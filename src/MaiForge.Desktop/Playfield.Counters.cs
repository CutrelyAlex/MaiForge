// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    private static void DrawCounters(Ink ink, float width, float height, ScoreReading score,
        Display display, AlphaDisplay state, bool alpha)
    {
        var layers = display.Video;
        var c = ink.C;
        // The HUD is anchored in output space. Camera rotation, reflection and zoom apply only to the field.
        float scale = Math.Min(width / 1080, height / 1080);
        float w = width / scale, h = height / scale;
        c.Save();
        c.Scale(scale);
        using var font = new SKFont(OverlayAssets.Font(layers), 22) { Edging = SKFontEdging.Antialias, Subpixel = true };
        using var paint = new SKPaint { IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        var n = score.Current;
        var full = score.Full;
        const uint white = 0xF6F7FF, gold = 0xFFE878, blue = 0x76DEFF;
        void Text(string label, float x, float y, float size, uint color, float limit = 0, bool right = false)
        {
            font.Size = size;
            if (limit > 0)
            {
                float length = font.MeasureText(label);
                if (length > limit) font.Size *= limit / length;
            }
            paint.Color = new SKColor(color | 0xFF000000);
            c.DrawText(label, x, y + font.Size * .34f, right ? SKTextAlign.Right : SKTextAlign.Left, font, paint);
        }
        void Number(int value, float x, float y, float size, uint color, float limit) =>
            Text(value.ToString(CultureInfo.InvariantCulture), x, y, size, color, limit, true);
        void Fade(float opacity)
        {
            if (opacity >= 1) return;
            paint.Color = SKColors.White.WithAlpha((byte)(255 * opacity));
            c.SaveLayer(paint);
        }

        // Central data is deliberately independent of COMBODISPLAY.
        void CenterValue(string title, string value, float opacity = 1)
        {
            if (value.Length == 0) return;
            Fade(opacity);
            c.Save();
            c.Translate(w / 2, h / 2);
            c.Scale((layers.RingPercent ?? 100) / 100f);
            SolidLetters(c, font, title, 0, -38, 39, 300, layers.Color);
            SolidLetters(c, font, value, 0, 28, value.Contains('%') ? 64 : 82, 320, layers.Color);
            c.Restore();
            if (opacity < 1) c.Restore();
        }
        if (state.ComboAlpha > 0 && state.ComboMode != 0 && full.Total != 0)
        {
            int mode = state.ComboMode;
            string value = mode switch
            {
                2 => n.Classic.ToString("N0", CultureInfo.InvariantCulture),
                3 => FormattableString.Invariant($"{n.Classic * 100m / full.Base:F2}%"),
                4 => FormattableString.Invariant($"{100 + n.Break * 10000m / full.Base:F2}%"),
                11 => ScoreReading.Percent(score.Achievement),
                12 => ScoreReading.Percent(score.FromHundred),
                13 => n.Dx.ToString(),
                101 or 102 => (Math.Round(full.Base * (mode == 101 ? score.Achievement : score.FromHundred) / 500) * 5)
                    .ToString("N0", CultureInfo.InvariantCulture),
                _ => n.Total == 0 ? "" : n.Total.ToString()
            };
            CenterValue(mode switch { 1 => "COMBO", 13 => "DX SCORE", 2 or 101 or 102 => "SCORE",
                _ => "ACHIEVEMENT" }, value, state.ComboAlpha);
        }
        if (layers.Center is { } modeChoice)
        {
            var (title, value) = modeChoice switch
            {
                CenterCounter.Combo => ("COMBO", n.Total.ToString()),
                CenterCounter.DxScore => ("DX SCORE", n.Dx.ToString()),
                CenterCounter.ClassicScore => ("SCORE", n.Classic.ToString("N0", CultureInfo.InvariantCulture)),
                CenterCounter.Maximum => ("ACHIEVEMENT", ScoreReading.Percent(score.Maximum)),
                CenterCounter.FromHundred => ("ACHIEVEMENT", ScoreReading.Percent(score.FromHundred)),
                _ => ("ACHIEVEMENT", ScoreReading.Percent(score.Achievement))
            };
            CenterValue(title, full.Total == 0 ? "–" : value);
        }
        if (state.JudgeInfo > 0)
        {
            Fade(state.JudgeInfo);
            // On a square canvas the empty corners provide more room than the horizontal margins.
            bool compact = w < 1600;
            c.Save();
            float start = display.HasVideoCard ? 412 : compact ? 42 : h / 2 - 166;
            c.Translate(44, start);
            if (compact) c.Scale(.58f);
            void Row(string name, int value, float y, uint color)
            {
                Text(name, 0, y, 23, color, 259);
                Number(value, 367, y, 31, white, 97);
            }
            Row("CRITICAL PERFECT", n.Total, 0, gold);
            Row("PERFECT", 0, 50, 0xFFB854);
            Row("GREAT", 0, 100, 0xFF7FBB);
            Row("GOOD", 0, 150, 0x69E6BA);
            Row("MISS", 0, 200, 0xB1B8CC);
            ink.Line(new(0, 230), new(367, 230), 0x44FFFFFF, 2);
            Row("FAST", 0, 272, blue);
            Row("LATE", 0, 322, 0xFF826E);
            c.Restore();
            if (state.JudgeInfo < 1) c.Restore();
        }
        if (state.ComboInfo > 0)
        {
            Fade(state.ComboInfo);
            c.Save();
            c.Translate(w - 48, w < 1600 ? 44 : h / 2 - 126);
            if (w < 1600) c.Scale(.58f);
            Text("COMBO", 0, 0, 26, gold, 300, true);
            Number(n.Total, 0, 74, 88, white, 310);
            ink.Line(new(-325, 139), new(0, 139), 0x44FFFFFF, 2);
            Text("ACHIEVEMENT", 0, 188, 23, gold, 310, true);
            Text(full.Total == 0 ? "–" : ScoreReading.Percent(score.Achievement), 0, 243, 53, white, 332, true);
            c.Restore();
            if (state.ComboInfo < 1) c.Restore();
        }

        var groups = layers.Statistics;
        if (!alpha && groups != StatGroups.None)
        {
            bool scores = groups.HasFlag(StatGroups.Scores), notes = groups.HasFlag(StatGroups.Notes),
                marks = groups.HasFlag(StatGroups.Marks);
            float heightBox = 28 + (scores ? 128 : 0) + (notes ? 266 : 0) + (marks ? 126 : 0);
            bool left = layers.Corner is CounterPosition.TopLeft or CounterPosition.BottomLeft;
            bool top = layers.Corner is CounterPosition.TopLeft or CounterPosition.TopRight;
            float fit = StatScale(w);
            float bottom = h - 38;
            if (!top && layers.Rhythm && left != layers.RhythmRight)
            {
                bottom -= 200 * RhythmScale(w, layers);
                if (display.HasVideoCard && left)
                    fit = Math.Min(fit, (bottom - 388) / heightBox);
            }
            c.Save();
            c.Translate(left ? 36 : w - 36 - 350 * fit, top ? 38 : bottom - heightBox * fit);
            c.Scale(fit);
            ink.Box(0, 0, 350, heightBox, 0xCC0C0E18, 18);
            float y = 14;
            void Rule() => ink.Line(new(21, y), new(329, y), 0x33FFFFFF, 1.5f);
            void Pair(int current, int total, float size, uint color)
            {
                if (total == 0) { Text("–", 323, y, 20, 0xA7AEC6, right: true); return; }
                Number(current, 235, y, size, color, 69);
                Text("/", 248, y, 16, 0x919BB7);
                Number(total, 326, y, 17, color == white ? 0xB2BDD4 : color, 55);
            }
            void Row(string title, int current, int total, uint color, bool mark = false)
            {
                y += 21;
                ink.Ring(new(22, y), 4, color);
                Text(title, 38, y, 18, mark ? color : white, 124);
                Pair(current, total, 22, white);
                y += 21;
            }
            if (scores)
            {
                Text("ACHIEVEMENT", 20, y + 14, 17, 0xBEC8DE, 300);
                Text(full.Total == 0 ? "–" : ScoreReading.Percent(score.Achievement), 19, y + 53, 42, gold, 310);
                y += 99;
                Text("DX SCORE", 20, y, 20, white, 130);
                Pair(n.Dx, full.Dx, 23, blue);
                y += 29;
                if (notes || marks) Rule();
            }
            if (notes)
            {
                Row("TAP", n.Tap, full.Tap, 0xF76AA0);
                Row("HOLD", n.Hold, full.Hold, 0xFF91C4);
                Row("SLIDE", n.Slide, full.Slide, blue);
                Row("TOUCH", n.Touch, full.Touch, 0x5BEAFF);
                Row("TOUCH HOLD", n.TouchHold, full.TouchHold, 0xAC98FF);
                Rule();
                y += 28;
                ink.Box(18, y - 9, 5, 18, gold, 2);
                Text("TOTAL", 38, y, 23, gold, 107);
                Pair(n.Total, full.Total, 27, gold);
                y += 28;
                if (marks) Rule();
            }
            if (marks)
            {
                Row("BREAK", n.Break, full.Break, 0xFF8948, true);
                Row("EX", n.Ex, full.Ex, 0xFFCB67, true);
                Row("FIREWORK", n.Firework, full.Firework, 0xEEA1FF, true);
            }
            c.Restore();
        }
        c.Restore();
    }

    private static float StatScale(float width) => Math.Clamp((width - 940) / 760, .68f, 1);

    // Paint each closed contour independently so the white backing fills even large counters
    // (O, B, 0, etc.). A rounded stroke then joins adjacent glyphs. No blur or gradients.
    private static void SolidLetters(SKCanvas canvas, SKFont font, string text, float x, float y,
        float size, float maxWidth, uint color)
    {
        font.Size = size;
        using var path = font.GetTextPath(text, new SKPoint(0, 0));
        var bounds = path.TightBounds;
        if (bounds.IsEmpty) return;
        canvas.Save();
        canvas.Translate(x, y);
        float ratio = Math.Min(1, maxWidth / bounds.Width);
        canvas.Scale(ratio);
        canvas.Translate(-bounds.MidX, -bounds.MidY);
        using var paint = new SKPaint { Color = SKColors.White, StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true, StrokeWidth = .15f * size, Style = SKPaintStyle.StrokeAndFill };
        using var contours = new SKPathMeasure(path, true);
        using var part = new SKPath();
        do
        {
            part.Rewind();
            if (contours.GetSegment(0, contours.Length, part, true))
            {
                part.Close();
                canvas.DrawPath(part, paint);
            }
        } while (contours.NextContour());
        paint.Style = SKPaintStyle.Fill;
        paint.Color = new SKColor(color | 0xFF000000);
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }
}
