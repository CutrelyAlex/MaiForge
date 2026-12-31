// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Core;
using MaiForge.Desktop;

internal partial class Program
{
    private static async Task CheckWorkspace(MainWindow w, Action<string, double> snapshot, double scale,
        Action<Control, Point, Point, int> gesture)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        T Find<T>(string name) where T : Control => w.FindControl<T>(name)!;
        void Require(bool ok, string label) { if (!ok) throw new Exception("Workspace " + label); }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Drag(string name, Point target)
        {
            var grip = Find<Border>(name);
            gesture(grip, new(5, 5), grip.PointToClient(w.PointToScreen(target)), 1);
        }
        void Double(string name) => gesture(Find<Border>(name), new(4, 5), new(4, 5), 2);
        var code = Find<AvaloniaEdit.TextEditor>("Code");
        var inspector = Find<Border>("InspectorPane");
        var board = Find<Border>("PlayfieldPane");
        var timeline = Find<Control>("Timeline");
        var rail = Find<StackPanel>("Rail");
        Require(inspector.Bounds.X < board.Bounds.X && board.Bounds.X < Find<Border>("CodePane").Bounds.X, "default pane order");
        Require(rail.Orientation == Avalonia.Layout.Orientation.Horizontal && rail.Children.Count(c => c.IsVisible) == 9, "tool row");
        void CheckTools()
        {
            foreach (var tool in rail.Children.Where(c => c.IsVisible).Append(Find<Control>("BreakLock")).Append(Find<Control>("ExLock")))
            {
                var center = tool.TranslatePoint(new Point(tool.Bounds.Width / 2, tool.Bounds.Height / 2), w)!.Value;
                var hit = w.InputHitTest(center) as Visual;
                Require(hit != null && (hit == tool || hit.GetVisualAncestors().Contains(tool)),
                    $"tool hit target {ToolTip.GetTip(tool)} at {center}, actual {hit} {hit?.GetVisualParent()} {hit?.GetVisualParent()?.GetVisualParent()}");
            }
        }
        // Practice just replaced the library. Wait for the first hit-test scene containing the rail.
        for (int i = 0; i < 30; i++)
        {
            var center = rail.TranslatePoint(new Point(rail.Bounds.Width / 2, rail.Bounds.Height / 2), w)!.Value;
            if (w.InputHitTest(center) is Visual hit && rail.IsVisualAncestorOf(hit)) break;
            await Task.Delay(20);
        }
        CheckTools();
        Require(!Find<ScrollBar>("LaneScroll").IsVisible, "all ten default key lanes");
        Call("SelectTab", 0);
        await Task.Delay(80);
        snapshot("workspace-slide", scale);
        Call("SelectTab", 2);
        await Task.Delay(100);
        snapshot("workspace-forge", scale);
        var title = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>().First();
        string original = title.Text!;
        title.Text = "折光练习 · Draft";
        async Task Theme(int index)
        {
            var task = (Task)Call("StudioPreferences")!;
            await Task.Delay(100);
            var panel = Find<Grid>("ModalLayer");
            var choice = panel.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Tag as string == "appearance-" + index);
            choice.IsChecked = true;
            Click(choice);
            if (index == 2) snapshot("workspace-appearance", scale);
            Click(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "应用"));
            await task;
            await Task.Delay(90);
            Require((int)StudioSettings.Load().Appearance == index, "persist theme " + index);
            var zones = Find<ToggleButton>("ZoneMenu");
            zones.IsChecked = true;
            w.UpdateLayout();
            var track = Find<CheckBox>("Judgement").GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Track");
            Require(track.Background == Palette.Primary, "live switch brush " + index);
            snapshot("workspace-switches-" + index, scale);
            zones.IsChecked = false;
        }
        await Theme(1);
        Require(title.Text == "折光练习 · Draft" && title.IsAttachedToVisualTree(), "retain form");
        title.Text = original;
        await Task.Delay(60);
        snapshot("workspace-black", scale);
        await Theme(2);
        snapshot("workspace-mist", scale);
        await Theme(0);
        var chart = (SimaiDifficulty)typeof(MainWindow).GetProperty("Chart", flags)!.GetValue(w)!;
        Call("SelectNotes", chart.Notes.Skip(4).Take(12).ToArray(), true);
        Call("SelectTab", 1);
        Click(Find<StackPanel>("Inspector").GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "变换"));
        await Task.Delay(70);
        snapshot("workspace-batch", scale);
        Call("FocusPractice");
        Call("SelectTab", 2);
        var layout = Find<Menu>("Commands").Items.OfType<MenuItem>().Single(i => i.Header as string == "视图")
            .Items.OfType<MenuItem>().Single(i => i.Header as string == "布局");
        var toolMenu = layout.Items.OfType<MenuItem>().Single(i => i.Header as string == "快捷工具栏");
        void ToolbarMode(int mode) => ((MenuItem)toolMenu.Items[mode]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var bar = Find<Border>("ToolsPane");
        var workspace = Find<Grid>("Workspace");
        var windowLayout = Find<Grid>("Layout");
        Drag("ToolGrip", new(70, 90));
        await Task.Delay(70);
        Require(bar.Parent == windowLayout && bar.VerticalAlignment == Avalonia.Layout.VerticalAlignment.Top, "window top");
        CheckTools();
        Drag("ToolGrip", new(600, 670));
        await Task.Delay(70);
        Require(bar.Parent == windowLayout && bar.VerticalAlignment == Avalonia.Layout.VerticalAlignment.Bottom, "window bottom");
        CheckTools();
        Drag("ToolGrip", new(620, 145));
        await Task.Delay(70);
        Require(bar.Parent == Find<Grid>("BoardGrid") && bar.VerticalAlignment == Avalonia.Layout.VerticalAlignment.Top, "board top");
        CheckTools();
        ToolbarMode(1);
        await Task.Delay(90);
        Require(bar.Parent == workspace && bar.Bounds.Right <= inspector.Bounds.Left, "rail on far left");
        Drag("ToolGrip", new(inspector.Bounds.Right + 10, 175));
        await Task.Delay(90);
        Require(bar.Bounds.Left >= inspector.Bounds.Right && bar.Bounds.Right <= board.Bounds.Left, "rail after inspector");
        CheckTools();
        Drag("ToolGrip", new(-48, 190));
        await Task.Delay(90);
        Require(TopLevel.GetTopLevel(rail) != w, "floating rail");
        Drag("ToolGrip", new(17, 150));
        await Task.Delay(90);
        Require(TopLevel.GetTopLevel(rail) == w && bar.Bounds.Right <= inspector.Bounds.Left, "redock rail");
        Drag("CodeGrip", new(50, 180));
        Drag("TimelineGrip", new(450, 93));
        await Task.Delay(130);
        Require(rail.Orientation == Avalonia.Layout.Orientation.Vertical && inspector.Bounds.X > board.Bounds.X, "swap and pin");
        Require(timeline.TranslatePoint(default, w)!.Value.Y < board.TranslatePoint(default, w)!.Value.Y, "timeline top");
        CheckTools();
        snapshot("workspace-rearranged", scale);
        var text = code.Text;
        code.CaretOffset = 3;
        Drag("CodeGrip", new(-40, 230));
        await Task.Delay(120);
        Require(TopLevel.GetTopLevel(code) is Window && TopLevel.GetTopLevel(code) != w && code.CaretOffset == 3 && code.Text == text, "pop out Simai");
        var floating = (Window)TopLevel.GetTopLevel(code)!;
        code.Text = text + " ";
        Require(code.Text == text + " " && (bool)typeof(MainWindow).GetField("_pendingText", flags)!.GetValue(w)!, "detached editor accepts changes");
        code.Text = text;
        Call("FlushText");
        var modal = (Task)Call("StudioPreferences")!;
        await Task.Delay(80);
        Require(!floating.IsEnabled, "modal disables separate editor");
        Click(Find<Grid>("ModalLayer").GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "取消"));
        await modal;
        Require(floating.IsEnabled && code.Text == text, "resume separate editor");
        Call("SaveLayout");
        Call("SetPreview", true);
        await Task.Delay(80);
        Require(w.OwnedWindows.Count == 0 && !code.IsEffectivelyVisible, "preview isolation");
        Call("SetPreview", false);
        await Task.Delay(90);
        Require(w.OwnedWindows.Count == 1 && code.Text == text, "restore on edit");
        ((Window)TopLevel.GetTopLevel(code)!).Close();
        await Task.Delay(90);
        Require(TopLevel.GetTopLevel(code) == w && code.Text == text, "dock on close");
        Call("ResetLayoutNow");
        Call("LoadLayout");
        await Task.Delay(110);
        Require(w.OwnedWindows.Count == 1 && rail.Orientation == Avalonia.Layout.Orientation.Vertical, "startup workspace");
        Drag("CodeGrip", new(w.Bounds.Right - 60, 410));
        await Task.Delay(100);
        Require(TopLevel.GetTopLevel(code) == w && code.Text == text && Find<Border>("CodePane").Bounds.Left > board.Bounds.Left,
            "drag from separate editor to the right");
        Call("ResetLayoutNow");
        await Task.Delay(100);
        foreach (var (name, control) in new[] { ("InspectorGrip", (Control)inspector), ("FieldGrip", board), ("TimelineGrip", timeline) })
        {
            Double(name);
            await Task.Delay(85);
            Require(TopLevel.GetTopLevel(control) != w, "detach " + name);
            Call("SetPreview", true);
            await Task.Delay(65);
            Require(TopLevel.GetTopLevel(board) == w && board.IsEffectivelyVisible, "board in final preview");
            Call("SetPreview", false);
            await Task.Delay(75);
            ((Window)TopLevel.GetTopLevel(control)!).Close();
            Require(TopLevel.GetTopLevel(control) == w, "return " + name);
        }
        Call("OpenExport");
        await Task.Delay(170);
        Require(Find<Border>("ExportHost").Bounds.Left < board.Bounds.Left, "left export panel");
        var video = ExportTool(w, "video");
        Click(video);
        await Task.Delay(150);
        var opening = Find<Border>("ExportPane").GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "片头");
        opening.IsChecked = true;
        Click(opening);
        w.UpdateLayout();
        var intro = Find<Border>("ExportPane").GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "经典片头");
        intro.IsChecked = true;
        Click(intro);
        await Task.Delay(100);
        snapshot("workspace-export", scale);
        Drag("ExportGrip", new(w.Bounds.Right - 50, 140));
        await Task.Delay(85);
        Require(Find<Border>("ExportHost").Bounds.Left > board.Bounds.Left, "dock output on right");
        Double("ExportGrip");
        await Task.Delay(85);
        Require(TopLevel.GetTopLevel(Find<Border>("ExportPane")) != w, "detach output");
        Call("CloseExport");
        Call("ResetLayoutNow");
        w.Width = 920;
        w.Height = 610;
        await Task.Delay(125);
        snapshot("workspace-compact", scale);
        Require(w.OwnedWindows.Count == 0 && code.Text == text && timeline.IsEffectivelyVisible, "all editors restored");
        Console.WriteLine("Workspace appearances, gestures, floating windows and preview round-trip OK");
    }
}
