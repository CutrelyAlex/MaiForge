// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed partial class MuriAnalysis
{
    private sealed record Contact(SimaiNote Source, double Down, double Up, bool Sweep, bool Physical);
    private sealed record Hand(SimaiNote Source, double Start, double End, string Pad, Stroke? Slide, bool Touch, TouchChord? Chord = null);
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
                AddContact(visit.Pad, stroke.Note, stroke.At(visit.Enter), stroke.At(visit.Leave) + extra,
                    sweep: true, physical: r.Fan != 0);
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
                if (k.Note.Kind == SimaiNoteKind.Touch) continue;
                _contacts.TryGetValue(k.Pad, out var contacts);
                bool covered = contacts?.Any(c => c.Sweep && c.Physical && c.Source != k.Note &&
                    Math.Abs(c.Down - k.Start) <= Tick + Epsilon) == true;
                // A hold ending exactly on a slide start continues as one motion.
                bool handoff = k.End > k.Start && contacts?.Any(c => c.Sweep && c.Physical &&
                    Math.Abs(c.Down - k.End) <= Tick + Epsilon) == true;
                double release = k.End + (handoff ? 0 : 3 * Tick);
                AddContact(k.Pad, k.Note, k.Start, release);
                if (!covered || k.End > k.Start)
                    _hands.Add(new(k.Note, Frame(k.Start), Frame(release), k.Pad, null, k.Touch));
            }
        }
        IndexTouches();
        CountHands();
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
    }

    private void AddContact(string pad, SimaiNote source, double start, double end, bool sweep = false, bool physical = true)
    {
        if (!_contacts.TryGetValue(pad, out var list)) _contacts[pad] = list = [];
        var down = Frame(start);
        list.Add(new(source, down, Math.Max(Frame(end), down + Tick), sweep, physical));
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
        if (a.Chord != null || b.Chord != null) return false;
        if (a.Slide is not { } first || b.Slide is not { } second)
            return a.Slide == b.Slide && a.Pad == b.Pad;
        var p = Position(first, time);
        var q = Position(second, time);
        if ((p - q).Length > 20) return false;
        var u = Position(first, time + Tick) - p;
        var v = Position(second, time + Tick) - q;
        return u.X * v.X + u.Y * v.Y >= .99863 * u.Length * v.Length;
    }

    private void CountHands()
    {
        var active = new List<Hand>();
        foreach (var group in _hands.OrderBy(x => x.Start).GroupBy(x => x.Start))
        {
            cancel.ThrowIfCancellationRequested();
            double time = group.Key;
            active.RemoveAll(x => x.End <= time + Epsilon);
            active.AddRange(group);
            if (active.Count < 3 && !active.Any(h => h.Chord != null)) continue;
            var distinct = new List<Hand>();
            foreach (var hand in active)
                if (!distinct.Any(x => Together(hand, x, time))) distinct.Add(hand);

            var holds = distinct.Where(h => h.Touch && h.Chord == null).ToArray();
            int count = distinct.Sum(h => h.Chord?.Cost ?? 1);
            FormattableString? hint = null;
            bool reachRisk = false;
            foreach (var hand in group.Where(h => h.Chord != null))
            {
                var chord = hand.Chord!;
                var other = distinct.FirstOrDefault(h => !h.Touch || h.Chord is { Cost: > 0 });
                int available = 2 - (count - holds.Length);
                ResolveChord(chord, holds, other, available);
                count += chord.Cost;
                hint ??= chord.Hint;
                reachRisk |= chord.ReachRisk;
            }
            if (count <= 2 && hint == null && !reachRisk) continue;

            var target = group.Last();
            var notes = distinct.SelectMany(h => h.Chord?.Members.Select(k => k.Note) ?? [h.Source]).Distinct().ToArray();
            string detail = string.Join(" + ", notes.Select(n => n.Token));
            // Seek to the musical onset, keeping the quantized simulation tick as evidence.
            double onset = target.Slide?.Route.Start ?? (double)target.Source.TimeSeconds;
            _issues.Add(new(MuriKind.多押, target.Source, notes[0], target.Pad, onset, null, time, detail, count)
            {
                Participants = notes, Hint = count > 2 ? null : hint, ReachRisk = reachRisk
            });
        }
    }
}
