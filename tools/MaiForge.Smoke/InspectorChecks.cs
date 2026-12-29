// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;

internal partial class Program
{
    private static void CheckNoisePositions(MainWindow window)
    {
        var inspector = window.FindControl<StackPanel>("Inspector")!;
        Button Find(string text) => inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text);
        var toggle = Find("＋ 位置");
        void Toggle()
        {
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        Toggle();
        var free = Find("A1");
        if (Find("E1").IsEnabled || Find("C").IsEnabled || !free.IsEnabled || !free.IsEffectivelyVisible)
            throw new Exception("Occupied noise zones were not excluded");
        Toggle();
        if (free.IsEffectivelyVisible) throw new Exception("Noise positions did not collapse");
        Toggle();
        if (Find("A1") != free || !free.IsEffectivelyVisible) throw new Exception("Noise positions rebuilt during toggle");
        Toggle();
        Console.WriteLine("Noise position availability and reuse OK");
    }

    private static async Task CheckStreamPicker(Button write, Func<Flyout> flyout, Func<int> current)
    {
        async Task<StackPanel> Show()
        {
            write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            return (StackPanel)flyout().Content!;
        }
        var box = await Show();
        flyout().Hide();
        if (await Show() != box) throw new Exception("Unchanged write picker rebuilt");
        box.Children.OfType<TextBox>().Single().Text = "@29";
        flyout().Hide();
        box = await Show();
        if (!string.IsNullOrEmpty(box.Children.OfType<TextBox>().Single().Text))
            throw new Exception("Write picker retained a search");
        var cleared = box.Children.OfType<TextBox>().Single();
        cleared.Text = "@37";
        cleared.Text = "";
        flyout().Hide();
        box = await Show();
        if (box.Children.OfType<TextBox>().Single() == cleared)
            throw new Exception("Write picker retained the cleared search's undo history");
        var list = box.GetVisualDescendants().OfType<ItemsControl>().First();
        var scroll = list.FindAncestorOfType<ScrollViewer>()!;
        var count = list.GetVisualDescendants().OfType<Button>().Count();
        if (list.ItemCount != 64 || count is 0 or >= 64) throw new Exception($"Expected a virtualized list, got {count}/{list.ItemCount}");
        scroll.Offset = new Vector(0, scroll.Extent.Height);
        await Task.Delay(80);
        var last = list.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is 64);
        if (!last.IsEffectivelyEnabled) throw new Exception("Cannot select a future write stream");
        last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (current() != 64) throw new Exception("Last stream not selectable");
        foreach (int id in new[] { 37, 0 })
        {
            var search = (await Show()).Children.OfType<TextBox>().Single();
            search.Text = "@" + id;
            search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            if (current() != id) throw new Exception("Stream search failed for " + id);
        }
        Console.WriteLine($"Stream list, last entry, exact number and main OK ({count}/64 realized)");
    }

    private static async Task CheckInspectorScroll(MainWindow window)
    {
        var view = window.FindControl<ScrollViewer>("InspectorScroll")!;
        var inspector = window.FindControl<StackPanel>("Inspector")!;
        view.Height = 190;
        view.Offset = default;
        try
        {
            await Task.Delay(110);
            window.UpdateLayout();
            var bar = view.GetVisualDescendants().OfType<ScrollBar>().Single(b =>
                b.Orientation == Avalonia.Layout.Orientation.Vertical && b.FindAncestorOfType<ScrollViewer>() == view);
            if (view.Extent.Height <= view.Viewport.Height || !bar.IsEffectivelyVisible || bar.AllowAutoHide)
                throw new Exception("Clipped inspector has no persistent scrollbar");
            var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
            var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
            if (window.InputHitTest(start) is not Control target || target != thumb && !target.GetVisualAncestors().Contains(thumb))
                throw new Exception($"Inspector thumb cannot be dragged at {start} ({window.InputHitTest(start)}, bar={bar.Bounds}, thumb={thumb.Bounds}, view={view.Bounds})");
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
