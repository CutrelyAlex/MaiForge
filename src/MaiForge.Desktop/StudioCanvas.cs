// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed class StudioCanvas : Control
{
    public Action<Ink, float, float>? Draw { get; set; }
    private WriteableBitmap? _buffer;

    public StudioCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        DetachedFromVisualTree += (_, _) => { _buffer?.Dispose(); _buffer = null; };
    }
    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = PixelSize.FromSize(Bounds.Size, scale);
        if (_buffer?.PixelSize != size)
        {
            _buffer?.Dispose();
            _buffer = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (var fb = _buffer.Lock())
        using (var surface = SKSurface.Create(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul), fb.Address, fb.RowBytes))
        using (var ink = new Ink(surface.Canvas))
        {
            surface.Canvas.Scale((float)scale);
            Draw?.Invoke(ink, (float)Bounds.Width, (float)Bounds.Height);
            surface.Canvas.Flush();
        }
        context.DrawImage(_buffer, new Rect(0, 0, size.Width, size.Height), new Rect(Bounds.Size));
    }
}

internal sealed class Ink(SKCanvas canvas) : IDisposable
{
    public SKCanvas C { get; } = canvas;
    internal PreviewRenderer? Preview { get; set; }
    internal SKColorFilter? NoteTint { get; set; }
    internal float NoteOpacity { get; set; } = 1;
    private readonly SKPaint _paint = new() { IsAntialias = true, StrokeCap = SKStrokeCap.Butt, StrokeJoin = SKStrokeJoin.Miter };
    private static readonly SKTypeface Face = SKTypeface.FromFamilyName(OperatingSystem.IsMacOS() ? "PingFang SC" : "Microsoft YaHei UI") ?? SKTypeface.Default;
    private readonly SKFont _font = new(Face, 12) { Edging = SKFontEdging.Antialias };
    public SKPaint Color(uint color, float stroke = 0)
    {
        _paint.Color = new SKColor(color < 0x1000000 ? color | 0xff000000 : color);
        _paint.StrokeWidth = stroke;
        _paint.Style = stroke == 0 ? SKPaintStyle.Fill : SKPaintStyle.Stroke;
        return _paint;
    }
    public void Ring(SKPoint p, float r, uint color, float stroke = 0) => C.DrawCircle(p, r, Color(color, stroke));
    public void Line(SKPoint a, SKPoint b, uint color, float width) => C.DrawLine(a, b, Color(color, width));
    public void Box(float x, float y, float w, float h, uint color, float corner = 0) =>
        C.DrawRoundRect(new SKRect(x, y, x + w, y + h), corner, corner, Color(color));
    public float TextWidth(string text, float size)
    {
        _font.Size = size;
        return _font.MeasureText(text);
    }
    public void Label(string text, SKPoint at, float size, uint color = 0xD7DEEB, SKTextAlign align = SKTextAlign.Center)
    {
        _font.Size = size;
        C.DrawText(text, at.X, at.Y + size * .35f, align, _font, Color(color));
    }
    public void Dispose() { _font.Dispose(); _paint.Dispose(); }
}
