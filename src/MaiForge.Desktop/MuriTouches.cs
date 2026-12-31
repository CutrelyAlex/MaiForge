// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using MaiForge.Core;
using SkiaSharp;

namespace MaiForge.Desktop;

// Indices match the six previews in settings. Compare the actual sensor gaps,
// not rounded labels or distances between rendered notes.
internal sealed record TouchLimits(
    int Warning = TouchLimits.DefaultWarning,
    int Risk = TouchLimits.DefaultRisk,
    double SwipeSpeed = TouchLimits.DefaultSwipeSpeed,
    double TailWarningSeconds = TouchLimits.DefaultTailWarningSeconds,
    double TailSevereSeconds = TouchLimits.DefaultTailSevereSeconds,
    bool AllowSlideDetour = false,
    double SlideDetourSpeed = TouchLimits.DefaultSlideDetourSpeed,
    bool IgnoreSharedHeadEx = false,
    bool AllowSharedSlide = false, int SharedSlideRange = TouchLimits.DefaultSharedSlideRange,
    int SlideRiskRadius = TouchLimits.DefaultSlideRiskRadius,
    int SlideWarningRadius = TouchLimits.DefaultSlideWarningRadius)
{
    internal const int DefaultSlideRiskRadius = 50, DefaultSlideWarningRadius = 60, MaxSlideRadius = 90;
    internal static readonly (string Name, int Risk, int Warning)[] SlidePresets =
        [("点", 0, 0), ("指尖", 20, 30), ("小手", 35, 45),
         ("标准", DefaultSlideRiskRadius, DefaultSlideWarningRadius), ("大手子", 65, 75)];
    internal static float WifiRadius(int radius) => radius * 100f / DefaultSlideWarningRadius;
    internal bool ValidSlideRadii => SlideRiskRadius >= 0 && SlideRiskRadius <= SlideWarningRadius &&
        SlideWarningRadius <= MaxSlideRadius;

    internal const int DefaultWarning = 1, DefaultRisk = 2; // B / C
    internal const int DefaultSharedSlideRange = 2; // C, inclusive
    internal const double DefaultSwipeSpeed = 1800;
    internal const double DefaultSlideDetourSpeed = 1300;
    internal const double MinSwipeSpeed = 100, MaxSwipeSpeed = 5000;
    internal const double DefaultTailWarningSeconds = .15, DefaultTailSevereSeconds = .10;
    internal const double MinTailThreshold = .02, MaxTailThreshold = .4;

    internal static readonly (string First, string Second)[] Examples =
        [("A1", "A2"), ("B1", "B3"), ("C", "A1"), ("B1", "B4"), ("E1", "E3"), ("A1", "A3")];
    internal bool ValidSharedSlideRange => SharedSlideRange >= 0 && SharedSlideRange < SharedSlideGeometry.Examples.Length;
    internal bool Valid => Warning >= 0 && Warning < Risk && Risk < Examples.Length &&
        double.IsFinite(SwipeSpeed) && SwipeSpeed is >= MinSwipeSpeed and <= MaxSwipeSpeed &&
        SlideDetourSpeed is >= MinSwipeSpeed and <= MaxSwipeSpeed &&
        double.IsFinite(TailWarningSeconds) && TailWarningSeconds is >= MinTailThreshold and <= MaxTailThreshold &&
        double.IsFinite(TailSevereSeconds) && TailSevereSeconds is >= MinTailThreshold and <= MaxTailThreshold &&
        TailSevereSeconds <= TailWarningSeconds && ValidSharedSlideRange && ValidSlideRadii;
}

internal sealed partial class MuriAnalysis
{
    // A quota belongs to one connected component of one exact Simai onset.
    // Mask bits refer to the 33 physical sensors, never to rendered sprite positions.
    private readonly record struct Demand(ulong Pads, int Need);
    private sealed record TouchChord(Press[] Members, Demand[] Demands);
    private const double TouchWindow = 9d / 60;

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
            foreach (var c in contacts.Where(c => c.Physical && c.Source.Kind != SimaiNoteKind.TouchHold).OrderBy(c => c.Down))
            {
                cancel.ThrowIfCancellationRequested();
                bool fresh = c.Down >= up - Epsilon;
                up = Math.Max(up, c.Up);
                if (!fresh) continue;
                while (first < targets.Length && Frame(targets[first].Start) < c.Down - TouchWindow - Epsilon) first++;
                Press? hit = null;
                double best = (c.Sweep ? TouchWindow : 0) + Epsilon;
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
        // TouchHold heads share the timing window but never contribute to a
        // TouchGroup quota. Only the middle interval requires continuous pressure.
        foreach (var k in _keys.Values.SelectMany(ks => ks).Where(k => k.Note.Kind == SimaiNoteKind.TouchHold))
        {
            touches.Add(k);
            double start = Frame(k.Start + 15d / 60), end = Frame(k.End - 12d / 60);
            if (start >= end - Epsilon) continue;
            _hands.Add(new(k.Note, start, end, k.Pad, null, true));
            AddContact(k.Pad, k.Note, start, end);
        }
        foreach (var batch in touches.GroupBy(k => (k.Note.Beat, k.Note.Stagger)))
        {
            cancel.ThrowIfCancellationRequested();
            var demands = new List<Demand>();
            ulong pending = 0;
            ulong all = 0, taken = 0;
            foreach (var k in batch)
            {
                if (k.Note.Kind == SimaiNoteKind.TouchHold)
                {
                    ulong bit = Sensors.Bit(k.Pad);
                    demands.Add(new(bit, 1));
                    pending |= bit;
                    continue;
                }
                all |= Sensors.Bit(k.Pad);
                if (swept.Contains(k)) taken |= Sensors.Bit(k.Pad);
            }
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

    private static string Names(ulong mask) =>
        string.Join(" + ", Pads.Where((_, i) => (mask & (1UL << i)) != 0).Select(p => p.Pad));

    private static ulong TakePads(ulong mask, int count)
    {
        ulong remaining = mask;
        while (count-- > 0 && remaining != 0) remaining &= remaining - 1;
        return mask ^ remaining;
    }

    private bool TryCover(Demand[] demands, ulong required, int available, int boundary, out Coverage result, ulong buttons = 0, bool fingers = false)
    {
        result = default;
        if (available <= 0 || BitOperations.PopCount(buttons) > available) return false;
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
            if (BitOperations.PopCount(buttons) == 2 && (a & buttons) == buttons)
                a &= ~TakePads(b & buttons, 1);
            if (available == 2 && a == selected && boundary == limits.Risk)
                a &= ~TakePads(a & ~buttons, 1);
            b = selected & ~a;
            return BitOperations.PopCount(a) >= BitOperations.PopCount(b) ? new(a, b) : new(b, a);
        }

        // The boundary itself belongs to the higher severity. The margin is
        // smaller than a sensor unit but larger than rotation rounding in SKPoint.
        double radius = Sensors.Thresholds[boundary] - .001;
        var options = PalmMasks(targets, radius);
        // An outer key anchors the palm. Increasing the span setting must not
        // free that hand by moving the entire palm off the button.
        if (buttons != 0)
        {
            var anchored = PalmMasks(targets, Sensors.Thresholds[0] - .001)
                .Where(m => (m & buttons) != 0);
            options = [.. options.Select(m => m & ~buttons).Where(m => m != 0), .. anchored];
        }
        // In the technique pass at least one hand must actually use an inner
        // ring grip. Reusing the normal palms here would turn all yellows blue.
        var firstOptions = fingers
            ? FingerMasks(targets, radius).Where(m => BitOperations.PopCount(m) >= 2).Distinct().ToArray()
            : options;
        if (fingers) options = [.. firstOptions, .. options];
        foreach (ulong a in firstOptions)
            if (BitOperations.PopCount(buttons) <= 1 && Fits(a)) { result = Assign(a, 0); return true; }
        if (available < 2) return false;
        for (int i = 0; i < firstOptions.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int j = i + 1; j < options.Length; j++)
            {
                if (!Fits(options[i] | options[j])) continue;
                if (BitOperations.PopCount(buttons) == 2 &&
                    ((options[i] & buttons) == 0 || (options[j] & buttons) == 0)) continue;
                result = Assign(options[i], options[j]);
                return true;
            }
        }
        return false;
    }

    // Sustained inner-ring chords can use fingers on the inside corners of
    // adjacent B sensors. Check explicit points inside the editor's B/C polygons.
    private static IEnumerable<ulong> FingerMasks(ulong targets, double radius)
    {
        for (int key = 1; key <= 8; key++)
        {
            double angle = FieldGeometry.Angle(key);
            var palm = FieldGeometry.Polar(angle, 158);
            ulong mask = 0;
            void Finger(string pad, SKPoint point)
            {
                if ((point - palm).Length < radius && FieldGeometry.ZoneAt(point) == pad)
                    mask |= Sensors.Bit(pad);
            }
            Finger("C", FieldGeometry.Polar(angle, 110));
            Finger($"B{key}", FieldGeometry.Polar(angle, 200));
            Finger($"B{(key + 6) % 8 + 1}", FieldGeometry.Polar(angle - 25, 188));
            Finger($"B{key % 8 + 1}", FieldGeometry.Polar(angle + 25, 188));
            if ((mask & targets) != 0) yield return mask & targets;
        }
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
