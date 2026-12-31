// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;

internal partial class Program
{
    private sealed class DeviceLog : IProgress<string>, IProgress<int>
    {
        internal readonly List<string> Devices = [];
        internal int Retries;
        public void Report(string name) => Devices.Add(name);
        public void Report(int progress) { if (progress == -1) Retries++; }
    }

    private sealed class AiFiles(string demucs, string drums) : HttpMessageHandler
    {
        internal bool Corrupt;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            string source = uri.Segments[^1] switch
            {
                "955717e8.safetensors" => demucs,
                "config.json" or "model.safetensors" => Path.Combine(drums, uri.Segments[^1]),
                _ when Corrupt && uri.AbsolutePath.EndsWith(".whl") => "",
                _ => throw new InvalidOperationException(uri.ToString())
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = Corrupt ? new ByteArrayContent([0]) : new StreamContent(File.OpenRead(source))
            });
        }
    }

    private static async Task CheckAudioAi(string[] files)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception("Audio AI: " + message); }
        var hits = AudioAi.ParseHits("[[0,0.5],[24000,1]]"u8.ToArray(), 48000);
        Check(hits.Length == 2 && hits[1].Seconds == .5 && hits[0].Strength == .5, "sample clock");
        foreach (string invalid in new[] { "[[24000,1],[24000,1]]", "[[-1,1]]", "[[48000,1]]", "[[0,4]]" })
        {
            try { AudioAi.ParseHits(System.Text.Encoding.UTF8.GetBytes(invalid), 48000); throw new Exception("invalid drum data"); }
            catch (InvalidDataException) { }
        }
        if (files.Length == 0) { Console.WriteLine("Drum data and sample clock OK"); return; }
        string root = Directory.CreateTempSubdirectory("MaiForge AI 测试-").FullName;
        try
        {
            var ai = new AudioAi(root, Path.GetFullPath(files[0]));
            var offline = new AiFiles(files[1], files[2]);
            using var client = new HttpClient(offline);
            var ffmpeg = await Ffmpeg.Probe(files[3], ToolSource.Selected, default);
            var music = await AudioTrack.Load(files[4], ffmpeg, maxSeconds: 12);
            var session = new OnsetSession(music);
            foreach (var id in new[] { AudioModel.Demucs, AudioModel.Dettato })
            {
                Check(!ai.Ready(id), "missing model");
                await ai.Install(id, new Progress<string>(), default, client);
                Check(ai.Ready(id), "offline installation");
                var log = new DeviceLog();
                var result = await ai.Analyze(id, session, log, default, log);
                Check(log.Devices.LastOrDefault() is "CPU" or "CUDA" or "MPS" or "XPU", "inference device");
                if (id == AudioModel.Demucs)
                    Check(result.Stems.Length == 4 && result.Stems.All(s => s.Audio.Pcm.Length == music.Pcm.Length &&
                        s.Audio.Peaks.Max() > 0 && s.Separated) && result.Stems.Select(s => s.Kind).Distinct().Count() == 4, "four aligned stems");
                else Check(result.Hits.Length > 0 && result.Hits.All(h => h.Seconds < music.Duration), "real transients");
                Console.WriteLine($"{id} ({string.Join(" -> ", log.Devices)}): {result.Stems.Length} stems, {result.Hits.Length} unique drum times in {music.Duration}s");
            }
            offline.Corrupt = true;
            try { await ai.Install(AudioModel.Dettato, new Progress<string>(), default, client); throw new Exception("bad model"); }
            catch (InvalidDataException) { }
            Check(ai.Ready(AudioModel.Dettato) && !Directory.EnumerateDirectories(root, "*.partial").Any(), "rollback");
            string venv = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(files[0]))!, ".."));
            if (OperatingSystem.IsWindows() && File.Exists(Path.Combine(venv, "pyvenv.cfg")))
            {
                // Reuse the local test venv's packages without changing its files or downloading CUDA.
                var managed = new AudioAi(root, "");
                string runtime = Path.Combine(root, "runtime-v1"), env = Path.Combine(runtime, "env");
                Directory.CreateDirectory(Path.Combine(env, "Scripts"));
                Directory.CreateDirectory(Path.Combine(env, "Lib/site-packages"));
                File.Copy(files[0], Path.Combine(env, "Scripts/python.exe"));
                File.Copy(Path.Combine(venv, "pyvenv.cfg"), Path.Combine(env, "pyvenv.cfg"));
                File.WriteAllText(Path.Combine(env, "Lib/site-packages/base.pth"), Path.Combine(venv, "Lib/site-packages"));
                File.WriteAllText(Path.Combine(runtime, "ready"), "");
                Check(managed.HasRuntime && !managed.HasCuda && managed.CudaBytes > int.MaxValue, "CPU runtime upgrade");
                try { await managed.InstallCuda(new Progress<string>(), default, client); throw new Exception("bad CUDA package"); }
                catch (InvalidDataException) { }
                Check(!managed.HasCuda && managed.Ready(AudioModel.Demucs) && !Directory.EnumerateFiles(runtime, "*.whl").Any(), "CUDA rollback");
                string overlay = Path.Combine(runtime, "torch-cu128");
                Directory.CreateDirectory(Path.Combine(overlay, "torch/lib"));
                File.WriteAllText(Path.Combine(overlay, "ready"), "");
                File.WriteAllText(Path.Combine(overlay, "torch/lib/torch_cuda.dll"), "");
                File.WriteAllText(Path.Combine(overlay, "torch/__init__.py"), "raise OSError('GPU runtime unavailable')");
                var fallback = new DeviceLog();
                var retry = await managed.Analyze(AudioModel.Dettato, session, fallback, default, fallback);
                Check(fallback.Retries == 1 && fallback.Devices.SequenceEqual(["CPU"]) && retry.Hits.Length > 0, "CPU recovery");
                File.WriteAllText(Path.Combine(overlay, "torch/__init__.py"), """
                    from pathlib import Path
                    print('device:cuda', flush=True)
                    Path('drums.pcm').write_bytes(b'partial')
                    raise RuntimeError('CUDA out of memory')
                    """);
                fallback = new DeviceLog();
                retry = await managed.Analyze(AudioModel.Demucs, session, fallback, default, fallback);
                Check(fallback.Retries == 1 && fallback.Devices.SequenceEqual(["CUDA", "CPU"]) &&
                    retry.Stems.All(s => s.Audio.Pcm.Length == music.Pcm.Length), "discard partial GPU render");
                Console.WriteLine("Broken CUDA download, GPU load failure and partial GPU render recovered on CPU");
            }
            using var stop = new CancellationTokenSource(300);
            try { await ai.Analyze(AudioModel.Demucs, session, new Progress<int>(), stop.Token); throw new Exception("ignored cancellation"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Console.WriteLine("Offline component download, failure recovery and inference cancellation OK");
        }
        finally { Directory.Delete(root, true); }
    }
}
