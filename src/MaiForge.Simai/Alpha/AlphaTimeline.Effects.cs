// SPDX-License-Identifier: GPL-3.0-only
// Adapted from MajdataViewAlpha v0.6.2 SimaiProcess, ScreenEffectController and
// DisplayTimelineController. Immutable interval indices replace playback-only cursors.
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

public readonly record struct AlphaDisplay(int? Line, float LineOpacity, float Expansion,
    float? Inner, float? Outer, int ComboMode, float ComboAlpha, float JudgeText, float JudgeInfo, float ComboInfo,
    float ZoneWeight, float DefaultZoneWeight)
{
    // Style 2 includes the touch overlay. A fade to Off retains the previous style.
    public float Zones(bool enabled) => Line == 2 || (Line == null && enabled)
        ? Math.Min(LineOpacity, ZoneWeight + (enabled ? DefaultZoneWeight : 0)) : 0;
}
public readonly record struct AlphaFilter(float Value, float A = 0, float B = 0, uint Color = 0, bool Flag = false, float Since = 0);

public sealed partial class AlphaTimeline
{
    private sealed record Effect(float Time, float Duration, AlphaFilter To, AlphaFilter From = default,
        float Attack = 0, float Hold = 0, float Release = 0, float LastEnd = 0)
    {
        public AlphaFilter At(float time)
        {
            float p = Duration <= 0 ? 1 : Math.Clamp((time - Time) / Duration, 0, 1);
            return To with { Value = float.Lerp(From.Value, To.Value, p),
                A = float.Lerp(From.A, To.A, p), B = float.Lerp(From.B, To.B, p) };
        }
    }

    private sealed class EffectTrack(bool triangular)
    {
        private readonly List<Effect> _state = [], _instant = [];

        public void Add(Effect effect, bool state, AlphaFilter initial)
        {
            if (state)
            {
                var from = _state.Count == 0 ? initial : _state[^1].At(effect.Time);
                _state.Add(effect with { From = from });
            }
            else _instant.Add(effect with { LastEnd = Math.Max(effect.Time + effect.Duration,
                _instant.Count == 0 ? float.NegativeInfinity : _instant[^1].LastEnd) });
        }

        private static int Find(List<Effect> list, float time)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (list[mid].Time <= time) lo = mid + 1;
                else hi = mid;
            }
            return lo - 1;
        }

        public AlphaFilter Get(float time, bool move, AlphaFilter initial)
        {
            int index = Find(_state, time);
            var current = index >= 0 ? _state[index].At(time) : initial;
            if (move && index >= 0) return current;
            AlphaFilter peak = default;
            for (int i = Find(_instant, time); i >= 0 && _instant[i].LastEnd >= time; --i)
            {
                var e = _instant[i];
                float f = EffectEnvelope.Evaluate(time - e.Time, e.Duration, e.Attack, e.Hold, e.Release, triangular);
                float v = e.To.Value * f;
                if (f > 0 && Math.Abs(v) >= Math.Abs(peak.Value))
                    peak = e.To with { Value = v, A = move ? e.To.A * f : e.To.A, B = move ? e.To.B * f : e.To.B };
            }
            return Math.Abs(current.Value) > Math.Abs(peak.Value) || _instant.Count == 0 ? current : peak;
        }
    }

    private readonly Dictionary<string, EffectTrack> _effects = [];
    public double VisualEnd { get; private set; }
    public bool HasFilters { get; private set; }
    public bool HasHistory => _effects.ContainsKey("TRAIL");
    public bool TransformsBackground => HasFilters || _effects.ContainsKey("PVMOVE") || _effects.ContainsKey("PVROTATE");

    private static bool Triangular(string key) => key is not ("GAUSSIAN" or "NEON" or "TRAIL" or "BRIGHTNESS" or
        "SATURATION" or "CONTRAST" or "RAINBOW" or "GLITCH" or "TVNOISE" or "FLIP");
    private void Insert(string key, Effect effect, bool state, AlphaFilter initial = default)
    {
        if (!_effects.TryGetValue(key, out var track))
            _effects[key] = track = new(Triangular(key));
        track.Add(effect, state, initial);
        // Long transitions frequently stand in for a permanent setting.
        // Only discrete content (e.g. a caption) can extend the song.
    }

    private void AddEffect(AlphaEvent e, string key)
    {
        string[] args = AlphaArguments.Split(e.Value);
        bool flag = key is "FLIP" or "VIGNETTE";
        if (key is "MOVE" or "ROTATE" or "FLIP" or "VIGNETTE" && args.Length > 1 &&
            bool.TryParse(args[^1], out bool set))
        {
            flag = set;
            args = args[..^1];
        }
        float N(int i) => i < args.Length ? Number(args[i]) : 0;
        float T(int i) => i < args.Length ? (float)AlphaArguments.Seconds(args[i], e.Bpm) : 0;
        uint Color(int i) => i < args.Length && uint.TryParse(args[i].TrimStart('#'), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out uint rgb) ? rgb : 0xFFFFFF;
        bool state = bool.TryParse(args[0], out bool on);
        bool instant = args[0].Equals("Instant", StringComparison.OrdinalIgnoreCase);
        bool modern = instant || state;
        int start = modern || args.Length == 2 ? 1 : 3;
        float x = N(start);
        if (modern && key == "ZOOM") x -= 1;
        if (e.Name == "FADE") x = -Math.Abs(x);
        var target = key switch
        {
            "MOVE" => new AlphaFilter(1, x, N(start + 1)),
            "FLIP" => new AlphaFilter(1, x, Flag: flag),
            "TINT" => modern ? new AlphaFilter(N(2), Color: Color(1)) : new AlphaFilter(x, Color: Color(start + 1)),
            "SHAKE" => new AlphaFilter(x, N(start + 1), N(start + 2),
                Flag: args.Length > start + 2 + (instant ? 1 : 0) && args[start + 2] != ""),
            _ => new AlphaFilter(x, Flag: flag)
        };
        if (state && !on)
        {
            var old = Filter(key, (double)e.Seconds);
            target = old with { Value = 0 };
            if (key == "MOVE") target = default;
        }
        float attack = 0, hold = 0, release = 0, duration;
        if (state) duration = T(!on ? 1 : key switch { "MOVE" or "TINT" => 3, "SHAKE" => 4, "FLIP" => args.Length, _ => 2 });
        else if (instant) hold = duration = T(args.Length - 1);
        else if (args.Length == 2) { attack = -1; duration = T(0); }
        else duration = (attack = T(0)) + (hold = T(1)) + (release = T(2));
        var item = new Effect((float)e.Seconds, duration, target with { Since = (float)e.Seconds }, default, attack, hold, release);
        if (state) RecordState(e, key, "", !on, duration);
        else
        {
            double edge = duration * (Triangular(key) ? .5 : .1);
            RecordTimed(e, duration, attack < 0 ? edge : attack, attack < 0 ? edge : release);
        }
        Insert(key, item, state);
        if (key is "MOVE" or "ROTATE" && (flag || _effects.ContainsKey("PV" + key))) Insert("PV" + key, item with { To = flag ? target : default }, state);
        if (key == "KALEIDOSCOPE") Insert("KALEIDOAMOUNT", item with { To = new(state && !on ? 0 : 1) }, state);
        HasFilters |= key is not ("MOVE" or "ROTATE" or "ZOOM" or "FLIP");
    }

    private void AddDisplay(AlphaEvent e)
    {
        string[] args = AlphaArguments.Split(e.Value);
        bool reset = args[0].Equals("Default", StringComparison.OrdinalIgnoreCase);
        float duration = args.Length > 1 ? (float)AlphaArguments.Seconds(args[1], e.Bpm) : 0;
        float initial = 0;
        AlphaFilter target;
        if (e.Name == "JUDGELINEEXPAND")
        {
            bool legacy = !bool.TryParse(args[0], out bool enabled);
            if (legacy) duration = (float)AlphaArguments.Seconds(args[0], e.Bpm);
            if (!legacy && !enabled) duration = 0;
            target = new(legacy || enabled ? 1 : 0, Flag: args[^1].ToUpperInvariant() is "CCW" or "-1");
        }
        else if (e.Name == "JUDGELINE")
        {
            JudgeLineStyles.TryParse(args[0], out int style);
            initial = 1;
            var old = Filter(e.Name, (double)e.Seconds, new(1));
            target = !reset && style == 0 ? old with { Value = 0 }
                : new(1, Color: reset ? 0 : (uint)JudgeLineStyles.Supported(style), Flag: !reset);
            AlphaFilter overlay = reset ? new(0, 1) : new(style == 2 ? 1 : 0);
            Insert("JudgeStyleOverlayOpacity", new((float)e.Seconds, duration, overlay), true, new(0, 1));
        }
        else if (e.Name == "COMBODISPLAY")
        {
            AlphaCommandGrammar.TryParseComboMode(args[0], out int mode);
            target = reset || mode == 0 ? Filter(e.Name, (double)e.Seconds) with { Value = 0 }
                : new(1, Color: (uint)mode);
        }
        else if (e.Name is "INNERBRIGHTNESS" or "OUTERBRIGHTNESS")
        {
            // MajdataAlpha stores black cover opacity. MaiForge interpolates visible light
            // plus the remaining contribution (A) from the user's brightness setting.
            target = reset ? new(0, 1) : new(1 - Math.Clamp(Number(args[0]), 0, 1));
            RecordState(e, e.Name, "", reset, duration);
            Insert(e.Name, new((float)e.Seconds, duration, target), true, new(0, 1));
            return;
        }
        else target = new(bool.TryParse(args[0], out bool visible) && visible ? 1 : 0);
        RecordState(e,e.Name,"",reset || e.Name == "JUDGELINEEXPAND" && !target.Value.Equals(1f),duration);
        Insert(e.Name, new((float)e.Seconds, duration, target), true, new(initial));
    }

    public AlphaFilter Filter(string key, double seconds, AlphaFilter initial = default) =>
        _effects.TryGetValue(key, out var track) ? track.Get((float)seconds, key is "MOVE" or "PVMOVE", initial) : initial;

    public AlphaFrame Frame(double seconds, float brightness = 1)
    {
        var move = Filter("MOVE", seconds);
        var pv = Filter("PVMOVE", seconds);
        var flip = Filter("FLIP", seconds);
        var line = Filter("JUDGELINE", seconds, new(1));
        var zones = Filter("JudgeStyleOverlayOpacity", seconds, new(0, 1));
        var expand = Filter("JUDGELINEEXPAND", seconds);
        var combo = Filter("COMBODISPLAY", seconds);
        float? Light(string name)
        {
            var value = Filter(name, seconds, new(0, 1));
            return value.A == 1 ? null : value.Value + value.A * brightness;
        }
        var display = new AlphaDisplay(line.Flag ? (int)line.Color : null, line.Value, expand.Value * (expand.Flag ? -1 : 1),
            Light("INNERBRIGHTNESS"), Light("OUTERBRIGHTNESS"), (int)combo.Color, combo.Value,
            Filter("SHOWJUDGETEXT", seconds).Value, Filter("SHOWJUDGEINFO", seconds).Value, Filter("SHOWCOMBOINFO", seconds).Value,
            zones.Value, zones.A);
        return new(Filter("ROTATE", seconds).Value, move.A, move.B,
            Math.Clamp(1 + Filter("ZOOM", seconds).Value, .1f, 8), LineAt((float)seconds),
            flip.Value > 0 && flip.Flag ? flip.A : null, flip.Value > 0 && !flip.Flag ? flip.A : null,
            Filter("PVROTATE", seconds).Value, pv.A, pv.B, display);
    }
}
