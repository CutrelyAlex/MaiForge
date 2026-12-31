// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;

namespace MaiForge.Core;

/// <summary>Audio-time attack candidates, independent of tempo fitting, snapping and chart contents.</summary>
public sealed class OnsetAnalysis
{
    private const int Fps = 200, Hop = 120, Size = 768, Part = Size / 3;
    private static readonly SpectrumPlan Plan = new(Part);
    private static readonly double[] Hann = Enumerable.Range(0, Size)
        .Select(i => .5 - .5 * Math.Cos(2 * Math.PI * i / (Size - 1))).ToArray();
    private static readonly Complex[] Roots = Enumerable.Range(0, Size)
        .Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Size)).ToArray();
    // 30, 130, 350, 2200 and 10000 Hz at 31.25 Hz per bin.
    private static readonly int[] Edges = [1, 5, 12, 71, 320];
    private static readonly float[] HalfBand = Enumerable.Range(0, 10).Select(i =>
    {
        double x = (2 * i + 1) * Math.PI;
        return (float)(Math.Sin(x / 2) / x * (.5 + .5 * Math.Cos(x / 20)));
    }).ToArray();

    private readonly float[] _curve;
    private readonly RhythmPulse[] _ranked;

    private OnsetAnalysis(float[] curve, CancellationToken cancel)
    {
        _curve = curve;
        var maxima = new List<int>();
        for (int i = 1; i + 1 < curve.Length; i++)
            if (curve[i] > .00001f && curve[i] > curve[i - 1] && curve[i] >= curve[i + 1]) maxima.Add(i);
        cancel.ThrowIfCancellationRequested();
        maxima.Sort((a, b) => curve[a] == curve[b] ? a.CompareTo(b) : curve[b].CompareTo(curve[a]));
        var blocked = new bool[curve.Length];
        var peaks = new List<RhythmPulse>();
        foreach (int i in maxima)
        {
            if (blocked[i]) continue;
            // The flux spans two hops. Report its midpoint, not the trailing window.
            peaks.Add(new((i - 1) / (double)Fps, curve[i]));
            for (int j = Math.Max(0, i - 7); j <= Math.Min(i + 7, blocked.Length - 1); ++j) blocked[j] = true;
        }
        _ranked = peaks.ToArray();
    }

    /// <summary>Rank across the requested interval, never fill a quiet second with invented attacks.</summary>
    public RhythmPulse[] Select(double start, double end, int perSecond)
    {
        if (start >= end || perSecond <= 0) return [];
        int budget = (int)Math.Clamp(Math.Round((end - start) * perSecond), 1, Math.Max(1, _ranked.Length));
        return _ranked.Where(p => p.Seconds >= start && p.Seconds < end)
            .Take(budget).OrderBy(p => p.Seconds).ToArray();
    }

    public OnsetAnalysis Blend(OnsetAnalysis other, CancellationToken cancel = default)
    {
        var sum = new float[_curve.Length];
        for (int i = 0; i < sum.Length; ++i)
            sum[i] = i >= other._curve.Length ? _curve[i] : .5f * (_curve[i] + other._curve[i]);
        return new(sum, cancel);
    }

    /// <summary>Interleaved 48 kHz stereo PCM16. Leading silence and the exact sample clock are retained.</summary>
    public static OnsetAnalysis Analyze(ReadOnlySpan<short> pcm, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        int frames = pcm.Length / (Hop * 4) + 1;
        float[][] bands = [new float[frames], new float[frames], new float[frames], new float[frames]];
        var window = new float[Size];
        var fft = new Complex[Size];
        var history = new float[2 * Edges[^1]];
        for (int f = 0; f < frames; ++f)
        {
            if ((f & 31) == 0) cancel.ThrowIfCancellationRequested();
            // Centered 2:1 low-pass decimation. Only retain the samples needed by this frame.
            Array.Copy(window, Hop, window, 0, Size - Hop);
            for (int i = f == 0 ? Size / 2 : Size - Hop; i < Size; i++)
            {
                int origin = (f * Hop - Size / 2 + i) * 4;
                float sample = .5f * Stereo(pcm, origin);
                for (int j = 0; j < HalfBand.Length; j++)
                {
                    int offset = j * 4 + 2;
                    sample += HalfBand[j] * (Stereo(pcm, origin - offset) + Stereo(pcm, origin + offset));
                }
                window[i] = sample / 65536;
            }

            // 768 = 3 x 256. Combine only the positive-frequency bins in the four bands.
            for (int lane = 0; lane < 3; lane++)
            {
                var part = fft.AsSpan(lane * Part, Part);
                for (int i = 0, j = lane; i < Part; i++, j += 3) part[i] = window[j] * Hann[j];
                Plan.Forward(part);
            }
            for (int band = 0; band < bands.Length; band++)
            {
                float flux = 0;
                for (int k = Edges[band]; k < Edges[band + 1]; k++)
                {
                    int i = k % Part;
                    var z = fft[i] + Roots[k] * fft[Part + i] + Roots[k * 2] * fft[Part * 2 + i];
                    float magnitude = (float)Math.Sqrt(z.Real * z.Real + z.Imaginary * z.Imaginary);
                    float next = MathF.Log(1 + 5 * magnitude);
                    int slot = (f & 1) * Edges[^1] + k;
                    flux += Math.Max(0, next - history[slot]);
                    history[slot] = next;
                }
                if (f >= 2) bands[band][f] = flux / (Edges[band + 1] - Edges[band]);
            }
        }
        var curve = new float[frames];
        var smooth = new float[frames];
        foreach (var band in bands)
        {
            cancel.ThrowIfCancellationRequested();
            // Gaussian blur (sigma 1 hop), subtract half of the local 205 ms floor.
            for (int i = 0; i < frames; i++)
            {
                smooth[i] = band[i] * .398943f;
                ReadOnlySpan<float> kernel = [.241971f, .053991f, .004432f, .000134f];
                for (int j = 1; j <= kernel.Length; j++)
                    smooth[i] += kernel[j - 1] * (band[Math.Max(0, i - j)] + band[Math.Min(frames - 1, i + j)]);
            }
            double sum = 0;
            for (int j = -20; j <= 20; ++j) sum += smooth[Math.Clamp(j, 0, frames - 1)];
            for (int i = 0; i < frames; i++)
            {
                band[i] = Math.Max(0, smooth[i] - (float)(sum / 82));
                sum += smooth[Math.Min(frames - 1, i + 21)] - smooth[Math.Max(0, i - 20)];
            }
            Array.Copy(band, smooth, frames);
            Array.Sort(smooth);
            float scale = .25f / (smooth[(int)((frames - 1) * .99)] + .0001f);
            for (int i = 0; i < frames; i++) curve[i] += band[i] * scale;
        }
        return new(curve, cancel);
    }

    private static int Stereo(ReadOnlySpan<short> samples, int i) =>
        (uint)(i + 1) < (uint)samples.Length ? samples[i] + samples[i + 1] : 0;
}

internal sealed class SpectrumPlan
{
    private readonly Complex[] _roots;
    private readonly (int A, int B)[] _swap;

    internal SpectrumPlan(int size)
    {
        if (!BitOperations.IsPow2(size)) throw new ArgumentOutOfRangeException(nameof(size));
        _roots = Enumerable.Range(0, size / 2).Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / size)).ToArray();
        var swaps = new List<(int, int)>();
        for (int i = 1, j = 0; i < size; i++)
        {
            int bit = size >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j |= bit;
            if (i < j) swaps.Add((i, j));
        }
        _swap = swaps.ToArray();
    }

    internal void Forward(Span<Complex> samples)
    {
        foreach (var (i, j) in _swap) (samples[i], samples[j]) = (samples[j], samples[i]);
        for (int step = 2; step <= samples.Length; step *= 2)
        {
            int stride = samples.Length / step;
            for (int start = 0; start < samples.Length; start += step)
            for (int j = 0; j < step / 2; j++)
            {
                int a = start + j, b = a + step / 2;
                var t = _roots[j * stride] * samples[b];
                samples[b] = samples[a] - t;
                samples[a] += t;
            }
        }
    }
}
