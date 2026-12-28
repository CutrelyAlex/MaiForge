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
        var matrix = Camera(effect, width / scale, height / scale, rotate);
        canvas.Concat(in matrix);
    }

    internal static SKMatrix Camera(AlphaFrame effect, float width, float height, bool rotate)
    {
        SKMatrix matrix = SKMatrix.CreateTranslation(effect.X * width, -effect.Y * height)
            .PreConcat(SKMatrix.CreateScale(effect.Scale, effect.Scale));
        if (rotate) matrix = matrix.PreConcat(SKMatrix.CreateRotationDegrees(-effect.Rotation));
        if (rotate && effect.Flip is { } angle) matrix = Reflection(angle).PreConcat(matrix);
        if (effect.FullFlip is { } full) matrix = Reflection(full).PreConcat(matrix);
        return matrix;
    }

    private static SKMatrix Reflection(float angle) => SKMatrix.CreateRotationDegrees(-2 * angle)
        .PreConcat(SKMatrix.CreateScale(1, -1));

    private static void DrawTransformedPv(SKCanvas canvas, float width, float height, SKBitmap? background, AlphaFrame effect)
    {
        canvas.DrawRect(0, 0, width, height, BackdropPaint);
        canvas.Save();
        canvas.Translate(width * .5f, height * .5f);
        if (effect.FullFlip is { } angle)
        {
            var matrix = Reflection(angle);
            canvas.Concat(in matrix);
        }
        canvas.Translate(effect.PvX * width, -effect.PvY * height);
        canvas.RotateDegrees(-effect.PvRotation);
        canvas.Translate(-width * .5f, -height * .5f);
        DrawBackdrop(canvas, width, height, background);
        canvas.Restore();
    }

    // Keep the dark centre and neutral highlights of the user's existing skin.
    private static readonly Lazy<SKRuntimeEffect> Colorize = new(() => SKRuntimeEffect.CreateColorFilter("""
        uniform float4 tint;
        half4 main(half4 c) {
            half lo = min(c.r, min(c.g, c.b)), hi = max(c.r, max(c.g, c.b));
            return half4(mix(c.rgb, half3(lo) + half3(tint.rgb) * (hi - lo), half(tint.a)), c.a);
        }
        """, out var error) ?? throw new InvalidOperationException(error));

    internal readonly struct AlphaLayer : IDisposable
    {
        private readonly SKCanvas? _canvas;
        private readonly Ink? _ink;
        private readonly SKColorFilter? _tint;
        private readonly int _saveCount;

        public AlphaLayer(Ink ink, SKPoint anchor, AlphaStyle style, float bounds = 180, bool single = false)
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
            _ink = ink;
            _tint = ink.NoteTint = style.Rgb is uint color && style.Strength > 0 ?
                Colorize.Value.ToColorFilter(new SKRuntimeEffectUniforms(Colorize.Value)
                {
                    ["tint"] = new float[] { ((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f,
                        (color & 255) / 255f, style.Strength }
                }) : null;
            // Apply tint while sampling a sprite. Allocating a surface for every
            // arrow, invisible carrier or single translucent tap stalls CPU rendering.
            if (style.Opacity >= 1 || single) { ink.NoteOpacity = style.Opacity; return; }
            canvas.ClipRect(SKRect.Create(anchor.X - bounds, anchor.Y - bounds, bounds * 2, bounds * 2));
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * style.Opacity)) };
            canvas.SaveLayer(paint);
        }
        public void Dispose()
        {
            if (_ink != null) { _ink.NoteTint = null; _ink.NoteOpacity = 1; }
            _tint?.Dispose();
            _canvas?.RestoreToCount(_saveCount);
        }
    }

    private static readonly Lazy<SKTypeface> CaptionFace = new(() => SKTypeface.FromFamilyName(
        OperatingSystem.IsMacOS() ? "PingFang SC" : "Microsoft YaHei UI", SKFontStyle.Bold) ?? SKTypeface.Default);

    // MajdataViewAlpha DisplayTimelineController.ResolveSubtitleFont, using the installed
    // fonts on this machine. File fonts live in the project's shared artwork lease.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<SKTypeface>> CaptionFamilies = new();
    private static SKTypeface CaptionFont(Artwork art, string key)
    {
        if (art.AlphaFonts.TryGetValue(key, out var face)) return face;
        if (key is "" or "Default" || Path.HasExtension(key)) return CaptionFace.Value;
        return CaptionFamilies.GetOrAdd(key, name => new Lazy<SKTypeface>(() =>
        {
            string[] choices = name switch
            {
                "CascadiaMono" => ["Cascadia Mono", "JetBrains Mono", "Cascadia Code", "Consolas"],
                "CascadiaCode" => ["Cascadia Code", "Consolas"],
                "MicrosoftYaHei" => ["Microsoft YaHei UI", "Microsoft YaHei"],
                "NotoSansSC" => ["Noto Sans SC", "Noto Sans CJK SC"],
                "SimSun" => ["NSimSun", "SimSun"],
                "DengXian" => ["DengXian", "Microsoft YaHei UI"],
                "NotoSerifSC" => ["Noto Serif SC", "SimSun"],
                "GlobalMonospace" => ["Global Monospace", "Consolas"],
                "Aileron" or "Allerta" => [name],
                _ => []
            };
            foreach (var family in choices)
                if (SKFontManager.Default.MatchFamily(family) is { } match) return match;
            return CaptionFace.Value;
        })).Value;
    }

    private static void DrawCaptions(Ink ink, float width, float height, AlphaTimeline alpha, double seconds, Artwork art)
    {
        foreach (var caption in alpha.Captions(seconds))
        {
            float x = caption.X * width, y = caption.Y * height;
            var lines = caption.Text.ReplaceLineEndings("\n").Split('\n');
            float step = caption.Size * 1.2f;
            var align = caption.Center ? SKTextAlign.Center : SKTextAlign.Left;
            if (caption.Center) { x += width / 2; y += (height - step * lines.Length) / 2; }
            var shadow = (uint)((caption.Color >> 24) * .85f) << 24;
            using var font = new SKFont(CaptionFont(art, caption.Font), caption.Size) { Edging = SKFontEdging.Antialias };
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
