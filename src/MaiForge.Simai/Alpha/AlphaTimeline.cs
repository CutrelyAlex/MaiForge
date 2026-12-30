// SPDX-License-Identifier: GPL-3.0-only
// Playback rules ported from Jian04/MajdataViewAlpha v0.6.2:
// JsonDataLoader.NoteAnimations, SvController, NoteDrop and SimaiProcess.
using System.Globalization;
using MaiForge.Core;
using static MaiForge.Simai.Alpha.AlphaVisualTiming;

namespace MaiForge.Simai.Alpha;

public readonly record struct AlphaStyle(float X, float Y, float Angle, float Opacity, uint? Rgb, float Strength)
{
    public static AlphaStyle Normal => new(1, 1, 0, 1, null, 0);
}

public readonly record struct AlphaMotion(float Radius, float Scale, float Tail, double Appearance,
    double TouchLead, double TouchDuration);

// One instance per immutable scene. No global animation clocks or shared seek cursors.
public sealed partial class AlphaTimeline
{
    private sealed record Change(double Time, string Target, bool Reset, float X, float Y, uint? Color,
        NoteValueTransition? Curve, bool Live, AlphaEvent Source)
    {
        public float Value(double elapsed) => Curve?.Evaluate(elapsed) ?? X;
    }

    private readonly Dictionary<(int Stream, string Name, string Target), List<Change>> _states = [];
    private readonly Dictionary<(int Stream, string Target), ScrollPoint[]> _scroll = [];
    private readonly Dictionary<int, ScrollPoint[]> _slideScroll = [];
    private readonly HashSet<(int Stream, decimal Time)> _each;
    private static readonly ScrollPoint[] NormalScroll = [new(0, 0, 1)];
    private readonly float _minimumSlideHs;
    private readonly float _minimumSv, _minimumHs, _longestPath, _longestBounce;
    public bool ChangesMotion { get; }

    // A positive lower bound keeps ordinary charts on the editor's indexed window.
    // With a stop or reversal a future note really can already be on screen.
    public double Approach(float speed, float touchSpeed, double starSeconds = 0)
    {
        if (_minimumSv <= 0 || _minimumHs <= 0 || _minimumSlideHs <= 0) return double.PositiveInfinity;
        double ring = (_longestPath + SpawnScaleDistance) / (ToViewNoteSpeed(speed) * _minimumHs);
        double approach = Math.Max(_longestBounce / _minimumHs, Math.Max(ring, GetTouchMotionDuration(touchSpeed * _minimumHs)));
        return Math.Max(starSeconds / _minimumSlideHs, approach / _minimumSv);
    }
    public bool ChangesFrame => _effects.Count > 0 || _tints.Count > 0;
    public string[] Unrendered { get; }

    // MajdataEdit marks simultaneous heads before applying FAKE. Global drawing and typed
    // overrides share the time key, but typed overrides only see heads in their own stream.
    public static decimal BeatTime(SimaiNote n) => Math.Round(n.TimeSeconds, 7);
    public static bool CountsHead(SimaiNote n) => !n.Mine && !n.Carrier &&
        (n.Branches.Count == 0 || !n.Branches[0].Mine) && !Notation.Flags(n.Token).HasFlag(NoteFlags.Headless);

    public AlphaTimeline(SimaiDifficulty chart)
    {
        _each = chart.Notes.Where(CountsHead)
            .GroupBy(n => (n.Stream, BeatTime(n))).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
        HashSet<string> missing = [];
        foreach (var e in chart.Events)
        {
            if (e.Name is "@OVERLAY" or "@DIRECTIVE" or "NOISE") continue;
            if (e.Name is "AUDIO" or "PVOVERLAY")
            {
                var media = AlphaArguments.Split(e.Value);
                if (media.Length != 0 && bool.TryParse(media[0],out bool enabled))
                    RecordState(e,e.Name,"",!enabled,e.Name == "PVOVERLAY" && media.Length > (enabled ? 2 : 1)
                        ? AlphaArguments.Seconds(media[^1],e.Bpm) : 0);
                continue;
            }
            if (e.Name == "FAKE")
            {
                foreach (var (target,value) in AlphaArguments.Targets(e.Value))
                {
                    // A typed False can override a global True, so it is an
                    // independent value. Only an explicit NULL clears that target.
                    string state = AlphaCommandGrammar.Unwrap(value).ToUpperInvariant();
                    RecordState(e,e.Name,AlphaCommandGrammar.NormalizeTarget(target),
                        state == "NULL" || target.Length == 0 && state is "FALSE" or "0",0);
                }
                continue;
            }
            if (e.Name == "JLINE") { AddTint(e); continue; }
            if (e.Name == "TEXT")
            {
                if (!AddCaption(e)) missing.Add("TEXT (font)");
                continue;
            }
            if (AlphaCommandGrammar.TryFind(e.Name, out var info) && info!.kind is AlphaCommandKind.Effect or AlphaCommandKind.Display)
            {
                if (info.kind == AlphaCommandKind.Display) AddDisplay(e);
                else AddEffect(e, info.Canonical.ToUpperInvariant());
                continue;
            }
            if (e.Name is not ("BOUNCE" or "SV" or "HS" or "SPAWN" or "DESTROY" or "SPAWNMODE" or
                "COLOR" or "COLORV" or "SIZE" or "SIZEV" or "ANGLE" or "ANGLEV" or "ALPHA" or "ALPHAV"))
            {
                missing.Add(e.Name);
                continue;
            }
            bool motion = e.Name is "BOUNCE" or "HS" or "SPAWN" or "DESTROY" or "SPAWNMODE" or "SV";
            ChangesMotion |= motion;
            AlphaCommandGrammar.TryFind(e.Name, out var descriptor);
            foreach (var (target, value) in AlphaArguments.Targets(e.Value))
            {
                string type = AlphaCommandGrammar.NormalizeTarget(target);
                var spec = type == "" ? descriptor!.scalar : descriptor!.TypedValueSpec;
                bool reset = spec!.IsReset(AlphaCommandGrammar.Unwrap(value));
                NoteValueTransition? curve = null;
                if (spec.allowsTransition) NoteValueTransition.TryParse(value, (float)e.Bpm, spec, out curve);
                var raw = AlphaCommandGrammar.Unwrap(value);
                float x = Number(raw), y = x;
                uint? rgb = null;
                if (e.Name is "COLOR" or "COLORV" && uint.TryParse(raw.TrimStart('#'), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var color)) rgb = color;
                if (e.Name is "SIZE" or "SIZEV" && AlphaCommandGrammar.TryParseScalePair(value, out var sx, out var sy))
                    (x, y) = (sx, sy);
                if (e.Name == "BOUNCE") x = (float)AlphaArguments.Seconds(raw, e.Bpm);
                if (e.Name == "SPAWNMODE") x = raw.Equals("once", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                var key = (e.Stream, e.Name, type);
                if (!_states.TryGetValue(key, out var list)) _states[key] = list = [];
                list.Add(new((double)e.Seconds, type, reset, x, y, rgb, curve, !motion && e.Name.EndsWith('V'),e));
                RecordState(e,e.Name,type,reset,curve?.duration ?? 0);
            }
        }
        foreach (var key in _states.Keys.Where(k => k.Name == "SV"))
        {
            if (key.Target == "slide")
                _slideScroll[key.Stream] = BuildCurve(key.Stream, "slide", typedOnly: true);
            else _scroll[(key.Stream, key.Target)] = BuildCurve(key.Stream, key.Target);
        }
        IndexFakeSources(chart);
        _minimumSv = _scroll.Values.SelectMany(curve => curve).Select(point => point.Multiplier).Append(1).Min();
        IEnumerable<float> Values(string name, float initial) =>
            _states.Where(pair => pair.Key.Name == name).SelectMany(pair => pair.Value)
                .Where(item => !item.Reset).SelectMany(item => item.Curve is { } c
                    ? new[] { c.from, c.to } : new[] { item.X }).Append(initial);
        _minimumSlideHs = _states.Where(kv => kv.Key.Name == "HS" && kv.Key.Target == "slide")
            .SelectMany(kv => kv.Value).Where(c => !c.Reset)
            .Select(c => c.Curve == null ? Math.Abs(c.X) : Math.Min(c.Curve.from, c.Curve.to)).Append(1).Min();
        _minimumHs = Values("HS", 1).Min();
        _longestBounce = Values("BOUNCE", 0).Max();
        var starts = Values("SPAWN", DefaultSpawnRadius);
        var ends = Values("DESTROY", DefaultDestroyRadius);
        _longestPath = Math.Max(Math.Abs(ends.Max() - starts.Min()), Math.Abs(starts.Max() - ends.Min()));
        foreach (var item in chart.Events.Where(e => e.Name == "NOISE")) AddBlock(item);
        if (_blocks.Count > 0) Noise.Configure(_blocks.Select(b => new NoiseZoneEvent(b.Sensor,
            (double)b.Source.TimeSeconds, (double)b.Source.HoldLength!.Value.Seconds, GetTouchMotionDuration(8 * b.Hs))));
        FinishIntervals();
        _liveTimes = _states.Where(pair => pair.Key.Name.EndsWith('V'))
            .GroupBy(pair => pair.Key.Stream).ToDictionary(g => g.Key,
                g => g.SelectMany(pair => pair.Value).Select(c => c.Time).Distinct().Order().ToArray());
        Unrendered = [.. missing];
    }

    private static float Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
        out float value) && float.IsFinite(value) ? value : 0;

    private Change? Lookup(int stream, string name, string type, double at)
    {
        if (!_states.TryGetValue((stream, name, type), out var list)) return null;
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].Time <= at) lo = mid + 1; else hi = mid;
        }
        return lo == 0 || list[lo - 1].Reset ? null : list[lo - 1];
    }

    private Change? Typed(SimaiNote n, string property, string type, bool broken, double at, bool? mineBranch = null)
    {
        if ((mineBranch ?? (type is "slide" or "slidestar" ? n.Branches.Any(b => b.Mine) : n.Mine)) && Lookup(n.Stream, property, "mine", at) is { } mine) return mine;
        if (broken && Lookup(n.Stream, property, "break", at) is { } b) return b;
        if (type != "blockarea" && _each.Contains((n.Stream, BeatTime(n))) && Lookup(n.Stream, property, "each", at) is { } each) return each;
        return Lookup(n.Stream, property, type, at) ?? (type == "star" && property is "COLOR" or "COLORV"
            ? Lookup(n.Stream, property, "tap", at) : null);
    }

    private (Change? Size, Change? Angle, Change? Opacity, Change? Color) ResolveStyle(
        SimaiNote n, string type, bool broken, double now, bool? mine)
    {
        double hit = (double)n.TimeSeconds;
        Change? Find(string property, string live, bool global = true) =>
            Typed(n, live, type, broken, now, mine) ?? Typed(n, property, type, broken, hit, mine) ??
            (global ? Lookup(n.Stream, live, "", now) ?? Lookup(n.Stream, property, "", hit) : null);
        var size = Find("SIZE", "SIZEV", type != "slide");
        var angle = Find("ANGLE", "ANGLEV", type is not ("slide" or "slidestar"));
        var alpha = Find("ALPHA", "ALPHAV");
        // A hazardous head carries its appearance through the entire path.
        // A path-only hazard does not recolour the playable head.
        var hazard = n.Mine || mine == true;
        var color = hazard ? Lookup(n.Stream, "COLORV", "mine", now) ?? Lookup(n.Stream, "COLOR", "mine", hit)
            : Find("COLOR", "COLORV");
        return (size, angle, alpha, color);
    }

    public AlphaStyle Style(SimaiNote n, string type, bool broken, double now, double appearance, bool? mine = null)
    {
        var (size, angle, alpha, color) = ResolveStyle(n, type, broken, now, mine);
        double Elapsed(Change c) => now - (c.Live ? c.Time : appearance);
        bool hazard = n.Mine || mine == true;
        uint? rgb = color?.Color;
        if (rgb == null && hazard) rgb = 0x898989;
        float strength = 1;
        if (color?.Curve is { } curve)
        {
            var elapsed = Elapsed(color);
            var (r, g, b) = curve.EvaluateColor(elapsed);
            static uint Byte(float x) => (uint)Math.Clamp(MathF.Round(255 * x), 0, 255);
            rgb = (Byte(r) << 16) | (Byte(g) << 8) | Byte(b);
            if (curve.fromUntinted) strength = Math.Clamp(curve.Progress(elapsed), 0, 1);
        }
        return new(size == null ? 1 : size.Value(Elapsed(size)),
            size == null ? 1 : size.Curve?.EvaluateY(Elapsed(size)) ?? size.Y,
            angle == null ? 0 : angle.Value(Elapsed(angle)),
            alpha == null ? 1 : Math.Clamp(alpha.Value(Elapsed(alpha)), 0, 1), rgb, rgb == null ? 0 : strength);
    }

    private Change? LineSource(SimaiNote note, bool broken, double now)
    {
        double hit = (double)note.TimeSeconds;
        var type = AlphaArguments.Target(note);
        return Lookup(note.Stream, "ALPHAV", "tapline", now) ?? Lookup(note.Stream, "ALPHA", "tapline", hit)
            ?? Typed(note, "ALPHAV", type, broken, now) ?? Typed(note, "ALPHA", type, broken, hit)
            ?? Lookup(note.Stream, "ALPHAV", "", now) ?? Lookup(note.Stream, "ALPHA", "", hit);
    }

    public float TapLineOpacity(SimaiNote note, bool broken, double now, double appearance, bool? mine = null)
    {
        var change = LineSource(note, broken, now);
        return change == null ? 1 : Math.Clamp(change.Value(now - (change.Live ? change.Time : appearance)), 0, 1);
    }

    // SvController.BuildEffectiveCurve. Bake nonlinear sections once, including zero crossings.
    private ScrollPoint[] BuildCurve(int stream, string target, bool typedOnly = false)
    {
        var entries = _states[(stream, "SV", target)];
        var times = new SortedSet<double> { 0 };
        var global = typedOnly ? null : _states.GetValueOrDefault((stream, "SV", ""));
        foreach (var e in target.Length > 0 && global != null ? entries.Concat(global) : entries)
        {
            if (e.Time > 0) times.Add(e.Time);
            if (e.Curve is not { duration: > 0 } curve) continue;
            int steps = curve.easing == "linear" ? 1 : 128;
            for (int j = 1; j <= steps; j++)
            {
                var end = e.Time + curve.duration * (double)j / steps;
                if (end > 0) times.Add(end);
            }
        }
        var sorted = times.ToArray();
        List<ScrollChange> changes = [];
        for (int i = 0; i < sorted.Length; i++)
        {
            double t = sorted[i], end = i + 1 < sorted.Length ? sorted[i + 1] : t;
            var source = Lookup(stream, "SV", target, t + 1e-7) ?? (typedOnly ? null : Lookup(stream, "SV", "", t + 1e-7));
            float At(double time) => source?.Value(time - source.Time) ?? 1;
            float multiplier = At(t), slope = end > t ? (float)((At(end) - multiplier) / (end - t)) : 0;
            changes.Add(new(t, multiplier, i, slope));
            if (slope == 0) continue;
            double zero = t - multiplier / slope;
            if (zero > t + Epsilon && zero < end - Epsilon) changes.Add(new(zero, 0, i, slope));
        }
        return BuildScrollCurve(changes);
    }

    private ScrollPoint[] Scroll(SimaiNote n, string type, bool broken)
    {
        if ((type is "slide" or "slidestar" ? n.Branches.Any(b => b.Mine) : n.Mine) && _scroll.TryGetValue((n.Stream, "mine"), out var mine)) return mine;
        if (broken && _scroll.TryGetValue((n.Stream, "break"), out var b)) return b;
        if (_each.Contains((n.Stream, BeatTime(n))) && _scroll.TryGetValue((n.Stream, "each"), out var each)) return each;
        return _scroll.GetValueOrDefault((n.Stream, type)) ?? _scroll.GetValueOrDefault((n.Stream, "")) ?? NormalScroll;
    }

    public float SlideProgress(SimaiNote n, double start, double end, double now) =>
        _slideScroll.TryGetValue(n.Stream, out var curve)
            ? GetScrollProgress(curve, start, end - start, now)
            : (float)Math.Clamp((now - start) / Math.Max(1e-9, end - start), 0, 1);
}
