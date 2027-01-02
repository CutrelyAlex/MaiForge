// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed partial class MuriAnalysis
{
    private sealed record Contact(SimaiNote Source, double Down, double Up, bool Sweep, bool Physical, double? Launch);
    // Keep occupancy on the chart clock. Only sensor contacts and the displayed
    // simulation tick are rounded, so moving &first cannot change a tap's age.
    private sealed record Hand(SimaiNote Source, double Start, double End, string Pad, Stroke? Slide, bool Touch,
        TouchChord? Chord = null);
    private readonly Dictionary<string, List<Contact>> _contacts = [];
    private readonly List<Hand> _hands = [];

    private void Simulate(Scene scene)
    {
        var sharedSweeps = WifiCoverage();
        if (scene.Alpha == null) CoverSharedBranches(sharedSweeps);
        foreach (var stroke in _strokes)
        {
            cancel.ThrowIfCancellationRequested();
            var r = stroke.Route;
            if (sharedSweeps.TryGetValue(r, out var visits) && visits.Length == 0) continue;
            AddSweep(stroke, visits ?? stroke.Visits, physical: r.Fan != 0);
            // The virtual centre lane judges the fan but is not an extra hand.
            if (r.Fan != 0)
                _hands.Add(new(stroke.Note, r.Start, r.End, $"A{r.StartKey}", stroke, false));
        }
        foreach (var keys in _keys.Values)
        {
            foreach (var k in keys)
            {
                cancel.ThrowIfCancellationRequested();
                if (k.Note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold) continue;
                double release = PressRelease(k);
                AddContact(k.Pad, k.Note, k.Start, k.End + 3 * Tick);
                if (release > k.Start + Epsilon) _hands.Add(new(k.Note, k.Start, release, k.Pad, null, false));
                double start = k.Start + 6d / 60, end = k.End - 12d / 60;
                if (start < end - Epsilon) _hands.Add(new(k.Note, start, end, k.Pad, null, false));
            }
        }
        IndexTouches();
        CountHands();
        foreach (var contacts in _contacts.Values) contacts.Sort((a,b) => a.Down.CompareTo(b.Down));
        JudgeSlides(scene);
    }

    private double PressRelease(Press key)
    {
        double end = key.Start + 3 * Tick;
        if (!_contacts.TryGetValue(key.Pad, out var contacts)) return end;
        foreach (var c in contacts)
        {
            if (!c.Sweep || !c.Physical || c.Source == key.Note) continue;
            // Only a real first stroke can take over a preceding tap. Keep the
            // hand until launch, even when both actions land on the same tick.
            if (key.Note.Kind == SimaiNoteKind.Tap && c.Launch is double launch)
            {
                if (launch <= key.Start && key.Start - launch <= Tick + Epsilon) return key.Start;
                if (launch > key.Start) end = Math.Min(end, launch);
            }
            else if (Math.Abs(c.Down - key.Start) <= Tick + Epsilon) return key.Start;
        }
        return end;
    }

    private void AddSweep(Stroke stroke, Visit[] visits, bool physical)
    {
        foreach (var visit in visits)
        {
            double extra = visit.Leave == 1 && stroke.Last ? 3 * Tick : 0;
            bool launch = physical && stroke.Note is { Kind: SimaiNoteKind.Slide, Carrier: false } &&
                stroke.Route is { First: true, Fan: 2 } && visit.Enter == 0 &&
                visit.Pad == $"A{stroke.Route.StartKey}";
            AddContact(visit.Pad, stroke.Note, stroke.At(visit.Enter), stroke.At(visit.Leave) + extra,
                sweep: true, physical: physical, launch: launch);
        }
    }

    private void AddContact(string pad, SimaiNote source, double start, double end, bool sweep = false, bool physical = true,
        bool launch = false)
    {
        if (!_contacts.TryGetValue(pad, out var list)) _contacts[pad] = list = [];
        var down = Frame(start);
        double up = Math.Max(Frame(end), down + Tick);
        if (_noise != null)
        {
            int sensor = AlphaTimeline.Sensor(pad);
            while (_noise.TryGetOverlap(sensor, down, up, out var blocked, out var resume))
            {
                double stop = Math.Min(Frame(blocked), up);
                if (stop > down + Epsilon) list.Add(new(source, down, stop, sweep, physical, launch ? start : null));
                launch = false;
                down = Math.Max(Frame(resume), resume);
            }
        }
        if (up > down + Epsilon) list.Add(new(source, down, up, sweep, physical, launch ? start : null));
    }

    // A release and a new press may share a frame. Evaluate transitions, not the
    // empty time between them. This also bounds the work for charts with long rests.
    private void Judge(Stroke stroke)
    {
        var r = stroke.Route;
        var areas = stroke.Areas;
        if (areas.Length < 2) return;
        double from = Frame(r.First ? (double)stroke.Note.TimeSeconds - 15 * Tick : r.Start);
        double until = Frame(r.End + 3 * Tick);
        var states = new Dictionary<string, Contact[]>();
        var times = new SortedSet<double> { from };
        foreach (string pad in areas.Select(v => v.Pad).Distinct())
        {
            var matches = _contacts.TryGetValue(pad, out var contacts) ? contacts.Where(c => c.Down <= until && c.Up >= from &&
                (c.Physical || r.Fan == 0 && c.Source == stroke.Note)).ToArray() : [];
            states[pad] = matches;
            foreach (var c in matches)
            {
                if (c.Down >= from) times.Add(c.Down);
                if (c.Up <= until) times.Add(c.Up);
            }
        }
        List<AreaHit> trace = [];
        int next = 0;
        string? held = null;
        string shape = r.Parts.Count == 1 ? r.Parts[0].Path : "";
        bool CanSkip(int i) => i < areas.Length - 1 && (areas.Length >= 4 || i != areas.Length - 2) &&
            !(shape.StartsWith('V') && i is 1 or 3) && !(shape.StartsWith('v') && i == 1);
        foreach (double time in times)
        {
            HashSet<string>? used = null;
            Contact? Down(string pad, bool release)
            {
                var list = states[pad];
                for (int i = list.Length - 1; i >= 0; --i)
                {
                    var c = list[i];
                    if (c.Down > time + Epsilon) continue;
                    if (c.Up > time + Epsilon) return c;
                    if (release && Math.Abs(c.Up - time) < Epsilon && (used == null || used.Add(pad))) return c;
                }
                return null;
            }
            while (next < areas.Length)
            {
                if (held != null && Down(held, false) == null)
                {
                    (used ??= []).Add(held);
                    held = null;
                }
                var area = areas[next];
                Contact? touch = Down(area.Pad, held != null);
                if (touch == null && held == null && CanSkip(next))
                {
                    touch = Down(areas[next + 1].Pad, true);
                    if (touch != null)
                    {
                        trace.Add(new(area.Pad, time, area.Closest, true, null));
                        area = areas[++next];
                    }
                }
                if (touch == null) break;
                next++;
                held = area.Pad;
                trace.Add(new(area.Pad, time, next == 1 ? 0 : next == areas.Length ? 1 : area.Closest, false, touch.Source.Id));
                if (next != areas.Length || !stroke.Last || touch.Source == stroke.Note) continue;
                double expected = stroke.At(area.Enter);
                double tolerance = Math.Max(42 * Tick + (r.End - expected) / 4, 51 * Tick);
                if (time < expected - tolerance && r.Fan == 2)
                {
                    string path = string.Join(" → ", trace.Select(a => a.Pad + (a.Skipped ? "(跳过)" : "")));
                    _issues.Add(new(MuriKind.内屏, stroke.Note, touch.Source, area.Pad, expected, null, time, path));
                }
            }
            if (next == areas.Length) break;
        }
        _progress[r] = trace.ToArray();
    }

    private static int MotionIndex(Stroke s, double time)
    {
        var route = s.Route;
        double f = (time - route.Start) / Math.Max(Epsilon, route.End - route.Start);
        return (int)Math.Round(Math.Clamp(f, 0, 1) * (s.Motion.Length - 1));
    }

    private static SKPoint Position(Stroke s, double time) => s.Motion[MotionIndex(s, time)];

    private static bool Aligned(Stroke first, Stroke second, double time, int span = 4)
    {
        if (first.Route.Fan != second.Route.Fan) return false;
        int i = MotionIndex(first, time), j = MotionIndex(second, time);
        if ((first.Motion[i] - second.Motion[j]).Length > 20) return false;
        // FieldGeometry samples every five units. Use the same local chord on
        // short and long arcs, even when one tick would not move a slow star.
        static SKPoint Direction(SKPoint[] path, int index, int span)
        {
            int end = Math.Min(index + span, path.Length - 1);
            return path[end] - path[Math.Max(0, end - span)];
        }
        var u = Direction(first.Motion, i, span);
        var v = Direction(second.Motion, j, span);
        if (u.Length < Epsilon || v.Length < Epsilon) return false;
        return u.X * v.X + u.Y * v.Y >= .99863 * u.Length * v.Length;
    }

    private static bool Together(Stroke first, Stroke second, double time)
    {
        if (!Aligned(first, second, time)) return false;
        // A shared tangent alone cannot prove that two simultaneous branches
        // stay together. Check their common time span, including the shorter tail.
        if (first.Note == second.Note && first.Route.Fan == 2)
        {
            double end = Math.Min(first.Route.End, second.Route.End);
            int steps = Math.Max(MotionIndex(first, end) - MotionIndex(first, time),
                MotionIndex(second, end) - MotionIndex(second, time));
            for (int k = steps; k > 0; k -= 4)
            {
                double at = time + (end - time) * k / steps;
                if ((Position(first, at) - Position(second, at)).Length > 20) return false;
            }
        }
        return true;
    }

    private sealed record Fork(Hand First, Hand Second, double Split);

    private IEnumerable<Fork> SharedStarts()
    {
        // A shared head must agree in both chart time and launch time. Ignore
        // later crossings, fan guides and starts of subsequent chain segments.
        var starts = _hands.Index().Where(p => p.Item.Slide?.Route is { First: true, Fan: 2 })
            .GroupBy(p => (p.Item.Source.TimeSeconds, p.Item.Start, p.Item.Pad));
        foreach (var group in starts)
        {
            if (group.Count() != 2) continue;
            // The simulation adds each branch's timed segments consecutively.
            // Only follow matching segment boundaries from the original pair.
            int left = group.First().Index, right = group.Last().Index;
            var prefix = new List<(Hand First, Hand Second)>();
            while (right < _hands.Count)
            {
                cancel.ThrowIfCancellationRequested();
                var first = _hands[left++];
                var second = _hands[right++];
                if (first.Slide is not { Route.Fan: 2 } a || second.Slide is not { Route.Fan: 2 } b ||
                    first.Start != second.Start || prefix.Count > 0 && (a.Route.First || b.Route.First)) break;
                double start = first.Start, end = Math.Min(first.End, second.End);
                // Use the immediate tangent here. Looking four samples ahead
                // would count a second hand before the paths actually diverge.
                int steps = Math.Max(MotionIndex(a, end), MotionIndex(b, end));
                int i = 0;
                while (i < steps && Aligned(a, b, start + (end - start) * i / steps, span: 1)) i++;
                if (i > 0) prefix.Add((first, second));
                if (i < steps)
                {
                    double split = start + (end - start) * i / steps;
                    foreach (var pair in prefix) yield return new(pair.First, pair.Second, split);
                    break;
                }
                // Identical paths (including a shorter prefix) need no warning.
                if (a.Last || b.Last || first.End != second.End) break;
            }
        }
    }

    // Two synchronized fans may share the outside strokes. Require a one-hand
    // assignment at each corresponding checkpoint and enough time to move on.
    private bool SharedFans(List<Stroke> slides)
    {
        if (slides.Count != 4 || slides.Any(s => Math.Abs(s.Route.Fan) != 1)) return false;
        var pairs = slides.GroupBy(s => s.Route.Fan).ToArray();
        if (pairs.Length != 2 || pairs.Any(g => g.Count() != 2)) return false;
        foreach (var pair in pairs)
        {
            var a = pair.First();
            var b = pair.Last();
            if (a.Note == b.Note || Math.Abs(a.Route.Start - b.Route.Start) > Tick ||
                Math.Abs(a.Route.End - b.Route.End) > Tick || a.Areas.Length != b.Areas.Length || a.Areas.Length < 2) return false;
            SKPoint? previous = null;
            double last = 0;
            for (int i = 0; i < a.Areas.Length; i++)
            {
                var p = a.Areas[i];
                var q = b.Areas[i];
                if (Math.Abs(a.At(p.Closest) - b.At(q.Closest)) > Tick ||
                    !TryCover([], Sensors.Bit(p.Pad) | Sensors.Bit(q.Pad), 1, limits.Risk, out _)) return false;
                var middle = ScalePoint(Position(a, a.At(p.Closest)) + Position(b, b.At(q.Closest)), .5f);
                if (previous.HasValue && (middle - previous.Value).Length * Millimetres >
                    limits.SwipeSpeed * (a.At(p.Closest) - last)) return false;
                previous = middle;
                last = a.At(p.Closest);
            }
        }
        return true;
    }

    private void CountHands()
    {
        var active = new List<Hand>();
        var ordered = _hands.OrderBy(x => x.Start).ToArray();
        var starts = ordered.ToLookup(h => h.Start);
        var forks = SharedStarts().ToDictionary<Fork, Hand>(f => f.Second, ReferenceEqualityComparer.Instance);
        var splits = forks.Values.ToLookup(f => f.Split);
        var reported = new Dictionary<string, MuriIssue>();
        // Re-evaluate sustained presses at a fork even without a new note.
        foreach (double at in starts.Select(g => g.Key).Union(splits.Select(g => g.Key)).Order())
        {
            cancel.ThrowIfCancellationRequested();
            var group = starts[at];
            double time = Frame(at);
            active.RemoveAll(x => x.End <= at + Epsilon);
            active.AddRange(group.Where(h => h.Chord == null));
            var chords = group.Where(h => h.Chord != null).ToArray();
            if (active.Count <= 2 && chords.Length == 0) continue;
            var slides = new List<Stroke>();
            ulong required = 0, buttons = 0, firm = 0, firmButtons = 0;
            bool sharedStart = false;
            foreach (var h in active)
            {
                if (h.Slide is { } stroke)
                {
                    if (forks.TryGetValue(h, out var fork) && at < fork.Split - Epsilon)
                    {
                        sharedStart = true;
                        continue;
                    }
                    int match = slides.FindIndex(s => !ReferenceEquals(s, fork?.First.Slide) && Together(stroke, s, at));
                    if (match < 0) slides.Add(stroke);
                    // A short prefix can match either side of a later fork.
                    // Keep the longer motion so it cannot merge both sides.
                    else if (slides[match].Note == stroke.Note && slides[match].Route.End < stroke.Route.End)
                        slides[match] = stroke;
                }
                else
                {
                    ulong bit = Sensors.Bit(h.Pad);
                    required |= bit;
                    if (!h.Touch) buttons |= bit;
                    // A release can be shortened. A new press on the same pad
                    // must still contribute to the firm set.
                    if (h.Source.Kind == SimaiNoteKind.Tap && at >= h.Start + Tick - Epsilon) continue;
                    firm |= bit;
                    if (!h.Touch) firmButtons |= bit;
                }
            }
            var demands = chords.SelectMany(h => h.Chord!.Demands).ToArray();
            var members = chords.SelectMany(h => h.Chord!.Members).ToArray();
            var target = chords.LastOrDefault() ?? group.LastOrDefault() ?? splits[at].Last().Second;
            var notes = active.Select(h => h.Source).Concat(members.Select(m => m.Note)).Distinct().ToArray();
            int available = 2 - slides.Count;
            bool shared = required == 0 && demands.Length == 0 && SharedFans(slides);
            bool beforeSplit = sharedStart && slides.Count == 1 && (required != 0 || demands.Length != 0);
            if (!shared && !beforeSplit && demands.Length == 0 && BitOperations.PopCount(required) <= available) continue;
            bool holds = notes.Count(n => n.Kind == SimaiNoteKind.TouchHold) >= 2;
            bool quiet = TryCover(demands, required, available, limits.Warning, out var plan, buttons);
            bool reachable = quiet || TryCover(demands, required, available, limits.Risk, out plan, buttons);
            // A looser red boundary must never hide a better fingertip solution
            // behind an ordinary yellow palm assignment. Preserve that assignment
            // as the fallback when there is no distinct fingertip grip.
            bool grip = false;
            if (!quiet && holds && TryCover(demands, required, available, limits.Risk, out var fingerPlan, buttons, fingers: true))
            {
                grip = true;
                plan = fingerPlan;
            }
            FormattableString? hint = null;
            bool informational = false;
            string? swipeRoute = null;
            int? swipeSpeed = null;
            var times = new Dictionary<string, double>();
            ulong selected = plan.First | plan.Second;
            if (shared)
            {
                informational = true;
                hint = $"两手分推扇形，分别兼顾相邻判定区";
            }
            else if (!quiet && members.Length != 0 &&
                TrySweep(time, members, demands, ordered, slides, required, buttons, times, out var route, out double speed))
            {
                informational = true;
                swipeRoute = route;
                swipeSpeed = (int)Math.Ceiling(speed);
                hint = $"快速横扫 {route}，估算速度 {Math.Ceiling(speed):0} mm/s";
            }
            else if (grip)
            {
                informational = true;
                string other = plan.Second != 0 ? Names(plan.Second) : slides[0].Note.Token;
                hint = $"指尖保持内圈触区，左右手分别覆盖 {Names(plan.First)} 和 {other}";
            }
            else if (!quiet && reachable)
            {
                string first = Names(plan.First);
                string other = plan.Second != 0 ? Names(plan.Second) : slides[0].Note.Token;
                if ((required & ~buttons) == 0) hint = $"建议同手覆盖 {first}，另一手负责 {other}";
                else hint = $"同手覆盖 {first}，另一手负责 {other}，保持 {Names(required & ~buttons)} 长按";
            }
            if (times.Count == 0)
            {
                if (!reachable && !grip)
                    foreach (var d in demands) selected |= TakePads(d.Pads, d.Need);
                foreach (var k in members)
                    if ((selected & Sensors.Bit(k.Pad)) != 0) times[k.Pad] = Frame(k.Start);
            }
            foreach (var k in members)
                if (times.TryGetValue(k.Pad, out double down))
                    AddContact(k.Pad, k.Note, down, down + 3 * Tick);
            if (quiet && !beforeSplit) continue;
            HandWarning warning = quiet ? HandWarning.SharedStart : HandWarning.None;
            // Only downgrade if dropping tap release tails alone makes the
            // remaining actions feasible. Two occupied slide hands leave zero.
            if (!informational && !reachable && firmButtons != buttons && available >= 0 &&
                (firm == 0 && demands.Length == 0 || TryCover(demands, firm, available, limits.Risk, out _, firmButtons)))
                warning = HandWarning.TapRelease;
            int count = informational ? 2 : reachable ? slides.Count + plan.Hands :
                Math.Max(3, slides.Count + BitOperations.PopCount(buttons) + (members.Length == 0 ? 0 : 1));
            string detail = string.Join(" + ", notes.Select(n => n.Token));
            double onset = splits.Contains(at) ? at : target.Slide?.Route.Start ?? (double)target.Source.TimeSeconds;
            var issue = new MuriIssue(MuriKind.多押, target.Source, notes[0], target.Pad, onset, null, time, detail, count)
            {
                Participants = notes, Hint = hint, Informational = informational, SwipeRoute = swipeRoute, SwipeSpeed = swipeSpeed,
                HandRisk = warning,
                ReachRisk = warning == HandWarning.None && !informational && !reachable &&
                    available > 0 && BitOperations.PopCount(buttons) <= available
            };
            // Head contact and sustained pressure can expose the same conflict.
            // Keep the strongest evidence for that set of simultaneous notes.
            string key = string.Join(",", notes.Select(n => n.Id).Order());
            if (!reported.TryGetValue(key, out var earlier) ||
                earlier.Informational && !issue.Informational || earlier.Caution && !issue.Caution && !issue.Informational)
                reported[key] = issue;
        }
        _issues.AddRange(reported.Values);
    }
}
