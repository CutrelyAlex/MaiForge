// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;

namespace MaiForge.Desktop;

// Geometry and level atlas metrics follow MiaCode's maimai_banner template.
// Native coordinates include a 54 px shoulder above the 420 x 636 body.
internal sealed partial class CoverRenderer
{
    private readonly SKFont _cardFont;
    private SKImage? _cardImage, _backdrop, _jacketImage;
    private SKBitmap? _jacket;
    private CoverCard? _rendered;
    private int _reveal;
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private void DisposeCard()
    {
        _cardFont.Dispose();
        _cardImage?.Dispose();
        _backdrop?.Dispose();
        _jacketImage?.Dispose();
    }

    private SKImage Jacket(SKBitmap? bitmap)
    {
        if (!ReferenceEquals(bitmap, _jacket))
        {
            _jacket = bitmap;
            _backdrop?.Dispose();
            _backdrop = null;
            _jacketImage?.Dispose();
            _jacketImage = null;
            _rendered = null;
        }
        if (_jacketImage != null) return _jacketImage;
        if (bitmap != null) return _jacketImage = SKImage.FromBitmap(bitmap);
        using var stream = typeof(CoverRenderer).Assembly.GetManifestResourceStream("MaiForge.CoverPlaceholder.png");
        return _jacketImage = SKImage.FromEncodedData(stream);
    }

    private static SKRect Crop(SKImage image, float aspect)
    {
        float w = Math.Min(image.Width, image.Height * aspect), h = w / aspect;
        return SKRect.Create((image.Width - w) / 2, (image.Height - h) / 2, w, h);
    }

    private void DrawCardBackground(Ink ink, float width, float height, SKBitmap? jacket, CoverLayout layout)
    {
        var image = Jacket(jacket);
        if (layout.Blur)
        {
            if (_backdrop == null)
            {
                using var surface = SKSurface.Create(new SKImageInfo(320, 320));
                surface.Canvas.Clear(new SKColor(0xff0a0414));
                using var blur = SKImageFilter.CreateBlur(7, 7, SKShaderTileMode.Clamp);
                using var paint = new SKPaint { ImageFilter = blur };
                surface.Canvas.DrawImage(image, Crop(image, 1), SKRect.Create(320, 320), Smooth, paint);
                _backdrop = surface.Snapshot();
            }
            image = _backdrop;
        }
        ink.C.DrawImage(image, Crop(image, width / height), SKRect.Create(width, height), Smooth);
        ink.Box(0, 0, width, height, (uint)((100 - (layout.Brightness ?? 45)) * 255 / 100 << 24) | 0x0A0414);
    }

    private void DrawCard(Ink ink, float width, float height, CoverCard card, SKBitmap? jacket, bool shadow, bool overlay, int reveal = 19, bool right = false)
    {
        var image = Jacket(jacket);
        if (_rendered != card || _cardImage == null || reveal != _reveal)
        {
            // Reuse the composite during playback. Only the source jacket and chart data change its contents.
            using var surface = SKSurface.Create(new SKImageInfo(840, 1380));
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.Scale(2);
            surface.Canvas.Translate(0, 54);
            using var draw = new Ink(surface.Canvas);
            _reveal = reveal;
            PaintCard(draw, card, image);
            _cardImage?.Dispose();
            _cardImage = surface.Snapshot();
            _rendered = card;
        }
        float h = overlay ? Math.Min(height * .32f, width * .31f) : Math.Min(height * (width < height ? .94f : .85f), width * 690 / 420);
        float w = h * 420 / 690;
        float x = overlay ? height * .015f : (width - w) / 2;
        if (overlay && right) x = width - w - x;
        float y = overlay ? height * .015f : (height - h) / 2;
        if (shadow && reveal >= 10)
        {
            using var mask = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, h * .022f);
            using var paint = new SKPaint { MaskFilter = mask, Color = new SKColor(0xA0000000) };
            ink.C.DrawRoundRect(SKRect.Create(x + w * .04f, y + h * .1f, w * .92f, h * .89f), w * .04f, w * .04f, paint);
        }
        ink.C.DrawImage(_cardImage, SKRect.Create(x, y, w, h), Smooth);
    }

    private void PaintCard(Ink ink, CoverCard card, SKImage jacket)
    {
        var c = ink.C;
        var (key, atlas, outline) = card.Difficulty switch
        {
            "EASY" => ("EASY", "EASY", 0x69A6FFu),
            "BASIC" => ("BSC", "01", 0x78C85Au),
            "ADVANCED" => ("ADV", "02", 0xDCC548u),
            "EXPERT" => ("EXP", "03", 0xE35C50u),
            "Re:MASTER" => ("MST_Re", "05", 0xD548B6u),
            "UTAGE" => ("UTAGE", "UTAGE", 0xE29A46u),
            _ => ("MST", "04", 0x7A4FD1u)
        };
        void Part(string id, int x, int y, int w, int h)
        {
            using var part = SKImage.FromEncodedData(Path.Combine(LocalMedia.CoverAssets, "trackstart", "UI_TST_" + id + ".png"));
            if (part != null) c.DrawImage(part, SKRect.Create(x, y, w, h), Smooth);
        }
        void Label(string text, float x, float y, float size, float max, uint color, bool centered = false, uint stroke = 0)
        {
            if (text.Length == 0) return;
            _cardFont.Typeface = _face;
            if (_face != _fallback && !_cardFont.ContainsGlyphs(text)) _cardFont.Typeface = _fallback;
            _cardFont.Size = size;
            float width = _cardFont.MeasureText(text);
            if (width > max) _cardFont.Size *= max / width;
            _cardFont.MeasureText(text, out var bounds);
            y -= bounds.MidY;
            var alignment = centered ? SKTextAlign.Center : SKTextAlign.Left;
            if (stroke != 0) c.DrawText(text, x, y, alignment, _cardFont, ink.Color(stroke, 5));
            c.DrawText(text, x, y, alignment, _cardFont, ink.Color(color));
        }

        void Stage(int delay, float duration)
        {
            if (_reveal >= 19) return;
            float f = Math.Clamp((_reveal - delay) / duration, 0, 1);
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * f * f * (3 - 2 * f))) };
            c.SaveLayer(paint);
        }
        void EndStage() { if (_reveal < 19) c.Restore(); }
        Stage(0, 11);
        Part("MBase_" + key, 0, 0, 420, 636);
        EndStage();
        Stage(0, 12);
        ink.Box(51, 42, 320, 320, 0x15131E);
        c.DrawImage(jacket, Crop(jacket, 1), SKRect.Create(51, 42, 320, 320), Smooth);
        c.Save();
        if (!card.Deluxe) { c.Translate(420, 0); c.Scale(-1, 1); }
        Part("MBase_" + key + "_Tab", 0, -54, 420, 96);
        c.Restore();
        if (card.Deluxe) Part("Infoicon_DeluxeMode", 13, -49, 200, 64);
        else Part("Infoicon_StandardMode", 207, -49, 200, 64);
        c.DrawRect(SKRect.Create(52, 43, 318, 318), ink.Color(0, 2));
        EndStage();
        Stage(4, 11);
        Part("MBase_LV_" + key, 223, 307, 180, 112);
        if (!DrawLevel(c, card.Level, atlas))
            Label(card.Level.Length == 0 ? "?" : card.Level, 336, 387, 53, 112, 0xffffff, true, outline);
        EndStage();
        Stage(1, 11);
        Label(card.Title, 210, 448.5f, 27, 366, 0xFFFFFF, true);
        EndStage();
        Stage(4, 11);
        Label(card.Artist, 210, 490, 16, 366, 0xE8E4F5, true);
        EndStage();
        Stage(6, 12);
        ink.Box(26, 518, 244, 30, 0xDDD9D2, 4);
        ink.Ring(new(302, 551), 26, 0xDDD9D2);
        ink.Ring(new(369, 551), 26, 0xDDD9D2);
        EndStage();
        Stage(7, 12);
        Label("NOTES DESIGNER", 28, 584.5f, 16, 243, 0x244A78);
        Label(card.Designer.Length == 0 ? "—" : card.Designer, 28, 607, 19, 243, 0x365B84);
        Label("BPM " + card.Bpm, 302, 607.5f, 19, 100, 0x4F4F4F);
        EndStage();
    }

    private static bool DrawLevel(SKCanvas canvas, string level, string atlas)
    {
        if (level.Length is 0 or > 4 || level.Any(ch => ch != '+' && !char.IsAsciiDigit(ch))) return false;
        using var sheet = SKImage.FromEncodedData(Path.Combine(LocalMedia.CoverAssets, "lv_atlas", $"UI_NUM_MLevel_{atlas}.png"));
        if (sheet == null) return false;
        ReadOnlySpan<(int Left, int Width)> metrics = [(4,38),(8,27),(5,38),(3,38),(3,38),(4,37),(3,40),
            (5,38),(4,38),(4,38),(9,26),(0,48),(0,48),(0,48),(5,39)];
        var glyphs = new int[level.Length + 1];
        glyphs[0] = 14;
        int total = metrics[14].Width - 1;
        for (int i = 0; i < level.Length; i++)
        {
            int glyph = glyphs[i + 1] = level[i] == '+' ? 10 : level[i] - '0';
            total += metrics[glyph].Width - (i == 0 ? 0 : 2);
        }
        canvas.Save();
        canvas.Translate(335, 384);
        canvas.Scale(Math.Min(1, 132f / total));
        float x = -total / 2f;
        foreach (int glyph in glyphs)
        {
            var (inset, width) = metrics[glyph];
            var src = SKRect.Create(glyph % 4 * 48 + inset, glyph / 4 * 60, width, 60);
            canvas.DrawImage(sheet, src, SKRect.Create(x, -30, width, 60), Smooth);
            x += width - (glyph == 14 ? 1 : 2);
        }
        canvas.Restore();
        return true;
    }
}
