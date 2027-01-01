// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    private static void DrawJudgements(Ink ink, Scene scene, double time, Artwork art,
        VideoLayers layers, float eventOpacity, Func<SimaiNote, bool>? hidden)
    {
        // An enabled export layer explicitly chooses its categories. With it off the
        // chart's SHOWJUDGETEXT still works, including fades and restoration.
        var categories = layers.Judgements;
        float opacity = categories == Judgements.None ? eventOpacity : 1;
        if (opacity <= 0) return;
        if (categories == Judgements.None) categories = Judgements.Both;
        var hits = scene.Score.Recent(time);
        if (hits.IsEmpty) return;
        using var paint = new SKPaint { IsAntialias = true };
        var c = ink.C;
        foreach (var hit in hits)
        {
            if (hit.Tail?.Mine ?? hit.Source.Mine) continue; // Avoided Mines have no tap or slide impact.
            var category = hit.Tail == null ? Judgements.Regular : Judgements.SlideEnd;
            if ((categories & category) == 0 || hidden?.Invoke(hit.Source) == true) continue;
            float age = (float)((time - hit.Time) / AutoplayScore.Lifetime);
            float alpha = opacity * Math.Clamp((1 - age) * 3, 0, 1);
            if (alpha <= 0) continue;
            c.Save();
            string sprite;
            float width;
            if (hit.Tail is { } tail)
            {
                var vector = hit.At - tail.Points[Math.Max(0, tail.Points.Length - 6)];
                float direction = MathF.Atan2(vector.Y, vector.X) * 180 / MathF.PI;
                bool left = vector.X < 0;
                bool arc = tail.Parts.LastOrDefault().Path is [ '<' or '>' or '^', .. ];
                if (tail.Fan == 0)
                {
                    bool down = hit.At.Y > 0;
                    sprite = down ? "just_wifi_d" : "just_wifi_u";
                    width = 330;
                    c.Translate(hit.At.X * .91f, hit.At.Y * .91f);
                    c.RotateDegrees(MathF.Atan2(hit.At.Y, hit.At.X) * 180 / MathF.PI + (down ? -90 : 90));
                }
                else
                {
                    width = arc ? 288 : 318;
                    sprite = arc ? left ? "just_curv_l" : "just_curv_r" : left ? "just_str_l" : "just_str_r";
                    c.Translate(hit.At.X, hit.At.Y);
                    c.RotateDegrees(direction + (left ? 180 : 0));
                    c.Translate((left ? 1 : -1) * width * .43f, arc ? 28 : 0);
                }
            }
            else
            {
                // All distances are in field units (diameter 960). The note camera
                // already scales these with the board in both preview and export.
                width = hit.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold ? 222 : 208;
                sprite = hit.Flags.HasFlag(NoteFlags.Break) ? "judge_text_break" : "judge_text_cperfect";
                float radius = hit.At.Length;
                if (radius < .001f)
                    c.Translate(0, 100); // C has no radial direction. Keep the hit point clear.
                else
                {
                    c.RotateDegrees(MathF.Atan2(hit.At.Y, hit.At.X) * 180 / MathF.PI + 90);
                    c.Translate(0, -Math.Max(0, radius - 104));
                }
            }
            if (art.Skin.TryGetValue(sprite, out var image))
            {
                float height = width * image.Height / image.Width;
                paint.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
                c.DrawImage(image, SKRect.Create(-width / 2, -height / 2, width, height), Linear, paint);
            }
            else DrawPerfect(ink, layers, hit, alpha, width);
            c.Restore();
        }
    }

    // Also works on machines with no external judgement artwork.
    private static void DrawPerfect(Ink ink, VideoLayers layers, ScoreHit hit, float opacity, float width)
    {
        using var font = new SKFont(OverlayAssets.Font(layers), 18);
        using var paint = new SKPaint { IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        var canvas = ink.C;
        bool tail = hit.Tail != null;
        bool broken = hit.Flags.HasFlag(NoteFlags.Break);
        byte alpha = (byte)(opacity * 255);
        canvas.Scale(width / (tail ? 265 : 150));
        if (tail)
        {
            using var ribbon = new SKPath();
            ribbon.MoveTo(-132, 0);
            ribbon.LineTo(-107, -26);
            ribbon.LineTo(107, -26);
            ribbon.LineTo(132, 0);
            ribbon.LineTo(107, 26);
            ribbon.LineTo(-107, 26);
            ribbon.Close();
            paint.Color = new SKColor(0xFFFCBE29).WithAlpha(alpha);
            canvas.DrawPath(ribbon, paint);
        }
        void Line(string text, float y, float size, float regularWidth)
        {
            font.Size = size;
            if (tail) font.Size *= Math.Min(1, 141 / font.MeasureText(text));
            else
            {
                // Match the two lines' proportions even with a narrow system font.
                font.Embolden = true;
                font.ScaleX = 1;
                font.ScaleX = regularWidth / Math.Max(1, font.MeasureText(text));
            }
            paint.Style = SKPaintStyle.StrokeAndFill;
            paint.StrokeWidth = size * .23f;
            paint.Color = new SKColor(broken ? 0xFFEF421A : 0xFF15101A).WithAlpha(alpha);
            canvas.DrawText(text, 0, y, SKTextAlign.Center, font, paint);
            paint.Style = SKPaintStyle.Fill;
            paint.Color = new SKColor(tail ? 0xFFFFFFFF : 0xFFFFF56F).WithAlpha(alpha);
            canvas.DrawText(text, 0, y, SKTextAlign.Center, font, paint);
        }
        Line("CRITICAL", -4, 16, 76);
        Line("PERFECT", 19, tail ? 24 : 28, 140);
    }
}
