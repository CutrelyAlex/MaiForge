// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal enum CoverElement { Frame, Card, Text, Image, Jacket }
internal sealed record CoverLayer(CoverElement Kind, string Text = "", byte[]? Image = null, bool Visible = true,
    bool Locked = false, int X = 0, int Y = 0, int Scale = 100, int Opacity = 100, int Rotation = 0, bool Shadow = true,
    string Color = "FFFFFF");

internal sealed record CoverLayout(CoverLayer[] Layers, string Font = "", bool Transparent = false,
    string Mode = "", int? Brightness = null, bool Blur = true)
{
    public static CoverLayout Default => new([new(CoverElement.Card)]);
    public static CoverLayout FrameOnly => new([new(CoverElement.Frame)]);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesCard => Layers.Any(l => l.Kind == CoverElement.Card && l.Visible && l.Opacity > 0);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesFrame => Layers.Any(l => l.Kind == CoverElement.Frame && l.Visible && l.Opacity > 0);
}

// A preset is self-contained. No machine-specific paths, chart metadata or output destinations.
internal sealed record CoverPreset(CoverLayout Layout, int Size, int Version = 2)
{
    public const int MaxImages = 35 * 1024 * 1024;
    public static CoverPreset Read(string path, int sizes)
    {
        if (new FileInfo(path).Length <= 48 * 1024 * 1024 &&
            JsonSerializer.Deserialize<CoverPreset>(File.ReadAllBytes(path)) is { Version: 1 or 2, Layout: { } design } preset &&
            preset.Size >= 0 && preset.Size < sizes && design.Font is { Length: <= 200 } &&
            design.Mode is "" or "DX" or "SD" && design.Brightness is null or >= 0 and <= 95 &&
            design.Layers is { Length: > 0 and <= 32 } && design.Layers.All(l => l != null && Enum.IsDefined(l.Kind) &&
                l.X is >= -100 and <= 100 && l.Y is >= -100 and <= 100 && l.Scale is >= 5 and <= 300 &&
                l.Opacity is >= 0 and <= 100 && l.Rotation is >= -180 and <= 180 && l.Text is { Length: <= 1024 } &&
                l.Color is { Length: 6 } && l.Color.All(Uri.IsHexDigit) && (l.Kind == CoverElement.Image ? l.Image != null : l.Image == null)))
        {
            if (design.Layers.Sum(l => l.Image?.LongLength ?? 0) <= MaxImages)
            {
                // Only migrate the old factory stack. Keep user transforms, locks, and custom layers.
                if (preset.Version == 1 && design.Layers.SequenceEqual([new(CoverElement.Frame), new(CoverElement.Card)]))
                    design = design with { Layers = CoverLayout.Default.Layers };
                return new(design, preset.Size);
            }
        }
        throw new InvalidDataException(Tr("封面预设无效或过大。"));
    }

    public async Task Save(string path, bool replace = false)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this);
        if (bytes.Length > 48 * 1024 * 1024) throw new IOException(Tr("封面预设无效或过大。"));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, path, replace);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed record CoverCard(CoverLayout Layout, string Title, string Artist, string Difficulty, string Level,
    string Designer, int Notes, string Bpm, bool Deluxe);

internal sealed partial class CoverRenderer : IDisposable
{
    private readonly Dictionary<byte[], SKBitmap> _images = [];
    private readonly SKTypeface _face;
    private readonly SKTypeface _fallback;
    private readonly SKFont _font;
    private readonly SKPaint _text = new() { IsAntialias = true };
    public static readonly Lazy<string[]> Fonts = new(() => SKFontManager.Default.FontFamilies.Order().ToArray());
    public static bool Missing(string name) => name.Length > 0 && !Fonts.Value.Contains(name, StringComparer.OrdinalIgnoreCase);

    public CoverRenderer(CoverLayout layout)
    {
        _fallback = SKTypeface.FromFamilyName(OperatingSystem.IsMacOS() ? "PingFang SC" : "Microsoft YaHei UI") ?? SKTypeface.Default;
        _face = layout.Font.Length == 0 || Missing(layout.Font) ? _fallback : SKTypeface.FromFamilyName(layout.Font) ?? _fallback;
        _cardFont = new(_face, 16) { Edging = SKFontEdging.Antialias, Embolden = true, Subpixel = true };
        _font = new(_face, 12) { Edging = SKFontEdging.Antialias };
        try
        {
            if (layout.Layers.Sum(l => l.Image?.LongLength ?? 0) > CoverPreset.MaxImages)
                throw new IOException(Tr("封面预设无效或过大。"));
            long pixels = 0;
            foreach (var layer in layout.Layers)
            {
                if (layer.Image is not { } data || _images.ContainsKey(data)) continue;
                using var stream = new SKMemoryStream(data);
                using var codec = SKCodec.Create(stream);
                if (codec == null || (pixels += (long)codec.Info.Width * codec.Info.Height) > 48_000_000 ||
                    SKBitmap.Decode(codec) is not { } bitmap) throw new IOException(Tr("背景图片无法解码。"));
                _images[data] = bitmap;
            }
        }
        catch { Dispose(); throw; }
    }

    // Layout coordinates are percentages of the actual canvas. Frame and artwork
    // are composited for covers and intros only, never over the playing chart.
    public void Draw(Ink ink, float width, float height, CoverCard card, double time, SKBitmap? jacket, Action? frame = null, bool overlay = false, bool trailer = false)
    {
        var c = ink.C;
        var layout = card.Layout;
        float unit = height / 1080;
        if (!overlay && layout.UsesCard && !layout.UsesFrame && frame != null && !trailer)
            DrawCardBackground(ink, width, height, jacket, layout);
        if (trailer && !layout.UsesFrame) frame?.Invoke();
        foreach (var l in layout.Layers)
        {
            if (!l.Visible || l.Opacity == 0 || l.Kind == CoverElement.Frame && frame == null || overlay && l.Kind == CoverElement.Jacket) continue;
            c.Save();
            c.Translate(width * (.5f + l.X / 100f), height * (.5f + l.Y / 100f));
            c.RotateDegrees(l.Rotation);
            c.Scale(l.Scale / 100f);
            c.Translate(-width / 2, -height / 2);
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * l.Opacity / 100)) };
            if (l.Opacity != 100) c.SaveLayer(paint);
            switch (l.Kind)
            {
                case CoverElement.Frame:
                    c.ClipRect(SKRect.Create(width, height));
                    frame!();
                    break;
                case CoverElement.Card:
                    DrawCard(ink, width, height, card, jacket, l.Shadow, overlay || trailer);
                    break;
                case CoverElement.Image:
                case CoverElement.Jacket:
                    var bitmap = l.Image == null ? jacket : _images[l.Image];
                    if (bitmap != null)
                    {
                        float ratio = Math.Min(width / bitmap.Width, height / bitmap.Height);
                        float w = bitmap.Width * ratio, h = bitmap.Height * ratio;
                        c.DrawBitmap(bitmap, SKRect.Create((width - w) / 2, (height - h) / 2, w, h));
                    }
                    break;
                case CoverElement.Text:
                    Text(l.Text.Replace("{title}", card.Title).Replace("{artist}", card.Artist)
                        .Replace("{time}", MainWindow.Clock(time)).Replace("{notes}", card.Notes.ToString())
                        .Replace("{level}", card.Level).Replace("{difficulty}", card.Difficulty).Replace("{designer}", card.Designer),
                        width / 2, height / 2, 64, width * .94f, 0xff000000 | Convert.ToUInt32(l.Color, 16), true, l.Shadow);
                    break;
            }
            if (l.Opacity != 100) c.Restore();
            c.Restore();
        }

        void Text(string text, float x, float y, float size, float max, uint color, bool center = false, bool shadow = false)
        {
            if (text.Length == 0) return;
            _font.Typeface = _face;
            if (_face != _fallback && !_font.ContainsGlyphs(text)) _font.Typeface = _fallback;
            _font.Size = size * unit;
            float width = _font.MeasureText(text);
            if (width > max) _font.Size *= max / width;
            var align = center ? SKTextAlign.Center : SKTextAlign.Left;
            y += _font.Size * .34f;
            if (shadow)
            {
                _text.Color = new SKColor(0xB0000000);
                c.DrawText(text, x + 3 * unit, y + 4 * unit, align, _font, _text);
            }
            _text.Color = new SKColor(color);
            c.DrawText(text, x, y, align, _font, _text);
        }
    }

    public void Dispose()
    {
        foreach (var image in _images.Values) image.Dispose();
        DisposeCard();
        _text.Dispose();
        _font.Dispose();
        if (_face != _fallback) _face.Dispose();
        if (_fallback != SKTypeface.Default) _fallback.Dispose();
    }
}
