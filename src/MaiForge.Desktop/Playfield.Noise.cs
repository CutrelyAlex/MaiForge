// SPDX-License-Identifier: GPL-3.0-only
// MajdataViewAlpha NoiseZoneController.FillActiveMask, with a CPU Skia renderer.
using System.Numerics;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    private static class NoiseField
    {
        internal static readonly Vector2[] Centers = Zones.OrderBy(AlphaTimeline.Sensor).Select(zone =>
        {
            var p = AlphaPosition(zone);
            return new Vector2(p.X / 100, -p.Y / 100);
        }).ToArray();
        internal static readonly List<Vector2>[] Cells = NoiseZoneGeometry.BuildCells(Centers, 4.8f);
    }

    private static void DrawNoise(Ink d, AlphaTimeline timeline, double time, float speed, Func<MaiForge.Core.SimaiNote,bool>? hidden)
    {
        var blocks = timeline.Blocks(time, speed, hidden);
        if (!blocks.Any(b => b.Active || b.Warning > 0)) return;
        var centers = NoiseField.Centers;
        var cells = NoiseField.Cells;
        var warnings = blocks.Select(b => b.Warning).ToArray();
        var marked = warnings.Select(w => w > 0).ToArray();
        var shine = marked.Select(on => on ? (float)(.06*(1+.5*Math.Sin(time*37.9))) : 0).ToArray();
        NoiseZoneGeometry.MergeWarningLevels(cells, centers, marked, 4.8f, warnings, shine);
        using var shape = new SKPath();
        void Polygon(List<Vector2> points, int i)
        {
            shape.Reset();
            var origin = centers[i];
            var style = blocks[i].Style;
            foreach (var point in points)
            {
                var delta = point - origin;
                SKPoint xy = new((origin.X + delta.X * style.X)*100, -(origin.Y + delta.Y * style.Y)*100);
                if (shape.IsEmpty) shape.MoveTo(xy); else shape.LineTo(xy);
            }
            shape.Close();
        }
        void Fill(uint rgb, float opacity, float stroke = 0)
        {
            if (opacity < .002f) return;
            var paint = d.Color(rgb, stroke);
            paint.Color = paint.Color.WithAlpha((byte)Math.Clamp((int)Math.Round(opacity * 255),0,255));
            d.C.DrawPath(shape,paint);
        }
        for (int i = 0; i < 33; i++)
        {
            var style = blocks[i].Style;
            if (marked[i])
            {
                Polygon(cells[i],i);
                Fill(style.Rgb ?? 0x7E2529, warnings[i]*style.Opacity*.74f);
                Fill(0xFFFFFF, shine[i]*style.Opacity);
            }
            if (!blocks[i].Active || !timeline.Noise.TryGetActiveSpan(i,time,out double start,out double end)) continue;
            double transition = end-start <= .25 ? 0 : Math.Min(.24,(end-start)*.3);
            bool entering = time < start + transition, leaving = time > end - transition;
            var cell = cells[i];
            bool anchored = false;
            void Active(List<Vector2> polygon)
            {
                Polygon(polygon,i);
                Fill(0x161219,style.Opacity*.9f);
                Fill(style.Rgb ?? 0xCC282E,style.Opacity*.38f);
                d.C.Save();
                d.C.ClipPath(shape);
                float offset = (float)(time*100 % 36);
                for (float y = -512+offset; y < 512; y += 36)
                    d.Line(new(-500,y),new(500,y),0x48FFFFFF,2);
                d.C.Restore();
            }
            if (entering || leaving)
            {
                for (int j = 0; j < cell.Count; j++)
                {
                    var a = cell[j]; var b = cell[(j+1)%cell.Count];
                    int adjacent = NoiseZoneGeometry.EdgeNeighbor(i,a,b,centers,4.8f);
                    double boundary = entering ? start : end;
                    if (!timeline.Noise.TryGetActiveSpan(adjacent,boundary,out var other,out _) || other >= boundary) continue;
                    Active(NoiseZoneGeometry.GrowFromEdge(cell,a,b,(float)((entering ? time-start : end-time)/transition)));
                    anchored = true;
                }
            }
            if (!anchored) Active(leaving ? NoiseZoneGeometry.ShrinkToCenter(cell,centers[i],(float)((end-time)/transition)) : cell);
        }
        foreach (var border in NoiseZoneGeometry.UnionContours(cells,centers,marked,4.8f))
        {
            int i = border.Sensor;
            Polygon(border.Points,i);
            Fill(blocks[i].Style.Rgb ?? 0xFF5454, warnings[i]*blocks[i].Style.Opacity, 6);
        }
    }
}
