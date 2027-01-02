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
    private ShortcutMap _shortcuts = new();
    private static readonly Shortcut[] ToolShortcuts = [Shortcut.Select, Shortcut.Tap, Shortcut.Hold, Shortcut.Slide,
        Shortcut.Wifi, Shortcut.Touch, Shortcut.TouchHold, Shortcut.Erase, Shortcut.Pan];
    private bool _beforeFull;
    private void RefreshSkinIcons()
    {
        BreakIcon.InvalidateVisual();
        ExIcon.InvalidateVisual();
        if (_buttons[(int)Tool.TouchHold].Content is StudioCanvas icon) icon.InvalidateVisual();
        if (ActiveToolIcon.Child is StudioCanvas active) active.InvalidateVisual();
    }

    private void WireCommands()
    {
        foreach (var tool in Enum.GetValues<Tool>())
        {
            var button = new ToggleButton
            {
                Width = 36,
                Height = 28,
                Padding = new Thickness(0),
                Content = ToolIcons.Create(tool, _art)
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
            double menuWidth = CaptionBrandMenu.Margin.Left + Commands.Bounds.Right + 12;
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
            ToolTip.SetTip(_buttons[i], _shortcuts.Caption(ToolShortcuts[i], _names[i], "    "));
            Avalonia.Automation.AutomationProperties.SetName(_buttons[i], _names[i]);
        }
        ToolLabel.Text = _chain == null ? _names[(int)_tool] : Tr("连续星星");
        RefreshShortcutTips();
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
        MenuGroup(Tr("文件"), (Tr("#MaiForge  ·  工程"), () => { }), (_shortcuts.Caption(Shortcut.New), () => Run(NewSong)),
            (_shortcuts.Caption(Shortcut.Open), () => Run(Open)),
            (Tr("打开工程文件夹"), () => Run(OpenFolder)), (Tr("导入音频"), () => Run(Import)),
            (Tr("重新载入音视频"), () => Run(ReloadMedia)),
            (Tr("#保存与交付"), () => { }), (_shortcuts.Caption(Shortcut.Save), () => Run(() => SaveProject(false))),
            (_shortcuts.Caption(Shortcut.SaveAs), () => Run(() => SaveProject(true))), (Tr("导出…"), OpenExport));
        var edit = MenuGroup(Tr("编辑"), (_shortcuts.Caption(Shortcut.Undo), () => History(false)), (_shortcuts.Caption(Shortcut.Redo), () => History(true)),
            (_shortcuts.Caption(Shortcut.SelectAll), SelectAll), (_shortcuts.Caption(Shortcut.Copy), () => Copy(false)), (_shortcuts.Caption(Shortcut.Cut), () => Copy(true)),
            (_shortcuts.Caption(Shortcut.Paste), Paste), (_shortcuts.Caption(Shortcut.Delete, Tr("删除")), DeleteNotes), (_shortcuts.Caption(Shortcut.Find), () => Run(Search)));
        var simaiMenu = new MenuItem { Header = Tr("Simai 编辑器") };
        foreach (var def in ShortcutMap.Commands.Where(c => ShortcutMap.IsSimai(c.Id)))
        {
            var item = new MenuItem { Header = _shortcuts.Caption(def.Id) };
            item.Click += (_, _) => Guard(() => { HideLibrary(); SimaiCommand(def.Id); });
            simaiMenu.Items.Add(item);
        }
        edit.Items.Add(simaiMenu);
        var view = MenuGroup(Tr("视图"), (Tr("#工作区"), () => { }), (Tr("保存为启动布局"), SaveLayout), (Tr("恢复默认布局"), ResetLayoutNow),
            (Tr("工程转换"), () => Run(ConvertChartMode)),
            (Tr("#预览与轨道"), () => { }), (_shortcuts.Caption(Shortcut.Fullscreen), ToggleFull),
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
        MenuGroup(Tr("工具"), (Tr("音视频工具"), OpenMediaTools), (Tr("智能踩音"), OpenOnsetMenu),
            (_shortcuts.Caption(Shortcut.Chain), StartChain), (_shortcuts.Caption(Shortcut.Endpoints), ToggleEndpoints),
            (_shortcuts.Caption(Shortcut.Marker), Marker), (Tr("上个标记"), () => JumpMarker(-1)), (Tr("下个标记"), () => JumpMarker(1)),
            (Tr("清除所有标记"), () => { _marks.Clear(); TimelineChanged(); }
        ),
            (Tr("清除循环区间"), () => { _loopA = _loopB = 0; Repeat.IsChecked = false; _rangeDensity = 0; SelectOnsets(); TimelineChanged(); Restart(); }
        ));
        var warningsMenu = MenuGroup(Tr("无理"), (Tr("#当前难度"), () => { }),
            (Tr("静态无理检测"), () => ManualCheck(_staticCheck)), (Tr("动态无理检测"), () => ManualCheck(_dynamicCheck)),
            (Tr("#查看提示"), () => { }), (Tr("问题列表…"), WarningList),
            (Tr("上一个问题"), () => JumpWarning(-1)), (Tr("下一个问题"), () => JumpWarning(1)));
        BuildWarningMenu(warningsMenu);
        var help = MenuGroup(Tr("软件与帮助"), (Tr("使用向导…"), () => Run(SetupWizard)), (Tr("操作与快捷键"), () => Run(Help)));
        var updates = new MenuItem { Header = Tr("检查更新") };
        updates.Click += (_, _) => Run(CheckUpdates);
        help.Items.Insert(0, updates);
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
        ActiveToolIcon.Child = ToolIcons.Create(tool, _art);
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
            Tool.Hold or Tool.TouchHold => Tr("松手定起点，移动预览，再单击定尾   ·   框体滚轮调时长   ·   右键或 Esc 取消"),
            Tool.Slide => Tr("拖动或点击起终点   ·   按住 D 手绘形状") + ShortcutHint(Shortcut.Chain),
            Tool.Wifi => Tr("框体拖动或依次点击起终点   ·   时间轴拖至结束拍   ·   Esc 取消"),
            Tool.Touch => Tr("拖动调整落点   ·   Shift 拖动连续铺 Touch   ·   右键擦除"),
            Tool.Erase => Tr("单击或框选删除") + ShortcutHint(Shortcut.Undo),
            Tool.Pan => Tr("拖动平移时间轴   ·   Ctrl + 滚轮缩放时间   ·   Alt + 滚轮缩放轨道宽度"),
            _ => Tr("点击框体或轨道放置，Shift 拖动铺 Tap   ·   Ctrl 绝赞   ·   Alt 保护套")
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

    private static KeyModifiers Primary => ShortcutMap.Primary;
    private static bool PrimaryKey(Key key) => OperatingSystem.IsMacOS()
        ? key is Key.LWin or Key.RWin : key is Key.LeftCtrl or Key.RightCtrl;
    private static bool PlacementModifier(Key key) => PrimaryKey(key) || key is Key.LeftAlt or Key.RightAlt;

    private KeyModifiers HeldModifiers =>
        (_held.Any(PrimaryKey) ? Primary : 0) |
        (_held.Contains(Key.LeftAlt) || _held.Contains(Key.RightAlt) ? KeyModifiers.Alt : 0);

    private static bool InTextBox(object? focus) =>
        focus is TextBox or AvaloniaEdit.TextEditor || focus is Visual visual &&
        (visual.FindAncestorOfType<TextBox>() != null || visual.FindAncestorOfType<AvaloniaEdit.TextEditor>() != null);

    private static bool TextShortcut(KeyEventArgs e, Shortcut command)
    {
        if (e.Key is >= Key.F1 and <= Key.F24) return true;
        // Respect text selection, clipboard, word navigation, and AltGr input even after rebinding.
        if (!e.KeyModifiers.HasFlag(Primary) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;
        return e.Key switch
        {
            Key.A or Key.C or Key.X or Key.V or Key.Left or Key.Right or Key.Home or Key.End or
                Key.Delete or Key.Back or Key.Insert => false,
            Key.Z or Key.Y => command is Shortcut.Undo or Shortcut.Redo,
            _ => true
        };
    }

    private void RefreshModifierLights()
    {
        // IsChecked is the persistent lock. A momentary highlight must never toggle it.
        bool placing = !_preview && _dismiss == null && !InTextBox(WorkspaceFocus()) &&
            (_tool is Tool.Tap or Tool.Hold or Tool.Slide or Tool.Wifi or Tool.Touch or Tool.TouchHold || _held.Contains(Key.D));
        var mods = placing ? HeldModifiers : KeyModifiers.None;
        BreakLock.Classes.Set("momentary", mods.HasFlag(Primary));
        ExLock.Classes.Set("momentary", mods.HasFlag(KeyModifiers.Alt));
        if (_timelinePointer.HasValue)
        {
            _timelineMods = HeldModifiers | (_timelineMods & KeyModifiers.Shift);
            RefreshPlacementHover();
        }
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (_captureShortcut != null && _captureShortcut(e)) { e.Handled = true; return; }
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
        if (_openShapeBox is { IsDropDownOpen: true } picker)
        {
            if (e.Key == Key.Escape) { picker.IsDropDownOpen = false; e.Handled = true; }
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
        bool ctrl = e.KeyModifiers.HasFlag(Primary);
        if (OperatingSystem.IsMacOS() && ctrl)
        {
            Action? mac = e.Key switch
            {
                Key.W => sender is Window window ? window.Close : Close,
                Key.OemComma => () => Run(StudioPreferences),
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
        // During chained slides and live recording the number row is part of the gesture.
        bool noteKey = e.Key is >= Key.D1 and <= Key.D8;
        bool enteringNotes = _chain != null || Record.IsChecked == true && _transport.Running;
        var command = noteKey && enteringNotes ? Shortcut.None : _shortcuts.Resolve(e);
        if (Code.IsKeyboardFocusWithin && CompletionKey(e)) { e.Handled = true; return; }
        var focused = WorkspaceFocus();
        bool input = InTextBox(focused);
        if (!OutputView && SimaiKey(e, command, input)) { e.Handled = true; return; }
        // Simai disables the native undo stack. Keep standard text history keys even
        // when the user changes or clears the chart editor's undo/redo shortcuts.
        if (input && Code.IsKeyboardFocusWithin && command is not (Shortcut.Undo or Shortcut.Redo))
        {
            if (e.KeyModifiers == Primary && e.Key == Key.Z) command = Shortcut.Undo;
            else if (e.KeyModifiers == Primary && e.Key == Key.Y ||
                e.KeyModifiers == (Primary | KeyModifiers.Shift) && e.Key == Key.Z) command = Shortcut.Redo;
        }
        // Printable shortcuts must never intercept Simai typing or editing a field.
        bool textShortcut = !input || TextShortcut(e, command);
        if (focused is ComboBox { IsDropDownOpen: true } && e.Key != Key.Escape) return;
        if (command is Shortcut.PreviousIssue or Shortcut.NextIssue && textShortcut &&
            (ErrorPanel.IsVisible || WarningNav.IsVisible))
        {
            int direction = command == Shortcut.PreviousIssue ? -1 : 1;
            e.Handled = true;
            Guard(() => { if (ErrorPanel.IsVisible) JumpError(direction); else StepWarningPanel(direction); });
            return;
        }
        if (OutputView && e.Key != Key.Escape && command is not (Shortcut.Fullscreen or Shortcut.Save or Shortcut.SaveAs or Shortcut.Open))
        {
            if (input || !OutputBar.IsVisible && !_full) return;
            var output = command switch
            {
                Shortcut.Play => Key.Space, Shortcut.Start => Key.Home, Shortcut.End => Key.End,
                Shortcut.Previous => Key.Left, Shortcut.Next => Key.Right, _ => Key.None
            };
            if (output != Key.None) { e.Handled = true; Guard(() => OutputKey(output)); }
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
            else if (e.Key == Key.Back || command == Shortcut.Undo) UndoChain();
            else if (noteKey)
            {
                int key = e.Key - Key.D0;
                Guard(() => AddChainStep(_chain, key, key, false, Modifiers(e.KeyModifiers)));
            }
            else if (PlacementModifier(e.Key) || e.Key is Key.LeftShift or Key.RightShift or Key.Tab) return;
            else Info(Tr("连续绘制中　·　Enter 确认　·　Esc 取消"));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && focused is TextBox tb && tb.Classes.Contains("noteInput")) return;
        if (input && e.Key != Key.Escape && (!textShortcut || !(command is Shortcut.Save or Shortcut.SaveAs or
            Shortcut.Open or Shortcut.Find or Shortcut.Fullscreen || Code.IsKeyboardFocusWithin && command is Shortcut.Undo or Shortcut.Redo))) return;
        if (Record.IsChecked == true && _transport.Running)
        {
            if (e.Key == Key.Escape)
            {
                _take.Clear(); Arm(false); e.Handled = true; return;
            }
            if (noteKey)
            {
                if (_held.Add(e.Key)) CaptureKey((e.Key - Key.D0).ToString(), e.KeyModifiers);
                e.Handled = true;
                return;
            }
        }
        if (_preview && e.Key != Key.Escape && command is not (Shortcut.Play or Shortcut.Fullscreen or
            Shortcut.Start or Shortcut.End or Shortcut.Previous or Shortcut.Next or Shortcut.LoopA or Shortcut.LoopB or
            Shortcut.Marker or Shortcut.Save or Shortcut.SaveAs or Shortcut.Open or Shortcut.New or Shortcut.Undo or
            Shortcut.Redo or Shortcut.Find or Shortcut.Copy or Shortcut.Cut or Shortcut.Paste or Shortcut.SelectAll or
            Shortcut.BreakLock or Shortcut.ExLock or Shortcut.Record or Shortcut.Earlier or Shortcut.Later or Shortcut.SplitVideo)) return;

        Action? action = command switch
        {
            Shortcut.Save or Shortcut.SaveAs => () => Run(() => SaveProject(command == Shortcut.SaveAs)),
            Shortcut.Open => () => Run(Open),
            Shortcut.New => () => Run(NewSong),
            Shortcut.SplitVideo when _videoSelection != null => SplitVideo,
            Shortcut.Undo or Shortcut.Redo => () => History(command == Shortcut.Redo),
            Shortcut.SelectAll => SelectAll,
            Shortcut.Copy or Shortcut.Cut => () => Copy(command == Shortcut.Cut),
            Shortcut.Paste => Paste,
            Shortcut.Find => () => Run(Search),
            Shortcut.BreakLock => () => BreakLock.IsChecked = BreakLock.IsChecked != true,
            Shortcut.ExLock => () => ExLock.IsChecked = ExLock.IsChecked != true,
            Shortcut.Record => () => Arm(Record.IsChecked != true),
            Shortcut.Earlier or Shortcut.Later => () => Move(command == Shortcut.Earlier ? -1 : 1),
            Shortcut.Play => TogglePlay,
            Shortcut.Chain => StartChain,
            Shortcut.Fullscreen => ToggleFull,
            Shortcut.Start => () => Seek(StartTime),
            Shortcut.End => () => Seek(Duration),
            Shortcut.Previous or Shortcut.Next => () => StepCursor(command == Shortcut.Previous ? -1 : 1),
            Shortcut.LoopA or Shortcut.LoopB => () => SetLoop(command == Shortcut.LoopA),
            Shortcut.Delete => DeleteNotes,
            Shortcut.Break => () => Flags(NoteFlags.Break),
            Shortcut.Ex => () => Flags(NoteFlags.Ex),
            Shortcut.SlideBreak => () => Flags(NoteFlags.SlideBreak),
            Shortcut.Firework => () => Flags(NoteFlags.Firework),
            Shortcut.Star or Shortcut.Unstar => () => Flags(NoteFlags.Star, command == Shortcut.Star),
            Shortcut.Stagger => Stagger,
            Shortcut.Quarter => Quarter,
            Shortcut.Endpoints => ToggleEndpoints,
            Shortcut.Marker => Marker,
            _ => null
        };
        if (command != Shortcut.None && Array.IndexOf(ToolShortcuts, command) is >= 0 and var index)
            action = () => SetTool((Tool)index);
        if (e.Key == Key.Escape)
            action = () =>
            {
                if (_full) ToggleFull();
                else if (input) Field.Focus();
                else if (_gesture != null || _star != null) { CancelGesture(); Info(Tr("已取消操作")); }
                else if (ExportPane.IsVisible) CloseExport();
                else if (_preview) SetPreview(false);
                else { SelectNotes([]); SetTool(Tool.Select); }
            };
        else if (noteKey && command == Shortcut.None)
            action = () => Place(_tool is Tool.Select or Tool.Erase or Tool.Pan ? Tool.Tap : _tool, CursorBeat,
                e.Key - Key.D0, _zone, Modifiers(e.KeyModifiers), _endKey, null, true);
        else if (_tool == Tool.Tap && e.Key is Key.Up or Key.Down)
            action = () =>
            {
                Place(Tool.Tap, CursorBeat, _key, _zone, Modifiers(e.KeyModifiers), _endKey, null, true);
                _key = Notation.Wrap(_key + (e.Key == Key.Down ? 1 : -1));
                Info(Fmt($"下一格   ·   {_key} 号键"));
            };
        if (action == null) return;
        e.Handled = true;
        Guard(action);
    }
}
