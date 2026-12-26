// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal sealed partial class MuriAnalysis
{
    private sealed record Contact(SimaiNote Source, double Down, double Up);
    private sealed record Hand(SimaiNote Source, double Start, double End, string Pad, Stroke? Slide, bool Touch);
    private readonly Dictionary<string, List<Contact>> _contacts = [];
    private readonly List<Hand> _hands = [];

    private void Simulate()
    {
        foreach (var stroke in _strokes)
        {
            cancel.ThrowIfCancellationRequested();
            var r = stroke.Route;
            foreach (var visit in stroke.Visits)
            {
                double extra = visit.Leave == 1 && stroke.Last ? 3 * Tick : 0;
                AddContact(visit.Pad, stroke.Note, stroke.At(visit.Enter), stroke.At(visit.Leave) + extra);
            }
            // The centre of a fan is judged, but only the two outside strokes occupy hands.
            if (r.Fan != 0)
                _hands.Add(new(stroke.Note, Frame(r.Start), Frame(r.End), $"A{r.StartKey}", stroke, false));
        }
        foreach (var keys in _keys.Values)
        {
            foreach (var k in keys)
            {
                cancel.ThrowIfCancellationRequested();
                bool covered = _contacts.TryGetValue(k.Pad, out var contacts) &&
                    contacts.Any(c => c.Source.Branches.Count > 0 && c.Source != k.Note &&
                        Math.Abs(c.Down - k.Start) <= (k.Touch ? 24 : 1) * Tick + Epsilon);
                // A hold ending exactly on a slide start continues as one motion.
                bool handoff = k.End > k.Start && contacts?.Any(c => c.Source.Branches.Count > 0 &&
                    Math.Abs(c.Down - k.End) <= Tick + Epsilon) == true;
                double release = k.End + (handoff ? 0 : 3 * Tick);
                AddContact(k.Pad, k.Note, k.Start, release);
                if (!covered || k.End > k.Start)
                    _hands.Add(new(k.Note, Frame(k.Start), Frame(release), k.Pad, null, k.Touch));
            }
        }
        foreach (var contacts in _contacts.Values) contacts.Sort((a,b) => a.Down.CompareTo(b.Down));
        foreach (var stroke in _strokes)
        {
            cancel.ThrowIfCancellationRequested();
            Judge(stroke);
        }
        foreach (var fan in _strokes.Where(s => s.Route.Fan == 0))
        {
            var lanes = _strokes.Where(s => s.Note == fan.Note && s.Route.Fan != 2 &&
                s.Route.Start == fan.Route.Start && s.Route.End == fan.Route.End).ToArray();
            if (lanes.Length != 3 || lanes.Any(s => !_progress.TryGetValue(s.Route, out var trace) ||
                    trace.Length == 0 || trace[^1].Fraction < 1)) continue;
            var last = lanes.MaxBy(s => _progress[s.Route][^1].Time)!;
            var hit = _progress[last.Route][^1];
            double expected = lanes.Max(s => s.At(s.Areas[^1].Enter));
            if (hit.Time >= expected - 42 * Tick - (last.Route.End - expected) / 4 || hit.Source == last.Note.Id) continue;
            var source = _contacts[hit.Pad].First(c => c.Source.Id == hit.Source).Source;
            _issues.Add(new(MuriKind.内屏, last.Note, source, hit.Pad, expected, null, hit.Time, "扇形三路提前完成"));
        }
        CountHands();
    }

    private void AddContact(string pad, SimaiNote source, double start, double end)
    {
        if (!_contacts.TryGetValue(pad, out var list)) _contacts[pad] = list = [];
        var down = Frame(start);
        list.Add(new(source, down, Math.Max(Frame(end), down + Tick)));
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
            var matches = _contacts[pad].Where(c => c.Down <= until && c.Up >= from).ToArray();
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

    private static SKPoint Position(Stroke s, double time)
    {
        var route = s.Route;
        double f = (time - route.Start) / Math.Max(Epsilon, route.End - route.Start);
        return route.Points[(int)Math.Round(Math.Clamp(f, 0, 1) * (route.Points.Length - 1))];
    }

    private static bool Together(Hand a, Hand b, double time)
    {
        if (a.Slide is not { } first || b.Slide is not { } second)
            return a.Slide == b.Slide && a.Pad == b.Pad;
        var p = Position(first, time);
        var q = Position(second, time);
        if ((p - q).Length > 20) return false;
        var u = Position(first, time + Tick) - p;
        var v = Position(second, time + Tick) - q;
        return u.X * v.X + u.Y * v.Y >= .99863 * u.Length * v.Length;
    }

    // A single palm fits if the radius-180 discs around all target points intersect.
    // Testing the two possible centres through each boundary pair avoids bias towards
    // a dense cluster, e.g. a central touch together with B4, B5 and E5.
    private static bool FitsOneHand(SKPoint[] targets)
    {
        const float radius = 180;
        bool Covers(SKPoint center) => targets.All(p => (p - center).Length <= radius + .001f);
        if (targets.Length < 2 || Covers(targets[0])) return true;
        for (int i = 0; i < targets.Length; i++)
            for (int j = i + 1; j < targets.Length; j++)
            {
                var a = targets[i];
                var b = targets[j];
                var delta = b - a;
                float distance = delta.Length;
                if (distance > 2 * radius) return false;
                if (distance < .001f) continue;
                var middle = new SKPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                float h = MathF.Sqrt(radius * radius - distance * distance / 4) / distance;
                var offset = new SKPoint(-delta.Y * h, delta.X * h);
                if (Covers(middle + offset) || Covers(middle - offset)) return true;
            }
        return false;
    }

    // Keep the conservative count. A simultaneous touch might be reached by the
    // hand starting a hold, but spanning both pads does not guarantee a clean release.
    private static FormattableString? SharedHoldHint(List<Hand> actions, int hands)
    {
        if (hands != 3) return null;
        var touches = actions.Where(h => h.Touch && h.Source.HoldLength == null).ToArray();
        foreach (var hold in actions.Where(h => h.Touch && h.Source.HoldLength != null))
        {
            if (touches.Length == 0 || touches.Any(h => h.Start != hold.Start)) continue;
            int free = 2 - (actions.Count - touches.Length);
            if (free is < 0 or > 1) continue;
            if (FitsOneHand([Zone(hold.Pad), .. touches.Select(h => Zone(h.Pad))]))
                return $"可尝试同手覆盖 {hold.Pad} 和 {string.Join("、", touches.Select(h => h.Pad))}，保持 {hold.Pad} 长按";
            if (free == 0) continue;
            foreach (var touch in touches)
            {
                if (!FitsOneHand([Zone(hold.Pad), Zone(touch.Pad)])) continue;
                var rest = touches.Where(h => h != touch).ToArray();
                if (FitsOneHand(rest.Select(h => Zone(h.Pad)).ToArray()))
                    return $"可尝试同手覆盖 {hold.Pad} 和 {touch.Pad}，另一手负责 {string.Join("、", rest.Select(h => h.Pad))}，保持 {hold.Pad} 长按";
            }
        }
        return null;
    }

    private void CountHands()
    {
        var active = new List<Hand>();
        var seen = new HashSet<string>();
        foreach (var group in _hands.OrderBy(x => x.Start).GroupBy(x => x.Start))
        {
            cancel.ThrowIfCancellationRequested();
            double time = group.Key;
            active.RemoveAll(x => x.End <= time + Epsilon);
            active.AddRange(group);
            if (active.Count < 3) continue;
            var distinct = new List<Hand>();
            foreach (var hand in active)
                if (!distinct.Any(x => Together(hand, x, time))) distinct.Add(hand);
            int count = distinct.Count;
            foreach (var batch in distinct.Where(h => h.Touch && h.Source.HoldLength == null).GroupBy(h => h.Start))
            {
                var points = batch.Select(h => Zone(h.Pad)).ToArray();
                count -= points.Length - (FitsOneHand(points) ? 1 : 2);
            }
            if (count <= 2 || !seen.Add(string.Join(",", distinct.Select(h => h.Source.Id)))) continue;
            var target = group.Last();
            string detail = string.Join(" + ", distinct.Select(h => h.Source.Token));
            // Seek to the actual onset so a short Touch is still visible. Preserve the
            // quantized simulation tick as separate evidence.
            double onset = target.Slide?.Route.Start ?? (double)target.Source.TimeSeconds;
            _issues.Add(new(MuriKind.多押, target.Source, distinct[0].Source, target.Pad, onset, null, time, detail, count)
            {
                Participants = distinct.Select(h => h.Source).Distinct().ToArray(),
                Hint = SharedHoldHint(distinct, count)
            });
        }
    }
}
