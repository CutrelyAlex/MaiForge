// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed partial class CoverRenderer
{
    // Motion timing and easing adapted from gfdfdxc/maimai-transition, 1d77eef.
    // Draw the panels, trails and MaiForge badge from the output clock. No
    // accumulated animation state, so a seek and both encoder passes match.
    private readonly record struct Pose(float At, float Scale, float Alpha = 1, float Angle = 0);
    private static readonly Pose[] BadgeIn = [
        new(0, 4.50f, 0, -180), new(.05f, 4.30f, .55f, -170), new(.18f, 3.60f, .85f, -140),
        new(.32f, 2.50f, .95f, -100), new(.48f, 1.40f, 1, -55), new(.62f, .96f, 1, -22),
        new(.74f, .91f, 1, -8), new(.86f, .97f, 1, -2), new(.94f, 1.015f), new(1, 1)
    ];
    private static readonly Pose[] BadgeOut = [
        new(0, 1), new(.30f, .82f), new(.50f, 2.20f, .65f), new(.70f, 3.40f, .30f),
        new(.85f, 4.20f, .05f), new(1, 4.60f, 0)
    ];
    private static readonly Pose[] PanelOut = [
        new(0, 1), new(.30f, .94f), new(.55f, 1.9f), new(.75f, 2.90f, .55f),
        new(.90f, 3.70f, .15f), new(1, 4.2f, 0)
    ];

    private static Pose SamplePose(Pose[] keys, float time)
    {
        int n = 1;
        while (n < keys.Length - 1 && time > keys[n].At) n++;
        var a = keys[n - 1];
        var b = keys[n];
        float t = Math.Clamp((time - a.At) / (b.At - a.At), 0, 1);
        return new(time, float.Lerp(a.Scale, b.Scale, t), float.Lerp(a.Alpha, b.Alpha, t),
            float.Lerp(a.Angle, b.Angle, t));
    }

    private static float Bezier(float x, float x1, float y1, float x2, float y2)
    {
        static float Curve(float t, float a, float b) =>
            t * (3 * (1 - t) * ((1 - t) * a + t * b) + t * t);
        if (x <= 0 || x >= 1) return Math.Clamp(x, 0, 1);
        float lo = 0, hi = 1;
        for (int i = 0; i < 14; ++i)
        {
            float t = (lo + hi) / 2;
            if (Curve(t, x1, x2) < x) lo = t;
            else hi = t;
        }
        return Curve((lo + hi) / 2, y1, y2);
    }

    // The stage is 900 units tall. Pull the outer lanes inward for 4:3 and
    // square exports without distorting the badge or changing the 45° tracks.
    private readonly record struct ForgeColors(uint Field, uint Band, uint Corner, uint Left, uint Right,
        uint High, uint Small, uint Hold, uint Shadow);

    private static readonly ForgeColors Circle = new(0xFE5ABF, 0xFDB7F2, 0xFDFFFF, 0x42B8FC, 0xC1F423,
        0xFF0098, 0xFDB7F2, 0xFDB7F2, 0xFF8EDA);
    private static readonly ForgeColors Magical = new(0xEFFFFC, 0x55D9A1, 0x00AD69, 0x70F1E3, 0xEED2A8,
        0xF599A0, 0xF4FF8C, 0x85F4E7, 0x21BB84);

    // Load the same vector mark as the app. Retain its facet and sparks,
    // replacing its fill colors so the centre belongs to the chosen palette.
    private static readonly Lazy<SKPath[]> Anvil = new(() =>
    {
        using var stream = typeof(CoverRenderer).Assembly.GetManifestResourceStream("MaiForge.Anvil.svg")!;
        return System.Xml.Linq.XDocument.Load(stream).Root!.Elements()
            .Where(e => e.Name.LocalName == "path")
            .Select(e => SKPath.ParseSvgPathData(e.Attribute("d")!.Value)).ToArray();
    });

    private static void DrawBadge(Ink ink, ForgeColors colors)
    {
        var c = ink.C;
        ink.Ring(default, 180, colors.Band);
        ink.Ring(default, 121, colors.Field);
        c.Save();
        c.RotateDegrees(22.5f);
        // Eight curved windows in the controller rim.
        for (int i = 0; i < 8; i++)
        {
            c.DrawArc(new(-150, -150, 150, 150), -99.5f, 19, false, ink.Color(colors.Field, 36));
            c.RotateDegrees(45);
        }
        c.Restore();
        c.Scale(1.52f);
        c.Translate(-64, -60);
        var paths = Anvil.Value;
        for (int i = 0; i < paths.Length; i++)
            c.DrawPath(paths[i], ink.Color(i == 1 ? colors.Shadow : colors.Band));
    }

    private static void DrawCorner(Ink ink, float time, float inset, uint color, bool edge)
    {
        var c = ink.C;
        float t = (time - .17f) / (edge ? .68f : .70f);
        if (t <= 0) return;
        float x = t < .65f ? float.Lerp(-1000, 42, Bezier(t / .65f, .22f, 1, .36f, 1))
            : t < .85f ? float.Lerp(42, -10, Bezier((t - .65f) / .2f, .4f, 0, .6f, 1))
            : float.Lerp(-10, 0, Bezier((t - .85f) / .15f, .4f, 0, .6f, 1));
        c.Save();
        c.Translate(x, x * .6f - inset);
        c.Save();
        c.RotateDegrees(-45);
        ink.Box(-1800, -2000, 3600, 2000, color);
        c.Restore();
        // Loose checkerboard clusters break up the two diagonal edges.
        // Keep the inner clusters between the large stars and the long notes.
        ReadOnlySpan<int> steps = edge
            ? [-26, -24, -23, -21, -20, -19, -18, -16, -15, -13, -12, -11, -9, -8, -7]
            : [-26, -25, -23, -22, -21, -20, -19, -16, -15, -14, -13, -7, -4, -2, -1];
        foreach (int step in steps)
            ink.Box(step * 30, -step * 30 - 30, 30, 30, color);
        void Cluster(int column, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                float dx = 30 * (column + i);
                ink.Box(dx, -dx, 30, 30, color);
                if ((edge || count > 2) && i % 2 == 1) ink.Box(dx, 60 - dx, 30, 30, color);
            }
        }
        if (edge)
        {
            Cluster(-20, 3);
            Cluster(-16, 2);
            Cluster(-12, 2);
            Cluster(-9, 2);
        }
        else
        {
            Cluster(-23, 4);
            Cluster(-15, 2);
            Cluster(-7, 1);
            Cluster(-2, 2);
        }
        c.Restore();
    }

    // Long notes have six corners, a wide leading rim and a fine inset
    // highlight on the opposite bevel. Their centres remain transparent.
    private static void DrawHold(Ink ink, float length, float width, uint color)
    {
        float r = width * .5f, bevel = r * .58f, rim = r * .32f, thin = r * .065f;
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        void Hull(float left, float right, float top, float bottom)
        {
            path.MoveTo(left, 0);
            path.LineTo(left + bevel, top);
            path.LineTo(right - bevel, top);
            path.LineTo(right, 0);
            path.LineTo(right - bevel, bottom);
            path.LineTo(left + bevel, bottom);
            path.Close();
        }
        Hull(0, length, -r, r);
        Hull(rim * .55f, length - rim * .55f, -r + rim, r - thin);
        ink.C.DrawPath(path, ink.Color(color));
        path.Reset();
        path.MoveTo(rim * .55f, 0);
        path.LineTo(bevel + rim, r - rim * .75f);
        path.LineTo(length - bevel - rim, r - rim * .75f);
        path.LineTo(length - rim * .55f, 0);
        ink.C.DrawPath(path, ink.Color(color, thin));
    }

    private static readonly SKPath Chevron = SKPath.ParseSvgPathData("M0 0L-22 -36H-52L-30 0L-52 36H-22Z");
    private static readonly SKPath StarOutline = MakeStar();
    private static SKPath MakeStar()
    {
        var path = new SKPath();
        for (int i = 0; i < 10; ++i)
        {
            float a = i * MathF.PI / 5, r = i % 2 == 0 ? 47 : 26;
            var p = new SKPoint(r * MathF.Cos(a), r * MathF.Sin(a));
            if (i == 0) path.MoveTo(p); else path.LineTo(p);
        }
        path.Close();
        return path;
    }

    private static void DrawStarTrail(Ink ink, int arrows, float tail, uint color)
    {
        var c = ink.C;
        var outline = ink.Color(color, 20);
        outline.StrokeJoin = SKStrokeJoin.Round;
        c.DrawPath(StarOutline, outline);
        outline.StrokeJoin = SKStrokeJoin.Miter;
        c.Translate(-54, 0);
        for (int i = 0; i < arrows; i++)
        {
            c.DrawPath(Chevron, ink.Color(color));
            c.Translate(-48, 0);
        }
        if (tail <= 0) return;
        using var ribbon = new SKPath();
        ribbon.AddPoly([new(0, 0), new(-22, -36), new(-tail, -36), new(22 - tail, 0),
            new(-tail, 36), new(-22, 36)], true);
        c.DrawPath(ribbon, ink.Color(color));
    }

    private static void DrawTrails(Ink ink, float time, float compact, ForgeColors colors)
    {
        var c = ink.C;
        // Stable per-lane offsets make seeking and multi-pass exports repeatable.
        int lane = 0;
        bool Move(float x, float y, float size, bool hold, ref uint color)
        {
            int i = lane++;
            float enter = (time - .17f - i * 7 % 13 * .005f) / (.55f + i * 5 % 13 * .016f);
            float leave = (time - 1.583f - i * 3 % 13 * .0033f) / (.15f + i * 8 % 13 * .0025f);
            if (enter <= 0 || leave >= 1) return false;
            float eased = Bezier(leave, .55f, 0, 1, .45f);
            float distance = ((1 - Bezier(enter, .16f, 1, .3f, 1)) * 1000 - eased * 917) * (hold ? 1 : -1);
            int alpha = (int)(255 * Bezier(enter / .18f, .16f, 1, .3f, 1) * (1 - eased));
            if (alpha == 0) return false;
            color |= (uint)alpha << 24;
            c.Save();
            c.Translate(x + distance, y - distance);
            c.RotateDegrees(-45);
            c.Scale(size * (1 - .19f * compact));
            return true;
        }
        void Hold(float x, float y, float length, float width, uint color)
        {
            if (!Move(x, y, 1, true, ref color)) return;
            DrawHold(ink, length, width, color);
            c.Restore();
        }
        void Star(float x, float y, float size, int count, float tail, uint color)
        {
            if (!Move(x, y, size, false, ref color)) return;
            DrawStarTrail(ink, count, tail, color);
            c.Restore();
        }

        Hold(290 - 95 * compact, -15, 468, 86, colors.Hold);
        Hold(630 - 155 * compact, -355 + 60 * compact, 530, 86, colors.Hold);
        Hold(380 - 125 * compact, 30, 400, 45, colors.Hold);
        Hold(242 - 97 * compact, 168, 182, 45, colors.Hold);
        Hold(-840 + 175 * compact, 576 - 45 * compact, 755, 85, colors.Hold);
        Hold(-710 + 92 * compact, 602 - 13 * compact, 446, 44, colors.Hold);
        Hold(-590 + 96 * compact, 602 - 54 * compact, 480, 86, colors.Band);

        Star(-275 + 49 * compact, -146 + 70 * compact, 1, 5, 385, colors.Left);
        Star(106 - 17 * compact, 306 - 74 * compact, 1.14f, 7, 260, colors.Right);
        Star(446 - 125 * compact, -343 + 88 * compact, .56f, 8, 0, colors.Small);
        Star(-156 + 44 * compact, 330 - 78 * compact, .52f, 8, 205, colors.Small);
        Star(25 - 9 * compact, -432 + 122 * compact, .53f, 8, 0, colors.Small);
        Star(292 - 20 * compact, -524 + 65 * compact, .90f, 6, 0, colors.High);
    }

    private static void DrawForge(Ink ink, float width, float height, float time, WipeStyle style)
    {
        if (time is <= .15f or >= (float)IntroSequence.ForgeDuration) return;
        var colors = style == WipeStyle.Circle ? Circle : Magical;
        float compact = Math.Clamp((1600 - width * 900 / height) / 700, 0, 1);
        var c = ink.C;
        c.Save();
        c.ClipRect(SKRect.Create(width, height));
        c.Translate(width / 2, height / 2);
        c.Scale(Math.Max(width / 1600, height / 900));
        using var opacity = new SKPaint();
        float exit = (time - 1.62f) / .42f;
        var bg = SamplePose(PanelOut, exit);
        if (time >= .17f)
        {
            opacity.Color = SKColors.White.WithAlpha((byte)(255 * bg.Alpha));
            if (bg.Alpha < 1) c.SaveLayer(opacity);
            c.Save();
            c.Scale(bg.Scale);
            float travel = 1 - Bezier((time - .17f) / .80f, .22f, 1, .36f, 1)
                + Math.Clamp((time - 1.746f) / .294f, 0, 1);
            c.Save();
            c.RotateDegrees(-45);
            for (int side = 0; side < 2; side++)
            {
                ink.Box(-1600, -2400 - travel * 1150, 3200, 2403, colors.Field);
                c.RotateDegrees(180);
            }
            c.Restore();
            DrawTrails(ink, time, compact, colors);
            for (int side = 0; side < 2; side++)
            {
                DrawCorner(ink, time, 500 - 92 * compact, colors.Band, false);
                DrawCorner(ink, time, 692 - 117 * compact, colors.Corner, true);
                c.RotateDegrees(180);
            }
            c.Restore();
            if (bg.Alpha < 1) c.Restore();
        }

        var badge = exit >= 0 ? SamplePose(BadgeOut, exit) : SamplePose(BadgeIn, (time - .15f) / .62f);
        opacity.Color = SKColors.White.WithAlpha((byte)(255 * badge.Alpha));
        if (badge.Alpha < 1) c.SaveLayer(opacity);
        c.RotateDegrees(badge.Angle);
        c.Scale(badge.Scale);
        DrawBadge(ink, colors);
        if (badge.Alpha < 1) c.Restore();
        c.Restore();
    }
}
