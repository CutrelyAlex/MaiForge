// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static class FreehandRecognizer
{
    internal readonly record struct Result(string Path, int Start, int End, double Error);

    // Only 64 endpoint pairs are possible. Cache immutable samples, never a user's strokes.
    private sealed record Template(string Path, SKPoint[] Samples);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), Template[]> Cache = new();

    private static Template[] Templates(int start, int end)
    {
        var candidates = new List<Template>();
        foreach (var shape in Notation.Shapes)
        {
            // The central path of Wifi is indistinguishable from a straight line.
            if (shape == "w") continue;
            int[] turns = shape == "V" ? [Notation.Wrap(start - 2), Notation.Wrap(start + 2)] : [0];
            foreach (int turn in turns)
            {
                string path;
                try { path = Notation.Path(start, shape, end, turn); }
                catch (ArgumentException) { continue; }
                candidates.Add(new(path, Resample(FieldGeometry.Route(start, path), 48)));
            }
        }
        return candidates.ToArray();
    }

    public static Result? Recognize(IReadOnlyList<SKPoint> stroke)
    {
        if (stroke.Count < 2 || stroke[0].Length is < 320 or > 578 || stroke[^1].Length is < 320 or > 578)
            return null;
        int start = FieldGeometry.KeyAt(stroke[0]), end = FieldGeometry.KeyAt(stroke[^1]);
        // Ignore a click that only crossed the boundary between neighbouring keys.
        float minimumTravel = start == end ? 280 : 140;
        if (!stroke.Any(p => (p - stroke[0]).Length >= minimumTravel)) return null;
        var drawn = Resample(stroke, 48);
        Result? best = null;
        foreach (var candidate in Cache.GetOrAdd((start, end), pair => Templates(pair.Item1, pair.Item2)))
        {
            var expected = candidate.Samples;
            float scale = (float)FitScale(expected, drawn);
            double error = 0;
            for (int i = 0; i < expected.Length; i++)
                error += (new SKPoint(expected[i].X * scale, expected[i].Y * scale) - drawn[i]).Length;
            error /= expected.Length * 480;
            if (best is null || error < best.Value.Error)
                best = new(candidate.Path, start, end, error);
        }
        return best is { Error: <= .20 } value ? value : null;
    }

    private static double FitScale(SKPoint[] expected, SKPoint[] drawn)
    {
        double numerator = 0, denominator = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            numerator += expected[i].X * drawn[i].X + expected[i].Y * drawn[i].Y;
            denominator += expected[i].X * expected[i].X + expected[i].Y * expected[i].Y;
        }
        return denominator <= .001 ? 1 : Math.Clamp(numerator / denominator, .55, 1.45);
    }

    private static SKPoint[] Resample(IReadOnlyList<SKPoint> source, int count)
    {
        double total = 0;
        for (int i = 1; i < source.Count; i++) total += (source[i] - source[i - 1]).Length;
        if (total <= .001) return Enumerable.Repeat(source[0], count).ToArray();
        var result = new SKPoint[count];
        int segment = 1;
        double passed = 0;
        for (int i = 0; i < count; i++)
        {
            double wanted = total * i / (count - 1);
            while (segment < source.Count - 1 && passed + (source[segment] - source[segment - 1]).Length < wanted)
            {
                passed += (source[segment] - source[segment - 1]).Length;
                segment++;
            }
            double length = (source[segment] - source[segment - 1]).Length;
            double fraction = length <= .001 ? 0 : (wanted - passed) / length;
            var delta = source[segment] - source[segment - 1];
            float t = (float)Math.Clamp(fraction, 0, 1);
            result[i] = source[segment - 1] + new SKPoint(delta.X * t, delta.Y * t);
        }
        return result;
    }
}
