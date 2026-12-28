// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal sealed record SlideDetour(string Leave, int Key, int OtherKey, string Resume, int Speed)
{
    public string Route => $"{Leave} → {Key} → {Resume} / {OtherKey}";
    public FormattableString Hint =>
        $"从 {Leave} 暂离，按 {Key} 键，另一手按 {OtherKey} 键，回到 {Resume} 继续划。估算速度 {Speed} mm/s。";
}

internal sealed partial class MuriAnalysis
{
    // Only reconsider isolated three-hand conflicts after the ordinary simulation.
    // A failed trial must not change the original evidence or the arrow trace.
    private void ResolveSlideDetours(Scene scene)
    {
        if (!limits.AllowSlideDetour || _issues.Count == 0) return;
        var singles = _strokes.Where(s => s.Note.Kind == SimaiNoteKind.Slide && s.Route.Fan == 2 &&
            s.Note.Branches is [{ Segments.Count: 1 }] && s.Route.Parts.Count == 1 && s.Areas.Length >= 2)
            .ToDictionary(s => s.Note.Id);
        for (int index = 0; index < _issues.Count; index++)
        {
            cancel.ThrowIfCancellationRequested();
            var issue = _issues[index];
            if (issue is not { Kind: MuriKind.多押, Hands: 3, Informational: false, Caution: false,
                Participants.Length: 3, Actual: double hit }) continue;
            var slide = issue.Participants.FirstOrDefault(n => n.Kind == SimaiNoteKind.Slide);
            if (slide == null || !singles.TryGetValue(slide.Id, out var stroke)) continue;
            var taps = issue.Participants.Where(n => n.Kind == SimaiNoteKind.Tap).ToArray();
            if (taps.Length != 2 || taps[0].TimeSeconds != taps[1].TimeSeconds ||
                Math.Abs(Frame((double)taps[0].TimeSeconds) - hit) > Epsilon ||
                Notation.Key(taps[0]) == Notation.Key(taps[1])) continue;
            var plan = FindDetour(scene, stroke, taps, hit, out var trace);
            if (plan == null) continue;
            _progress[stroke.Route] = trace;
            _issues[index] = issue with { Hands = 2, Informational = true, Detour = plan, Hint = plan.Hint };
        }
    }

    private SlideDetour? FindDetour(Scene scene, Stroke stroke, SimaiNote[] taps, double hit, out AreaHit[] trace)
    {
        trace = [];
        var r = stroke.Route;
        double release = hit + 3 * Tick;
        int next = Array.FindIndex(stroke.Areas, a => Frame(stroke.At(a.Closest)) > hit + Epsilon);
        if (next <= 0 || release >= Frame(r.End) || !_progress.TryGetValue(r, out var original) ||
            original.Length != stroke.Areas.Length || original[^1].Time <= hit + Epsilon) return null;
        // Leave and resume on consecutive checkpoints. Never infer a skippable
        // turn just because two distant points happen to be close on the disk.
        var a = stroke.Areas[next - 1];
        var b = stroke.Areas[next];
        double leave = Frame(stroke.At(a.Closest));
        if (leave >= hit - Epsilon || original[next - 1].Skipped || original[next - 1].Time > leave + Epsilon) return null;
        SKPoint At(Visit area) => r.Points[(int)Math.Round(area.Closest * (r.Points.Length - 1))];
        var start = At(a);
        var finish = At(b);
        double remaining = 0;
        for (int i = (int)Math.Round(b.Closest * (r.Points.Length - 1)) + 1; i < r.Points.Length; ++i)
            remaining += (r.Points[i] - r.Points[i - 1]).Length * Millimetres;

        // The spare hand must be able to reach its Tap and the next action.
        // Reject overlapping holds, Touch groups, other slides and repeat detours:
        // their assignments cannot be changed safely in a local replay.
        double guard = Math.Max(TouchWindow, 2 * 260 / limits.SlideDetourSpeed + 4 * Tick);
        var neighbours = new List<SimaiNote>();
        foreach (var note in scene.Candidates(r.Start - guard, r.End + guard))
        {
            cancel.ThrowIfCancellationRequested();
            var n = note.Note;
            if (n == stroke.Note || n == taps[0] || n == taps[1] ||
                (double)n.EndSeconds < r.Start - guard || (double)n.TimeSeconds > r.End + guard) continue;
            if (n.Kind != SimaiNoteKind.Tap) return null;
            neighbours.Add(n);
        }
        neighbours.Sort((x, y) => x.TimeSeconds.CompareTo(y.TimeSeconds));
        SlideDetour? best = null;
        double bestDistance = double.PositiveInfinity;
        for (int i = 0; i < 2; ++i)
        {
            cancel.ThrowIfCancellationRequested();
            var key = Notation.Key(taps[i]);
            var other = Notation.Key(taps[1 - i]);
            double toKey = (Key(key) - start).Length * Millimetres;
            double outward = toKey / (hit - leave);
            double spare = SpareHandSpeed(neighbours, hit, other);
            double distance = (Key(key) - finish).Length * Millimetres;
            double fixedSpeed = Math.Max(outward, spare);
            if (fixedSpeed > limits.SlideDetourSpeed + .001) continue;
            double length = toKey + distance;
            double end = Frame(r.End);
            // Equal speed on the return and the remaining arc minimizes their
            // peak. If the outbound leg already dominates, prefer rejoining
            // sooner. The configured limit filters plans, not their estimates.
            double pace = Math.Max(fixedSpeed, (distance + remaining) / (end - release));
            double nominal = Frame(stroke.At(b.Closest));
            double balanced = Frame(release + distance / Math.Max(Epsilon, pace));
            foreach (double back in new[] { nominal, balanced - Tick, balanced })
            {
                if (back < nominal - Epsilon || back > end + Epsilon || back <= release + Epsilon ||
                    remaining > Epsilon && end <= back + Epsilon) continue;
                double inbound = distance / (back - release);
                double resume = remaining <= Epsilon ? 0 : remaining / (end - back);
                double peak = Math.Max(fixedSpeed, Math.Max(inbound, resume));
                // SKPoint distances are floats. Do not turn 1300.00008 into 1301.
                if (peak > limits.SlideDetourSpeed + .001) continue;
                int speed = (int)Math.Ceiling(peak - .001);
                if (best != null && (best.Speed < speed || best.Speed == speed && bestDistance <= length)) continue;
                var replay = ReplayDetour(stroke, next, leave, back, hit);
                if (replay == null) continue;
                trace = replay;
                bestDistance = length;
                best = new(a.Pad, key, other, b.Pad, speed);
            }
        }
        return best;
    }

    private static double SpareHandSpeed(List<SimaiNote> neighbours, double hit, int other)
    {
        double speed = 0, ready = double.NegativeInfinity;
        SKPoint previous = default;
        bool inserted = false;
        void PressAt(double time, int key)
        {
            var point = Key(key);
            speed = time <= ready + Epsilon ? double.PositiveInfinity :
                Math.Max(speed, (point - previous).Length * Millimetres / (time - ready));
            previous = point;
            ready = time + 3 * Tick;
        }
        foreach (var note in neighbours)
        {
            double time = Frame((double)note.TimeSeconds);
            if (!inserted && time >= hit) { PressAt(hit, other); inserted = true; }
            PressAt(time, Notation.Key(note));
        }
        if (!inserted) PressAt(hit, other);
        return speed;
    }

    private AreaHit[]? ReplayDetour(Stroke stroke, int next, double leave, double back, double hit)
    {
        var r = stroke.Route;
        var trial = new MuriAnalysis(cancel, limits) { _noise = _noise };
        double from = Frame((double)stroke.Note.TimeSeconds - 15 * Tick);
        double until = Frame(r.End + 3 * Tick);
        double join = stroke.Areas[next].Closest;
        double At(double f) => join == 1 ? back :
            back + (Frame(r.End) - back) * Math.Max(0, f - join) / (1 - join);
        // Preserve the original head, both key presses and all other real contacts.
        // No sensor is pressed by the moving hand while it is off the surface.
        foreach (var v in stroke.Visits)
        {
            if (!trial._contacts.ContainsKey(v.Pad))
                trial._contacts[v.Pad] = _contacts[v.Pad].Where(c => c.Down <= until && c.Up >= from &&
                    !(c.Sweep && c.Source == stroke.Note)).ToList();
            double down = Frame(stroke.At(v.Enter));
            if (down < leave - Epsilon)
                trial.AddContact(v.Pad, stroke.Note, down, Math.Min(leave, stroke.At(v.Leave)), sweep: true);
            if (v.Leave < join) continue;
            trial.AddContact(v.Pad, stroke.Note, At(v.Enter), At(v.Leave) + (v.Leave == 1 ? 3 * Tick : 0), sweep: true);
        }
        foreach (var (pad, contacts) in trial._contacts)
        {
            contacts.Sort((x, y) => x.Down.CompareTo(y.Down));
            if (pad[0] != 'A') continue;
            foreach (var c in contacts.Where(c => c.Sweep && c.Source == stroke.Note))
                if (Range(pad, c.Down - 3 * Tick, c.Up + Available).Any(k => k.Note != stroke.Note))
                    return null;
        }
        trial.Judge(stroke);
        var trace = trial._progress[r];
        if (trace.Length != stroke.Areas.Length || trial._issues.Count != 0 ||
            trace[next - 1].Skipped || trace[next - 1].Time > leave + Epsilon ||
            trace[next].Skipped || trace[next].Time < back - Epsilon ||
            trace[next].Source != stroke.Note.Id || trace[^1].Source != stroke.Note.Id ||
            trace[^1].Time <= hit || trace[^1].Fraction != 1) return null;
        double expected = stroke.At(stroke.Areas[^1].Enter);
        double tolerance = 42 * Tick + Math.Min(22d / 60, (r.End - expected) / 4);
        return Math.Abs(trace[^1].Time - expected) <= tolerance + Epsilon ? trace : null;
    }
}
