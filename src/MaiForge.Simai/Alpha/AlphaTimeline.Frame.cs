// SPDX-License-Identifier: GPL-3.0-only
// Based on MajdataViewAlpha v0.6.2, SimaiProcess.TryParseSubtitleChange,
// DisplayTimelineController.DrawSubtitle, ScreenEffectController.EffectTrack.
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

public readonly record struct AlphaCaption(string Text, float X, float Y, int Size, uint Color, bool Center, string Font);
public readonly record struct AlphaFrame(float Rotation, float X, float Y, float Scale, uint LineColor = 0xFFFFFF,
    float? Flip = null, float? FullFlip = null, float PvRotation = 0, float PvX = 0, float PvY = 0,
    AlphaDisplay Display = default);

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
        RecordState(e,e.Name,"",text.Equals("NULL",StringComparison.OrdinalIgnoreCase),duration);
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
        string requested = Value("font");
        bool supported = AlphaCommandGrammar.TryNormalizeSubtitleFont(requested, out var font);
        if (!_captions.TryGetValue(index, out var list)) _captions.Add(index, list = []);
        list.Add(new((double)e.Seconds, duration, fade, typing ? StringInfo.ParseCombiningCharacters(text) : null,
            new(text, Number(Value("x")), Number(Value("y")), size, color, centered, font)));
        if (text.Length > 0 && duration > 0) RecordTimed(e,duration,Math.Min(duration,fade),0);
        VisualEnd = Math.Max(VisualEnd, (double)e.Seconds + Math.Max(duration, 0));
        return requested.Length == 0 || supported;
    }

    public bool HasCaptions => _captions.Count > 0;
    public IEnumerable<AlphaCaption> Captions(double seconds)
    {
        double now = seconds;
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
            float p = c.Fade > 0 ? (float)Math.Clamp((now - c.Time) / c.Fade, 0, 1) : 1;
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

}
