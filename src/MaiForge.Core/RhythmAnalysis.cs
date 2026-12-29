// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

public readonly record struct RhythmPulse(double Seconds, double Strength, bool Downbeat = false);
public readonly record struct BeatGrid(double Bpm, double First, double Agreement, bool Unstable);
public sealed record RhythmAnalysis(RhythmPulse[] Attacks, RhythmPulse[] Beats)
{
    // Input is the exact decoder clock used by the editor (48 kHz, stereo PCM16).
    // Positive changes in three energy bands, at 2.5 ms intervals. Preserve the
    // leading silence: &first is relative to sample zero, not the first loud frame.
    public static RhythmPulse[] DetectAttacks(ReadOnlySpan<short> samples, CancellationToken cancel = default)
    {
        const int step = 120, fps = 400;
        var flux = new double[samples.Length / (step * 2)];
        double low = 0, mid = 0, oldBass = 0, oldBody = 0, oldHigh = 0;
        for (int i = 0, pos = 0; i < flux.Length; ++i)
        {
            if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
            double bass = 0, body = 0, high = 0;
            for (int j = 0; j < step; j++, pos += 2)
            {
                double x = (samples[pos] + samples[pos + 1]) / 65536d;
                low += .019 * (x - low);
                mid += .21 * (x - mid);
                bass += low * low;
                body += (mid - low) * (mid - low);
                high += (x - mid) * (x - mid);
            }
            double Rise(double energy, ref double previous)
            {
                double level = Math.Sqrt(energy / step);
                double change = Math.Max(0, level - previous);
                previous = Math.Max(level, previous * .92);
                return change;
            }
            flux[i] = 1.6 * Rise(bass, ref oldBass) + Rise(body, ref oldBody) + Rise(high, ref oldHigh);
        }
        if (flux.Length < 3 * fps) return [];
        var sorted = (double[])flux.Clone();
        Array.Sort(sorted);
        double scale = Math.Max(sorted[^1] * .05, sorted[(int)(sorted.Length * .995)]);
        if (scale < .0001) return [];
        var attacks = new List<RhythmPulse>();
        for (int i = 0; i < flux.Length; i++)
        {
            if (flux[i] < scale * .23) continue;
            int end = Math.Min(i + 16, flux.Length);
            int peak = i;
            for (int j = i + 1; j < end; j++)
                if (flux[j] > flux[peak]) peak = j;
            int onset = peak;
            while (onset > i && flux[onset - 1] >= .2 * flux[peak]) onset--;
            attacks.Add(new(onset / (double)fps, Math.Min(2, flux[peak] / scale)));
            i = peak + 15;
        }
        return [.. attacks];
    }

    // Model times carry metrical information at 50 Hz. Use nearby transients to
    // refine phase without quantizing the final offset to 20 ms.
    private RhythmPulse[] Anchors()
    {
        if (Beats.Length < 5) return Attacks;
        var result = new RhythmPulse[Beats.Length];
        int left = 0;
        for (int i = 0; i < Beats.Length; i++)
        {
            var beat = Beats[i];
            while (left < Attacks.Length && Attacks[left].Seconds < beat.Seconds - .04) left++;
            double best = 0, time = beat.Seconds;
            for (int j = left; j < Attacks.Length && Attacks[j].Seconds < beat.Seconds + .04; j++)
            {
                double value = Attacks[j].Strength * (1 - Math.Abs(beat.Seconds - Attacks[j].Seconds) / .045);
                if (value > best) { best = value; time = Attacks[j].Seconds; }
            }
            result[i] = beat with { Seconds = time, Strength = best > 0 ? 1 + best : .75 };
        }
        return result;
    }

    public BeatGrid? Estimate(double? knownBpm = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (knownBpm.HasValue && !(knownBpm.Value is >= 20 and <= 600))
            throw new ArgumentOutOfRangeException(nameof(knownBpm));
        var grid = EstimateFrom(Anchors(), knownBpm, cancel);
        if (Beats.Length < 5 || Attacks.Length < 5) return grid;
        var signal = EstimateFrom(Attacks, knownBpm, cancel);
        if (grid == null) return signal;
        // With a consistent pulse train the model may drift a few frames
        // early. Keep its downbeat choice but align it to the physical attack.
        if (signal is { Agreement: >= .85 } precise && Math.Abs(precise.Bpm / grid.Value.Bpm - 1) < .015)
        {
            double period = 60 / precise.Bpm;
            double n = Math.Round((grid.Value.First - precise.First) / period);
            return precise with { First = Math.Round(precise.First + Math.Max(0, n) * period, 5) };
        }
        return grid;
    }

    private static BeatGrid? EstimateFrom(RhythmPulse[] hits, double? knownBpm, CancellationToken cancel)
    {
        if (hits.Length < 5 || hits[^1].Seconds - hits[0].Seconds < 1.5) return null;
        if (knownBpm is { } locked) return Fit(hits, locked, true);
        // Vote with multiple spans so a missing beat or subdivisions do not
        // dominate. Long spans give sub-BPM seeds for a whole-song fit.
        var votes = new double[2701];
        const int rate = 400;
        var intervals = new double[rate * 8 + 16];
        for (int i = 0; i < hits.Length; i++)
        {
            if ((i & 127) == 0) cancel.ThrowIfCancellationRequested();
            for (int j = i + 1; j < hits.Length && j <= i + 32; j++)
            {
                double dt = hits[j].Seconds - hits[i].Seconds;
                if (dt > 10) break;
                if (dt < .22) continue;
                double mass = hits[i].Strength * hits[j].Strength;
                if (dt <= 8)
                {
                    int lag = (int)Math.Round(dt * rate);
                    for (int k = -6; k <= 6; ++k) intervals[lag + k] += (7 - Math.Abs(k)) * mass;
                }
                for (int count = Math.Max(1, (int)Math.Ceiling(dt)); count <= Math.Min(32, dt * 4.5); count++)
                {
                    int index = (int)Math.Round(600 * count / dt);
                    votes[index] += mass / Math.Sqrt(count);
                    if (count == j - i) votes[index] += mass * .65;
                }
            }
        }
        // Repeated accents are more reliable than the number of detected
        // attacks in dense music. Compare a lag with its local background.
        var periodic = new double[votes.Length];
        for (int i = 600; i < periodic.Length; i++)
        {
            for (int n = 1; n <= 8; n++)
            {
                int lag = (int)Math.Round(n * 600d * rate / i);
                periodic[i] += (intervals[lag] - .5 * (intervals[lag - 14] + intervals[lag + 14])) / Math.Sqrt(n);
            }
        }
        double maxVote = Math.Max(.001, votes.Max()), maxPeriod = Math.Max(.001, periodic.Max());
        for (int i = 600; i < votes.Length; i++)
            votes[i] = votes[i] / maxVote + periodic[i] / maxPeriod;
        double top = 0;
        BeatGrid? result = null;
        for (int i = 0; i < 14; ++i)
        {
            cancel.ThrowIfCancellationRequested();
            int index = Array.IndexOf(votes, votes.Max());
            if (index == 0 || votes[index] <= 0) break;
            var grid = Fit(hits, index / 10d, false);
            if (grid is { } candidate)
            {
                // A fast grid fits random attacks more easily. Account for the
                // share of each beat occupied by the matching window.
                double score = candidate.Agreement - Math.Min(.32, .08 * candidate.Bpm / 60) * .55
                    + .32 * periodic[index] / maxPeriod;
                if (score > top) { top = score; result = candidate; }
            }
            Array.Clear(votes, index - 5, Math.Min(11, votes.Length - index + 5));
        }
        return result;
    }

    private static BeatGrid? Fit(RhythmPulse[] hits, double bpm, bool locked)
    {
        double period = 60 / bpm;
        const int bins = 96;
        Span<double> histogram = stackalloc double[bins];
        histogram.Clear();
        foreach (var hit in hits)
        {
            int center = (int)Math.Round(hit.Seconds / period * bins) % bins;
            for (int i = -4; i <= 4; i++)
                histogram[(center + i + bins) % bins] += (5 - Math.Abs(i)) * hit.Strength;
        }
        int peak = 0;
        for (int i = 1; i < bins; i++) if (histogram[i] > histogram[peak]) peak = i;
        double origin = period * peak / bins;
        // Iteratively reject syncopation and fit the same integer beat indices.
        for (int pass = 0; pass < 4; pass++)
        {
            double w = 0, x = 0, y = 0, xx = 0, xy = 0;
            double tolerance = Math.Min(.18 * period, pass == 0 ? .08 : .038);
            foreach (var hit in hits)
            {
                double n = Math.Round((hit.Seconds - origin) / period);
                double error = hit.Seconds - origin - n * period;
                if (Math.Abs(error) > tolerance) continue;
                double weight = hit.Strength;
                w += weight; x += n * weight; y += error * weight;
                xx += n * n * weight; xy += n * error * weight;
            }
            if (w < 1 || w * xx - x * x < .0001) return null;
            double slope = locked ? 0 : (w * xy - x * y) / (w * xx - x * x);
            origin += (y - x * slope) / w;
            period += slope;
            if (!locked && pass == 2)
            {
                double rounded = Math.Round(60 / period);
                if (Math.Abs(60 / period - rounded) < .06 && Math.Abs(60 / rounded - period) * hits[^1].Seconds / period < .04)
                {
                    period = 60 / rounded;
                    locked = true;
                }
            }
        }
        double aligned = 0, total = 0, first = double.NaN, down = double.NaN;
        int count = 0, last = -1;
        foreach (var hit in hits)
        {
            total += hit.Strength;
            int n = (int)Math.Round((hit.Seconds - origin) / period);
            double time = origin + n * period;
            if (Math.Abs(time - hit.Seconds) > Math.Min(.16 * period, .04) || last == n) continue;
            if (double.IsNaN(first)) first = time;
            if (double.IsNaN(down) && hit.Downbeat) down = time;
            last = n;
            count++;
            aligned += hit.Strength;
        }
        if (count < 4) return null;
        double precision = aligned / total;
        double coverage = Math.Min(1, count / (1 + (hits[^1].Seconds - hits[0].Seconds) / period));
        double agreement = 2 * precision * coverage / Math.Max(1e-8, precision + coverage);
        if (agreement < .22) return null;
        // A late first recognised downbeat must not discard a long intro.
        if (down - first <= 4 * period + .001) first = down;
        if (Math.Abs(first) < .0015) first = 0;
        return new(Math.Round(60 / period, 4), Math.Round(first, 5), agreement, agreement < .62);
    }
}
