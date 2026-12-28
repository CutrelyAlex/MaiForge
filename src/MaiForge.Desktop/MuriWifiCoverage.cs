// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal sealed partial class MuriAnalysis
{
    // Test the two hand motions alone. Neither a candidate's own sweep nor an
    // unrelated tap may help prove that the fan completes a whole branch.
    private Dictionary<SlideRoute, Visit[]> WifiCoverage()
    {
        var sweeps = new Dictionary<SlideRoute, Visit[]>(ReferenceEqualityComparer.Instance);
        if (!_strokes.Any(s => s.Route.Fan == 0)) return sweeps;
        var branches = Enumerable.Range(0, _strokes.Count)
            .Where(i => _strokes[i].Route is { First: true, Fan: 2 })
            .ToLookup(i => (_strokes[i].Note.Beat, _strokes[i].Note.Stagger, _strokes[i].Route.StartKey));
        var cache = new Dictionary<(int, int), Visit[]>();
        for (int i = 1; i + 1 < _strokes.Count; i++)
        {
            var fan = _strokes[i];
            var r = fan.Route;
            if (r is not { Fan: 0, First: true, Parts.Count: 1 } || !fan.Last ||
                Math.Abs(r.StartKey - r.Parts[0].Key) != 4) continue;
            var candidates = branches[(fan.Note.Beat, fan.Note.Stagger, r.StartKey)];
            if (!candidates.Any()) continue;
            cancel.ThrowIfCancellationRequested();
            // Scene builds each fan in left / middle / right order. The hands
            // aim between the middle and outer destinations (D5/D6 for 1w5).
            var trial = new MuriAnalysis(cancel, limits) { _noise = _noise };
            Visit[] Sweep(int side)
            {
                var key = (r.StartKey, side);
                if (!cache.TryGetValue(key, out var visits))
                {
                    var start = Key(r.StartKey);
                    var end = Polar(Angle(r.Parts[0].Key) + side * 22.5, 480);
                    var points = new SKPoint[r.Points.Length];
                    for (int p = 0; p < points.Length; p++)
                        points[p] = start + ScalePoint(end - start, (float)p / (points.Length - 1));
                    cache[key] = visits = SampleVisits(points, 100);
                }
                trial.AddSweep(fan, visits, physical: true);
                return visits;
            }
            var left = Sweep(-1);
            var right = Sweep(1);
            foreach (var list in trial._contacts.Values) list.Sort((a, b) => a.Down.CompareTo(b.Down));
            bool Complete(Stroke stroke, out double finish)
            {
                finish = 0;
                trial.Judge(stroke);
                if (!trial._progress.TryGetValue(stroke.Route, out var trace) ||
                    trace.Length != stroke.Areas.Length || trace[^1].Fraction != 1) return false;
                finish = trace[^1].Time;
                return true;
            }
            if (!Complete(_strokes[i - 1], out _) || !Complete(fan, out _) || !Complete(_strokes[i + 1], out _)) continue;
            foreach (int first in candidates)
            {
                cancel.ThrowIfCancellationRequested();
                var start = _strokes[first].Route;
                if (sweeps.ContainsKey(start) || start.Start >= r.End || start.End <= r.Start) continue;
                double previous = r.Start;
                for (int j = first; j < _strokes.Count; j++)
                {
                    var stroke = _strokes[j];
                    if (stroke.Route.Fan != 2 || !Complete(stroke, out double hit) || hit < previous - Epsilon) break;
                    previous = hit;
                    if (!stroke.Last) continue;
                    double expected = stroke.At(stroke.Areas[^1].Enter);
                    double tolerance = 42 * Tick + Math.Min(22d / 60, (stroke.Route.End - expected) / 4);
                    if (Math.Abs(hit - expected) > tolerance + Epsilon) break;
                    // Only remove the extra action. Keep all heads, judgements,
                    // arrow traces and collision checks, including explicit '/'.
                    for (int k = first; k <= j; k++) sweeps[_strokes[k].Route] = [];
                    sweeps[_strokes[i - 1].Route] = left;
                    sweeps[r] = [];
                    sweeps[_strokes[i + 1].Route] = right;
                    break;
                }
            }
        }
        return sweeps;
    }
}
