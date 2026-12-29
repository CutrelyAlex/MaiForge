// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using MaiForge.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record TrackedRhythm(RhythmAnalysis Rhythm, string? Model, string? Warning);

internal static class BeatTracker
{
    private static readonly SemaphoreSlim Inference = new(1);
    internal static TrackedRhythm Analyze(AudioTrack track, BeatEngine engine, CancellationToken token,
        IProgress<int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var pcm = MemoryMarshal.Cast<byte, short>(track.Pcm);
        var hits = RhythmAnalysis.DetectAttacks(pcm, token);
        var model = BeatModel.For(engine);
        if (model == null) return new(new(hits, []), null, null);
        if (track.Duration < 3) return new(new(hits, []), null, Tr("音频过短。"));
        if (model.Location is not { } path)
            return new(new(hits, []), null, Tr("缺少模型，已使用常规检测。"));
        Inference.Wait(token);
        try
        {
            var spect = BeatSpectrogram.Create(pcm, token);
            var beats = Predict(model.Load(path, token), spect, token, progress);
            if (beats.Length < 5) return new(new(hits, beats), null, Tr("模型节拍不足，已使用常规检测。"));
            return new(new(hits, beats), model.Id, null);
        }
        catch (Exception e) when (e is OnnxRuntimeException or DllNotFoundException or TypeInitializationException
            or IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException or EntryPointNotFoundException)
        {
            token.ThrowIfCancellationRequested();
            System.Diagnostics.Trace.WriteLine(e);
            return new(new(hits, []), null, e is InvalidDataException ? e.Message + "  " + Tr("常规检测") : Tr("模型不可用，已使用常规检测。"));
        }
        finally { Inference.Release(); }
    }

    // Shorter overlapping windows bound the quadratic attention buffers on desktops.
    // Discard predictions near chunk edges before looking for peaks across seams.
    private static RhythmPulse[] Predict(byte[] weights, float[] spect, CancellationToken token, IProgress<int>? progress)
    {
        const int bands = 128, border = 6, window = 600, overlap = 50;
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1,
            EnableMemoryPattern = false
        };
        using var session = new InferenceSession(weights, options);
        using var run = new RunOptions();
        using var registration = token.Register(() => run.Terminate = true);
        string inputName = session.InputMetadata.Keys.Single();
        int length = spect.Length / bands;
        var beat = new float[length];
        var downbeat = new float[length];
        int filled = 0;
        while (filled < length)
        {
            token.ThrowIfCancellationRequested();
            int start = filled == 0 ? -border : Math.Min(filled - overlap, length + border - window);
            int size = Math.Min(window, length + border - start);
            int end = start + size - border;
            var block = new float[size * bands];
            int from = Math.Max(start, 0);
            Array.Copy(spect, from * bands, block, (from - start) * bands, (Math.Min(start + size, length) - from) * bands);
            var tensor = new DenseTensor<float>(block, new[] { 1, size, bands });
            var input = NamedOnnxValue.CreateFromTensor(inputName, tensor);
            using var output = session.Run(new[] { input }, new[] { "beat", "downbeat" }, run);
            void Copy(string name, float[] target)
            {
                var values = output.Single(o => o.Name == name).AsTensor<float>();
                for (int i = filled; i < end; i++) target[i] = values[0, i - start];
            }
            Copy("beat", beat);
            Copy("downbeat", downbeat);
            filled = end;
            progress?.Report(100 * filled / length);
        }
        return Peaks(beat, downbeat);
    }

    internal static RhythmPulse[] Peaks(float[] beat, float[] downbeat)
    {
        static IEnumerable<int> Maxima(float[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] <= 0) continue;
                int best = i;
                for (int j = Math.Max(0, i - 3); j <= Math.Min(values.Length - 1, i + 3); j++)
                    if (values[j] > values[best]) best = j;
                if (best != i) continue;
                yield return i;
                i += 3;
            }
        }
        var frames = Maxima(beat).ToArray();
        var strong = new HashSet<int>();
        foreach (int down in Maxima(downbeat))
        {
            int index = Array.BinarySearch(frames, down);
            if (index < 0) index = ~index;
            if (index > 0 && (index == frames.Length || down - frames[index - 1] < frames[index] - down)) index--;
            if (index < frames.Length && Math.Abs(frames[index] - down) <= 5) strong.Add(frames[index]);
        }
        return frames.Select(f => new RhythmPulse(f / 50d, 1, strong.Contains(f))).ToArray();
    }
}
