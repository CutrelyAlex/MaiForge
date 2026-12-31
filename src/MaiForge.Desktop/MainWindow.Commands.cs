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
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly List<ToggleButton> _buttons = [];
    private static string[] ToolNames() => [Tr("选择"), "Tap", "Hold", "Slide", "Wifi", "Touch", "Touch Hold", Tr("橡皮擦"), Tr("平移")];
    private string[] _names = [];
    private const string KeysByTool = "VAHQWTREG";
    private bool _beforeFull;
    private void WireCommands()
    {
        foreach (var tool in Enum.GetValues<Tool>())
        {
            var button = new ToggleButton
            {
                Width = 36,
                Height = 28,
                Padding = new Thickness(0),
                Content = ToolIcons.Create(tool)
            };
            button.Classes.Add("flat");
            button.Click += (_, _) => SetTool(tool);
            Rail.Children.Add(button); _buttons.Add(button);
        }
        BuildAlphaTools();
        WireDocking();
        RefreshCommandLabels();
        WireWarningControls();
        WireCaption();
        WireExports();
        BreakIcon.Draw = (d, w, h) => Playfield.LockIcon(d, _art, w, h, false);
        ExIcon.Draw = (d, w, h) => Playfield.LockIcon(d, _art, w, h, true);
        WireDifficultyBar();
        WireBpm();
        Find.Click += (_, _) => Run(Search);
        Properties.Click += (_, _) => SelectTab(0);
        Batch.Click += (_, _) => SelectTab(1);
        Project.Click += (_, _) => SelectTab(2);
        ResetLayout.Click += (_, _) => ResetLayoutNow();
        void FitCaption()
        {
            // Keep the title centered when possible, but give longer menu labels priority.
            double menuWidth = Commands.Bounds.Right + 24;
            CaptionGrid.ColumnDefinitions[0].MinWidth = menuWidth;
            SongHeader.MaxWidth = Math.Max(128, Bounds.Width - 2 * menuWidth);
        }
        Commands.SizeChanged += (_, _) => FitCaption();
        SizeChanged += (_, _) =>
        {
            FitCaption();
            if (IsLoaded) ApplyPanels();
        };
    }

    private void RefreshCommandLabels()
    {
        _names = ToolNames();
        for (int i = 0; i < _buttons.Count; i++)
        {
            ToolTip.SetTip(_buttons[i], $"{_names[i]}    {KeysByTool[i]}");
            Avalonia.Automation.AutomationProperties.SetName(_buttons[i], _names[i]);
        }
        ToolLabel.Text = _chain == null ? _names[(int)_tool] : Tr("连续星星");
        Commands.Items.Clear();
        MenuItem MenuGroup(string label, params (string Label, Action Action)[] items)
        {
            var group = new MenuItem { Header = label };
            Commands.Items.Add(group);
            foreach (var item in items)
            {
                if (item.Label.StartsWith('#'))
                {
                    var heading = Pair(Label(item.Label[1..], 11, Palette.Accent),
                        new Border { Background = Palette.Edge, Height = 1, Width = 125, VerticalAlignment = VerticalAlignment.Center }, "Auto,*");
                    group.Items.Add(new MenuItem { Header = heading, IsEnabled = false, IsHitTestVisible = false, Height = 25 });
                    continue;
                }
                var menu = new MenuItem { Header = item.Label };
                menu.Click += (_, _) => Guard(() => { HideLibrary(); item.Action(); });
                group.Items.Add(menu);
            }
            return group;
        }
        MenuGroup(Tr("文件"), (Tr("#MaiForge  ·  工程"), () => { }), (Tr("新建空谱     Ctrl+N"), () => Run(NewSong)),
            (Tr("打开谱面或压缩包     Ctrl+O"), () => Run(Open)),
            (Tr("打开工程文件夹"), () => Run(OpenFolder)), (Tr("导入音频"), () => Run(Import)),
            (Tr("重新载入音视频"), () => Run(ReloadMedia)),
            (Tr("#保存与交付"), () => { }), (Tr("保存工程     Ctrl+S"), () => Run(() => SaveProject(false))),
            (Tr("另存为     Ctrl+Shift+S"), () => Run(() => SaveProject(true))), (Tr("导出…"), ToggleExport));
        MenuGroup(Tr("编辑"), (Tr("撤销     Ctrl+Z"), () => History(false)), (Tr("重做     Ctrl+Y"), () => History(true)),
            (Tr("全选     Ctrl+A"), SelectAll), (Tr("复制     Ctrl+C"), () => Copy(false)), (Tr("剪切     Ctrl+X"), () => Copy(true)),
            (Tr("粘贴     Ctrl+V"), Paste), (Tr("删除     Del"), DeleteNotes), (Tr("查找     Ctrl+F"), () => Run(Search)));
        var view = MenuGroup(Tr("视图"), (Tr("#工作区"), () => { }), (Tr("保存为启动布局"), SaveLayout), (Tr("恢复默认布局"), ResetLayoutNow),
            (Tr("工程转换"), () => Run(ConvertChartMode)),
            (Tr("#预览与轨道"), () => { }), (Tr("全屏预览     F11"), ToggleFull),
            (Tr("恢复默认轨道宽度"), ResetLaneHeight),
            (Tr("显示所有轨道并解锁"), () => { _locked.Clear(); _hidden.Clear(); _videoLocked = false; if (_editor.Video.Hidden) ToggleVideoVisibility(); else if (_videoSelection != null) RefreshInspector(); RefreshBatch(); Redraw(); }));
        view.Items.Insert(1, LayoutMenu());
        var settings = MenuGroup(Tr("配置"), (Tr("MaiForge 设置"), () => Run(StudioPreferences)), (Tr("#预览"), () => { }), (Tr("预览设置"), () => Run(Preferences)), (Tr("音量设置"), () => Run(VolumeSettings)),
            (Tr("#音符皮肤"), () => { }), (Tr("默认"), () => ApplySkin(LocalMedia.Installed("默认"))),
            (Tr("经典"), () => ApplySkin(LocalMedia.ClassicSkin())), (Tr("从目录载入…"), () => Run(ChooseSkin)),
            (Tr("#圆框主题"), () => { }), (Tr("从文件加载…"), () => Run(ChooseBoardFrame)));
        settings.Items.Insert(settings.Items.Count - 1, BoardMenu());
        MenuGroup(Tr("谱面"), (Tr("#难度管理"), () => { }), (Tr("新增难度"), () => Run(() => AddDifficulty(false))),
            (Tr("复制为新难度"), () => Run(() => AddDifficulty(true))), (Tr("删除当前难度"), () => Run(RemoveDifficulty)),
            (Tr("#曲目与时间"), () => { }), (Tr("曲目信息与 BPM"), ShowProject), (Tr("插入或变化变速点"), EditTempoAtCursor), (Tr("音符统计"), () => Run(Statistics)),
            (Tr("#背景素材"), () => { }), (Tr("导入背景图"), () => Run(BackgroundImage)), (Tr("导入背景视频"), () => Run(BackgroundVideo)),
            (Tr("重新载入背景"), () => Run(ReloadBackground)));
        MenuGroup(Tr("工具"), (Tr("音视频工具"), OpenMediaTools), (Tr("连续绘制星星     C"), StartChain), (Tr("切换星星端点编辑     L"), ToggleEndpoints),
            (Tr("添加 / 删除标记     P"), Marker), (Tr("上个标记"), () => JumpMarker(-1)), (Tr("下个标记"), () => JumpMarker(1)),
            (Tr("清除所有标记"), () => { _marks.Clear(); TimelineChanged(); }
        ),
            (Tr("清除循环区间"), () => { _loopA = _loopB = 0; Repeat.IsChecked = false; TimelineChanged(); Restart(); }
        ));
        var warningsMenu = MenuGroup(Tr("无理"), (Tr("#当前难度"), () => { }),
            (Tr("静态无理检测"), () => ManualCheck(_staticCheck)), (Tr("动态无理检测"), () => ManualCheck(_dynamicCheck)),
            (Tr("#查看提示"), () => { }), (Tr("问题列表…"), WarningList),
            (Tr("上一个问题"), () => JumpWarning(-1)), (Tr("下一个问题"), () => JumpWarning(1)));
        BuildWarningMenu(warningsMenu);
        MenuGroup(Tr("帮助"), (Tr("使用向导…"), () => Run(SetupWizard)), (Tr("操作与快捷键"), () => Run(Help)));
    }

    private void SetTool(Tool tool)
    {
        using var update = new InspectorUpdate(this);
        CancelGesture();
        _videoSelection = null;
        _clipSelection = null;
        _alphaSelection = null;
        _cueSet.Clear();
        _affected.Clear();
        _linkedNotes = [];
        _linksPending = false;
        _clipSet.Clear();
        _alphaTool = _alphaStart = null;
        RefreshAlphaTools();
        _tool = tool;
        for (int i = 0; i < _buttons.Count; i++) _buttons[i].IsChecked = (int)tool == i;
        ActiveToolIcon.Child = ToolIcons.Create(tool);
        ToolLabel.Text = _names[(int)tool];
        if (tool != Tool.Select)
        {
            _editor.SelectMany([]);
            SyncSelection();
            Highlight();
        }
        RefreshHeader();
        SelectTab(0);
        Field.Focus();
        RefreshModifierLights();
        ShowToolHint();
    }

    private void ShowToolHint()
    {
        Info(_tool switch
        {
            Tool.Select => Tr("单击选择   ·   Ctrl 增选   ·   轨道拖框多选   ·   拖动音符或尾端   ·   右键删除"),
            Tool.Hold or Tool.TouchHold => Tr("松手定起点，移动预览，再单击定尾   ·   圆盘滚轮调时长   ·   右键或 Esc 取消"),
            Tool.Slide => Tr("拖动或点击起终点   ·   按住 D 手绘形状   ·   C 连续绘制"),
            Tool.Wifi => Tr("圆盘拖动或依次点击起终点   ·   时间轴拖至结束拍   ·   Esc 取消"),
            Tool.Touch => Tr("拖动调整落点   ·   Shift 拖动连续铺 Touch   ·   右键擦除"),
            Tool.Erase => Tr("单击或框选删除   ·   Ctrl+Z 撤销"),
            Tool.Pan => Tr("拖动平移时间轴   ·   Ctrl + 滚轮缩放时间   ·   Alt + 滚轮缩放轨道宽度"),
            _ => Tr("点击圆盘或轨道放置，Shift 拖动铺 Tap   ·   Ctrl 绝赞   ·   Alt 保护套")
        });
    }
    private void ToggleEndpoints() { _drawSlides = !_drawSlides; Info(Tr("拖动星星终点编辑") + (_drawSlides ? Tr("已开启") : Tr("已关闭"))); }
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
        Info(index >= 0 ? Tr("已移除标记") : Fmt($"已添加标记   {Clock(target)}   ·   再次右键移除"));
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

    private static KeyModifiers Primary => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    private static bool PrimaryKey(Key key) => OperatingSystem.IsMacOS()
        ? key is Key.LWin or Key.RWin : key is Key.LeftCtrl or Key.RightCtrl;
    private static bool PlacementModifier(Key key) => PrimaryKey(key) || key is Key.LeftAlt or Key.RightAlt;

    private KeyModifiers HeldModifiers =>
        (_held.Any(PrimaryKey) ? Primary : 0) |
        (_held.Contains(Key.LeftAlt) || _held.Contains(Key.RightAlt) ? KeyModifiers.Alt : 0);

    private static bool InTextBox(object? focus) =>
        focus is TextBox or AvaloniaEdit.TextEditor || focus is Visual visual &&
        (visual.FindAncestorOfType<TextBox>() != null || visual.FindAncestorOfType<AvaloniaEdit.TextEditor>() != null);

    private void RefreshModifierLights()
    {
        // IsChecked is the persistent lock. A momentary highlight must never toggle it.
        bool placing = !_preview && _dismiss == null && !InTextBox(WorkspaceFocus()) &&
            (_tool is Tool.Tap or Tool.Hold or Tool.Slide or Tool.Wifi or Tool.Touch or Tool.TouchHold || _held.Contains(Key.D));
        var mods = placing ? HeldModifiers : KeyModifiers.None;
        BreakLock.Classes.Set("momentary", mods.HasFlag(Primary));
        ExLock.Classes.Set("momentary", mods.HasFlag(KeyModifiers.Alt));
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (PlacementModifier(e.Key) && _held.Add(e.Key))
            RefreshModifierLights();
        if (_dismiss != null)
        {
            if (e.Key == Key.Escape) { _dismiss(); e.Handled = true; }
            return;
        }
        if (LibraryHost.IsVisible)
        {
            if (!_busy && !e.Handled) _libraryPage?.Keys(e);
            return;
        }
        if (_streamPicker?.IsOpen == true) return;
        if (TempoPopup.IsVisible && e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            FinishTempo(e.Key == Key.Enter);
            return;
        }
        if (_busy || e.Handled || e.Source == BpmInput ||
            e.Source == Volume && e.Key is Key.Left or Key.Right or Key.Up or Key.Down) return;
        bool ctrl = e.KeyModifiers.HasFlag(Primary), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (OperatingSystem.IsMacOS() && ctrl)
        {
            Action? mac = e.Key switch
            {
                Key.W => sender is Window window ? window.Close : Close,
                Key.OemComma => () => Run(StudioPreferences),
                Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control) => ToggleFull,
                _ => null
            };
            if (mac != null) { e.Handled = true; Guard(mac); return; }
        }
        if (e.Key == Key.Escape && (_pickPath != null || _alphaStart != null))
        {
            _pickPath = null;
            CancelGesture();
            RefreshInspector();
            e.Handled = true;
            return;
        }
        if ((_noise != null || _gesture?.Mode == Drag.Noise) && e.Key is Key.Escape or Key.Enter)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) CancelGesture();
            else if (_noise != null) Guard(() => CommitNoise(_noise));
            return;
        }
        if (_hold != null && e.Key is Key.Escape or Key.Enter)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) { CancelGesture(); Info(Tr("已取消长条")); }
            else Guard(() => CommitHold(_hold));
            return;
        }
        if (e.Key == Key.Escape && ExportTasks.IsVisible) { ExportTasks.IsVisible = false; RefreshJobs(); e.Handled = true; return; }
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
            Guard(() => StepWarningPanel(shift ? -1 : 1));
            return;
        }
        var focused = WorkspaceFocus();
        bool input = InTextBox(focused);
        if (OutputView && e.Key is not (Key.Escape or Key.F11) && !(ctrl && e.Key is Key.S or Key.O))
        {
            if (input || focused is ComboBox { IsDropDownOpen: true }) return;
            if (e.Key is Key.Space or Key.Home or Key.End or Key.Left or Key.Right && !ctrl && (OutputBar.IsVisible || _full))
            {
                e.Handled = true;
                Guard(() => OutputKey(e.Key));
            }
            return;
        }
        if (e.Key == Key.D && !ctrl && !input && !_preview && Record.IsChecked != true)
        {
            if (_held.Add(Key.D))
            {
                RefreshModifierLights();
                if (_chain != null) { _chain.Hover = 0; Field.InvalidateVisual(); }
                Info(FreehandHint);
            }
            e.Handled = true;
            return;
        }
        if (_gesture is { Mode: Drag.Draw })
        {
            if (e.Key == Key.Escape) CancelStroke();
            e.Handled = !PlacementModifier(e.Key) && e.Key is not (Key.LeftShift or Key.RightShift);
            return;
        }
        if (_chain != null && focused is ComboBox choice && (choice.IsDropDownOpen ||
            e.Key is Key.Up or Key.Down or Key.Space or Key.F4)) return;
        if (_chain != null && (e.Key is Key.Escape or Key.Enter || !input))
        {
            if (e.Key == Key.Escape) { CancelGesture(); Info(Tr("已取消连续绘制")); }
            else if (e.Key == Key.Enter) Guard(FinishChain);
            else if (e.Key == Key.Back || ctrl && e.Key == Key.Z) UndoChain();
            else if (e.Key is >= Key.D1 and <= Key.D8)
            {
                int key = e.Key - Key.D0 + 1;
                Guard(() => AddChainStep(_chain, key, key, false, Modifiers(e.KeyModifiers)));
            }
            else if (PlacementModifier(e.Key) || e.Key is Key.LeftShift or Key.RightShift or Key.Tab) return;
            else Info(Tr("连续绘制中　·　Enter 确认　·　Esc 取消"));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && focused is TextBox tb && tb.Classes.Contains("noteInput")) return;
        if (input && !(ctrl && (e.Key is Key.S or Key.O or Key.F || Code.IsKeyboardFocusWithin && e.Key is Key.Z or Key.Y)) && e.Key != Key.Escape) return;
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
            Key.K when _videoSelection != null => SplitVideo,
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
                Info(Fmt($"下一格   ·   {_key} 号键"));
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
                else if (_gesture != null || _star != null) { CancelGesture(); Info(Tr("已取消操作")); }
                else if (ExportPane.IsVisible) CloseExport();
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
