// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using MaiForge.Core;
using static MaiForge.Core.Messages;
using Part = MaiForge.Desktop.OnsetSession.Part;

namespace MaiForge.Desktop;

internal sealed partial class AudioAi
{
    internal sealed record Result(OnsetSession.Stem[] Stems, RhythmPulse[] Hits);

    internal async Task<Result> Analyze(AudioModel id, OnsetSession session,
        IProgress<int> progress, CancellationToken cancel, IProgress<string>? device = null)
    {
        cancel.ThrowIfCancellationRequested();
        var music = session.Music;
        if (music.Duration < .1) throw new InvalidDataException(Tr("音频太短，无法分析。"));
        if (!Ready(id)) throw new InvalidOperationException(Tr("请先安装音频组件。"));
        await Verify(id, cancel).ConfigureAwait(false);
        string work = Directory.CreateTempSubdirectory("maiforge-audio-").FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(work, "mix.pcm"), music.Pcm, cancel).ConfigureAwait(false);
            string? backend = null;
            void Report(string line)
            {
                if (int.TryParse(line, out int n)) progress.Report(Math.Clamp(n, 0, 95));
                else if (line.StartsWith("device:", StringComparison.Ordinal))
                {
                    backend = line[7..];
                    device?.Report(backend.ToUpperInvariant());
                }
            }
            string overlay = HasCuda ? CudaRoot : "";
            try
            {
                await Worker(id.ToString(), Folder(id), work, Report, cancel, overlay).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (!cancel.IsCancellationRequested &&
                (backend is "cuda" or "mps" or "xpu" || backend == null && overlay.Length > 0))
            {
                // A failed GPU import, out-of-memory error or unsupported kernel can leave the device unusable.
                // Restart once with the base runtime. The first window overwrites any partial stem files.
                progress.Report(-1);
                await Worker(id.ToString(), Folder(id), work, Report, cancel, forceCpu: true).ConfigureAwait(false);
            }
            if (id == AudioModel.Dettato)
            {
                var json = await File.ReadAllBytesAsync(Path.Combine(work, "hits.json"), cancel).ConfigureAwait(false);
                return new([], ParseHits(json, music.Pcm.Length / 4));
            }
            var stems = new List<OnsetSession.Stem>();
            foreach (var kind in new[] { Part.Drums, Part.Bass, Part.Vocals, Part.Other })
            {
                string path = Path.Combine(work, kind.ToString().ToLowerInvariant() + ".pcm");
                if (new FileInfo(path).Length != music.Pcm.Length)
                    throw new InvalidDataException(Tr("分轨长度与原曲不符。"));
                byte[] bytes = await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false);
                var audio = new AudioTrack("", bytes, AudioTrack.BuildPeaks(bytes));
                stems.Add(session.Prepare(audio, cancel, kind: kind));
                progress.Report(95 + stems.Count);
            }
            return new(stems.ToArray(), []);
        }
        finally { Clean(work); }
    }

    internal static RhythmPulse[] ParseHits(byte[] data, int frames)
    {
        using var json = JsonDocument.Parse(data);
        var pulses = new List<RhythmPulse>();
        long last = -1;
        foreach (var row in json.RootElement.EnumerateArray())
        {
            long frame = row[0].GetInt64();
            double strength = row[1].GetDouble();
            if (frame <= last || frame >= frames || !double.IsFinite(strength) || strength is < 0 or > 1)
                throw new InvalidDataException(Tr("鼓击数据无效。"));
            pulses.Add(new(frame / (double)AudioTrack.Rate, strength));
            last = frame;
        }
        return pulses.ToArray();
    }
}
