// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

// The selector and the solver use the same geometry, including the boundary itself.
internal static class SharedSlideGeometry
{
    internal sealed record Example(int Start, string First, string Second)
    {
        public SKPoint[] Left { get; } = FieldGeometry.Route(Start, First);
        public SKPoint[] Right { get; } = FieldGeometry.Route(Start, Second);
    }

    internal static readonly Example[] Examples = [new(7, ">1", "-1"), new(7, "-2", "v2"),
        new(7, "-3", "s3"), new(7, "-2", ">2"), new(7, "-1", "-2"), new(8, "-2", "-6")];
    internal static readonly float[] Limits = Examples.Select(e => Gap(e.Left, e.Right)).ToArray();

    private static SKPoint At(SKPoint[] points, double fraction)
    {
        double u = fraction * (points.Length - 1);
        int i = Math.Min((int)u, points.Length - 2);
        var d = points[i + 1] - points[i];
        return points[i] + new SKPoint(d.X * (float)(u - i), d.Y * (float)(u - i));
    }

    // Between two sample times both paths are linear. The maximum separation
    // occurs at a vertex of one of the paths, even for unequal path lengths.
    internal static float Gap(SKPoint[] a, SKPoint[] b)
    {
        static float MaxAtVertices(SKPoint[] x, SKPoint[] y)
        {
            float max = 0;
            for (int i = 0; i < x.Length; i++)
                max = Math.Max(max, (x[i] - At(y, (double)i / (x.Length - 1))).Length);
            return max;
        }
        return Math.Max(MaxAtVertices(a, b), MaxAtVertices(b, a));
    }

    internal static SKPoint[] Midpoint(SKPoint[] a, SKPoint[] b)
    {
        var points = new SKPoint[Math.Max(a.Length, b.Length)];
        for (int i = 0; i < points.Length; i++)
        {
            double f = (double)i / (points.Length - 1);
            var p = At(a, f) + At(b, f);
            points[i] = new SKPoint(p.X / 2, p.Y / 2);
        }
        return points;
    }
}

internal sealed partial class MuriAnalysis
{
    private static bool TailInWindow(Stroke stroke, double hit)
    {
        double expected = stroke.At(stroke.Areas[^1].Enter);
        double tolerance = 42 * Tick + Math.Min(22d / 60, (stroke.Route.End - expected) / 4);
        return Math.Abs(hit - expected) <= tolerance + Epsilon;
    }

    // Only '*' branches from the same playable head are candidates. Keep each
    // timed chain intact and leave Wi-Fi and its covered lanes to WifiCoverage.
    private void CoverSharedBranches(Dictionary<SlideRoute, Visit[]> sweeps)
    {
        foreach (var head in _strokes.Where(s => s.Note.Branches.Count >= 3).GroupBy(s => s.Note.Id))
        {
            cancel.ThrowIfCancellationRequested();
            var strokes = head.ToArray();
            if (strokes.Any(s => s.Route.Fan != 2 || sweeps.ContainsKey(s.Route))) continue;
            int first = 0;
            var branches = new List<Stroke[]>();
            for (int i = 0; i < strokes.Length; i++)
            {
                if (!strokes[i].Last) continue;
                branches.Add(strokes[first..(i + 1)]);
                first = i + 1;
            }
            foreach (var simultaneous in branches.GroupBy(b => b[0].Route.Start))
            {
                if (simultaneous.Count() < 3) continue;
                // Prefer long paths. Stable ordering and deduplication prevent a
                // repeated short prefix from deciding which motions are tried.
                var candidates = simultaneous.GroupBy(Key)
                    .OrderByDescending(g => g.First()[^1].Route.End)
                    .ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => g.First()).ToArray();
                if (candidates.Length < 3) continue;
                if (FindCoveringPair(candidates) is not { } pair) continue;
                foreach (var branch in simultaneous)
                {
                    if (branch == pair.First || branch == pair.Second) continue;
                    // Suppress physical inputs only. JudgeSlides will replay every
                    // original route with the selected hands and the rest of the chart.
                    foreach (var s in branch) sweeps[s.Route] = [];
                }
            }
        }

        static string Key(Stroke[] branch) => string.Join('|', branch.Select(s =>
            FormattableString.Invariant($"{string.Concat(s.Route.Parts.Select(p => p.Path))}:{s.Route.End:R}")));
    }

    private (Stroke[] First, Stroke[] Second)? FindCoveringPair(Stroke[][] branches)
    {
        // A missing sensor rules out the pair without a timed replay.
        ulong required = 0;
        var touched = new ulong[branches.Length];
        for (int i = 0; i < branches.Length; i++)
        foreach (var s in branches[i])
        {
            foreach (var area in s.Areas) required |= Sensors.Bit(area.Pad);
            foreach (var visit in s.Visits) touched[i] |= Sensors.Bit(visit.Pad);
        }
        // Bound speculative replays on unusually dense input. If no pair is
        // proved, keep the ordinary hand count and all original contacts.
        int remaining = 256;
        for (int a = 0; a < branches.Length - 1; a++)
        for (int b = a + 1; b < branches.Length; b++)
        {
            cancel.ThrowIfCancellationRequested();
            if (((touched[a] | touched[b]) & required) != required) continue;
            if (remaining-- == 0) return null;
            var trial = new MuriAnalysis(cancel, limits);
            foreach (var s in branches[a]) trial.AddSweep(s, s.Visits, physical: true);
            foreach (var s in branches[b]) trial.AddSweep(s, s.Visits, physical: true);
            foreach (var contacts in trial._contacts.Values) contacts.Sort((x, y) => x.Down.CompareTo(y.Down));
            if (branches.All(trial.ClearsBranch)) return (branches[a], branches[b]);
        }
        return null;
    }

    private bool ClearsBranch(Stroke[] branch)
    {
        double previous = branch[0].Route.Start;
        foreach (var s in branch)
        {
            cancel.ThrowIfCancellationRequested();
            Judge(s);
            if (!_progress.TryGetValue(s.Route, out var hits) || hits.Length != s.Areas.Length ||
                hits[^1].Fraction != 1 || hits[0].Time < previous - Epsilon ||
                hits.Any(h => h.Skipped || h.Source != s.Note.Id)) return false;
            previous = hits[^1].Time;
        }
        return TailInWindow(branch[^1], previous);
    }

    private void ResolveSharedSlides(Scene scene)
    {
        if (!limits.AllowSharedSlide || scene.Alpha != null || _issues.Count == 0) return;
        var pairs = _strokes.Where(s => s.Route is { Fan: 2, First: true, Parts.Count: 1 } && s.Last &&
            s.Note.Branches.Count == 2 && s.Areas.Length >= 2).ToLookup(s => s.Note.Id);
        for (int i = _issues.Count - 1; i >= 0; i--)
        {
            cancel.ThrowIfCancellationRequested();
            if (_issues[i] is not { Kind: MuriKind.多押, Hands: 3, Informational: false,
                Participants.Length: 2, Actual: double time } issue) continue;
            var slide = issue.Participants.FirstOrDefault(n => n.Kind == SimaiNoteKind.Slide);
            var tap = issue.Participants.FirstOrDefault(n => n.Kind == SimaiNoteKind.Tap);
            if (slide == null || tap == null || pairs[slide.Id].ToArray() is not [var a, var b] ||
                Notation.Flags(slide.Token).HasFlag(NoteFlags.Headless) || Notation.Key(tap) == a.Route.StartKey ||
                a.Route.Start != b.Route.Start || a.Route.End != b.Route.End || Frame(a.Route.Start) != time ||
                Frame((double)tap.TimeSeconds) != time) continue;
            // The tap at the shared start was already covered by the sweep and
            // therefore is not a third participant in the original hand count.
            var starts = Range("A" + a.Route.StartKey, a.Route.Start - Tick, a.Route.Start + Tick)
                .Where(k => k.Note.Kind == SimaiNoteKind.Tap && k.Note.TimeSeconds == tap.TimeSeconds).ToArray();
            if (starts.Length != 1 || !IsolatedPair(scene, a, tap, starts[0].Note)) continue;
            if (SharedSlideGeometry.Gap(a.Motion, b.Motion) > SharedSlideGeometry.Limits[limits.SharedSlideRange] + .001f) continue;
            if (TrySharedMotion(a, b, a.Visits) || TrySharedMotion(a, b, b.Visits) ||
                TrySharedMotion(a, b, SampleVisits(SharedSlideGeometry.Midpoint(a.Motion, b.Motion), SlideHandRadius)))
                _issues.RemoveAt(i);
        }
    }

    private static bool IsolatedPair(Scene scene, Stroke a, SimaiNote tap, SimaiNote start)
    {
        double from = a.Route.Start - 3 * Tick, until = a.Route.End + 3 * Tick;
        foreach (var v in scene.Candidates(from, until))
        {
            var n = v.Note;
            if (n == a.Note || n == tap || n == start) continue;
            if ((double)n.TimeSeconds <= until && (double)n.EndSeconds >= from) return false;
        }
        return true;
    }

    private bool TrySharedMotion(Stroke a, Stroke b, Visit[] visits)
    {
        var trial = new MuriAnalysis(cancel, limits);
        trial.AddSweep(a, visits, physical: true);
        // First prove the hand can clear both lanes without either tap or
        // contacts from the discarded motion. Then replay the real surroundings.
        bool Complete(Stroke s)
        {
            trial.Judge(s);
            if (!trial._progress.TryGetValue(s.Route, out var trace) || trace.Length != s.Areas.Length ||
                trace[^1].Fraction != 1 || trace[^1].Source != s.Note.Id || trace[^1].Time < s.Route.Start) return false;
            return TailInWindow(s, trace[^1].Time);
        }
        if (!Complete(a) || !Complete(b)) return false;
        double from = Frame((double)a.Note.TimeSeconds - 15 * Tick), until = Frame(a.Route.End + 3 * Tick);
        foreach (var pad in a.Areas.Concat(b.Areas).Select(v => v.Pad).Distinct())
        {
            if (!_contacts.TryGetValue(pad, out var original)) continue;
            if (!trial._contacts.TryGetValue(pad, out var list)) trial._contacts[pad] = list = [];
            list.AddRange(original.Where(c => c.Down <= until && c.Up >= from && !(c.Sweep && c.Source == a.Note)));
            list.Sort((x, y) => x.Down.CompareTo(y.Down));
        }
        if (!Complete(a) || !Complete(b) || trial._issues.Count > 0) return false;
        _progress[a.Route] = trial._progress[a.Route];
        _progress[b.Route] = trial._progress[b.Route];
        return true;
    }
}
