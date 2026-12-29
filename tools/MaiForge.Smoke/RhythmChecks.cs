// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using MaiForge.Core;
using MaiForge.Desktop;

internal partial class Program
{
    private sealed class ModelResponse(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
    }

    private static AudioTrack Pulses(double bpm, double offset, int seconds = 16)
    {
        var pcm = new byte[AudioTrack.Rate * 4 * seconds];
        var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
        var noise = new Random(1);
        for (int i = 0; offset + i * 60 / bpm < seconds - .1; i++)
        {
            int start = (int)Math.Round((offset + i * 60 / bpm) * AudioTrack.Rate);
            for (int j = 0; j < 4800; j++)
            {
                double t = j / (double)AudioTrack.Rate;
                var value = (short)(Math.Exp(-55 * t) * (Math.Sin(t * 440) * (i % 4 == 0 ? 22000 : 14500)
                    + noise.Next(-4500, 4500)));
                samples[2 * (start + j)] = samples[2 * (start + j) + 1] = value;
            }
        }
        return new("clicks", pcm, AudioTrack.BuildPeaks(pcm));
    }

    private static async Task MeasureRhythm(string executable, string sample, string[] engines)
    {
        var tool = await Ffmpeg.Probe(executable, ToolSource.Selected, default);
        var audio = await AudioTrack.Load(sample, tool);
        var previous = Environment.GetEnvironmentVariable("MAIFORGE_SETTINGS");
        var root = Directory.CreateTempSubdirectory("MaiForgeRhythm").FullName;
        Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", root);
        try
        {
            foreach (string id in engines.Prepend("signal"))
            {
                var engine = id switch { "signal" => BeatEngine.Signal, "small0" => BeatEngine.Small,
                    "final0" => BeatEngine.Final, _ => throw new ArgumentException(id) };
                if (BeatModel.For(engine) is { } model)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(model.Managed)!);
                    File.Copy($"models/beat-this-{id}.onnx", model.Managed);
                }
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var data = BeatTracker.Analyze(audio, engine, default);
                var estimate = data.Rhythm.Estimate();
                Console.WriteLine($"{id}, {audio.Duration:F1}s audio, {watch.Elapsed.TotalSeconds:F2}s analysis, {estimate} {data.Warning}");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", previous);
            Directory.Delete(root, true);
        }
    }

    private static void CheckRhythm(string[] models)
    {
        string root = Directory.CreateTempSubdirectory("MaiForgeRhythm").FullName;
        var previous = Environment.GetEnvironmentVariable("MAIFORGE_SETTINGS");
        Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", root);
        try
        {
            foreach (var bpm in new[] { 75, 123.45, 150, 200, 240 })
            {
                var clicks = Pulses(bpm, 1.237);
                var rhythm = BeatTracker.Analyze(clicks, BeatEngine.Signal, default).Rhythm;
                var grid = rhythm.Estimate();
                Console.WriteLine($"{bpm} => {grid}");
                if (grid is not { } result || Math.Abs(result.Bpm - bpm) > .06 || Math.Abs(result.First - 1.237) > .005)
                    throw new Exception("Wrong tempo or lost leading silence.");
                if (rhythm.Estimate(bpm)?.Bpm != bpm) throw new Exception("BPM lock");
            }
            if (new RhythmAnalysis(RhythmAnalysis.DetectAttacks(new short[480000]), []).Estimate() != null)
                throw new Exception("False grid on silence");
            var pulses = Enumerable.Range(0, 30).Select(i => new RhythmPulse(.25 + i * .5, 1, i % 4 == 2)).ToArray();
            if (new RhythmAnalysis([], pulses).Estimate()?.First != 1.25) throw new Exception("Pickup");
            var audio = Pulses(150, .235);
            if (BeatModel.Final.Location == null && BeatTracker.Analyze(audio, BeatEngine.Final, default) is not { Warning: not null, Model: null })
                throw new Exception("Missing model");
            try { BeatTracker.Analyze(audio, BeatEngine.Signal, new(true)); throw new Exception("Cancel"); }
            catch (OperationCanceledException) { }
            var mock = BeatModel.Small with { Package = BeatModel.Small.Package with { Bytes = 4 } };
            using var bad = new HttpClient(new ModelResponse(new byte[4]));
            try { mock.Install(new Progress<InstallProgress>(), default, bad).GetAwaiter().GetResult(); throw new Exception("Checksum"); }
            catch (InvalidDataException) { }
            if (Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any()) throw new Exception("Leaked download");
            File.WriteAllBytes(mock.Managed, [1]);
            if (BeatTracker.Analyze(audio, BeatEngine.Small, default) is not { Warning: not null, Model: null } fallback ||
                fallback.Rhythm.Estimate()?.Bpm != 150) throw new Exception("Signal fallback");
            foreach (var id in models)
            {
                var engine = id switch { "small0" => BeatEngine.Small, "final0" => BeatEngine.Final, _ => throw new ArgumentException(id) };
                var model = BeatModel.For(engine)!;
                var bytes = File.ReadAllBytes($"models/beat-this-{id}.onnx");
                using var client = new HttpClient(new ModelResponse(bytes));
                model.Install(new Progress<InstallProgress>(), default, client).GetAwaiter().GetResult();
                var tracked = BeatTracker.Analyze(audio, engine, default);
                var grid = tracked.Rhythm.Estimate();
                Console.WriteLine($"{id}: {tracked.Rhythm.Beats.Length} pulses, {grid} {tracked.Warning}");
                if (tracked.Model != id || tracked.Rhythm.Beats.Length < 15 || grid is not { } estimate ||
                    Math.Abs(estimate.Bpm - 150) > .1 || Math.Abs(estimate.First - .235) > .015)
                    throw new Exception("Model inference or chunk boundary");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", previous);
            Directory.Delete(root, true);
        }
    }
}
