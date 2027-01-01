// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static readonly SKPath Diamond = SKPath.ParseSvgPathData("M0 -1L1 0L0 1L-1 0Z");

    private void DrawSlideTracks(Ink d, VisualNote v, float x, float y, float radius, float width, bool selected)
    {
        var n = v.Note;
        int routeIndex = 0, segmentIndex = 0, stepIndex = 0;
        for (int branchIndex = 0; branchIndex < n.Branches.Count; branchIndex++)
        {
            var branch = n.Branches[branchIndex];
            float sx = X((double)branch.Segments[0].StartSeconds);
            float sy = Types && !PerformanceNote(n) ? Y(Lane(n) + branchIndex) : y;
            string variant = Playfield.PathVariant(v, v.Routes[routeIndex]);
            var style = TrackStyle(n, "slide", branch.Broken || v.Routes[routeIndex].IsBreak, (double)branch.Segments[0].StartSeconds, branch.Mine);
            uint color = style.Rgb ?? (variant == "_break" ? Playfield.Coral : variant == "_each" ? 0xFFDD55u : Playfield.Ice);
            // Wait guides belong to their own paths, never to other simultaneous heads.
            // Use one guide for coincident branches on a key lane and one per row in type view.
            if (Types || branchIndex == 0)
            {
                float guideEnd = sx;
                if (!Types && n.Branches.Count > 1)
                    guideEnd = X((double)n.Branches.Max(b => b.Segments[0].StartSeconds));
                DrawSlideWait(d, x, sy, guideEnd, radius, width, color);
            }
            if (Types && branchIndex > 0)
                d.Label(n.Token[..1], new(x + radius + 5, sy), 10, color, SKTextAlign.Left);

            int firstHit = _hits.Count;
            foreach (var segment in branch.Segments)
            {
                var route = v.Routes[routeIndex];
                if (segment != branch.Segments[0])
                {
                    style = TrackStyle(n, "slide", branch.Broken || route.IsBreak, route.Start, branch.Mine);
                    color = style.Rgb ?? (variant == "_break" ? Playfield.Coral : variant == "_each" ? 0xFFDD55u : Playfield.Ice);
                }
                using var tint = new Playfield.AlphaLayer(d, default, style, single:true);
                routeIndex += route.Fan == 2 ? 1 : 3;
                for (int i = 0; i < route.Parts.Count; i++, stepIndex++)
                {
                    var part = route.Parts[i];
                    bool shared = i + 1 < route.Parts.Count;
                    double time = shared ? route.Start + (route.End - route.Start) * part.Fraction : route.End;
                    float ex = X(time), ey = Types || PerformanceNote(n) ? sy : Y(part.Key);
                    if (ex >= Gutter - 10 && sx < width + 10)
                    {
                        DrawTrackStrip(d, new(sx, sy), new(ex, ey), radius, width, color, variant, selected);
                        if (Types || selected || branch.Segments.Count > 1 || route.Parts.Count > 1)
                        {
                            float size = Math.Clamp(RowHeight * .57f, 9, 11);
                            float labelWidth = part.Path.Length * size * .65f + 6;
                            if (ex - sx > labelWidth + radius * 3 && RowHeight >= 11)
                            {
                                var mid = new SKPoint((sx + ex) / 2, (sy + ey) / 2);
                                d.Box(mid.X - labelWidth / 2, mid.Y - size * .65f, labelWidth, size * 1.3f, 0xF0192934, 3);
                                d.Label(part.Path, mid, size, selected ? 0xF0FFFFu : color);
                            }
                        }
                    }
                    _hits.Add(new(n, ex, ey, true, segmentIndex, shared ? stepIndex : -1, time));
                    (sx, sy) = (ex, ey);
                }
                segmentIndex++;
            }
            // Paint joins above both adjoining strips. Hollow = proportional timing, solid = editable time.
            float r = Math.Clamp(radius * .97f, 3.5f, 7);
            for (int i = firstHit; i < _hits.Count; i++)
            {
                var hit = _hits[i];
                if (i == _hits.Count - 1)
                {
                    DrawSlideTail(d, hit.X, hit.Y, r, color);
                    continue;
                }
                d.C.Save();
                d.C.Translate(hit.X, hit.Y);
                d.C.Scale(r);
                d.C.DrawPath(Diamond, d.Color(0x121B25));
                d.C.DrawPath(Diamond, d.Color(0x121B25, 4 / r));
                d.C.DrawPath(Diamond, d.Color(color, hit.SharedStep >= 0 ? 1.6f / r : 0));
                d.C.Restore();
            }
        }
    }

    private void DrawSlideWait(Ink d, float x, float y, float end, float radius, float width, uint color)
    {
        float left = x + radius + (Types ? 15 : 3);
        float first = left + Math.Max(0, MathF.Ceiling((Gutter - left) / 5)) * 5;
        for (float t = first; t < Math.Min(width, end - 1); t += 5)
            d.Ring(new(t, y), 1, color);
    }

    private static void DrawSlideTail(Ink d, float x, float y, float r, uint color)
    {
        d.Box(x - 3, y - r - 1, 6, 2 * r + 2, 0x111923);
        d.Box(x - 1.8f, y - r, 3.6f, 2 * r, color);
    }

    private void DrawTrackStrip(Ink d, SKPoint from, SKPoint to, float radius, float width, uint color, string variant, bool selected)
    {
        float length = (to - from).Length;
        if (length < .1f) return;
        float dx = (to.X - from.X) / length, dy = (to.Y - from.Y) / length;
        if (selected) d.Line(from, to, 0x995A98AF, radius * 2.2f);
        d.Line(from, to, 0x104557, radius * 1.7f);
        float angle = (float)(Math.Atan2(dy, dx) * 180 / Math.PI) + 180;
        float start = dx > 0 ? Math.Max(0, (Gutter - from.X - 8) / dx) : 0;
        float limit = dx > 0 ? Math.Min(length, (width - from.X + 8) / dx) : length;
        for (float t = 4 + 11 * MathF.Floor(start / 11); t < limit; t += 11)
        {
            float px = from.X + t * dx, py = from.Y + t * dy;
            if (Playfield.Sprite(d, _art, "slide" + variant, new(px, py), radius * .02f, angle)) continue;
            d.Line(new(px - dx * 3 + dy * 3, py - dy * 3 - dx * 3), new(px, py), color, 2.4f);
            d.Line(new(px - dx * 3 - dy * 3, py - dy * 3 + dx * 3), new(px, py), color, 2.4f);
        }
    }
}
