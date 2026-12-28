// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Desktop.FieldGeometry;

namespace MaiForge.Desktop;

internal readonly record struct Impact(double Time, SKPoint At, SimaiNote Source)
{
    public static Impact[] Build(SimaiDifficulty chart)
    {
        List<Impact> hits = [];
        foreach (var n in chart.Notes)
        {
            if (n.IsFake) continue;
            int key = Notation.Key(n);
            var point = key == 0 ? TouchPosition(n) : n.IsDKey ? Polar(Angle(key) - 22.5, 480) : Key(key);
            if (!n.Mine && !n.IsFakeHead && !Notation.Flags(n.Token).HasFlag(NoteFlags.Headless))
                hits.Add(new((double)n.TimeSeconds, point, n));
            if (!n.Mine && !n.IsFakeHead && n.HoldLength is { Seconds: > 0 }) hits.Add(new((double)n.EndSeconds, point, n));
            if (n.IsFakeSlide) continue;
            foreach (var branch in n.Branches)
            {
                if (branch.Mine) continue;
                var end = branch.Segments[^1];
                hits.Add(new((double)end.EndSeconds, end.Steps.Count > 0 ? AlphaPosition(end.Steps[^1].End) : Key(end.Path[^1] - '0'), n));
            }
        }
        return hits.OrderBy(h => h.Time).ToArray();
    }
}

internal static partial class Playfield
{
    private static void DrawImpacts(Ink d, Scene scene, double seconds, Func<SimaiNote, bool>? hidden)
    {
        const double duration = .23;
        var hits = scene.Impacts;
        int lo = 0, hi = hits.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (hits[mid].Time <= seconds - duration) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < hits.Length && hits[i].Time <= seconds; i++)
        {
            var hit = hits[i];
            if (hidden?.Invoke(hit.Source) == true) continue;
            bool duplicate = false;
            for (int j = i - 1; j >= lo && hits[j].Time == hit.Time; j--)
                if (hits[j].At == hit.At && hidden?.Invoke(hits[j].Source) != true) { duplicate = true; break; }
            if (!duplicate) Spark(d, hit.At, (float)((seconds - hit.Time) / duration));
        }
    }

    // The shape is derived entirely from chart time, including during seeks and frame export.
    private static void Spark(Ink d, SKPoint p, float age)
    {
        float remaining = 1 - age, spread = 1 - remaining * remaining;
        uint alpha = (uint)(255 * remaining) << 24;
        if (alpha == 0) return;
        float r = 24 + spread * 57;
        uint gold = alpha | 0xFFD338, light = alpha | 0xFFFAAC;
        uint glow = (uint)(42 * remaining) << 24;
        if (glow != 0) d.Ring(p, r, glow | 0xFFB422);
        d.Ring(p, 29 * remaining, light);
        var rect = SKRect.Create(p.X - r, p.Y - r, r * 2, r * 2);
        for (int i = 0; i < 4; i++)
        {
            float angle = i * 90 + spread * 32;
            d.C.DrawArc(rect, angle + 8, 68 * remaining, false, d.Color(gold, 2 + remaining * 8));
            d.Line(p + Polar(angle, r - 9), p + Polar(angle, r + 20 * remaining), light, 6 * remaining);
            var mote = p + Polar(angle + 42, r + 25 * spread);
            d.Ring(mote, 7 * remaining, gold);
        }
    }
}
