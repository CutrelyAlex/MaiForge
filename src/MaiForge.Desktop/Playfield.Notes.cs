// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);
    // Local texture centres for the eleven strips of a 1w5. The original strips are slightly off-axis.
    private static readonly SKPoint[] FanCenters = [
        new(157.8f,-389.4f), new(138.9f,-339.2f), new(115.61913f,-281.1f), new(91.1f,-220.4f),
        new(64.1f,-159.7f), new(32.9f,-84.1f), new(1.7f,-11.3f), new(-28,61), new(-57.7f,132.1f),
        new(-86.4f,205f), new(-122.5f,286.8f)];
    private static readonly SKColorFilter[] ExColors = new uint[] { 0xFFF2B0DB, 0xFFFFFF59, 0xFFFFB03B, 0xFF38B5EB }
        .Select(c => SKColorFilter.CreateBlendMode(new SKColor(c), SKBlendMode.Modulate)).ToArray();
    internal static SKColorFilter ExTint(VisualNote v) => ExTint(v.Flags, v.Each, v.Routes.Count > 0);
    internal static SKColorFilter ExTint(NoteFlags flags, bool each = false, bool slide = false) =>
        ExColors[flags.HasFlag(NoteFlags.Break) ? 2 : each ? 1 : slide || flags.HasFlag(NoteFlags.Star) ? 3 : 0];
    internal static void LockIcon(Ink d, Artwork art, float width, float height, bool ex)
    {
        d.C.Clear(SKColors.Transparent);
        var center = new SKPoint(width / 2, height / 2);
        float scale = Math.Min(width, height) / 122;
        if (!Sprite(d, art, ex ? "tap" : "tap_break", center, scale))
            d.Ring(center, 41 * scale, ex ? 0xFF437Fu : Coral, 15 * scale);
        if (ex && !Sprite(d, art, "tap_ex", center, scale, tint: ExColors[0]))
            d.Ring(center, 54 * scale, 0xFFE3A1, 6 * scale);
    }

    internal static string Variant(VisualNote v) =>
        v.Flags.HasFlag(NoteFlags.Break) ? "_break" : v.Each ? "_each" : "";
    internal static string PathVariant(VisualNote v, SlideRoute route) =>
        route.IsBreak ? "_break" : v.SlideEach ? "_each" : "";

    internal static bool Sprite(Ink d, Artwork art, string name, SKPoint p, float scale = 1, float rotation = 0,
        float opacity = 1, bool mirror = false, SKColorFilter? tint = null, string? skin = null)
    {
        if (!art.Skin.TryGetValue(name, out var bmp)) return false;
        if (opacity <= 0 || scale <= 0) return true;
        bool custom = false;
        if (!string.IsNullOrEmpty(skin) && art.AlphaImages.TryGetValue(skin, out var picture))
        {
            scale *= (float)bmp.Width / picture.Width;
            bmp = picture;
            custom = true;
        }
        var c = d.C;
        c.Save();
        c.Translate(p);
        c.RotateDegrees(rotation);
        c.Scale(mirror ? -scale : scale, scale);
        if (name[0] == 'b' && art.BeatMasks.TryGetValue(name, out var mask)) c.ClipPath(mask);
        var paint = d.Color(0xffffff);
        paint.Color = paint.Color.WithAlpha((byte)Math.Clamp(255 * d.NoteOpacity * opacity, 0, 255));
        paint.ColorFilter = d.NoteTint ?? tint;
        var pivot = custom ? new SKPoint(.5f,.5f) : name.StartsWith("star_double") ? new SKPoint(.5f, .487374f) :
            name.StartsWith("star") ? new SKPoint(.486226f, .501148f) : new SKPoint(.5f, .5f);
        c.DrawImage(bmp, -bmp.Width * pivot.X, -bmp.Height * pivot.Y, Linear, paint);
        paint.ColorFilter = null;
        c.Restore();
        return true;
    }

    internal static void Hold(Ink d, Artwork art, VisualNote v, SKPoint a, SKPoint b, float width, float grow = 1, bool tail = false) =>
        DrawHold(d, art, v.Flags, v.Each, Angle(Notation.Key(v.Note)), a, b, width, grow, tail, 1);

    internal static void DrawHold(Ink d, Artwork art, NoteFlags flags, bool each, float angle, SKPoint a, SKPoint b,
        float width, float grow, bool tail, float opacity, string? skin = null)
    {
        string variant = flags.HasFlag(NoteFlags.Break) ? "_break" : each ? "_each" : "";
        if (grow <= 0) return;
        float length = (b - a).Length;
        var c = d.C;
        c.Save();
        c.Translate(a);
        c.RotateDegrees(length == 0 && width == 122 ? angle + 90 :
            (float)(Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI - 90));
        float w = width * grow, cap = w * .57f;
        if (art.Skin.TryGetValue("hold" + variant, out var main))
        {
            Stamp(!string.IsNullOrEmpty(skin) ? art.AlphaImages.GetValueOrDefault(skin) ?? main : main);
            if (flags.HasFlag(NoteFlags.Ex) && art.Skin.TryGetValue("hold_ex", out var edge)) Stamp(edge, ExTint(flags, each));
            if (tail) Sprite(d, art, "hold" + variant + "_end", new(0, length), w / 122);
        }
        else
        {
            using var shape = new SKPath();
            float x = w * .38f;
            shape.AddPoly([new(0,-cap),new(x,-cap/2),new(x,length+cap/2),new(0,length+cap),
                new(-x,length+cap/2),new(-x,-cap/2)], true);
            c.DrawPath(shape, d.Color(0x252732));
            c.DrawPath(shape, d.Color(variant == "_break" ? Coral : each ? 0xFFCE42u : 0xFF437Fu, w * .14f));
        }
        c.Restore();
        void Stamp(SKImage bitmap, SKColorFilter? tint = null)
        {
            var paint = d.Color(0xFFFFFF);
            paint.Color = paint.Color.WithAlpha((byte)(255 * d.NoteOpacity * opacity));
            paint.ColorFilter = d.NoteTint ?? tint;
            // Unity's sliced Hold has a 61 px head and 56 px tail, centred 73 px above its origin.
            float unit = w / 122;
            c.Save();
            c.Scale(1, -1);
            void Slice(int from, int to, float top, float bottom) => c.DrawImage(bitmap,
                new SKRect(0, from * bitmap.Height / 200f, bitmap.Width, to * bitmap.Height / 200f),
                new SKRect(-w / 2, top, w / 2, bottom), Linear, paint);
            Slice(0, 56, -length - 67 * unit, -length - 11 * unit);
            Slice(56, 139, -length - 11 * unit, 12 * unit);
            Slice(139, 200, 12 * unit, 73 * unit);
            c.Restore();
            paint.ColorFilter = null;
        }
    }

    private static void Touch(Ink d, Artwork art, VisualNote v, SKPoint at, double lead, double duration, double remaining, bool reverse)
    {
        float alpha = (float)Math.Clamp((1 - lead / duration) * 5, 0, 1);
        float gap = (float)Math.Clamp(42 - 100 * Math.Exp(-4 * lead / duration - .85), 0, 40);
        bool hold = v.Note.Kind == SimaiNoteKind.TouchHold;
        TouchIcon(d, art, at, hold, v.Each, 1, alpha, gap, v.Note.Decoration?.Skin);
        if (hold && lead <= 0 && v.Note.HoldLength is { Seconds: > 0 } time)
            TouchHoldRing(d, art, at, 1 - remaining / (double)time.Seconds, reverse);
    }

    private static void TouchHoldRing(Ink d, Artwork art, SKPoint at, double progress, bool reverse)
    {
        // Skia sweeps clockwise in screen coordinates. The optional legacy animation drains the same arc.
        float fraction = (float)Math.Clamp(reverse ? 1 - progress : progress, 0, 1);
        if (fraction <= 0) return;
        d.C.Save();
        if (fraction < 1)
        {
            using var clip = new SKPath();
            clip.MoveTo(at);
            clip.ArcTo(SKRect.Create(at.X - 155, at.Y - 155, 310, 310), -90, 360 * fraction, false);
            clip.Close();
            d.C.ClipPath(clip, SKClipOperation.Intersect, true);
        }
        if (!Sprite(d, art, "touchhold_border", at)) d.Ring(at, 84, Mint, 8);
        d.C.Restore();
    }

    internal static void TouchIcon(Ink d, Artwork art, SKPoint at, bool hold, bool each, float scale, float alpha = 1, float gap = 0, string? skin = null)
    {
        string suffix = each ? "_each" : "";
        for (int i = 0; i < 4; i++)
        {
            float angle = 90 * i + (hold ? 45 : 0);
            var p = at + Polar(angle - 90, gap + 22.434f * scale);
            if (!Sprite(d, art, hold ? "touchhold_" + i : "touch" + suffix, p, scale, angle + 180, alpha, skin:skin))
            {
                var tip = at + Polar(angle - 90, gap + 18 * scale);
                d.Line(at + Polar(angle - 120, gap + 54 * scale), tip, Ice, 9 * scale);
                d.Line(at + Polar(angle - 60, gap + 54 * scale), tip, Ice, 9 * scale);
            }
        }
        if (!Sprite(d, art, "touch_point" + (hold ? "" : suffix), at, scale, opacity: alpha)) d.Ring(at, 9 * scale, Ice);
    }

    private static (int First, int Count, double Stride) ArrowRun(int start, int end, bool joinedStart, bool joinedEnd)
    {
        // Samples are 5 field units apart. Leave room for the 51-unit arrow and
        // the board dot on both sides of a join, regardless of timing syntax.
        const int margin = 11, stride = 9;
        if (end - start < 2) return default;
        if (!joinedStart && !joinedEnd)
        {
            // Preserve the original spacing and end cutoff for a standalone slide.
            return end < 8 ? default : (5, 1 + (end - 8) / stride, stride);
        }

        // Fit whole arrows between the margins without leaving a larger gap at one end.
        int first = start + (joinedStart ? margin : 5);
        int last = end - margin;
        int span = last - first;
        if (span < stride - 1) return ((start + end) / 2, 1, 0);
        int steps = (int)Math.Round(span / (double)stride);
        return (first, steps + 1, span / (double)steps);
    }

    private static void Slide(Ink d, Artwork art, VisualNote v, SlideRoute route, double seconds, Display options, float cleared, AlphaTimeline? alpha)
    {
        var pts = route.Points;
        bool wifi = route.Fan != 2;
        double hit = (double)v.Note.TimeSeconds;
        float progress = alpha?.SlideProgress(v.Note, route.Start, route.End, seconds)
            ?? (float)Math.Clamp((seconds - route.Start) / Math.Max(1e-9, route.End - route.Start), 0, 1);
        int head = (int)(progress * (pts.Length - 1));
        float arrows = Math.Max(progress, cleared);
        string suffix = PathVariant(v, route);
        uint color = suffix == "_break" ? Coral : v.SlideEach ? 0xffd540u : 0x1DE3EFu;
        // A delayed path enters at the current progress. Only early paths have a pre-hit fade.
        float opacity = 1;
        double appearance = hit - options.StarSeconds;
        if (alpha != null)
        {
            double lead = wifi && options.StarLead == 0 ? 3 / options.Velocity : options.StarSeconds;
            (appearance, opacity) = alpha.SlideFade(v.Note, seconds, lead);
            if (opacity <= 0) return;
        }
        else if (seconds < hit)
        {
            float fade = (float)Math.Clamp((seconds - hit + options.StarSeconds) / Math.Min(.2, options.StarSeconds), 0, 1);
            opacity = (wifi ? 1 : .55f) * fade * fade * (3 - 2 * fade);
        }
        var pathStyle = alpha?.Style(v.Note, "slide", route.IsBreak, seconds, appearance, route.Mine) ?? AlphaStyle.Normal;
        if (pathStyle.Opacity > 0 && wifi && route.Fan == 0)
        {
            // One expanding fan. The two side heads only provide motion, never additional arrow tracks.
            for (int i = (int)(arrows * 11); i < FanCenters.Length; i++)
            {
                var p = FanCenters[i];
                var at = Polar(45 * (route.StartKey - 1), p.X) + Polar(45 * (route.StartKey - 1) + 90, p.Y);
                using var layer = new AlphaLayer(d, at, pathStyle, 520, true);
                if (!Sprite(d, art, $"wifi{suffix}_{i}", at, 1, 45 * (route.StartKey - 1), opacity, true))
                {
                    var tip = at + Polar(Angle(route.StartKey) + 180, 10 + i * 12);
                    foreach (var side in new[] { -1, 1 })
                        d.Line(tip, tip + Polar(Angle(route.StartKey) + side * 67.5, 45 + i * 25), color, 18);
                }
            }
        }
        if (!wifi && pathStyle.Opacity > 0)
        {
            int clearBefore = (int)(arrows * (pts.Length - 1));
            string sprite = "slide" + suffix;
            // At a crossing the first arrow of a standard slide is on top.
            for (int part = route.Parts.Count - 1; part >= 0; part--)
            {
                var step = route.Parts[part];
                if (step.Fraction <= arrows) break;
                double from = part == 0 ? 0 : route.Parts[part - 1].Fraction;
                if (step.Layout is { } layout)
                {
                    if (step.Fraction <= from) continue;
                    int first = (int)(Math.Max(0, arrows - from) / (step.Fraction - from) * (layout.Arrows.Length + 1));
                    for (int i = layout.Arrows.Length - 1; i >= first; i--)
                    {
                        var bar = layout.Arrows[i];
                        DrawArrow(bar.At, bar.Direction);
                    }
                    continue;
                }
                // Custom Alpha paths have no authored bars. Fit each step independently.
                bool last = part == route.Parts.Count - 1;
                int start = (int)Math.Round(from * (pts.Length - 1));
                int end = last ? pts.Length - 1 : (int)Math.Round(step.Fraction * (pts.Length - 1));
                var run = ArrowRun(start, end, part != 0 || !route.First, !last || route.Continues);
                for (int i = 0; i < run.Count; i++)
                {
                    int j = run.First + (int)Math.Round(i * run.Stride);
                    if (j < clearBefore) continue;
                    var delta = pts[j + 1] - pts[j - 1];
                    DrawArrow(pts[j], (float)(Math.Atan2(delta.Y, delta.X) * 180 / Math.PI));
                }
            }
            void DrawArrow(SKPoint point, float degrees)
            {
                using var layer = new AlphaLayer(d, point, pathStyle, single:true);
                if (Sprite(d, art, sprite, point, 1, degrees + 180, opacity)) return;
                var tip = point + Polar(degrees, 12);
                d.Line(point + Polar(degrees - 112, 34), tip, color, 16);
                d.Line(point + Polar(degrees + 112, 34), tip, color, 16);
            }
        }
        if (seconds < hit || !route.First && seconds < route.Start) return;
        float appear = route.First && route.Start > hit ? (float)Math.Clamp((seconds - hit) / (route.Start - hit), 0, 1) : 1;
        if (appear <= 0) return;
        var (pos, rotation) = GuidePose();
        (SKPoint, float) GuidePose()
        {
            if (wifi) return (Lerp(pts[0], pts[^1], progress), 22.5f * (9 + route.Fan + 2 * (route.StartKey - 1)));
            double from = 0;
            for (int i = 0; i < route.Parts.Count; i++)
            {
                var step = route.Parts[i];
                if (progress <= step.Fraction)
                {
                    if (step.Layout is { } layout && step.Fraction > from)
                        return layout.Guide((progress - from) / (step.Fraction - from));
                    break;
                }
                from = step.Fraction;
            }
            var next = pts[Math.Min(head + 1, pts.Length - 1)];
            var dir = next - pts[Math.Max(0, head - 1)];
            return (Lerp(pts[head], next, progress * (pts.Length - 1) - head),
                (float)(Math.Atan2(dir.Y, dir.X) * 180 / Math.PI - 90));
        }
        using var guide = new AlphaLayer(d, pos, alpha?.Style(v.Note, "slidestar", route.IsBreak,
            seconds, appearance, route.Mine) ?? AlphaStyle.Normal, single:true);
        if (!Sprite(d, art, "star" + suffix, pos, 1.5f * (1 + 2 * appear) / 3, rotation, appear, skin:route.Skin))
            Star(d, pos, 49 * appear, color);
        static SKPoint Lerp(SKPoint a, SKPoint b, float f) => new(a.X + f * (b.X - a.X), a.Y + f * (b.Y - a.Y));
    }

    private static void Notes(Ink d, Scene scene, double seconds, Display options, Artwork art, ISet<string>? selected,
        Func<SimaiNote, bool>? hidden, MuriReport? judgement)
    {
        // Allow for the float clock used by note heads.
        double slack = (1 + Math.Abs(seconds) + options.LookAhead) * 2e-7;
        var alpha = scene.Alpha;
        var list = alpha != null ? scene.Visible(seconds, options) : scene.Candidates(seconds - slack, seconds + scene.LookAhead(options) + slack);
        for (int i = list.Length - 1; i >= 0; i--)
        {
            var v = list[i];
            var n = v.Note;
            if (n.Carrier || v.Routes.Count == 0 || alpha == null && !options.ShowSlide((double)n.TimeSeconds, seconds) ||
                seconds > (double)n.EndSeconds || hidden?.Invoke(n) == true) continue;
            foreach (var route in v.Routes)
                if (seconds <= route.End) Slide(d, art, v, route, seconds, options, judgement?.Cleared(v, route, seconds) ?? 0, alpha);
        }
        foreach (var v in list)
        {
            var n = v.Note;
            if (n.Carrier || Notation.Key(n) == 0 || v.Flags.HasFlag(NoteFlags.Headless) || hidden?.Invoke(n) == true) continue;
            double until = (float)n.TimeSeconds - (float)seconds;
            if ((float)seconds > (float)(n.HoldLength != null ? n.EndSeconds : n.TimeSeconds)) continue;
            var motion = alpha?.Motion(n, seconds, (float)options.Speed, (float)options.TouchSpeed);
            if ((motion?.Scale ?? options.Growth(until)) <= .3f) continue;
            var suffix = Variant(v);
            if (suffix == "" && (v.Flags.HasFlag(NoteFlags.Star) || v.Routes.Count > 0 && !n.Token.Contains('@'))) suffix = "_star";
            float opacity = alpha?.TapLineOpacity(n, v.Flags.HasFlag(NoteFlags.Break), seconds, motion!.Value.Appearance) ?? 1;
            if (opacity > 0) Sprite(d, art, "beat_line" + suffix, default, (motion?.Radius ?? options.Radius(until)) / 480,
                (n.IsDKey ? 0 : 22.5f) + 45 * (Notation.Key(n) - 1), opacity);
        }
        for (int i = list.Length - 1; i >= 0; i--)
        {
            var v = list[i];
            var n = v.Note;
            if (n.Carrier)
            {
                if (hidden?.Invoke(n) != true) Carrier(d, art, v, alpha!, seconds, options, selected?.Contains(n.Id) == true);
                continue;
            }
            int key = Notation.Key(n);
            double lead = (float)n.TimeSeconds - (float)seconds;
            double remaining = n.HoldLength == null ? lead : (double)n.EndSeconds - seconds;
            if (remaining < 0 || v.Flags.HasFlag(NoteFlags.Headless) || hidden?.Invoke(n) == true) continue;
            var motion = alpha?.Motion(n, seconds, (float)options.Speed, (float)options.TouchSpeed);
            if (motion is { Scale: <= 0 } || motion == null && lead > (key == 0 ? options.TouchApproach : options.Approach)) continue;
            var angle = Angle(key) - (n.IsDKey ? 22.5f : 0);
            var p = key == 0 ? TouchPosition(n) : Polar(angle, motion?.Radius ?? options.Radius(lead));
            uint color = Tint(v);
            if (selected?.Contains(n.Id) == true)
                for (int k = 0; k < 4; k++)
                {
                    float x = (k % 2 == 0 ? 1 : -1), y = k < 2 ? 1 : -1;
                    var q = p + new SKPoint(67 * x, 67 * y);
                    d.Line(q, q - new SKPoint(0, 22 * y), Ice, 5);
                    d.Line(q, q - new SKPoint(22 * x, 0), Ice, 5);
                }
            var style = alpha?.Style(n, AlphaArguments.Target(n), v.Flags.HasFlag(NoteFlags.Break),
                seconds, motion!.Value.Appearance) ?? AlphaStyle.Normal;
            if (style.Opacity <= 0 || style.X == 0 || style.Y == 0) continue;
            using var layer = new AlphaLayer(d, p, style,
                n.Kind == SimaiNoteKind.Hold ? 180 + Math.Abs((motion?.Radius ?? 0) - (motion?.Tail ?? 0)) : 180,
                key > 0 && n.HoldLength == null && !v.Flags.HasFlag(NoteFlags.Ex));
            if (key == 0 && !Notation.IsSlide(n))
            {
                Touch(d, art, v, p, motion?.TouchLead ?? lead, motion?.TouchDuration ?? options.TouchApproach,
                    remaining, options.ReverseTouchHold);
                continue;
            }
            float scale = motion?.Scale ?? options.Growth(lead);
            if (n.Kind == SimaiNoteKind.Hold)
            {
                DrawHold(d, art, v.Flags, v.Each, angle, p, Polar(angle, motion?.Tail ?? options.Radius(remaining)),
                    122, scale, remaining * options.Velocity <= 3.5750003f, 1, n.Decoration?.Skin);
                continue;
            }
            bool star = (v.Routes.Count > 0 && !n.Token.Contains('@')) || v.Flags.HasFlag(NoteFlags.Star);
            string kind = star ? v.DoubleStar ? "star_double" : "star" : "tap";
            float rotate = star && n.Branches.Count > 0 ?
                (float)(180 * seconds / Math.Max(.001, (double)n.Branches.Min(b => b.Segments[^1].EndSeconds - b.Segments[0].StartSeconds))) : 0;
            if (star) rotate += angle + 90;
            if (!Sprite(d, art, kind + Variant(v), p, scale, rotate, skin:n.Decoration?.Skin))
            {
                if (star) Star(d, p, 50 * scale, color);
                else d.Ring(p, 42 * scale, color, 13 * scale);
            }
            if (v.Flags.HasFlag(NoteFlags.Ex) && !Sprite(d, art, kind + "_ex", p, scale, rotate, tint: ExTint(v)))
                d.Ring(p, 54 * scale, 0xFFE7BA, 6 * scale);
        }
    }
}
