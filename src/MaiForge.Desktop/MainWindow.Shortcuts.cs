// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Func<KeyEventArgs, bool>? _captureShortcut;

    private TabItem ShortcutPage(Dictionary<string, string>? saved, out Func<ShortcutMap> read,
        out Action reset, out Action endCapture)
    {
        var draft = new ShortcutMap(saved);
        var search = new TextBox
        {
            Tag = "shortcut-search", PlaceholderText = Tr("搜索命令或快捷键"),
            VerticalContentAlignment = VerticalAlignment.Center, Height = 34
        };
        AutomationProperties.SetName(search, Tr("搜索命令或快捷键"));
        var changed = new ToggleButton { Tag = "shortcut-changed", Content = Tr("仅看已修改"), Height = 34 };
        var message = Label("", 12, Palette.Danger);
        message.Tag = "shortcut-message";
        message.IsVisible = false;
        var list = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 4) };
        var scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var rows = new Dictionary<Shortcut, (Grid Row, Button Key, Button Clear, Button Reset)>();
        var sections = new List<(StackPanel Panel, Grid Grid, ShortcutDefinition[] Items)>();
        var empty = Label(Tr("没有匹配的快捷键"), 14, Palette.Muted);
        Shortcut active = Shortcut.None;
        var restore = Btn(Tr("重置快捷键"), Reset);
        restore.Tag = "shortcut-reset";
        var bar = Pair(search, Pair(changed, restore, "Auto,Auto"), "*,Auto");
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 12 };
        body.Children.Add(Section(bar, message));
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);
        var page = SettingTab(Tr("快捷键"),
            "M2,4 H22 V18 H2 Z M5,8 H7 M9,8 H11 M13,8 H15 M17,8 H19 M5,11 H7 M9,11 H11 M13,11 H15 M17,11 H19 M7,14 H17", body);
        void Notice(string? text = null, bool error = true)
        {
            message.Text = text;
            message.Foreground = error ? Palette.Danger : Palette.Secondary;
            message.IsVisible = !string.IsNullOrEmpty(text);
        }
        void Paint(Shortcut id)
        {
            var (_, key, clear, undo) = rows[id];
            string value = draft.Keys(id);
            bool recording = active == id;
            key.Content = recording ? Tr("请按键…") : value.Length > 0 ? value : Tr("未设置");
            key.FontSize = value.Length > 18 ? 11 : 13;
            key.Foreground = recording || draft.Customized(id) ? Palette.Accent : Palette.Text;
            key.Background = recording ? Palette.Tint : Palette.Input;
            key.BorderBrush = recording ? Palette.Accent : Palette.Edge;
            AutomationProperties.SetName(key, ShortcutMap.Title(id) + "  " + key.Content);
            clear.IsEnabled = value.Length > 0;
            undo.IsVisible = draft.Customized(id);
        }
        void Stop()
        {
            Notice();
            if (active == Shortcut.None) return;
            var old = active;
            active = Shortcut.None;
            _captureShortcut = null;
            Paint(old);
        }
        void Filter(bool top)
        {
            if (rows.Count == 0) return;
            var query = search.Text?.Trim() ?? "";
            bool any = false;
            foreach (var (panel, grid, items) in sections)
            {
                int n = 0;
                grid.RowDefinitions.Clear();
                foreach (var def in items)
                {
                    var row = rows[def.Id].Row;
                    bool match = changed.IsChecked != true || draft.Customized(def.Id);
                    match &= query.Length == 0 || Tr(def.Group).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        ShortcutMap.Title(def.Id).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        draft.Keys(def.Id).Contains(query, StringComparison.OrdinalIgnoreCase);
                    row.IsVisible = match;
                    if (!match) continue;
                    if (n % 2 == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    Grid.SetColumn(row, n % 2);
                    Grid.SetRow(row, n++ / 2);
                }
                panel.IsVisible = n > 0;
                any |= panel.IsVisible;
            }
            empty.IsVisible = !any;
            if (top) scroll.Offset = default;
        }
        void Reset()
        {
            Stop();
            draft = new();
            foreach (var id in rows.Keys) Paint(id);
            changed.IsChecked = false;
            search.Text = "";
            Filter(true);
        }
        void Assign(Shortcut id, ShortcutKey key)
        {
            var conflict = draft.Assign(id, key);
            if (conflict != Shortcut.None)
            {
                Notice(Fmt($"与「{ShortcutMap.Title(conflict)}」冲突，请先清除它的快捷键或换一个按键。"));
                return;
            }
            Stop();
            Paint(id);
            Filter(false);
        }
        void Capture(Shortcut id)
        {
            if (id == active) { Stop(); return; }
            Stop();
            active = id;
            Paint(id);
            rows[id].Key.Focus();
            Notice(Tr("按下新的快捷键，Esc 取消录入。"), false);
            _captureShortcut = e =>
            {
                if (e.Key == Key.Escape) { Stop(); return true; }
                if (e.Key == Key.Tab) { Stop(); return false; }
                if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or
                    Key.RightAlt or Key.LWin or Key.RWin) return true;
                var key = new ShortcutKey(e.Key, e.KeyModifiers);
                if (!key.Allowed) Notice(Tr("此按键已保留或不支持，请换一个按键。"));
                else Assign(id, key);
                return true;
            };
        }
        Button Small(string path, string hint, Action action, string tag)
        {
            var button = Btn("", action);
            button.Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(path), Width = 10, Height = 10, Stroke = Palette.Muted,
                StrokeThickness = 1.5, Stretch = Stretch.Uniform
            };
            button.Classes.Add("flat");
            button.Tag = tag;
            button.Width = 24;
            button.MinWidth = 0;
            button.Padding = default;
            ToolTip.SetTip(button, hint);
            AutomationProperties.SetName(button, hint);
            return button;
        }
        void Build()
        {
            if (rows.Count > 0) return;
            foreach (var group in ShortcutMap.Commands.GroupBy(cmd => cmd.Group))
            {
                var heading = Pair(SettingTitle(Tr(group.Key)), Rule(), "Auto,*");
                heading.ColumnSpacing = 12;
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 30, RowSpacing = 4 };
                var section = Section(heading, grid);
                section.Spacing = 7;
                sections.Add((section, grid, group.ToArray()));
                list.Children.Add(section);
                foreach (var def in group)
                {
                    var id = def.Id;
                    var key = Btn("", () => Capture(id));
                    key.Tag = "shortcut-" + id;
                    key.Height = 30;
                    key.MinHeight = 0;
                    key.CornerRadius = new(6);
                    key.Padding = new Thickness(3, 1);
                    key.HorizontalContentAlignment = HorizontalAlignment.Center;
                    key.LostFocus += (_, _) => { if (active == id) Stop(); };
                    var clear = Small("M2 2L12 12M12 2L2 12", Tr("清除快捷键"), () =>
                        { Stop(); Assign(id, default); }, "shortcut-clear-" + id);
                    var undo = Small("M1 1V6H6M1 6A6 6 0 1 1 2 11", Tr("恢复默认值") + "  " + def.Default.Display,
                        () => { Stop(); Assign(id, def.Default); }, "shortcut-reset-" + id);
                    var actions = Pair(clear, undo, "24,24");
                    actions.ColumnSpacing = 0;
                    var row = Pair(Label(Tr(def.Title), 13, Palette.Text), Pair(key, actions, "136,48"), "*,Auto");
                    rows[id] = (row, key, clear, undo);
                    Paint(id);
                    grid.Children.Add(row);
                }
            }
            list.Children.Add(empty);
            Filter(true);
        }
        body.AttachedToVisualTree += (_, _) => Build();
        body.DetachedFromVisualTree += (_, _) => Stop();
        search.TextChanged += (_, _) => { Stop(); Filter(true); };
        changed.IsCheckedChanged += (_, _) => { Stop(); Filter(true); };
        read = () => draft;
        reset = Reset;
        endCapture = Stop;
        return page;
    }

    private void RefreshShortcutTips()
    {
        void Tip(Control control, Shortcut id, string label, string? extra = null) =>
            ToolTip.SetTip(control, _shortcuts.Caption(id, Tr(label), "   ") + (extra == null ? "" : "    ·    " + Tr(extra)));
        Tip(Find, Shortcut.Find, "查找");
        Tip(PrevError, Shortcut.PreviousIssue, "上一个错误");
        Tip(NextError, Shortcut.NextIssue, "下一个错误");
        Tip(PrevWarning, Shortcut.PreviousIssue, "上一个无理");
        Tip(NextWarning, Shortcut.NextIssue, "下一个无理");
        Tip(EarlierWarning, Shortcut.PreviousIssue, "上一个无理");
        Tip(LaterWarning, Shortcut.NextIssue, "下一个无理");
        Tip(Fullscreen, Shortcut.Fullscreen, "全屏预览");
        Tip(Play, Shortcut.Play, "播放 / 暂停");
        Tip(MarkA, Shortcut.LoopA, "设循环起点");
        Tip(MarkB, Shortcut.LoopB, "设循环终点");
        Tip(BreakLock, Shortcut.BreakLock, "锁定绝赞", "按住 Ctrl 临时使用");
        Tip(ExLock, Shortcut.ExLock, "锁定保护套", "按住 Alt 临时使用");
        Tip(Record, Shortcut.Record, "实时录入", "播放时按 1–8 或点击框体，暂停时一起写入");
    }

    private string ShortcutHint(Shortcut id) => _shortcuts[id] == default ? "" : "   ·   " + _shortcuts.Caption(id, gap: "  ");
}
