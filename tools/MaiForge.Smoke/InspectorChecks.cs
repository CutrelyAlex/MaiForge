// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Desktop;

internal partial class Program
{
    private static async Task CheckInspectorScroll(MainWindow window)
    {
        var view = window.FindControl<ScrollViewer>("InspectorScroll")!;
        var inspector = window.FindControl<StackPanel>("Inspector")!;
        view.Height = 190;
        view.Offset = default;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var bar = view.GetVisualDescendants().OfType<ScrollBar>().Single(b =>
                b.Orientation == Avalonia.Layout.Orientation.Vertical && b.FindAncestorOfType<ScrollViewer>() == view);
            if (view.Extent.Height <= view.Viewport.Height || !bar.IsEffectivelyVisible || bar.AllowAutoHide)
                throw new Exception("Clipped inspector has no persistent scrollbar");
            var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
            var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
            if (window.InputHitTest(start) is not Control target || target != thumb && !target.GetVisualAncestors().Contains(thumb))
                throw new Exception("Inspector thumb cannot be dragged");
            var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            var end = start + new Vector(0, bar.Bounds.Height);
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, window, start, 0, down, 0, 1));
            thumb.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, thumb, pointer, window, end, 1, down, 0));
            thumb.RaiseEvent(new PointerReleasedEventArgs(thumb, pointer, window, end, 2,
                new PointerPointProperties(0, PointerUpdateKind.LeftButtonReleased), 0, MouseButton.Left));
            window.UpdateLayout();
            var last = inspector.Children.Last(c => c.IsVisible);
            if (view.Offset.Y < view.Extent.Height - view.Viewport.Height - 1 ||
                last.TranslatePoint(new Point(0, last.Bounds.Height), view)!.Value.Y > view.Viewport.Height + 1)
                throw new Exception($"Drag did not reveal final row: {view.Offset} / {view.Extent} / {view.Viewport}");
            double before = view.Offset.Y;
            var point = view.TranslatePoint(new Point(view.Viewport.Width / 2, view.Viewport.Height - 22), window)!.Value;
            var hit = (Control)window.InputHitTest(point)!;
            hit.RaiseEvent(new PointerWheelEventArgs(hit, pointer, window, point, 3,
                new PointerPointProperties(0, PointerUpdateKind.Other), 0, new Vector(0, 1)));
            if (view.Offset.Y >= before) throw new Exception("Cannot scroll back over inspector controls");
            Console.WriteLine("Inspector drag and wheel OK");
        }
        finally
        {
            view.Offset = default;
            view.ClearValue(Control.HeightProperty);
            window.UpdateLayout();
        }
    }
}
