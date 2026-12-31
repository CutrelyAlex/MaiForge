// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed record SlideBrush(string Pads, bool Marginal);

internal sealed partial class MuriAnalysis
{
    // Only a neighbouring sweep changes size. Keep the target's own hand, ordered
    // pads, head presses, release frames and independent button checks unchanged.
    private void JudgeSlides(Scene scene)
    {
        var moving = _hands.Where(h => h.Slide != null).Select(h => h.Slide!).ToLookup(s => s.Note.Id);
        var samples = new Dictionary<(SKPoint[] Path, float Radius), Visit[]>();
        var fans = _strokes.Where(s => s.Route.Fan != 2)
            .ToLookup(s => (s.Note.Id, s.Route.Start, s.Route.End));

        foreach (var target in _strokes)
        {
            cancel.ThrowIfCancellationRequested();
            var r = target.Route;
            if (r.Fan is -1 or 1) continue;
            Stroke[] lanes = r.Fan == 0 ? fans[(target.Note.Id, r.Start, r.End)].ToArray() : [target];
            double from = Frame(r.First ? (double)target.Note.TimeSeconds - 15 * Tick : r.Start);
            double until = Frame(r.End + 3 * Tick);
            List<Stroke>? neighbours = null;
            // Each replay owns its results. Only the outer pass can supply
            // an issue and the corresponding arrow trace to the main report.
            MuriAnalysis? Replay(int radius)
            {
                if (neighbours == null)
                {
                    neighbours = [];
                    foreach (var v in scene.Candidates(from - 4 * Tick, until))
                    {
                        if (v.Note == target.Note) continue;
                        foreach (var s in moving[v.Note.Id])
                            if (s.Route.Start <= until && s.Route.End + 4 * Tick >= from) neighbours.Add(s);
                    }
                }
                if (neighbours.Count == 0) return null;
                var replay = new MuriAnalysis(cancel, limits) { _noise = _noise };
                foreach (string pad in lanes.SelectMany(s => s.Areas).Select(a => a.Pad).Distinct())
                    if (_contacts.TryGetValue(pad, out var list))
                        replay._contacts[pad] = list.Where(c => c.Down <= until && c.Up >= from &&
                            (!c.Sweep || c.Source == target.Note)).ToList();
                foreach (var s in neighbours)
                {
                    cancel.ThrowIfCancellationRequested();
                    float size = s.Route.Fan == 2 ? radius : TouchLimits.WifiRadius(radius);
                    var visits = s.Visits;
                    if (radius != TouchLimits.DefaultSlideWarningRadius &&
                        !samples.TryGetValue((s.Motion, size), out visits))
                        samples[(s.Motion, size)] = visits = SampleVisits(s.Motion, size);
                    replay.AddSweep(s, visits, physical: true);
                }
                foreach (var list in replay._contacts.Values) list.Sort((a, b) => a.Down.CompareTo(b.Down));
                replay.JudgeLanes(lanes);
                return replay;
            }

            int previous = _issues.Count;
            if (limits.SlideWarningRadius != TouchLimits.DefaultSlideWarningRadius &&
                Replay(limits.SlideWarningRadius) is { } outer)
            {
                foreach (var (route, trace) in outer._progress) _progress[route] = trace;
                _issues.AddRange(outer._issues);
            }
            else JudgeLanes(lanes);
            if (_issues.Count == previous || limits.SlideWarningRadius == 0) continue;

            // A direct hit stays red. Recheck the same branch (or all three
            // lanes of one fan) because another source may take over a skip.
            var point = Replay(0);
            if (point == null || point._issues.Count > 0) continue;
            bool marginal = limits.SlideRiskRadius != limits.SlideWarningRadius &&
                (limits.SlideRiskRadius == 0 || Replay(limits.SlideRiskRadius)?._issues.Count == 0);
            var pads = new List<string>();
            foreach (var lane in lanes)
            foreach (var h in _progress[lane.Route])
            {
                if (h.Skipped || h.Source == target.Note.Id) continue;
                if (point._contacts.TryGetValue(h.Pad, out var contacts) &&
                    contacts.Any(c => c.Source.Id == h.Source && c.Down <= h.Time + Epsilon && c.Up >= h.Time - Epsilon)) continue;
                if (!pads.Contains(h.Pad)) pads.Add(h.Pad);
            }
            // Larger contact can also change release timing without introducing
            // an extra pad. Avoid attributing that to an unrelated button.
            _issues[^1] = _issues[^1] with { Brush = new(string.Join("、", pads), marginal) };
        }
    }

    private void JudgeLanes(Stroke[] lanes)
    {
        foreach (var s in lanes) Judge(s);
        if (lanes.Length != 3 || lanes.Any(s => !_progress.TryGetValue(s.Route, out var trace) ||
                trace.Length == 0 || trace[^1].Fraction < 1)) return;
        var last = lanes.MaxBy(s => _progress[s.Route][^1].Time)!;
        var hit = _progress[last.Route][^1];
        double expected = lanes.Max(s => s.At(s.Areas[^1].Enter));
        if (hit.Time >= expected - 42 * Tick - (last.Route.End - expected) / 4 || hit.Source == last.Note.Id) return;
        var source = _contacts[hit.Pad].First(c => c.Source.Id == hit.Source).Source;
        _issues.Add(new(MuriKind.内屏, last.Note, source, hit.Pad, expected, null, hit.Time, "扇形三路提前完成"));
    }
}
