// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private async void Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (OperationCanceledException) { Info(Tr("已取消")); }
        catch (Exception ex) { Error(ex.Message); }
        finally { _busy = false; Layout.IsEnabled = true; }
    }
    private Action? _dismiss, _acceptSheet;
    private async Task<int> Sheet(string title, Control content, string[] actions, double width = 460,
        Func<int, bool>? accept = null, Control? footer = null,
        Action<Action<int>>? onOpen = null, bool primaryFirst = true, bool reverseButtons = false,
        double? pageHeight = null)
    {
        var signal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 16, Margin = new Thickness(22) };
        void Finish(int result)
        {
            if (accept?.Invoke(result) == false) return;
            signal.TrySetResult(result);
        }
        var close = Btn("×", () => Finish(0));
        close.Classes.Add("flat"); close.FontSize = 18; close.Width = 30;
        var header = Pair(Label(title, 18, Palette.Text), close, "*,Auto");
        body.Children.Add(header);
        // Paginated settings scroll each page independently so navigation and actions stay visible.
        var scroll = pageHeight == null ? new ScrollViewer { Content = content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } : null;
        var middle = scroll ?? content;
        Grid.SetRow(middle, 1);
        body.Children.Add(middle);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < actions.Length; ++i)
        {
            // Keep the action IDs and default action independent of the visual order.
            int choice = reverseButtons ? actions.Length - i : i + 1;
            var btn = Btn(actions[choice - 1], () => Finish(choice), primaryFirst && choice == 1);
            btn.Padding = new Thickness(14, 6);
            bar.Children.Add(btn);
        }
        Control bottom = footer == null ? bar : Pair(footer, bar, "*,Auto");
        Grid.SetRow(bottom, 2);
        body.Children.Add(bottom);
        var panel = new Border
        {
            Background = Palette.Panel,
            BorderBrush = Palette.Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Child = body,
            Focusable = true,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxHeight = Math.Max(300, Bounds.Height - 30),
            Width = Math.Min(width, Bounds.Width - 32)
        };
        if (pageHeight is double height)
        {
            panel.VerticalAlignment = VerticalAlignment.Stretch;
            panel.HorizontalAlignment = HorizontalAlignment.Stretch;
            panel.Margin = new Thickness(16, 12);
            panel.Width = double.NaN;
            panel.MaxWidth = width;
            panel.MaxHeight = height;
        }
        var old = _dismiss;
        var oldAccept = _acceptSheet;
        _acceptSheet = () => Finish(1);
        var prev = ModalLayer.Children.LastOrDefault();
        if (prev != null) prev.IsEnabled = false;
        Layout.IsEnabled = false;
        ModalLayer.IsVisible = true;
        ModalLayer.Children.Add(panel);
        _dismiss = () => Finish(0);
        panel.Focus();
        try
        {
            onOpen?.Invoke(Finish);
            return await signal.Task;
        }
        finally
        {
            ModalLayer.Children.Remove(panel);
            if (scroll != null) scroll.Content = null;
            else body.Children.Remove(content);
            _dismiss = old;
            _acceptSheet = oldAccept;
            if (prev != null) { prev.IsEnabled = true; prev.Focus(); }
            else { ModalLayer.IsVisible = false; Layout.IsEnabled = true; Field.Focus(); }
        }
    }
    private Task<int> Dialog(string title, Control[] controls, params string[] actions)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var c in controls) stack.Children.Add(c);
        return Sheet(title, stack, actions);
    }

    private async Task Help()
    {
        var notes = Section(
            Label(Tr("按住 D 在圆盘手绘。连续绘制时按退格撤回末段，Enter 确认，Esc 取消。")),
            Label(Tr("按 1–8 落键。Tap 下按 ↑ 或 ↓ 落键并切换下一键位。录入时暂停提交，Esc 放弃。")),
            Label(Tr("按住 Ctrl 添加绝赞，Alt 添加保护套。Shift 拖动连铺 Tap 或 Touch。Ctrl 单击增选。")),
            Label(Tr("滚轮平移时间轴，配合 Ctrl 缩放时间，Alt 调整轨道宽度，Shift 上下滚动。")),
            Label(Tr("右键标尺添加或移除标记，拖动可移动。右键蓝色变速点修改 BPM。")));
        foreach (var group in ShortcutMap.Commands.GroupBy(x => x.Group))
        {
            notes.Children.Add(Rule());
            notes.Children.Add(SettingTitle(Tr(group.Key)));
            foreach (var def in group)
            {
                string value = _shortcuts.Keys(def.Id);
                notes.Children.Add(Pair(Label(Tr(def.Title)), Label(value.Length > 0 ? value : Tr("未设置"), 13,
                    Palette.Accent), "*,200"));
            }
        }
        if (await Sheet(Tr("操作与快捷键"), notes, [Tr("快捷键设置"), Tr("关闭")], 640) == 1)
            await ShowPreferences(5);
    }

    private async Task Preferences()
    {
        TextBox Box(double value) => new() { Text = Num((decimal)value) };
        var speed = Box(_display.Speed);
        var touch = Box(_display.TouchSpeed);
        var star = Box(_display.StarLead);
        Avalonia.Automation.AutomationProperties.SetName(star, Tr("星星提前显示秒数"));
        var starHint = Label(Tr("−3 到 3 秒，支持小数。正数提前，负数延后，0 随流速自动计算。"), 12);
        bool ValidStar()
        {
            bool ok = TryNumber(star.Text, out var value)
                && value >= (decimal)Display.MinStarLead && value <= (decimal)Display.MaxStarLead;
            starHint.Foreground = ok ? Palette.Secondary : Palette.Danger;
            star.BorderBrush = ok ? Palette.Edge : Palette.Danger;
            return ok;
        }
        star.TextChanging += (_, _) => ValidStar();
        var picture = Box(-_offsetMs);
        var sound = Box(_answerDelayMs);
        var brightness = new VolumeBar { Minimum = 0, Maximum = 95, Value = _display.Brightness, Height = 28 };
        Control Level(VolumeBar bar)
        {
            var percent = Label($"{bar.Value:0}%");
            bar.PropertyChanged += (_, _) => percent.Text = $"{bar.Value:0}%";
            return Pair(bar, percent, "*,42");
        }
        Grid Item(string label, Control c) => Pair(Label(label), c, "174,*");
        var options = Section(
            Item(Tr("按键流速  ·  1–20"), speed), Item(Tr("触摸流速  ·  1–20"), touch),
            Item(Tr("星星提前显示 / 秒"), star), starHint,
            Item(Tr("画面延迟 / ms"), picture), Item(Tr("正解音延迟 / ms"), sound),
            Label(Tr("以原曲为基准，正数延后、负数提前。两项均仅影响实时预览。"), 12),
            Item(Tr("背景亮度"), Level(brightness)),
            Label(_art.SkinFolder == null ? Tr("当前使用内置矢量皮肤") : Tr("当前皮肤  ·  ") + SkinLabel(_art.SkinFolder), 12)
        );
        options.Spacing = 12;
        if (await Sheet(Tr("预览设置"), options, [Tr("应用"), Tr("取消")], accept: result =>
            {
                if (result != 1 || ValidStar()) return true;
                star.Focus();
                star.SelectAll();
                return false;
            }) != 1) return;
        double Read(TextBox box, double min, double max) => Math.Clamp((double)Number(box.Text), min, max);
        var next = _display with
        {
            Speed = Read(speed, 1, 20),
            TouchSpeed = Read(touch, 1, 20),
            StarLead = Read(star, Display.MinStarLead, Display.MaxStarLead),
            Brightness = (int)brightness.Value
        };
        (_offsetMs, _answerDelayMs) = (-Read(picture, -1000, 1000), Read(sound, -1000, 1000));
        SetDisplay(next);
        Restart();
        SavePreviewSettings();
    }
    private async Task Statistics()
    {
        var data = Chart.Notes.GroupBy(n => n.Kind).Select(g => $"{(g.Key == SimaiNoteKind.Slide ? Tr("星星") : g.Key.ToString())}    {g.Count()}");
        await Dialog(Tr("音符统计  ·  ") + Difficulty(_id), [Label(string.Join("\n", data)),
            Label(Fmt($"音符头 {Chart.Notes.Count}    星星分支 {Chart.Notes.Sum(n => n.Branches.Count)}\n绝赞 {Chart.Notes.Count(n => Notation.Flags(n.Token).HasFlag(NoteFlags.Break))}    EX {Chart.Notes.Count(n => Notation.Flags(n.Token).HasFlag(NoteFlags.Ex))}"))], Tr("关闭"));
    }
    private string _query = "";
    private async Task Search()
    {
        var query = new TextBox { Text = _query, PlaceholderText = Tr("音符写法、类型或 ID") };
        if (await Dialog(Tr("查找下一个音符"), [query], Tr("查找"), Tr("取消")) != 1) return;
        _query = query.Text?.Trim() ?? "";
        var list = Chart.Notes.Where(n => n.Token.Contains(_query, StringComparison.OrdinalIgnoreCase)
            || n.Kind.ToString().Equals(_query, StringComparison.OrdinalIgnoreCase)
            || (_query is "星星" or "スライド" && Notation.IsSlide(n)) || n.Id == _query).ToArray();
        if (list.Length == 0) { Info(Tr("未找到匹配音符")); return; }
        var index = (Array.FindIndex(list, n => _selected.Contains(n.Id)) + 1) % list.Length;
        SelectNotes([list[index]]); Seek((double)list[index].TimeSeconds);
        Info(Fmt($"匹配 {index + 1} / {list.Length}   ·   {list[index].Token}"));
    }
    private async Task AddDifficulty(bool copy)
    {
        BeforeEdit();
        string[] ids = Enumerable.Range(1, 20).Select(i => i.ToString()).Where(id => Doc.Difficulties.All(d => d.Id != id)).ToArray();
        if (ids.Length == 0) throw new InvalidOperationException(Tr("可在 Simai 文件中添加更高编号。"));
        int selected = Math.Max(0, Array.IndexOf(ids, "6"));
        var selector = Options(ids.Select(key => int.Parse(key) <= 7 ? key + "  " + Difficulty(key) : Difficulty(key)).ToArray(),
            selected, i => selected = i, columns: 3);
        if (await Dialog(copy ? Tr("复制当前难度为") : Tr("新增难度"), [selector], Tr("确定"), Tr("取消")) != 1) return;
        string id = ids[selected];
        ReplaceDocument(NoteActions.AddDifficulty(Doc, id, copy ? Body : $"({Num(Chart.Tempo.BpmAt(default))}){{16}}\nE"), Tr("新增难度 ") + id, id);
    }
    private async Task RemoveDifficulty()
    {
        FlushText();
        if (_transport.Running) Pause();
        if (Doc.Difficulties.Count == 1) throw new InvalidOperationException(Tr("请保留至少一个难度。"));
        string message = Drafts.ContainsKey(_id) ? Tr("将删除当前难度及其未修正的原文，可以撤销。")
            : Fmt($"将移除当前难度的 {Chart.Notes.Count} 个音符，可以撤销。");
        if (await Dialog(Tr("删除 ") + Difficulty(_id), [Label(message)], Tr("取消"), Tr("删除")) != 2) return;
        // The repair preview uses body-relative offsets. Remove only the original document span.
        var next = Doc.Reparse(NoteActions.RemoveDifficulty(Doc, SourceChart));
        _editor.Apply(next, [], Tr("删除难度"), _id);
        _draftRedo = null;
        Reload();
        Info(Tr("删除难度") + ShortcutHint(Shortcut.Undo));
    }
    private async Task ConnectSlides()
    {
        var notes = RequireNotes();
        var result = SlideEditing.Connect(notes, Chart.Tempo);
        if (await Dialog(Tr("合成 FESTiVAL 连续星星"), [Label(Fmt($"将 {notes.Length} 条星星合为一个星头，保留首段等待与各段滑动时长，移除中间的星头和间隔。")), Label(result.Token, 14, Palette.Accent)], Tr("合成"), Tr("取消")) == 1)
            Change(notes, [result], Tr("合成 FESTiVAL 星星"));
    }
}
