// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;

namespace MaiForge.Core;

/// <summary>Lightweight harmonic/percussive separation for listening. Transients include non-drum instruments.</summary>
public static class Percussion
{
    private const int Size = 2048, Hop = Size / 4, Bins = Size / 2 + 1, Radius = 8, Width = 2 * Radius + 1;
    private static readonly SpectrumPlan Plan = new(Size);
    private static readonly double[] Hann = Enumerable.Range(0, Size).Select(i =>
        .5 - .5 * Math.Cos(2 * Math.PI * i / Size)).ToArray();

    // Streaming version of the 17 x 17 median-mask experiment. Only 17 spectra and
    // one overlap buffer stay resident, independent of the length of the recording.
    public static void Extract(ReadOnlySpan<short> pcm, Span<short> output, CancellationToken cancel, IProgress<int>? progress = null)
    {
        if (pcm.Length != output.Length || pcm.Length % 2 != 0) throw new ArgumentException(nameof(output));
        cancel.ThrowIfCancellationRequested();
        int samples = pcm.Length / 2, frames = (samples + Hop - 1) / Hop;
        var energy = new float[Width * Bins];
        var spectra = new Complex[Width * Size];
        var overlap = new Complex[Size];
        Span<float> lateral = stackalloc float[Width];
        Span<float> vertical = stackalloc float[Width];
        int last = -1;
        for (int f = -1; f <= frames + 1; f++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int t = f == -1 ? -1 : f + Radius; t <= Math.Min(frames + 1, f + Radius); t++)
            {
                int slot = (t + 1) % Width;
                var spectrum = spectra.AsSpan(slot * Size, Size);
                for (int i = 0; i < Size; ++i)
                {
                    int k = t * Hop + i - Size / 2;
                    spectrum[i] = (uint)k < (uint)samples ? new Complex(pcm[k * 2] * Hann[i], pcm[k * 2 + 1] * Hann[i]) : default;
                }
                // Pack L and R into one FFT. The sum of mirrored bin powers is
                // proportional to stereo power, so both channels share a single real mask.
                Plan.Forward(spectrum);
                for (int k = 0; k < Bins; k++)
                    energy[slot * Bins + k] = (float)(Power(spectrum[k]) + Power(spectrum[(Size - k) % Size]));
            }

            int row = (f + 1) % Width;
            var current = spectra.AsSpan(row * Size, Size);
            for (int k = 0; k < Bins; ++k)
            {
                for (int j = 0; j < Width; j++)
                {
                    int neighbor = Math.Clamp(f + j - Radius, -1, frames + 1);
                    lateral[j] = energy[((neighbor + 1) % Width) * Bins + k];
                    vertical[j] = energy[row * Bins + Math.Clamp(k + j - Radius, 0, Bins - 1)];
                }
                lateral.Sort();
                vertical.Sort();
                double mask = vertical[Radius] / (vertical[Radius] + lateral[Radius] + 1e-20);
                current[k] = Complex.Conjugate(current[k]) * mask;
                if (k > 0 && k < Size / 2) current[Size - k] = Complex.Conjugate(current[Size - k]) * mask;
            }
            Plan.Forward(current);
            // Squared Hann windows sum to 1.5 with a quarter-window hop.
            for (int i = 0; i < Size; ++i) overlap[i] += Complex.Conjugate(current[i]) * (Hann[i] / (1.5 * Size));
            int start = f * Hop - Size / 2;
            if (start >= 0)
                for (int i = 0; i < Hop && start + i < samples; ++i)
                {
                    output[2 * (start + i)] = ToPcm(overlap[i].Real);
                    output[2 * (start + i) + 1] = ToPcm(overlap[i].Imaginary);
                }
            Array.Copy(overlap, Hop, overlap, 0, Size - Hop);
            Array.Clear(overlap, Size - Hop, Hop);
            int percent = (f + 2) * 100 / (frames + 3);
            if (last != percent) progress?.Report(last = percent);
        }
        static double Power(Complex z) => z.Real * z.Real + z.Imaginary * z.Imaginary;
        static short ToPcm(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
    }
}
