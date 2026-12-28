// SPDX-License-Identifier: GPL-3.0-only
// Based on MajdataViewAlpha v0.6.2 SvController and NotePropertyAnimation.
// Keep birth curves local to a chart. They are shared by preview and export readers.
using System.Collections.Concurrent;
using MaiForge.Core;
using static MaiForge.Simai.Alpha.AlphaVisualTiming;

namespace MaiForge.Simai.Alpha;

public sealed partial class AlphaTimeline
{
    private sealed record Birth(float Setting, ScrollPoint[] Curve, float Speed, double Target, double Tail,
        double Appearance, double OnceAt, float Spawn, float Destroy, float TouchDuration, Bounce? Arc);
    private sealed record Bounce(double Start, float Duration, float Direction, float Hs, bool Once);
    private readonly ConcurrentDictionary<SimaiNote, Birth> _births = new(ReferenceEqualityComparer.Instance);

    private sealed record Fade(double Setting, double Birth, ScrollPoint[]? Curve);
    private readonly ConcurrentDictionary<SimaiNote, Fade> _fades = new(ReferenceEqualityComparer.Instance);

    // SlideDrop and WifiDrop fade across the entire approach, on a separate clock from the route.
    public (double Appearance, float Opacity) SlideFade(SimaiNote note, double now, double lead)
    {
        double hit = (double)note.TimeSeconds;
        if (!_fades.TryGetValue(note, out var fade) || fade.Setting != lead)
        {
            var hs = Lookup(note.Stream, "HS", "slide", hit);
            double speed = Math.Abs(hs?.Value(0) ?? 1);
            double appearance = speed < Epsilon ? hit : hit - lead / speed;
            var curve = hs?.Curve is { } transition && lead > 0
                ? BirthSpeedCurve(NormalScroll, hit, (double)note.EndSeconds, lead, transition, ref appearance) : null;
            _fades[note] = fade = new(lead, appearance, curve);
        }
        if (now < fade.Birth) return (fade.Birth, 0);
        if (now >= hit) return (fade.Birth, 1);
        if (fade.Curve == null) return (fade.Birth, (float)((now - fade.Birth) / (hit - fade.Birth)));
        double start = GetCumulativeScroll(fade.Curve, fade.Birth);
        double distance = GetCumulativeScroll(fade.Curve, hit) - start;
        return (fade.Birth, Math.Abs(distance) < Epsilon ? 0 :
            (float)Math.Clamp((GetCumulativeScroll(fade.Curve, now) - start) / distance, 0, 1));
    }

    // Earliest possible crossing, not the last approach. Reversing SV can reveal a note repeatedly.
    // A per-note interval keeps one stopped stream from widening every other stream's window.
    public double Earliest(SimaiNote note, float ringSpeed, float touchSpeed, double starLead, double start)
    {
        double hit = (double)note.TimeSeconds;
        if (note.Carrier) return hit;
        bool touch = note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold;
        float setting = touch ? touchSpeed : ringSpeed;
        if (!_births.TryGetValue(note, out var b) || b.Setting != setting)
            _births[note] = b = BirthAt(note, touch, setting);
        double first;
        if (b.Arc != null) first = b.Arc.Start;
        else if (Math.Abs(b.Speed) < Epsilon) first = start;
        else
        {
            double threshold = touch ? b.Target - b.TouchDuration :
                b.Target - (Math.Abs(b.Destroy - b.Spawn) + SpawnScaleDistance) / b.Speed;
            first = FindFirstTimeAtCumulativeScroll(b.Curve, start, hit, threshold, touch || b.Speed > 0);
            if (double.IsNaN(first)) first = start;
            first = Math.Min(first, b.OnceAt);
        }
        if (note.Branches.Count != 0)
            first = Math.Min(first, SlideFade(note, hit, starLead).Appearance);
        return Math.Min(hit, first);
    }

    public float CarrierLength(SimaiNote n, float speed)
    {
        if (n.HoldLength == null) return 0;
        var birth = BirthAt(n, false, speed);
        return Math.Abs((float)(GetCumulativeScroll(birth.Curve, (double)(n.TimeSeconds + n.HoldLength.Value.Seconds)) -
            birth.Target) * birth.Speed * 100);
    }

    public AlphaMotion Motion(SimaiNote note, double now, float ringSpeed, float touchSpeed)
    {
        bool touch = note.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold;
        float setting = touch ? touchSpeed : ringSpeed;
        if (!_births.TryGetValue(note, out var b) || setting != b.Setting)
            _births[note] = b = BirthAt(note, touch, setting);
        double scroll = GetCumulativeScroll(b.Curve, now);
        double hit = (double)note.TimeSeconds;
        if (touch)
        {
            double lead = now >= hit || Math.Abs(b.Speed) < Epsilon ? 0 : Math.Abs(scroll - b.Target);
            return new(0, lead > b.TouchDuration ? 0 : 1, 0, b.Appearance, lead, b.TouchDuration);
        }

        float spawn = b.Spawn, destroy = b.Destroy;
        if (b.Arc is { } arc)
        {
            float headRadius = destroy;
            if (now < hit)
            {
                float phase = 1 + arc.Direction * arc.Hs * (float)(scroll - b.Target) / arc.Duration;
                if (now < arc.Start || !arc.Once && phase < -Epsilon) return new(0, 0, 0, b.Appearance, 0, 0);
                float t = phase * 2 - 1;
                headRadius -= arc.Direction * (destroy - spawn) * (1 - t * t);
            }
            // HoldDrop keeps the authored length until the bounce lands.
            float limit = Math.Abs(destroy - spawn);
            float body = GetPathDirection(spawn, destroy) * b.Speed * (float)(b.Tail - (now < hit ? b.Target : scroll));
            return new(headRadius * 100, 1, (headRadius - Math.Clamp(body, -limit, limit)) * 100, b.Appearance, 0, 0);
        }
        var value = GetVisualRadius(b.Target, scroll, b.Speed, spawn, destroy);
        bool running = IsPastSpawnNow(b.Target, scroll, b.Speed, spawn, destroy) || now >= b.OnceAt;
        float head = now >= hit ? destroy : GetSpawnPresentationRadius(value, spawn, running);
        float tail = GetVisualRadius(b.Tail, scroll, b.Speed, spawn, destroy);
        if (GetPathPosition(tail, spawn, destroy) < 0) tail = spawn;
        return new(100 * head, running ? 1 : Math.Clamp(GetSpawnScale(value, spawn, destroy), 0, 1),
            100 * tail, b.Appearance, 0, 0);
    }

    private Birth BirthAt(SimaiNote note, bool touch, float setting)
    {
        string type = AlphaArguments.Target(note);
        bool broken = Notation.Flags(note.Token).HasFlag(NoteFlags.Break);
        double hit = (double)note.TimeSeconds, end = (double)note.EndSeconds;
        Change? Get(string key) => Typed(note, key, type, broken, hit) ?? Lookup(note.Stream, key, "", hit);
        var points = Scroll(note, type, broken);
        double target = GetCumulativeScroll(points, hit);
        var hs = Get("HS");
        float baseSpeed = touch ? setting : ToViewNoteSpeed(setting);
        float speed = baseSpeed * (hs?.Value(0) ?? 1);
        var start = Get("SPAWN");
        var finish = Get("DESTROY");
        float spawn = start?.Value(0) ?? DefaultSpawnRadius;
        float destroy = finish?.Value(0) ?? DefaultDestroyRadius;
        double distance = Math.Abs(destroy - spawn) + SpawnScaleDistance;
        double appearance = hit;
        if (Math.Abs(speed) > Epsilon)
        {
            if (touch)
            {
                var duration = GetTouchMotionDuration(speed);
                double lower = FindLastTimeAtCumulativeScroll(points, hit, target - duration);
                double upper = FindLastTimeAtCumulativeScroll(points, hit, target + duration);
                appearance = double.IsNaN(lower) ? upper : double.IsNaN(upper) ? lower : Math.Max(lower, upper);
            }
            else appearance = FindLastTimeAtCumulativeScroll(points, hit, target - distance / speed);
            if (double.IsNaN(appearance)) appearance = hit;
        }
        Bounce? arc = null;
        bool onceMode = !touch && Get("SPAWNMODE")?.X == 1;
        if (!touch && Get("BOUNCE") is { X: > 0 } bounce)
        {
            float factor = hs?.Value(0) ?? 1;
            float direction = Math.Abs(factor) <= Epsilon ? 1 : Math.Sign(factor * LatestSpeed(points, hit));
            double first = Math.Abs(factor) <= Epsilon ? hit : FindFirstTimeAtCumulativeScroll(points,
                points[0].Time, hit, target - bounce.X / (factor * direction), factor * direction > 0);
            arc = new(double.IsNaN(first) ? hit : first, bounce.X, direction, factor, onceMode);
        }
        if (hs?.Curve is { } transition)
        {
            speed = baseSpeed;
            points = BirthSpeedCurve(points, hit, end + .15, touch ? GetTouchMotionDuration(speed) : distance / speed,
                transition, ref appearance);
            target = GetCumulativeScroll(points, hit);
        }
        double once = double.PositiveInfinity;
        if (onceMode && arc == null)
        {
            if (Math.Abs(speed) <= Epsilon) once = GameplayRevealTime;
            else
            {
                double threshold = GetSpawnCrossingThreshold(target, speed, spawn, destroy);
                double crossing = FindFirstTimeAtCumulativeScroll(points, GameplayRevealTime, hit, threshold, speed > 0);
                if (!double.IsNaN(crossing)) once = crossing;
            }
        }
        return new(setting, points, speed, target, GetCumulativeScroll(points, end), appearance, once,
            spawn, destroy, touch ? GetTouchMotionDuration(speed) : 0, arc);
    }

    private static float LatestSpeed(ScrollPoint[] points, double time)
    {
        float sv = GetMultiplier(points, time);
        if (Math.Abs(sv) > Epsilon) return sv;
        sv = points.LastOrDefault(p => p.Time <= time && Math.Abs(p.Multiplier) > Epsilon).Multiplier;
        return sv == 0 ? 1 : sv;
    }

    // SvController.CreateBirthSpeedCurve uses an integral to find the start of
    // an HS transition before its elapsed-time curve can be sampled.
    private static ScrollPoint[] BirthSpeedCurve(ScrollPoint[] source, double hit, double end, double distance,
        NoteValueTransition hs, ref double appearance)
    {
        double Integral(double start)
        {
            double dt = (hit - start) / 64, sum = 0;
            for (int i = 0; i < 64; i++)
            {
                double t = start + (i + .5) * dt;
                sum += GetMultiplier(source, t) * hs.Evaluate(t - start) * dt;
            }
            return sum;
        }
        float sv = LatestSpeed(source, hit);
        int direction = Math.Sign(hs.from != 0 ? hs.from : hs.to) * Math.Sign(sv);
        double low = hit - Math.Max(.01, hit - appearance);
        for (int i = 0; direction != 0 && i < 24 && Integral(low) * direction < distance; i++)
            low -= hit - low;
        if (direction != 0 && Integral(low) * direction >= distance)
        {
            double high = hit;
            for (int i = 0; i < 28; i++)
            {
                double middle = (low + high) * .5;
                if (Integral(middle) * direction >= distance) low = middle;
                else high = middle;
            }
            appearance = (low + high) * .5;
        }
        double birth = appearance;
        var boundaries = new SortedSet<double> { birth, hit, end };
        foreach (var point in source)
            if (point.Time > birth && point.Time < end) boundaries.Add(point.Time);
        for (int i = 1; i <= 128; i++)
        {
            double time = birth + hs.duration * i / 128d;
            if (time < end) boundaries.Add(time);
        }
        var times = boundaries.ToArray();
        List<ScrollChange> changes = [];
        float Value(double t) => GetMultiplier(source, t) * hs.Evaluate(t - birth);
        for (int i = 0; i < times.Length; i++)
        {
            double t = times[i], next = i + 1 < times.Length ? times[i + 1] : t;
            float value = Value(t);
            float slope = next > t ? (float)((Value(next - 1e-8) - value) / (next - t)) : 0;
            changes.Add(new(t, value, i, slope));
            if (slope == 0) continue;
            double zero = t - value / slope;
            if (zero > t + Epsilon && zero < next - Epsilon) changes.Add(new(zero, 0, i, slope));
        }
        return BuildScrollCurve(changes);
    }
}
