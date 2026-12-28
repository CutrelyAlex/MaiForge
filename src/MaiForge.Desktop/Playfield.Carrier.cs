// SPDX-License-Identifier: GPL-3.0-only
// Adapted from MajdataViewAlpha TrajectoryCarrierDrop.SetPose and JsonDataLoader.InstantiateTrajectoryCarrier.
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    internal static bool CarrierPose(VisualNote v, AlphaTimeline alpha, double time, out SKPoint point,
        out SKPoint tangent, out float progress)
    {
        point = default;
        tangent = default;
        progress = 0;
        if (time < (double)v.Note.TimeSeconds || time > (double)v.Note.EndSeconds) return false;
        foreach (var route in v.Routes)
        {
            if (time > route.End || route.Fan is -1 or 1) continue;
            progress = alpha.SlideProgress(v.Note, route.Start, route.End, time);
            var pts = route.Points;
            float index = Math.Clamp(progress, 0, 1) * (pts.Length - 1);
            int i = Math.Min((int)index, pts.Length - 2);
            if (i < 0) return false;
            var delta = pts[i+1] - pts[i];
            point = pts[i] + new SKPoint(delta.X * (index-i), delta.Y * (index-i));
            var length = Math.Max(delta.Length,.0001f);
            tangent = new(delta.X / length, delta.Y / length);
            return true;
        }
        return false;
    }

    private static void Carrier(Ink d, Artwork art, VisualNote v, AlphaTimeline alpha, double now, Display options, bool selected)
    {
        var n = v.Note;
        if (!CarrierPose(v, alpha, now, out var head, out var tangent, out float progress)) return;
        double start = (double)n.TimeSeconds;
        bool broken = v.Flags.HasFlag(NoteFlags.Break);
        var style = alpha.Style(n, AlphaArguments.Target(n), broken, now, start);
        if (selected) d.Ring(head, 72, Ice, 3);
        if (style.Opacity <= 0 || style.X == 0 || style.Y == 0) return;
        float trail = n.Kind == SimaiNoteKind.Hold ? alpha.CarrierLength(n, (float)options.Speed) : 0;
        float angle = (float)(Math.Atan2(head.Y, head.X) * 180 / Math.PI);
        if (Notation.Key(n) != 0 && head.Length > .01f)
            Sprite(d, art, "beat_line" + Variant(v), default, head.Length / 480, angle + 90,
                alpha.TapLineOpacity(n, broken, now, start));
        using var layer = new AlphaLayer(d, head, style, 170 + trail, n.Kind == SimaiNoteKind.Tap && !v.Flags.HasFlag(NoteFlags.Ex));
        string? skin = n.Decoration?.Skin;
        if (n.Kind == SimaiNoteKind.Hold)
        {
            var tail = head - new SKPoint(tangent.X * trail, tangent.Y * trail);
            DrawHold(d, art, v.Flags, v.Each, angle, head, tail, 122, 1, false, 1, skin);
        }
        else if (n.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold)
        {
            bool hold = n.Kind == SimaiNoteKind.TouchHold;
            float gap = hold ? 0 : Math.Clamp(42 - 100 * MathF.Exp(3.2f * (progress-1) - .85f), 0, 40);
            TouchIcon(d, art, head, hold, v.Each, 1, 1, gap, skin);
            if (hold && progress > 0)
            {
                using var mask = new SKPath();
                mask.MoveTo(head);
                mask.ArcTo(SKRect.Create(head.X-155, head.Y-155, 310, 310), -90, 359.99f * progress, false);
                mask.Close();
                d.C.Save();
                d.C.ClipPath(mask);
                Sprite(d, art, "touchhold_border", head);
                d.C.Restore();
            }
        }
        else
        {
            bool star = v.Flags.HasFlag(NoteFlags.Star);
            string kind = star ? "star" : "tap";
            var origin = v.Routes[0].Points[0];
            float rotation = star ? (float)(Math.Atan2(origin.Y,origin.X)*180/Math.PI + 90 - 400*(now-start)) : 0;
            if (!Sprite(d, art, kind + Variant(v), head, rotation:rotation, skin:skin)) d.Ring(head, 42, Tint(v), 12);
            if (v.Flags.HasFlag(NoteFlags.Ex)) Sprite(d, art, kind + "_ex", head, rotation:rotation, tint:ExTint(v.Flags,v.Each));
        }
    }
}
