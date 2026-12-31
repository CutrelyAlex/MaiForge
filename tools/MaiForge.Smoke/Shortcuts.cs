// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;

internal partial class Program
{
    private static async Task CheckShortcuts(MainWindow window, Action<string, double> snapshot, double scale)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string method, params object[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(window)!;
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        var modal = Find<Grid>("ModalLayer");
        var field = Find<Control>("Field");
        T Tagged<T>(string id) where T : Control =>
            modal.GetVisualDescendants().OfType<T>().Single(c => c.Tag as string == "shortcut-" + id);
        void Click(string id) => Tagged<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Send(Key key, KeyModifiers mods = 0)
        {
            var ev = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods };
            window.RaiseEvent(ev);
            return ev.Handled;
        }
        void Require(bool ok, string reason) { if (!ok) throw new Exception("Shortcuts: " + reason); }
        var primary = ShortcutMap.Primary;
        var map = new ShortcutMap();
        Require(ShortcutMap.Commands.Select(c => c.Group).Distinct().SequenceEqual(
            ["制谱工具", "音符修饰", "录入与时间轴", "检查与其他", "Simai 编辑器", "播放与定位", "编辑", "工程"]), "command priority");
        foreach (var def in ShortcutMap.Commands)
        {
            Require(def.Default.Allowed && ShortcutKey.TryRead(def.Default.Serialize(), out var roundTrip) &&
                roundTrip == def.Default, "default key " + def.Id);
            var scope = def.Scope == ShortcutScope.Library ? ShortcutScope.Library : ShortcutScope.Editor;
            Shortcut Resolve(ShortcutKey k) => map.Resolve(new KeyEventArgs { Key = k.Symbol, KeyModifiers = k.Mods }, scope);
            Require(Resolve(def.Default) == def.Id, "default route " + def.Id);
            if (def.Alternative != default) Require(Resolve(def.Alternative) == def.Id, "alternate " + def.Id);
        }
        Require(map.Assign(Shortcut.Tap, new(Key.K, primary)) == Shortcut.SplitVideo &&
            map.Assign(Shortcut.LibrarySearch, new(Key.O, primary)) == Shortcut.Open, "scope conflicts");
        Require(map.Assign(Shortcut.Tap, new(Key.Z, primary | KeyModifiers.Shift)) == Shortcut.Redo, "alternate conflict");
        Require(map.Assign(Shortcut.Tap, default) == Shortcut.None &&
            map.Assign(Shortcut.Slide, new(Key.A)) == Shortcut.None &&
            map.Assign(Shortcut.Tap, new(Key.Q)) == Shortcut.None, "swap");
        map = new ShortcutMap(map.Save());
        Require(map[Shortcut.Tap].Symbol == Key.Q && map[Shortcut.Slide].Symbol == Key.A, "swapped keys persist");
        var invalid = new ShortcutMap(new() { ["Tap"] = "D", ["Slide"] = "nonsense", ["Wifi"] = "H", ["Old"] = "L" });
        Require(invalid.Save() == null, "invalid bindings fall back");
        Task Show() => (Task)Call("ShowPreferences", 5)!;
        var open = Show();
        await Task.Delay(160);
        var panel = (Border)modal.Children.Last();
        Require(panel.Bounds.Width <= window.Bounds.Width - 30 && panel.Bounds.Height <= window.Bounds.Height - 20 &&
            panel.Bounds.Width >= 1000 && panel.Bounds.Height >= 610, "dialog bounds " + panel.Bounds);
        var tabs = modal.GetVisualDescendants().OfType<TabControl>().Single();
        Require(tabs.SelectedIndex == 5 && ((TabItem)tabs.Items[0]!).Width == 136, "shortcut page and sidebar");
        Require(Tagged<Button>("Tap").Content as string == "A", "initial binding");
        snapshot("shortcut-settings", scale);
        Click("Tap");
        Send(Key.Q);
        Require(Tagged<TextBlock>("message").Text!.Contains("Slide") && Tagged<TextBlock>("message").IsVisible, "collision notice");
        Send(Key.D);
        Require(Tagged<TextBlock>("message").Text!.Contains("保留"), "hand drawing reserved");
        Send(Key.D3, primary);
        Require(Tagged<TextBlock>("message").Text!.Contains("保留"), "note input reserved");
        Send(Key.Escape);
        Require(!open.IsCompleted && Tagged<Button>("Tap").Content as string == "A", "Esc cancels only capture");
        Click("Tap");
        Send(Key.U);
        Require(Tagged<Button>("Tap").Content as string == "U", "capture");
        Click("clear-Hold");
        Require(Tagged<Button>("Hold").Content as string == "未设置", "clear");
        Click("reset-Hold");
        Require(Tagged<Button>("Hold").Content as string == "H", "single reset");
        var filter = Tagged<ToggleButton>("changed");
        filter.IsChecked = true;
        await Task.Delay(60);
        Require(Tagged<Button>("Tap").IsEffectivelyVisible && !Tagged<Button>("Hold").IsEffectivelyVisible, "modified only");
        filter.IsChecked = false;
        var search = Tagged<TextBox>("search");
        search.Text = new ShortcutKey(Key.K, primary).Display;
        await Task.Delay(80);
        Require(Tagged<Button>("LibrarySearch").IsEffectivelyVisible && Tagged<Button>("SplitVideo").IsEffectivelyVisible &&
            !Tagged<Button>("Tap").IsEffectivelyVisible, "search two contexts by binding");
        search.Text = "";
        await Task.Delay(70);
        Click("Chain"); Send(Key.F2);
        Click("Play"); Send(Key.F6);
        Click("LibrarySearch"); Send(Key.F7);
        Click("clear-Pan");
        Click("clear-Copy");
        Click("Find"); Send(Key.C, primary);
        Click("Undo"); Send(Key.F9);
        Click("Save"); Send(Key.S, primary | KeyModifiers.Alt);
        Click("Slide");
        tabs.SelectedIndex = 0;
        await Task.Delay(65);
        Require(Get<object?>("_captureShortcut") == null, "switching pages disarms capture");
        Get<Action>("_acceptSheet")();
        await open;
        var saved = new ShortcutMap(StudioSettings.Load().Shortcuts);
        Require(saved[Shortcut.Tap].Symbol == Key.U && saved[Shortcut.Pan] == default &&
            saved[Shortcut.Save] == new ShortcutKey(Key.S, primary | KeyModifiers.Alt), "saved settings");
        Require((ToolTip.GetTip(Find<Button>("Play")) as string)?.Contains("F6") == true, "play hint");
        var file = (MenuItem)Find<Menu>("Commands").Items[0]!;
        Require(file.Items.OfType<MenuItem>().Any(m => (m.Header as string)?.EndsWith(saved[Shortcut.Save].Display) == true), "file menu");
        field.Focus(); Send(Key.V); Send(Key.A);
        Require(Get<Tool>("_tool") == Tool.Select, "old key released");
        Send(Key.U);
        Require(Get<Tool>("_tool") == Tool.Tap, "new key works");
        Send(Key.G);
        Require(Get<Tool>("_tool") == Tool.Tap, "unassigned stays inactive");
        var code = Find<AvaloniaEdit.TextEditor>("Code");
        code.TextArea.Focus();
        Send(Key.V);
        Require(Get<Tool>("_tool") == Tool.Tap, "typing protected");
        Require(saved[Shortcut.Find] == new ShortcutKey(Key.C, primary) && !Send(Key.C, primary) &&
            !Send(Key.V, primary) && !Send(Key.Left, primary) && !modal.IsVisible, "text clipboard and navigation protected");
        Require(Send(Key.Z, primary) && Send(Key.F9), "Simai retains text history and accepts the custom undo key");
        field.Focus();
        Require(!Send(Key.Z, primary), "old undo shortcut released in chart editor");
        Send(Key.F2);
        Require(Get<object?>("_chain") != null, "chain command");
        Send(Key.Escape);
        Call("ShowLibrary");
        await Task.Delay(100);
        Send(Key.F7);
        Require(Find<Border>("LibraryHost").GetVisualDescendants().OfType<TextBox>().Any(t => t.IsKeyboardFocusWithin),
            "library search focused");
        Call("HideLibrary");
        open = Show();
        await Task.Delay(110);
        Click("reset");
        Get<Action>("_dismiss")();
        await open;
        Require(new ShortcutMap(StudioSettings.Load().Shortcuts)[Shortcut.Tap].Symbol == Key.U, "cancel discards reset");
        window.Width = 920; window.Height = 610;
        await Task.Delay(110);
        open = Show();
        await Task.Delay(140);
        snapshot("shortcut-compact", scale);
        Require(((Border)modal.Children.Last()).Bounds.Width < 920 && Tagged<Button>("Tap").Bounds.Width > 100,
            "minimum screen");
        Click("reset");
        Get<Action>("_acceptSheet")();
        await open;
        Require(StudioSettings.Load().Shortcuts == null, "default settings stored without overrides");
        field.Focus(); Send(Key.A);
        Require(Get<Tool>("_tool") == Tool.Tap, "defaults restored");
        Console.WriteLine($"Shortcuts OK: {ShortcutMap.Commands.Length} commands, scopes, conflicts, search, capture, persistence, focus and compact layout");
    }
}
