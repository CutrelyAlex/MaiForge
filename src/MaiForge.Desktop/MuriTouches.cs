// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using MaiForge.Core;

namespace MaiForge.Desktop;

// Indices match the six previews in settings. Compare the actual sensor gaps,
// not rounded labels or distances between rendered notes.
internal sealed record TouchLimits(int Warning = 0, int Risk = 1)
{
    internal static readonly (string First, string Second)[] Examples =
        [("A1", "A2"), ("B1", "B3"), ("C", "A1"), ("B1", "B4"), ("E1", "E3"), ("A1", "A3")];
    internal bool Valid => Warning >= 0 && Warning < Risk && Risk < Examples.Length;
}

internal sealed partial class MuriAnalysis
{
    // A quota belongs to one connected component of one exact Simai onset.
    // Mask bits refer to the 33 physical sensors, never to rendered sprite positions.
    private readonly record struct Demand(ulong Pads, int Need);
    private sealed class TouchChord(Press[] members, Demand[] demands)
    {
        public Press[] Members { get; } = members;
        public Demand[] Demands { get; } = demands;
        public int Cost { get; set; }
        public bool ReachRisk { get; set; }
        public FormattableString? Hint { get; set; }
    }

    private static class Sensors
    {
        private static readonly Dictionary<string, ulong> Bits =
            Pads.Select((p, i) => (p.Pad, Bit: 1UL << i)).ToDictionary(x => x.Pad, x => x.Bit);
        public static ulong Bit(string pad) => Bits[pad];
        public static readonly double[] Thresholds = TouchLimits.Examples.Select(pair =>
        {
            var a = Pads[BitOperations.TrailingZeroCount(Bit(pair.First))];
            var b = Pads[BitOperations.TrailingZeroCount(Bit(pair.Second))];
            return ((a.Center - b.Center).Length - a.Radius - b.Radius) / 2d;
        }).ToArray();
        public static readonly ulong[] Neighbours = Pads.Select(p =>
        {
            ulong mask = 0;
            foreach (var other in Pads)
                if (Adjacent(p.Pad, other.Pad)) mask |= Bit(other.Pad);
            return mask;
        }).ToArray();

        // Same adjacency as the Touch groups in MiaCode and ChroMAI.
        private static bool Adjacent(string a, string b)
        {
            if (a == "C" || b == "C") return a[0] == 'B' || b[0] == 'B';
            if (a[0] > b[0]) (a, b) = (b, a);
            int step = (b[1] - a[1] + 8) % 8;
            return (a[0], b[0]) switch
            {
                ('B', 'B') => step is 1 or 7,
                ('A', 'B') or ('D', 'E') => step == 0,
                ('A', 'D') or ('A', 'E') or ('B', 'E') => step <= 1,
                _ => false
            };
        }
    }

    private static IEnumerable<ulong> Components(ulong pending)
    {
        while (pending != 0)
        {
            ulong component = 0, frontier = 1UL << BitOperations.TrailingZeroCount(pending);
            while (frontier != 0)
            {
                int i = BitOperations.TrailingZeroCount(frontier);
                component |= 1UL << i;
                pending &= ~(1UL << i);
                frontier = (frontier & (frontier - 1)) | (Sensors.Neighbours[i] & pending);
            }
            yield return component;
        }
    }

    private void IndexTouches()
    {
        const double sweepWindow = 24 * Tick;
        var swept = new HashSet<Press>(ReferenceEqualityComparer.Instance);
        var touches = new List<Press>();
        foreach (var (pad, keys) in _keys)
        {
            var targets = keys.Where(k => k.Note.Kind == SimaiNoteKind.Touch).ToArray();
            if (targets.Length == 0) continue;
            touches.AddRange(targets);
            if (!_contacts.TryGetValue(pad, out var contacts)) continue;

            // One rising edge can serve only one Touch. A slide passing over a held
            // sensor does not create a second down, nor does the virtual middle of Wifi.
            double up = double.NegativeInfinity;
            int first = 0;
            foreach (var c in contacts.Where(c => c.Physical).OrderBy(c => c.Down))
            {
                cancel.ThrowIfCancellationRequested();
                bool fresh = c.Down >= up - Epsilon;
                up = Math.Max(up, c.Up);
                if (!fresh) continue;
                while (first < targets.Length && Frame(targets[first].Start) < c.Down - sweepWindow - Epsilon) first++;
                Press? hit = null;
                double best = (c.Sweep ? sweepWindow : 0) + Epsilon;
                for (int i = first; i < targets.Length; i++)
                {
                    var t = targets[i];
                    double delta = Frame(t.Start) - c.Down;
                    if (delta > best) break;
                    if (Math.Abs(delta) >= best || swept.Contains(t)) continue;
                    best = Math.Abs(delta);
                    hit = t;
                }
                if (hit != null) swept.Add(hit);
            }
        }
        foreach (var batch in touches.GroupBy(k => (k.Note.Beat, k.Note.Stagger)))
        {
            cancel.ThrowIfCancellationRequested();
            ulong all = 0, taken = 0;
            foreach (var k in batch)
            {
                all |= Sensors.Bit(k.Pad);
                if (swept.Contains(k)) taken |= Sensors.Bit(k.Pad);
            }
            var demands = new List<Demand>();
            ulong pending = 0;
            foreach (ulong component in Components(all))
            {
                int need = (51 * BitOperations.PopCount(component) + 99) / 100
                    - BitOperations.PopCount(component & taken);
                if (need <= 0) continue;
                demands.Add(new(component & ~taken, need));
                pending |= component & ~taken;
            }
            if (pending == 0) continue;
            var members = batch.Where(k => (pending & Sensors.Bit(k.Pad)) != 0)
                .OrderBy(k => k.Note.Span.Start).DistinctBy(k => k.Pad).ToArray();
            var last = members[^1];
            _hands.Add(new(last.Note, Frame(last.Start), Frame(last.Start + 3 * Tick), last.Pad,
                null, true, new TouchChord(members, demands.ToArray())));
        }
    }

    private readonly record struct Coverage(ulong First, ulong Second)
    {
        public int Hands => Second != 0 ? 2 : 1;
    }

    private void ResolveChord(TouchChord chord, Hand[] holds, Hand? otherHand, int available)
    {
        ulong required = 0;
        foreach (var h in holds) required |= Sensors.Bit(h.Pad);
        var demands = chord.Demands;
        Coverage plan;
        if (!TryCover(demands, required, available, limits.Warning, out plan))
        {
            if (TryCover(demands, required, available, limits.Risk, out plan))
            {
                static string Names(ulong mask) => string.Join(" + ", Pads.Where((_, i) => (mask & (1UL << i)) != 0).Select(p => p.Pad));
                string first = Names(plan.First);
                string other = plan.Second != 0 ? Names(plan.Second) : otherHand!.Source.Token;
                if (holds.Length == 0)
                    chord.Hint = $"建议同手覆盖 {first}，另一手负责 {other}";
                else
                    chord.Hint = $"同手覆盖 {first}，另一手负责 {other}，保持 {Names(required)} 长按";
            }
            else
            {
                // No feasible two-hand assignment below the red boundary. Keep a
                // lower bound on hand count and only emit the necessary presses.
                chord.ReachRisk = available > 0 && holds.Length <= available;
                chord.Cost = Math.Max(1, available - holds.Length + 1);
                if (available <= 0 && !TryCover(demands, 0, 1, limits.Risk, out _)) chord.Cost = 2;
                ulong fallback = 0;
                foreach (var d in demands) fallback |= TakePads(d.Pads, d.Need);
                plan = new(fallback, 0);
            }
        }
        if (chord.Cost == 0) chord.Cost = Math.Max(0, plan.Hands - holds.Length);
        foreach (var k in chord.Members)
            if (((plan.First | plan.Second) & Sensors.Bit(k.Pad)) != 0)
                AddContact(k.Pad, k.Note, k.Start, k.Start + 3 * Tick);
    }

    private static ulong TakePads(ulong mask, int count)
    {
        ulong remaining = mask;
        while (count-- > 0 && remaining != 0) remaining &= remaining - 1;
        return mask ^ remaining;
    }

    private bool TryCover(Demand[] demands, ulong required, int available, int boundary, out Coverage result)
    {
        result = default;
        if (available <= 0 || BitOperations.PopCount(required) > available) return false;
        ulong targets = required;
        foreach (var d in demands) targets |= d.Pads;
        if (BitOperations.PopCount(targets) <= available)
        {
            ulong first = TakePads(targets, 1);
            result = new(first, targets ^ first);
            return true;
        }

        bool Fits(ulong mask)
        {
            if ((mask & required) != required) return false;
            foreach (var d in demands)
                if (BitOperations.PopCount(mask & d.Pads) < d.Need) return false;
            return true;
        }
        Coverage Assign(ulong a, ulong b)
        {
            ulong selected = required;
            foreach (var d in demands) selected |= TakePads(d.Pads & (a | b), d.Need);
            a &= selected;
            // Keep two holds on separate hands. For a tight reach with both
            // hands free, show a split even when a single larger palm could fit.
            if (BitOperations.PopCount(required) == 2 && (a & required) == required)
                a &= ~TakePads(b == 0 ? required : b & required, 1);
            if (available == 2 && a == selected && boundary == limits.Risk)
                a &= ~TakePads(a & ~required, 1);
            b = selected & ~a;
            return BitOperations.PopCount(a) >= BitOperations.PopCount(b) ? new(a, b) : new(b, a);
        }

        // The boundary itself belongs to the higher severity. The margin is
        // smaller than a sensor unit but larger than rotation rounding in SKPoint.
        var options = PalmMasks(targets, Sensors.Thresholds[boundary] - .001);
        foreach (ulong a in options)
            if (Fits(a)) { result = Assign(a, 0); return true; }
        if (available < 2) return false;
        for (int i = 0; i < options.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int j = i + 1; j < options.Length; j++)
            {
                if (!Fits(options[i] | options[j])) continue;
                if (BitOperations.PopCount(required) == 2 &&
                    ((options[i] & required) == 0 || (options[j] & required) == 0)) continue;
                result = Assign(options[i], options[j]);
                return true;
            }
        }
        return false;
    }

    // A palm reaches a sensor when the centre falls in its expanded disc.
    // Every nonempty intersection contains a disc centre or a boundary crossing.
    // Enumerate these candidates instead of all subsets of up to 33 sensors.
    private static ulong[] PalmMasks(ulong targets, double radius)
    {
        var discs = Pads.Select((p, i) => (Bit: 1UL << i, X: (double)p.Center.X, Y: (double)p.Center.Y, R: p.Radius + radius))
            .Where(p => (p.Bit & targets) != 0).ToArray();
        var masks = new HashSet<ulong>();
        void Visit(double x, double y)
        {
            ulong mask = 0;
            foreach (var p in discs)
            {
                double dx = p.X - x, dy = p.Y - y;
                if (dx * dx + dy * dy <= p.R * p.R + Epsilon) mask |= p.Bit;
            }
            if (mask != 0) masks.Add(mask);
        }

        for (int i = 0; i < discs.Length; i++)
        {
            var a = discs[i];
            Visit(a.X, a.Y);
            for (int j = 0; j < i; j++)
            {
                var b = discs[j];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance > a.R + b.R || distance <= Math.Abs(a.R - b.R)) continue;
                double along = (distance * distance + a.R * a.R - b.R * b.R) / (2 * distance);
                double side = Math.Sqrt(Math.Max(0, a.R * a.R - along * along)) / distance;
                double x = a.X + along * dx / distance, y = a.Y + along * dy / distance;
                Visit(x + side * dy, y - side * dx);
                Visit(x - side * dy, y + side * dx);
            }
        }
        return masks.ToArray();
    }
}
