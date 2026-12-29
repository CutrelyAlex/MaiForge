// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;

namespace MaiForge.Desktop;

// CPJKU/beat_this preprocessing.LogMelSpect (MIT, see Assets/BeatThis).
// Periodic Hann, centered reflect padding, |FFT| / sqrt(N), Slaney scale
// without filter-area normalization and log1p(1000 * magnitude).
internal static class BeatSpectrogram
{
    private const int Size = 1024, Bands = 128, Hop = 441, Radius = 24;
    private static readonly float[] Window = Enumerable.Range(0, Size)
        .Select(i => .5f - .5f * MathF.Cos(2 * MathF.PI * i / Size)).ToArray();
    private static readonly Complex[] Roots = Enumerable.Range(0, Size / 2)
        .Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Size)).ToArray();
    private static readonly (int Bin, float Weight)[][] Filters = MelFilters();
    private static readonly float[][] Kernel = ResamplingKernel();

    private static (int, float)[][] MelFilters()
    {
        static double Mel(double hz) => hz < 1000 ? .015 * hz : 15 + 27 * Math.Log(hz / 1000) / Math.Log(6.4);
        static double Hz(double mel) => mel < 15 ? mel / .015 : 1000 * Math.Pow(6.4, (mel - 15) / 27);
        var edges = Enumerable.Range(0, Bands + 2)
            .Select(i => Hz(Mel(30) + (Mel(11000) - Mel(30)) * i / (Bands + 1))).ToArray();
        return Enumerable.Range(0, Bands).Select(b =>
        {
            var weights = new List<(int, float)>();
            for (int i = 0; i <= Size / 2; i++)
            {
                double hz = i * 22050d / Size;
                double weight = Math.Min((hz - edges[b]) / (edges[b + 1] - edges[b]),
                    (edges[b + 2] - hz) / (edges[b + 2] - edges[b + 1]));
                if (weight > 0) weights.Add((i, (float)weight));
            }
            return weights.ToArray();
        }).ToArray();
    }

    // Exact 147:320 clock ratio with a centered windowed-sinc low-pass filter.
    private static float[][] ResamplingKernel() => Enumerable.Range(0, 147).Select(p =>
    {
        var kernel = new float[Radius * 2];
        for (int j = 0; j < kernel.Length; j++)
        {
            double t = j - Radius + 1 - p / 147d, x = Math.PI * t * (147d / 320);
            kernel[j] = (float)((x == 0 ? 1 : Math.Sin(x) / x) * (.5 + .5 * Math.Cos(Math.PI * t / Radius)));
        }
        float sum = kernel.Sum() * 65536;
        for (int i = 0; i < kernel.Length; i++) kernel[i] /= sum;
        return kernel;
    }).ToArray();

    internal static float[] Create(ReadOnlySpan<short> source, CancellationToken token)
    {
        var mono = new float[(int)((long)(source.Length / 2) * 147 / 320)];
        if (mono.Length < Size) return [];
        for (int i = 0; i < mono.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int start = (int)((long)i * 320 / 147) - Radius + 1;
            var kernel = Kernel[i % 147 * 320 % 147];
            int end = Math.Min(kernel.Length, source.Length / 2 - start);
            float sum = 0;
            for (int j = Math.Max(0, -start); j < end; j++)
            {
                int k = (start + j) * 2;
                sum += (source[k] + source[k + 1]) * kernel[j];
            }
            mono[i] = sum;
        }
        return LogMel(mono, token);
    }

    internal static float[] LogMel(float[] mono, CancellationToken token)
    {
        int frames = mono.Length / Hop + 1;
        var mel = new float[frames * Bands];
        var data = new Complex[Size];
        var magnitude = new float[Size / 2 + 1];
        for (int frame = 0; frame < frames; frame++)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < Size; i++)
            {
                int sample = Math.Abs(frame * Hop + i - Size / 2);
                if (sample >= mono.Length) sample = mono.Length * 2 - 2 - sample;
                data[i] = mono[sample] * Window[i];
            }
            Fft(data);
            for (int i = 0; i < magnitude.Length; i++) magnitude[i] = (float)data[i].Magnitude / 32;
            for (int b = 0; b < Bands; b++)
            {
                float sum = 0;
                foreach (var (bin, weight) in Filters[b]) sum += magnitude[bin] * weight;
                mel[frame * Bands + b] = MathF.Log(1 + 1000 * sum);
            }
        }
        return mel;
    }

    private static void Fft(Complex[] data)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j |= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int step = 2; step <= Size; step *= 2)
        for (int start = 0; start < Size; start += step)
        for (int j = 0; j < step / 2; j++)
        {
            int a = start + j, b = a + step / 2;
            Complex t = Roots[j * (Size / step)] * data[b];
            data[b] = data[a] - t;
            data[a] += t;
        }
    }
}
