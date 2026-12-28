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
        Action<Action<int>>? onOpen = null, bool primaryFirst = true, bool reverseButtons = false)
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
        var scroll = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);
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
            scroll.Content = null;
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

    private async Task Help() => await Dialog(Tr("制谱快捷键"), [
        Label(Tr("V 选择    A Tap    H Hold    Q Slide    W Wifi\nT Touch    R Touch Hold    E 擦除    G 平移")),
        Label(Tr("按住 Ctrl 添加绝赞，Alt 添加保护套。Ctrl+B / Ctrl+E 锁定两种标记。B / X 转换选区，S 切换星星绝赞，F 烟花，J / K 星头，M 伪双押。")),
        Label(Tr("1–8 落键后前进。左右移动播放头，Ctrl + 左右移动选区。圆盘拖动或点两次画星星。Ctrl + 单击增选，时间轴拖框，拖尾端改时长。")),
        Label(Tr("按住 D 在圆盘手绘，松手识别标准路径。C 连续绘制星星，依次点击起点和终点。右键或退格撤回末段，Enter 确认，Esc 取消。F8 / Shift+F8 跳转下一个 / 上一个 Simai 错误。")),
        Label(Tr("Ctrl+R 实时录入，按 1–8 或点击圆盘，空格提交整次录入，Esc 放弃。Shift 拖动可在时间轴连铺 Tap 或 Touch，也可在圆盘连铺 Touch。长条松手定头，再次单击定尾。右键或 Esc 取消。")),
        Label(Tr("空格播放，F11 全屏，[ 和 ] 定循环。P 切换标记，右键或双击空白标尺添加标记，拖动移动，再次右键移除。录入旁的磁铁控制紫色标记吸附。悬停蓝色变速点查看 BPM，右键修改。时间轴滚轮平移，Ctrl + 滚轮缩放时间，Alt + 滚轮调整轨道宽度，Shift + 滚轮上下滚动。Esc 取消。\nCtrl+S 保存，Ctrl+Shift+S 另存，Ctrl+Z / Y 撤销重做。"))
    ], Tr("关闭"));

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
        var next = SimaiDocument.Parse(NoteActions.RemoveDifficulty(Doc, SourceChart), Doc.HasUtf8Bom);
        _editor.Apply(next, [], Tr("删除难度"), _id);
        _draftRedo = null;
        Reload();
        Info(Tr("删除难度") + Tr("   ·   Ctrl+Z 撤销"));
    }
    private async Task AppendSlide()
    {
        var notes = RequireNotes();
        if (notes.Length != 1 || !Notation.IsSlide(notes[0])) throw new ArgumentException(Tr("请先选中一条星星。"));
        var n = notes[0];
        var shape = Choice(Notation.Shapes);
        var end = Choice(Enumerable.Range(1, 8).Select(k => k.ToString()).ToArray());
        var duration = new TextBox { Text = "1" };
        int action = await Dialog(Tr("连接星星"), [RowOf(Tr("路径"), shape), RowOf(Tr("终点"), end), RowOf(Tr("时长 / 拍"), WithSteps(duration, Tr("时长"), duration: true)),
            Label(Tr("续接从最后一段的终点出发，分支与原星星共用星头。"))], Tr("续接"), Tr("同头分支"), Tr("取消"));
        if (action is not (1 or 2)) return;
        string next = SlideEditing.Extend(n, action == 2, Notation.Shapes[shape.SelectedIndex], end.SelectedIndex + 1, Notation.Beats(Number(duration.Text)));
        Change(notes, [n.At(next)], Tr("连接星星"));
    }

    private async Task EditSegment()
    {
        var notes = RequireNotes();
        if (notes.Length != 1 || !Notation.IsSlide(notes[0])) throw new ArgumentException(Tr("请先选中一条星星。"));
        var n = notes[0];
        var steps = SlideEditing.Steps(n.Token);
        var index = Choice(steps.Select(s => Fmt($"分支 {s.Branch + 1}   ·   第 {s.Index + 1} 段     {s.Start} {s.Shape} {s.End}")).ToArray());
        var shape = Choice(Notation.Shapes);
        var end = Choice(Enumerable.Range(1, 8).Select(i => i.ToString()).ToArray());
        var turn = Choice([Tr("自动"), .. Enumerable.Range(1, 8).Select(i => i.ToString())]);
        var time = new TextBox();
        void ShowPart()
        {
            var step = steps[Math.Max(index.SelectedIndex, 0)];
            shape.SelectedIndex = Array.IndexOf(Notation.Shapes, step.Shape);
            end.SelectedIndex = step.End - 1;
            turn.SelectedIndex = step.Turn;
            time.Text = step.Suffix;
        }
        ShowPart();
        index.SelectionChanged += (_, _) => ShowPart();
        int result = await Dialog(Tr("编辑星星分段"), [index, RowOf(Tr("形状"), shape), RowOf(Tr("终点"), end), RowOf(Tr("V 折点"), turn),
            RowOf(Tr("时值"), time), Label(Tr("共用时长时只在末段填写时值。修改终点将同时改变下一段的起点。"))], Tr("应用"), Tr("移除末段"), Tr("取消"));
        if (result is not (1 or 2)) return;
        var next = result == 1 ? SlideEditing.Edit(n.Token, steps[index.SelectedIndex], Notation.Shapes[shape.SelectedIndex],
            end.SelectedIndex + 1, turn.SelectedIndex, time.Text ?? "") : SlideEditing.Trim(n.Token);
        Change(notes, [n.At(next)], Tr("编辑星星分段"));
    }

    private async Task ConnectSlides()
    {
        var notes = RequireNotes();
        var result = SlideEditing.Connect(notes, Chart.Tempo);
        if (await Dialog(Tr("合成 FESTiVAL 连续星星"), [Label(Fmt($"将 {notes.Length} 条星星合为一个星头，保留首段等待与各段滑动时长，移除中间的星头和间隔。")), Label(result.Token, 14, Palette.Accent)], Tr("合成"), Tr("取消")) == 1)
            Change(notes, [result], Tr("合成 FESTiVAL 星星"));
    }
}
