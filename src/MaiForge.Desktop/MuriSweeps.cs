// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed partial class MuriAnalysis
{
    // The drawing field has radius 480. This is a cabinet-scale estimate, not
    // a measurement of the player or a guarantee of a specific judgement.
    private const double Millimetres = 260d / 480;
    private sealed record SweepWindow(double From, double To, Region? Start = null, Region? End = null);
    private sealed record SweepPath(int[] Order, double[] Hits, double Speed);
    private sealed record SweepPlan(ulong Pads, SweepPath First, SweepPath Second)
    {
        public double Speed => Math.Max(First.Speed, Second.Speed);
    }

    private bool TrySweep(double time, Press[] members, Demand[] demands, Hand[] ordered,
        List<Stroke> slides, ulong required, ulong buttons, Dictionary<string, double> hits,
        out string route, out double speed)
    {
        route = "";
        speed = 0;
        // Do not borrow time from the previous/next onset or a held sensor.
        double from = Frame(members.Max(k => k.Start) - TouchWindow);
        double to = Math.Floor((members.Min(k => k.Start) + TouchWindow + Epsilon) / Tick) * Tick;
        double previousEnd = _lastSweepEnd, nextStart = double.PositiveInfinity;
        foreach (var h in ordered)
        {
            if (h.End <= time + Epsilon) previousEnd = Math.Max(previousEnd, Frame(h.End));
            else if (h.Start > time + Epsilon) { nextStart = Frame(h.Start) - Tick; break; }
        }
        from = Math.Max(from, previousEnd);
        to = Math.Min(to, nextStart);
        if (from >= to) return false;
        int free = 2 - slides.Count;
        if (required != 0)
        {
            if (!TryCover([], required, free, limits.Warning, out var fixedHands, buttons)) return false;
            free -= fixedHands.Hands;
        }
        var windows = new List<SweepWindow>();
        for (int i = 0; i < free; i++) windows.Add(new(from, to));
        if (free == 0 && required == 0 && slides.Count == 2)
        {
            // A lead-in must reach the actual slide head. A detour may only
            // leave and return between consecutive required slide areas.
            foreach (var slide in slides)
            {
                if (Frame(slide.Route.Start) == time)
                {
                    windows.Add(new(from, time, null, Sensor($"A{slide.Route.StartKey}")));
                    continue;
                }
                for (int i = 1; i < slide.Areas.Length; i++)
                {
                    var a = slide.Areas[i - 1];
                    var b = slide.Areas[i];
                    double start = slide.At(a.Closest), end = slide.At(b.Closest);
                    if (start > time || end <= time) continue;
                    // Bound the search on very slow slides by a full screen crossing.
                    double crossing = 2 * 480 * Millimetres / limits.SwipeSpeed;
                    double leave = Frame(Math.Max(Math.Max(start, previousEnd), from - crossing));
                    double back = Math.Min(Math.Min(end, nextStart), to + crossing);
                    windows.Add(new(leave, back, new(a.Pad, Position(slide, leave), 0),
                        new(b.Pad, Position(slide, back), 0)));
                    break;
                }
            }
        }
        if (windows.Count == 0 || windows.Count > 2) return false;

        // Keep a bounded set of actual one- or two-hand routes. Failure to
        // find a feasible route must never turn a risk into a technique tip.
        SweepPath empty = new([], [], 0);
        var plans = new List<SweepPlan> { new(0, empty, empty) };
        int need = demands.Sum(d => d.Need);
        for (int step = 0; step < need; step++)
        {
            cancel.ThrowIfCancellationRequested();
            var next = new Dictionary<(ulong, int, int), SweepPlan>();
            foreach (var plan in plans)
            {
                ulong remaining = 0;
                foreach (var d in demands)
                    if (BitOperations.PopCount(plan.Pads & d.Pads) < d.Need) remaining |= d.Pads & ~plan.Pads;
                for (; remaining != 0; remaining &= remaining - 1)
                {
                    int pad = BitOperations.TrailingZeroCount(remaining);
                    for (int hand = 0; hand < windows.Count; hand++)
                    {
                        var prior = hand == 0 ? plan.First : plan.Second;
                        var path = Schedule([.. prior.Order, pad], windows[hand], from, to);
                        if (path == null || path.Speed > limits.SwipeSpeed + Epsilon ||
                            path.Hits[0] < from - Epsilon || path.Hits[^1] > to + Epsilon) continue;
                        var candidate = new SweepPlan(plan.Pads | (1UL << pad), hand == 0 ? path : plan.First, hand == 1 ? path : plan.Second);
                        var key = (candidate.Pads, candidate.First.Order.LastOrDefault(-1), candidate.Second.Order.LastOrDefault(-1));
                        if (!next.TryGetValue(key, out var previous) || candidate.Speed < previous.Speed) next[key] = candidate;
                    }
                }
            }
            if (next.Count == 0) return false;
            plans = next.Values.OrderBy(x => x.Speed).Take(64).ToList();
        }
        var best = plans[0];
        if (best.Speed <= 0 || best.Speed > limits.SwipeSpeed + Epsilon) return false;
        var paths = new[] { best.First, best.Second }.Take(windows.Count).ToArray();
        foreach (var path in paths)
            for (int i = 0; i < path.Order.Length; ++i)
                hits[Pads[path.Order[i]].Pad] = path.Hits[i];
        _lastSweepEnd = hits.Values.Max() + Tick;
        for (int i = 0; i < paths.Length; ++i)
            if (paths[i].Order.Length != 0 && windows[i].End != null)
                _lastSweepEnd = Math.Max(_lastSweepEnd, windows[i].To);
        route = string.Join(" / ", paths.Select((p, i) =>
        {
            if (p.Order.Length == 0) return null;
            var path = p.Order.Select(index => Pads[index].Pad).ToList();
            if (windows[i].Start is { } start) path.Insert(0, start.Pad);
            if (windows[i].End is { } end) path.Add(end.Pad);
            return string.Join(" → ", path);
        }).Where(p => p != null));
        speed = best.Speed;
        return true;
    }

    private double _lastSweepEnd = double.NegativeInfinity;

    private static Region Sensor(string pad) => Pads[BitOperations.TrailingZeroCount(Sensors.Bit(pad))];

    private static SKPoint ScalePoint(SKPoint p, float factor) => new(p.X * factor, p.Y * factor);

    private SweepPath? Schedule(int[] order, SweepWindow window, double earliest, double latest)
    {
        int head = window.Start == null ? 0 : 1;
        int count = order.Length + head + (window.End == null ? 0 : 1);
        int ticks = (int)Math.Floor((window.To - window.From + Epsilon) / Tick);
        if (ticks < count - 1) return null;
        if (count == 1) return new(order, [Frame((window.From + window.To) / 2)], 0);
        Span<SKPoint> points = stackalloc SKPoint[count];
        for (int i = 0; i < order.Length; i++) points[head + i] = Pads[order[i]].Center;
        if (window.Start != null) points[0] = window.Start.Center;
        if (window.End != null) points[^1] = window.End.Center;

        // Pick a single contact point per sensor. Subtracting a radius on
        // every edge would allow instantaneous jumps across intermediate pads.
        for (int pass = 0; pass < 3; pass++)
            for (int i = 0; i < count; i++)
            {
                var pad = i == 0 && head == 1 ? window.Start! :
                    i == count - 1 && window.End != null ? window.End : Pads[order[i - head]];
                var target = i == 0 ? points[1] : i == count - 1 ? points[^2] : ScalePoint(points[i - 1] + points[i + 1], .5f);
                var delta = target - pad.Center;
                points[i] = delta.Length <= pad.Radius ? target : pad.Center + ScalePoint(delta, pad.Radius / delta.Length);
            }
        Span<double> distances = stackalloc double[count - 1];
        Span<int> duration = stackalloc int[count - 1];
        int used = 0;
        for (int i = 0; i < distances.Length; i++)
        {
            distances[i] = (points[i + 1] - points[i]).Length * Millimetres;
            duration[i] = Math.Max(1, (int)Math.Ceiling(distances[i] / (limits.SwipeSpeed * Tick) - Epsilon));
            used += duration[i];
        }
        if (used > ticks) return null;
        // Allocate spare frames to the fastest segment until peak speed is minimal.
        for (; used < ticks; used++)
        {
            int fastest = 0;
            for (int i = 1; i < duration.Length; i++)
                if (distances[i] / duration[i] > distances[fastest] / duration[fastest]) fastest = i;
            duration[fastest]++;
        }
        if (window.Start != null && window.End != null)
        {
            // The leave/return times may lie outside the Touch judgement window.
            // Transfer slack from the first or final segment to keep every down in it.
            int minFirst = (int)Math.Ceiling((earliest - window.From) / Tick - Epsilon);
            int minLast = ticks - (int)Math.Floor((latest - window.From) / Tick + Epsilon);
            int shift = Math.Max(0, minFirst - duration[0]) - Math.Max(0, minLast - duration[^1]);
            duration[0] += shift;
            duration[^1] -= shift;
            if (duration[0] < 1 || duration[^1] < 1) return null;
        }
        var hits = new double[order.Length];
        double speed = 0, hit = window.From;
        for (int i = 0; i < count; i++)
        {
            if (i >= head && i < head + order.Length) hits[i - head] = hit;
            if (i == duration.Length) break;
            speed = Math.Max(speed, distances[i] / (duration[i] * Tick));
            hit += duration[i] * Tick;
        }
        return new(order, hits, speed);
    }
}
