// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;

namespace MaiForge.Desktop;

internal sealed class VolumeBar : RangeBase
{
    private const double Edge = 6;
    private static readonly IBrush Track = Brush.Parse("#535866"), Fill = Brush.Parse("#65D8C1");
    static VolumeBar() => AffectsRender<VolumeBar>(ValueProperty, IsPointerOverProperty, IsFocusedProperty);

    public VolumeBar()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public override void Render(DrawingContext context)
    {
        double span = Math.Max(1, Bounds.Width - Edge * 2);
        double x = Edge + span * (Value - Minimum) / Math.Max(1, Maximum - Minimum), y = Bounds.Height / 2;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.FillRectangle(Track, new Rect(Edge, y - 1.5, span, 3), 1.5f);
        context.FillRectangle(Fill, new Rect(Edge, y - 1.5, x - Edge, 3), 1.5f);
        double radius = IsPointerOver || IsFocused ? 5 : 4;
        context.DrawEllipse(Brushes.White, null, new Point(x, y), radius, radius);
    }

    private void SetAt(PointerEventArgs e)
    {
        var fraction = (e.GetPosition(this).X - Edge) / Math.Max(1, Bounds.Width - Edge * 2);
        Value = Math.Round(Minimum + (Maximum - Minimum) * Math.Clamp(fraction, 0, 1));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        SetAt(e);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured == this) SetAt(e);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this) return;
        SetAt(e);
        e.Pointer.Capture(null);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        Value += e.Key is Key.Left or Key.Down ? -1 : 1;
        e.Handled = true;
    }
}
