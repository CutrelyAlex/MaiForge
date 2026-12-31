// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckShapePreview(MainWindow window, Action<string> snapshot)
    {
        var panel = window.FindControl<StackPanel>("Inspector")!;
        var field = window.FindControl<StudioCanvas>("Field")!;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object? Call(string method, params object?[] args) => window.GetType().GetMethod(method, flags)!.Invoke(window, args);
        object? Read(string name) => window.GetType().GetField(name, flags)!.GetValue(window);
        SKPoint[][]? Preview() => (Read("_shapePreview") as (ComboBoxItem, SKPoint[][])?)?.Item2;
        // Send moves through the window's hit tester. Raising PointerEntered on a detached item would pass too.
        using var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var mouse = Activator.CreateInstance(typeof(MouseDevice), pointer)!;
        var root = typeof(TopLevel).GetProperty("InputRoot", flags | System.Reflection.BindingFlags.Public)!.GetValue(window)!;
        var process = root.GetType().GetMethod("HandleInput", flags | System.Reflection.BindingFlags.Public)!;
        ulong stamp = 0;
        void Input(Point at, RawPointerEventType kind = RawPointerEventType.Move) =>
            process.Invoke(root, [Activator.CreateInstance(typeof(RawPointerEventArgs), mouse, ++stamp, root, kind, at,
                kind == RawPointerEventType.LeftButtonDown ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None)]);
        int frames = 0;
        var draw = field.Draw!;
        field.Draw = (ink, w, h) => { frames++; draw(ink, w, h); };
        async Task<ComboBox> Open()
        {
            window.UpdateLayout();
            var box = panel.GetVisualDescendants().OfType<ComboBox>().Single(b => b.ItemCount >= 12);
            box.IsDropDownOpen = true;
            await Task.Delay(85);
            return box;
        }
        async Task<Point> Hover(ComboBox box, int i)
        {
            box.ScrollIntoView(i);
            window.UpdateLayout();
            var item = (ComboBoxItem)box.ContainerFromIndex(i)!;
            var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            int before = frames;
            Input(at);
            await Task.Delay(75);
            if (!item.IsPointerOver || frames == before || Preview() == null)
                throw new Exception($"No field redraw on hover: {item.Content}, {at}, hit={item.IsPointerOver}");
            return at;
        }
        void Cancel(ComboBox box)
        {
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            if (box.IsDropDownOpen || Preview() != null) throw new Exception("Escape left a preview");
            Input(new Point(10, 10));
        }
        foreach (var (alpha, token, part, expected) in new[]
        {
            (false, "2-6[8:3]", 0, "2p6[8:3]"),
            (true, "2-6[8:3]", 0, "2p6[8:3]"),
            (true, "B1-B4[4:1]", 0, "B1pB4[4:1]"),
            (false, "6>6[4:1]-2[4:1]*-1[4:1]-3[4:1]", 3, "6>6[4:1]-2[4:1]*-1[4:1]p3[4:1]"),
            (true, "1Q8K5[8:1]", 0, "1p5[8:1]"),
            (true, "1~[5-7[8:1]]", 0, "1~[5p7[8:1]]")
        })
        {
            var doc = SimaiDocument.Parse("&inote_5=(150){4}" + token + ",E", majdataAlpha:alpha);
            var editor = new SimaiDocumentEditor(doc);
            Call("ResetSong",editor,null,"Simai",null,null);
            Call("SelectNotes",new[]{doc.Difficulties.Single().Notes.Single()},true);
            window.UpdateLayout();
            if (part != 0) panel.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Slide.Part." + part)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var box = await Open();
            if (alpha)
            {
                int custom = box.ItemCount - 1;
                await Hover(box,custom);
                if (token.StartsWith("2-") && !Preview()!.Single().SequenceEqual(FieldGeometry.AlphaPreview("2CK6")))
                    throw new Exception("SlideCode preview did not use the new center node");
                if (token.StartsWith("B1"))
                {
                    await Hover(box,17);
                    if (!Preview()!.Single().SequenceEqual(FieldGeometry.AlphaPreview("B1>>B4")))
                        throw new Exception("Touch multi-loop geometry did not match");
                }
            }
            await Hover(box, 5);
            var route = Preview()!.Single();
            if (alpha && token.StartsWith("2-")) snapshot("alpha-shape-hover");
            await Hover(box, 6);
            if (route.SequenceEqual(Preview()!.Single())) throw new Exception("Switching p to q kept the old route");
            Input(new Point(10,10));
            if (Preview() != null) throw new Exception("Leaving the menu kept a preview");
            if (token.StartsWith("2-"))
            {
                await Hover(box,11);
                if (Preview() is not [_,_,_]) throw new Exception("Wifi needs three paths");
            }
            Cancel(box);
            if (editor.CanUndo || editor.Document.Text != doc.Text || editor.Selection == null)
                throw new Exception("Hover or cancellation changed the chart/selection");
            box = await Open();
            var click = await Hover(box,5);
            Input(click, RawPointerEventType.LeftButtonDown);
            Input(click, RawPointerEventType.LeftButtonUp);
            await Task.Delay(60);
            var chart = editor.Document.Difficulties.Single();
            if (Preview() != null || chart.Notes.Single().Token != expected ||
                !route.SequenceEqual(new Scene(chart).Notes.Single().Routes[part].Points))
                throw new Exception($"Preview did not match committed path: {token} -> {chart.Notes.Single().Token}");
            Call("History",false);
            if (editor.CanUndo || editor.Document.Text != doc.Text) throw new Exception("Expected one undo step");
            Console.WriteLine($"Shape preview and commit OK: alpha={alpha} {token}");
        }
        Call("SetTool", Tool.Slide);
        var placement = await Open();
        await Hover(placement,5);
        Cancel(placement);
        Call("StartChain");
        var chain = Read("_chain")!;
        Call("AddChainStep", chain, 2, 6, true, (NoteFlags)0, null);
        var next = await Open();
        await Hover(next,5);
        var expectedNext = new Scene(SimaiDocument.Parse("&inote_5=(150){4}6p2[4:1],E", majdataAlpha:true)
            .Difficulties.Single()).Notes.Single().Routes.Single().Points;
        if (!Preview()!.Single().SequenceEqual(expectedNext)) throw new Exception("Wrong next segment from key 6");
        Cancel(next);
        if (Read("_chain") != chain || (string)Call("ChainToken",chain)! != "2-6[4:1]")
            throw new Exception("Cancelling preview lost or altered a chain");
        Call("CancelGesture");
        field.Draw = draw;
        Console.WriteLine("Placement and chain preview OK");
    }

    private static async Task CheckCarrierEditor(MainWindow window, StackPanel rail, SimaiDocumentEditor editor,
        Func<Point,SKPoint> local, Action<string> snapshot)
    {
        var field = window.FindControl<Control>("Field")!;
        var panel = window.FindControl<StackPanel>("Inspector")!;
        void Press(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        void Type(string kind) => Press(panel.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Tag as string == "Carrier." + kind));
        var origin = new Point(field.Bounds.Width/2,field.Bounds.Height/2);
        var scale = 100 / (local(origin + new Vector(100,0)) - local(origin)).Length;
        void PointAt(SKPoint point, KeyModifiers mods = 0, bool right = false)
        {
            var p = field.TranslatePoint(origin + new Vector(point.X*scale,point.Y*scale),window)!.Value;
            var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(),PointerType.Mouse,true);
            var down = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
            field.RaiseEvent(new PointerPressedEventArgs(field,pointer,window,p,0,down,mods,1));
            field.RaiseEvent(new PointerReleasedEventArgs(field,pointer,window,p,1,new PointerPointProperties(0,
                right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased),mods,right ? MouseButton.Right : MouseButton.Left));
        }
        Press(rail.Children.OfType<ToggleButton>().Single(b => b.Tag as string == "Carrier"));
        Type("Hold");
        PointAt(FieldGeometry.Key(2));
        PointAt(FieldGeometry.Key(3)); // Adjacent keys cannot be joined by a straight path.
        if (editor.Document.Difficulties.Single().Notes.Count != 0) throw new Exception("Invalid carrier path committed");
        PointAt(FieldGeometry.Key(4,230),KeyModifiers.Shift);
        PointAt(default,right:true);
        PointAt(default,KeyModifiers.Shift);
        if (editor.Document.Difficulties.Single().Notes.Count != 0) throw new Exception("Shift committed a carrier too early");
        PointAt(FieldGeometry.Key(6));
        await Task.Delay(80);
        SimaiNote Current() => editor.Document.Difficulties.Single().Notes.Single();
        if (Current().Token != "2h[4:1]~[2CK6[4:1]]") throw new Exception("Carrier gesture: " + editor.Document.Text);
        Type("TouchHold");
        if (Current().Kind != SimaiNoteKind.TouchHold) throw new Exception("Carrier type switch");
        var fields = panel.GetVisualDescendants().OfType<TextBox>().Where(t => t.Tag as string == "Time.Value").ToArray();
        if (fields.Length != 2) throw new Exception("Carrier needs separate body and path times");
        fields[0].Text = "16:3";
        fields[0].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,Key = Key.Enter });
        await Task.Delay(80);
        if (Current().Token != "A2h[16:3]~[2CK6[4:1]]") throw new Exception("Carrier duration: " + Current().Token);
        snapshot("alpha-carrier");
        PointAt(FieldGeometry.Key(1));
        PointAt(default,KeyModifiers.Shift);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,Key = Key.Escape });
        PointAt(FieldGeometry.Key(3));
        PointAt(FieldGeometry.Key(7));
        if (!editor.Document.Difficulties.Single().Notes.Any(n => n.Token == "A3h[4:1]~[3-7[4:1]]"))
            throw new Exception("Carrier cancellation, remembered tool or direct path: " + editor.Document.Text);
        Console.WriteLine("Carrier placement, Shift node, right-click, properties, Esc and next path OK");
    }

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
