// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static partial class Playfield
{
    internal static void TransformFrame(SKCanvas canvas, float width, float height, Display display, AlphaFrame? frame, bool rotate)
    {
        if (frame is not { } effect) return;
        float scale = display.FieldScale(width, height, true);
        if (scale <= 0) return;
        canvas.Translate(effect.X * width / scale, -effect.Y * height / scale);
        canvas.Scale(effect.Scale);
        if (rotate) canvas.RotateDegrees(-effect.Rotation);
    }

    // Keep the dark centre and neutral highlights of the user's existing skin.
    private static readonly Lazy<SKRuntimeEffect> Colorize = new(() => SKRuntimeEffect.CreateColorFilter("""
        uniform float4 tint;
        half4 main(half4 c) {
            half lo = min(c.r, min(c.g, c.b)), hi = max(c.r, max(c.g, c.b));
            return half4(mix(c.rgb, half3(lo) + half3(tint.rgb) * (hi - lo), half(tint.a)), c.a);
        }
        """, out var error) ?? throw new InvalidOperationException(error));

    private readonly struct AlphaLayer : IDisposable
    {
        private readonly SKCanvas? _canvas;
        private readonly int _saveCount;

        public AlphaLayer(Ink ink, SKPoint anchor, AlphaStyle style, float bounds = 180)
        {
            if (style == AlphaStyle.Normal) return;
            var canvas = _canvas = ink.C;
            _saveCount = canvas.SaveCount;
            canvas.Save();
            canvas.Translate(anchor);
            canvas.RotateDegrees(-style.Angle);
            canvas.Scale(style.X, style.Y);
            canvas.Translate(-anchor.X, -anchor.Y);
            if (style.Opacity >= 1 && style.Strength == 0) return;
            // Limit the temporary compositing surface to the transformed note.
            canvas.ClipRect(SKRect.Create(anchor.X - bounds, anchor.Y - bounds, bounds * 2, bounds * 2));
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * style.Opacity)) };
            using var tint = style.Rgb is uint color && style.Strength > 0 ?
                Colorize.Value.ToColorFilter(new SKRuntimeEffectUniforms(Colorize.Value)
                {
                    ["tint"] = new float[] { ((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f,
                        (color & 255) / 255f, style.Strength }
                }) : null;
            paint.ColorFilter = tint;
            canvas.SaveLayer(paint);
        }
        public void Dispose() => _canvas?.RestoreToCount(_saveCount);
    }

    private static readonly Lazy<SKTypeface> CaptionFace = new(() => SKTypeface.FromFamilyName(
        OperatingSystem.IsMacOS() ? "PingFang SC" : "Microsoft YaHei UI", SKFontStyle.Bold) ?? SKTypeface.Default);

    private static void DrawCaptions(Ink ink, float width, float height, AlphaTimeline alpha, double seconds)
    {
        foreach (var caption in alpha.Captions(seconds))
        {
            float x = caption.X * width, y = caption.Y * height;
            var lines = caption.Text.ReplaceLineEndings("\n").Split('\n');
            float step = caption.Size * 1.2f;
            var align = caption.Center ? SKTextAlign.Center : SKTextAlign.Left;
            if (caption.Center) { x += width / 2; y += (height - step * lines.Length) / 2; }
            var shadow = (uint)((caption.Color >> 24) * .85f) << 24;
            using var font = new SKFont(CaptionFace.Value, caption.Size) { Edging = SKFontEdging.Antialias };
            foreach (var line in lines)
            {
                float baseline = y + step / 2 - (font.Metrics.Ascent + font.Metrics.Descent) / 2;
                if (shadow != 0) ink.C.DrawText(line, x + 2, baseline + 2, align, font, ink.Color(shadow));
                ink.C.DrawText(line, x, baseline, align, font, ink.Color(caption.Color));
                y += step;
            }
        }
    }
}
