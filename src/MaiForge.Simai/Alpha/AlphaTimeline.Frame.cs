// SPDX-License-Identifier: GPL-3.0-only
// Based on MajdataViewAlpha v0.6.2, SimaiProcess.TryParseSubtitleChange,
// DisplayTimelineController.DrawSubtitle, ScreenEffectController.EffectTrack.
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

public readonly record struct AlphaCaption(string Text, float X, float Y, int Size, uint Color, bool Center, string Font);
public readonly record struct AlphaFrame(float Rotation, float X, float Y, float Scale, uint LineColor = 0xFFFFFF);

public sealed partial class AlphaTimeline
{
    private sealed record Tint(float Time, float Duration, uint From, uint Target);
    private readonly List<Tint> _tints = [];

    private void AddTint(AlphaEvent e)
    {
        var args = AlphaArguments.Split(e.Value);
        var text = args[0].TrimStart('#');
        // DisplayTimelineController applies judgement-line opacity separately from RGB.
        if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint target)) target = 0xFFFFFF;
        if (text.Length == 8) target >>= 8;
        float at = (float)e.Seconds;
        float duration = args.Length > 1 ? (float)AlphaArguments.Seconds(args[1], e.Bpm) : 0;
        _tints.Add(new(at, duration, LineAt(at), target));
    }

    private uint LineAt(float now)
    {
        int lo = 0, hi = _tints.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_tints[mid].Time <= now) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return 0xFFFFFF;
        var e = _tints[lo - 1];
        if (e.Duration <= 0 || now >= e.Time + e.Duration) return e.Target;
        float progress = (now - e.Time) / e.Duration;
        uint Channel(int shift) => (uint)MathF.Round(((e.From >> shift) & 255) * (1 - progress) +
            ((e.Target >> shift) & 255) * progress) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    private sealed record Caption(double Time, double Duration, float Fade, int[]? Elements, AlphaCaption Value);
    private readonly SortedDictionary<int, List<Caption>> _captions = [];
    private readonly Dictionary<string, List<Effect>> _effects = [];
    private sealed record Effect(float Time, float Duration, float X, float Y, float FromX, float FromY,
        bool State, float Attack, float Hold, float Release);

    private bool AddCaption(AlphaEvent e)
    {
        var args = AlphaArguments.Split(e.Value);
        string text = args[0][1..^1].Replace("\\\"", "\"");
        string[] fields = ["", "duration", "x", "y", "size", "font", "index", "style", "transition", "color", "origin"];
        bool named = args.Skip(1).Any(s => s.Contains('='));
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "") continue;
            int sep = args[i].IndexOf('=');
            if (sep > 0) values[args[i][..sep].Trim()] = args[i][(sep + 1)..].Trim();
            else if (named || i < fields.Length) values[named ? "duration" : fields[i]] = args[i];
        }
        string Value(string key) => values.GetValueOrDefault(key, "");
        var duration = AlphaArguments.Seconds(Value("duration"), e.Bpm, -1);
        var fade = (float)AlphaArguments.Seconds(Value("transition"), e.Bpm);
        int.TryParse(Value("index"), out int index);
        int size = values.ContainsKey("size") ? (int)MathF.Round(Math.Clamp(Number(Value("size")), 8, 200)) : 32;
        bool centered = Value("origin").Equals("Center", StringComparison.OrdinalIgnoreCase);
        bool typing = Value("style").Equals("Typewriter", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(Value("color").TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
            color = 0xFFFFFF;
        AlphaCommandGrammar.TryNormalizeSubtitleFont(Value("font"), out var font);
        if (!_captions.TryGetValue(index, out var list)) _captions.Add(index, list = []);
        list.Add(new((double)e.Seconds, duration, fade, typing ? StringInfo.ParseCombiningCharacters(text) : null,
            new(text, Number(Value("x")), Number(Value("y")), size, color, centered, font)));
        return font is "" or "Default";
    }

    public bool HasCaptions => _captions.Count > 0;
    public IEnumerable<AlphaCaption> Captions(double seconds)
    {
        float now = (float)seconds;
        foreach (var list in _captions.Values)
        {
            // A replacement permanently supersedes the previous caption, even after expiry.
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid].Time <= now) lo = mid + 1; else hi = mid;
            }
            if (lo == 0) continue;
            var c = list[lo - 1];
            if (c.Value.Text == "" || c.Duration >= 0 && now > c.Time + c.Duration) continue;
            float p = c.Fade > 0 ? Math.Clamp((now - (float)c.Time) / c.Fade, 0, 1) : 1;
            if (p <= 0) continue;
            var text = c.Value.Text;
            if (c.Elements is { } elements && p < 1)
            {
                int count = (int)MathF.Ceiling(p * elements.Length);
                if (count < elements.Length) text = text[..elements[count]];
            }
            uint alpha = c.Elements == null ? (uint)Math.Round(p * 255) : 255;
            if (alpha > 0) yield return c.Value with { Text = text, Color = c.Value.Color | (alpha << 24) };
        }
    }

    private bool AddEffect(AlphaEvent e)
    {
        string[] args = AlphaArguments.Split(e.Value);
        bool move = e.Name == "MOVE";
        bool pv = false;
        if (e.Name != "ZOOM" && args.Length > 1 && bool.TryParse(args[^1], out pv)) args = args[..^1];
        if (!_effects.TryGetValue(e.Name, out var items)) _effects[e.Name] = items = [];
        float at = (float)e.Seconds;
        float Read(int i) => i < args.Length ? Number(args[i]) : 0;
        float Seconds(int i) => i < args.Length ? (float)AlphaArguments.Seconds(args[i], e.Bpm) : 0;
        if (bool.TryParse(args[0], out bool on))
        {
            var start = items.LastOrDefault(x => x.State);
            var from = start == null ? default : Current(start, at);
            items.Add(new(at, Seconds(on ? move ? 3 : 2 : 1), on ? Read(1) : 0, on && move ? Read(2) : 0,
                from.X, from.Y, true, 0, 0, 0));
        }
        else if (args[0].Equals("Instant", StringComparison.OrdinalIgnoreCase))
        {
            var hold = Seconds(move ? 3 : 2);
            items.Add(new(at, hold, Read(1), move ? Read(2) : 0, 0, 0, false, 0, hold, 0));
        }
        else if (args.Length == 2)
            items.Add(new(at, Seconds(0), Read(1), 0, 0, 0, false, -1, 0, 0));
        else
            items.Add(new(at, Seconds(0) + Seconds(1) + Seconds(2), Read(3), move ? Read(4) : 0, 0, 0, false,
                Seconds(0), Seconds(1), Seconds(2)));
        return !pv;
    }

    private static (float X, float Y) Current(Effect e, float time)
    {
        float progress = e.Duration <= 0 ? 1 : Math.Clamp((time - e.Time) / e.Duration, 0, 1);
        return (e.FromX + (e.X - e.FromX) * progress, e.FromY + (e.Y - e.FromY) * progress);
    }

    public AlphaFrame Frame(double seconds)
    {
        float now = (float)seconds;
        (float X, float Y) Sample(string key)
        {
            if (!_effects.TryGetValue(key, out var items)) return default;
            (float X, float Y) value = default;
            Effect? state = null;
            float max = 0;
            foreach (var e in items)
            {
                if (e.Time > now) break;
                if (e.State) { state = e; continue; }
                float f = EffectEnvelope.Evaluate(now - e.Time, e.Duration, e.Attack, e.Hold, e.Release, true);
                float amount = key == "MOVE" ? f : Math.Abs(e.X * f);
                if (amount <= max) continue;
                max = amount;
                value = (e.X * f, e.Y * f);
            }
            if (state == null) return value;
            var current = Current(state, now);
            return key == "MOVE" || Math.Abs(current.X) > max ? current : value;
        }
        var move = Sample("MOVE");
        return new(Sample("ROTATE").X, move.X, move.Y, Math.Clamp(1 + Sample("ZOOM").X, .1f, 8), LineAt(now));
    }
}
