// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MaiForge.Simai;
using Transform = MaiForge.Simai.Transform;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly List<ToggleButton> _buttons = [];
    private readonly string[] _names = ["选择", "Tap", "Hold", "星星", "Wifi", "Touch", "Touch Hold", "橡皮擦", "平移"];
    private const string KeysByTool = "VAHQWTREG";
    private bool _beforeFull;
    private void WireCommands()
    {
        foreach (var tool in Enum.GetValues<Tool>())
        {
            int i = (int)tool;
            var button = new ToggleButton
            {
                Width = 36,
                Height = 28,
                Padding = new Thickness(0),
                Content = ToolIcons.Create(tool)
            };
            button.Classes.Add("flat");
            ToolTip.SetTip(button, $"{_names[i]}    {KeysByTool[i]}");
            Avalonia.Automation.AutomationProperties.SetName(button, _names[i]);
            button.Click += (_, _) => SetTool(tool);
            Rail.Children.Add(button); _buttons.Add(button);
        }
        MenuItem MenuGroup(string label, params (string Label, Action Action)[] items)
        {
            var group = new MenuItem { Header = label };
            Commands.Items.Add(group);
            foreach (var item in items)
            {
                if (item.Label.StartsWith('#'))
                {
                    var heading = Pair(Label(item.Label[1..], 11, "#74DDC5"),
                        new Border { Background = Brush.Parse("#444955"), Height = 1, Width = 125, VerticalAlignment = VerticalAlignment.Center }, "Auto,*");
                    group.Items.Add(new MenuItem { Header = heading, IsEnabled = false, IsHitTestVisible = false, Height = 25 });
                    continue;
                }
                var menu = new MenuItem { Header = item.Label };
                menu.Click += (_, _) => Guard(item.Action);
                group.Items.Add(menu);
            }
            return group;
        }
        MenuGroup("文件", ("#MaiForge  ·  工程", () => { }), ("新建空谱     Ctrl+N", () => Run(NewSong)),
            ("打开谱面或压缩包     Ctrl+O", () => Run(Open)),
            ("打开工程文件夹", () => Run(OpenFolder)), ("导入音频", () => Run(Import)),
            ("#保存与交付", () => { }), ("保存工程     Ctrl+S", () => Run(() => SaveProject(false))),
            ("另存为     Ctrl+Shift+S", () => Run(() => SaveProject(true))), ("导出…", () => Run(ExportDialog)));
        MenuGroup("编辑", ("撤销     Ctrl+Z", () => History(false)), ("重做     Ctrl+Y", () => History(true)),
            ("全选     Ctrl+A", SelectAll), ("复制     Ctrl+C", () => Copy(false)), ("剪切     Ctrl+X", () => Copy(true)),
            ("粘贴     Ctrl+V", Paste), ("删除     Del", DeleteNotes), ("查找     Ctrl+F", () => Run(Search)));
        var view = MenuGroup("视图", ("#工作区", () => { }), ("保存为启动布局", SaveLayout), ("恢复默认布局", ResetLayoutNow),
            ("#预览与轨道", () => { }), ("全屏预览     F11", ToggleFull),
            ("恢复默认轨道宽度", ResetLaneHeight),
            ("显示所有轨道并解锁", () => { _locked.Clear(); _hidden.Clear(); RefreshBatch(); Redraw(); }));
        view.Items.Insert(1, LayoutMenu());
        MenuGroup("配置", ("MaiForge 设置", () => Run(StudioPreferences)), ("#预览", () => { }), ("预览设置", () => Run(Preferences)), ("音量设置", () => Run(VolumeSettings)),
            ("#音符皮肤", () => { }), ("默认", () => ApplySkin(LocalMedia.Installed("默认"))),
            ("经典", () => ApplySkin(LocalMedia.ClassicSkin())), ("从目录载入…", () => Run(ChooseSkin)));
        MenuGroup("谱面", ("#难度管理", () => { }), ("新增难度", () => Run(() => AddDifficulty(false))),
            ("复制为新难度", () => Run(() => AddDifficulty(true))), ("删除当前难度", () => Run(RemoveDifficulty)),
            ("#曲目与时间", () => { }), ("曲目信息与 BPM", ShowProject), ("插入或变化变速点", EditTempoAtCursor), ("音符统计", () => Run(Statistics)),
            ("#背景素材", () => { }), ("导入背景图", () => Run(BackgroundImage)), ("导入背景视频", () => Run(BackgroundVideo)),
            ("重新载入背景", ReloadBackground));
        MenuGroup("工具", ("连续绘制星星     C", StartChain), ("切换星星端点编辑     L", ToggleEndpoints),
            ("添加 / 删除标记     P", Marker), ("上个标记", () => JumpMarker(-1)), ("下个标记", () => JumpMarker(1)),
            ("清除所有标记", () => { _marks.Clear(); TimelineChanged(); }
        ),
            ("清除循环区间", () => { _loopA = _loopB = 0; Repeat.IsChecked = false; TimelineChanged(); Restart(); }
        ));
        var warningsMenu = MenuGroup("无理", ("#当前难度", () => { }),
            ("静态无理检测", () => ManualCheck(_staticCheck)), ("动态无理检测", () => ManualCheck(_dynamicCheck)),
            ("#查看提示", () => { }), ("问题列表…", () => Run(WarningList)),
            ("上一个问题", () => JumpWarning(-1)), ("下一个问题", () => JumpWarning(1)));
        WireWarningControls(warningsMenu);
        MenuGroup("帮助", ("操作与快捷键", () => Run(Help)));
        WireCaption();
        Export.Click += (_, _) => Run(ExportDialog);
        BreakIcon.Draw = (d, w, h) => Playfield.LockIcon(d, _art, w, h, false);
        ExIcon.Draw = (d, w, h) => Playfield.LockIcon(d, _art, w, h, true);
        WireDifficultyBar();
        WireBpm();
        Find.Click += (_, _) => Run(Search);
        Properties.Click += (_, _) => SelectTab(0);
        Batch.Click += (_, _) => SelectTab(1);
        Project.Click += (_, _) => SelectTab(2);
        ResetLayout.Click += (_, _) => ResetLayoutNow();
        double y = 0, height = 0;
        BottomSplit.PointerPressed += (_, e) => { y = e.GetPosition(this).Y; height = Timeline.Bounds.Height; e.Pointer.Capture(BottomSplit); };
        BottomSplit.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured == BottomSplit)
                Layout.RowDefinitions[5].Height = new GridLength(Math.Clamp(height + y - e.GetPosition(this).Y, 170, Math.Max(170, Bounds.Height - 350)));
        };
        BottomSplit.PointerReleased += (_, e) => e.Pointer.Capture(null);
        SizeChanged += (_, _) =>
        {
            FitWarningNav();
            SongName.MaxWidth = Math.Max(96, Bounds.Width - 820);
            AxisTitle.IsVisible = Timeline.IsVisible && Bounds.Width >= 1100;
            Answer.IsVisible = Tick.IsVisible = Bounds.Width >= 1120;
            if (CodePane.IsVisible && Bounds.Width < 1200 && Workspace.ColumnDefinitions[1].ActualWidth > 225)
                Workspace.ColumnDefinitions[1].Width = new GridLength(208);
        };
    }

    private void SetTool(Tool tool)
    {
        CancelGesture();
        _tool = tool;
        for (int i = 0; i < _buttons.Count; i++) _buttons[i].IsChecked = (int)tool == i;
        ToolLabel.Text = "◎   " + _names[(int)tool];
        if (tool != Tool.Select) SelectNotes([]);
        SelectTab(0);
        Field.Focus();
        Info(tool switch
        {
            Tool.Select => "单击选择   ·   Ctrl 增选   ·   轨道拖框多选   ·   拖动音符或尾端   ·   右键删除",
            Tool.Hold or Tool.TouchHold => "单击起点，移动预览，再单击定尾   ·   圆盘上也可滚轮调时长   ·   右键或 Esc 取消",
            Tool.Slide => "拖动或点击起终点   ·   按住 D 手绘形状   ·   C 连续绘制",
            Tool.Wifi => "圆盘拖动或依次点击起终点   ·   时间轴拖至结束拍   ·   Esc 取消",
            Tool.Touch => "点击触区放置   ·   右键放置并前进一格",
            Tool.Erase => "单击或框选删除   ·   Ctrl+Z 撤销",
            Tool.Pan => "拖动平移时间轴   ·   Ctrl + 滚轮缩放时间   ·   Alt + 滚轮缩放轨道宽度",
            _ => "点击圆盘或轨道放置，Shift 拖动铺 Tap   ·   Ctrl 绝赞   ·   Alt 保护套"
        });
    }
    private void ToggleEndpoints() { _drawSlides = !_drawSlides; Info("拖动星星终点编辑" + (_drawSlides ? "已开启" : "已关闭")); }
    private void SelectAll() => SelectNotes(Chart.Notes.Where(n => !Hidden(n)));
    private double MarkerTime(double seconds)
    {
        seconds = Math.Max(StartTime, seconds);
        if (MarkerSnap.IsChecked != true) return seconds;
        return At(Chart.Tempo.NearestGridBeat((decimal)seconds, Step, allowPickup: true));
    }

    private int MarkerAt(double time) => _marks.FindIndex(t => Math.Abs(t - time) < .000001);

    private void Marker()
    {
        if (_gesture is { Mode: Drag.Marker }) return;
        double target = MarkerTime(_seconds);
        int index = MarkerAt(_seconds);
        if (index < 0) index = MarkerAt(target);
        if (index >= 0) _marks.RemoveAt(index);
        else _marks.Add(target);
        TimelineChanged();
        Info(index >= 0 ? "已移除标记" : $"已添加标记   {Clock(target)}   ·   再次右键移除");
    }
    private void TimelineChanged()
    {
        if (_session != null) _session.SetTimeline(_marks, _loopA, _loopB);
        else _mediaDirty = true;
        RefreshHeader();
        Redraw();
    }
    private void JumpMarker(int dir)
    {
        if (dir > 0) Seek(_marks.Where(x => x > _seconds + .001).DefaultIfEmpty(Duration).Min());
        else Seek(_marks.Where(x => x < _seconds - .001).DefaultIfEmpty(StartTime).Max());
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (_dismiss != null)
        {
            if (e.Key == Key.Escape) { _dismiss(); e.Handled = true; }
            return;
        }
        if (TempoPopup.IsVisible && e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            FinishTempo(e.Key == Key.Enter);
            return;
        }
        if (_busy || e.Handled || e.Source == BpmInput ||
            e.Source == Volume && e.Key is Key.Left or Key.Right or Key.Up or Key.Down) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_hold != null && e.Key is Key.Escape or Key.Enter)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) { CancelGesture(); Info("已取消长条"); }
            else Guard(() => CommitHold(_hold));
            return;
        }
        if (e.Key == Key.Escape && CloseLayerMenus()) { e.Handled = true; return; }
        if (e.Key == Key.F8 && ErrorPanel.IsVisible)
        {
            e.Handled = true;
            Guard(() => JumpError(shift ? -1 : 1));
            return;
        }
        if (e.Key == Key.F8 && WarningNav.IsVisible)
        {
            e.Handled = true;
            Guard(() => JumpWarning(shift ? -1 : 1));
            return;
        }
        var focused = FocusManager?.GetFocusedElement();
        bool input = focused is TextBox || focused is Visual visual && visual.FindAncestorOfType<TextBox>() != null;
        if (e.Key == Key.D && !ctrl && !input && !_preview && Record.IsChecked != true)
        {
            if (_held.Add(Key.D))
            {
                if (_chain != null) { _chain.Hover = 0; Field.InvalidateVisual(); }
                Info(FreehandHint);
            }
            e.Handled = true;
            return;
        }
        if (_gesture is { Mode: Drag.Draw })
        {
            if (e.Key == Key.Escape) CancelStroke();
            e.Handled = e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl);
            return;
        }
        if (_chain != null && focused is ComboBox choice && (choice.IsDropDownOpen ||
            e.Key is Key.Up or Key.Down or Key.Space or Key.F4)) return;
        if (_chain != null && (e.Key is Key.Escape or Key.Enter || !input))
        {
            if (e.Key == Key.Escape) { CancelGesture(); Info("已取消连续绘制"); }
            else if (e.Key == Key.Enter) Guard(FinishChain);
            else if (e.Key == Key.Back || ctrl && e.Key == Key.Z) UndoChain();
            else if (e.Key is >= Key.D1 and <= Key.D8)
            {
                int key = e.Key - Key.D0 + 1;
                Guard(() => AddChainStep(_chain, key, key, false, Modifiers(e.KeyModifiers)));
            }
            else if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.Tab) return;
            else Info("连续绘制中　·　Enter 确认　·　Esc 取消");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && focused is TextBox tb && tb.Classes.Contains("noteInput")) return;
        if (input && !(ctrl && (e.Key is Key.S or Key.O or Key.F || Code.IsFocused && e.Key is Key.Z or Key.Y)) && e.Key != Key.Escape) return;
        if (Record.IsChecked == true && _transport.Running)
        {
            if (e.Key == Key.Escape)
            {
                _take.Clear(); Arm(false); e.Handled = true; return;
            }
            if (e.Key is >= Key.D1 and <= Key.D8)
            {
                if (_held.Add(e.Key)) CaptureKey((e.Key - Key.D0).ToString(), e.KeyModifiers);
                e.Handled = true;
                return;
            }
        }
        if (_preview && !ctrl && e.Key is not (Key.Space or Key.F11 or Key.Home or Key.End or Key.Left or Key.Right or
            Key.OemOpenBrackets or Key.OemCloseBrackets or Key.Escape or Key.P)) return;
        bool noteKey = !_preview && (e.Key is >= Key.D1 and <= Key.D8 || _tool == Tool.Tap && e.Key is Key.Up or Key.Down);
        Action? action = ctrl && !noteKey ? e.Key switch
        {
            Key.S => () => Run(() => SaveProject(shift)),
            Key.O => () => Run(Open),
            Key.N => () => Run(NewSong),
            Key.Z => () => History(shift),
            Key.Y => () => History(true),
            Key.A => SelectAll,
            Key.C => () => Copy(false),
            Key.X => () => Copy(true),
            Key.V => Paste,
            Key.F => () => Run(Search),
            Key.B => () => BreakLock.IsChecked = BreakLock.IsChecked != true,
            Key.R => () => Arm(Record.IsChecked != true),
            Key.E => () => ExLock.IsChecked = ExLock.IsChecked != true,
            Key.Left => () => Move(-1),
            Key.Right => () => Move(1),
            _ => null
        } : e.Key switch
        {
            Key.Space => TogglePlay,
            Key.C => StartChain,
            Key.F11 => ToggleFull,
            Key.Home => () => Seek(StartTime),
            Key.End => () => Seek(Duration),
            Key.Left => () => StepCursor(-1),
            Key.Right => () => StepCursor(1),
            Key.Up or Key.Down when _tool == Tool.Tap => () =>
            {
                Place(Tool.Tap, CursorBeat, _key, _zone, Modifiers(e.KeyModifiers), _endKey, null, true);
                _key = Notation.Wrap(_key + (e.Key == Key.Down ? 1 : -1));
                Info($"下一格   ·   {_key} 号键");
            }
            ,
            Key.OemOpenBrackets => () => SetLoop(true),
            Key.OemCloseBrackets => () => SetLoop(false),
            Key.Delete or Key.Back => DeleteNotes,
            Key.B => () => Flags(NoteFlags.Break),
            Key.X => () => Flags(NoteFlags.Ex),
            Key.S => () => Flags(NoteFlags.SlideBreak),
            Key.F => () => Flags(NoteFlags.Firework),
            Key.J => () => Flags(NoteFlags.Star, true),
            Key.K => () => Flags(NoteFlags.Star, false),
            Key.M => Stagger,
            Key.O => Quarter,
            Key.L => ToggleEndpoints,
            Key.P => Marker,
            Key.Escape => () =>
            {
                if (_full) ToggleFull();
                else if (input) Field.Focus();
                else if (_gesture != null || _star != null) { CancelGesture(); Info("已取消操作"); }
                else if (_preview) SetPreview(false);
                else { SelectNotes([]); SetTool(Tool.Select); }
            }
            ,
            >= Key.D1 and <= Key.D8 => () => Place(_tool is Tool.Select or Tool.Erase or Tool.Pan ? Tool.Tap : _tool, CursorBeat,
                e.Key - Key.D0, _zone, Modifiers(e.KeyModifiers), _endKey, null, true),
            _ => null
        };
        if (!ctrl && action == null && e.Key is >= Key.A and <= Key.Z && KeysByTool.IndexOf(e.Key.ToString(), StringComparison.Ordinal) is >= 0 and var index)
            action = () => SetTool((Tool)index);
        if (action == null) return;
        e.Handled = true;
        Guard(action);
    }
}
