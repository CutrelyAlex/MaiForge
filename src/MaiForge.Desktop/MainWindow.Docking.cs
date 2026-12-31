// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private enum Pane { Inspector, Board, Simai, Timeline, Output, Tools }
    private enum Toolbar { Floating, Left, Right, BoardTop, WindowTop, WindowBottom, AfterLeft, BeforeRight }
    private bool VerticalTools => _toolbar is Toolbar.Left or Toolbar.Right or Toolbar.AfterLeft or Toolbar.BeforeRight;
    private bool BoardTools => _toolbar is Toolbar.Floating or Toolbar.BoardTop;
    private bool WindowTools => _toolbar is Toolbar.WindowTop or Toolbar.WindowBottom;
    private sealed record PanePlacement(Pane Pane, int X, int Y, double Width, double Height);
    private sealed record DockState(Pane[] Order, bool TimelineTop, bool OutputRight, double OutputWidth,
        Toolbar Toolbar, PanePlacement[] Windows);
    private static readonly Pane[] DefaultOrder = [Pane.Inspector, Pane.Board, Pane.Simai];
    private Pane[] _order = [.. DefaultOrder];
    private readonly Dictionary<Pane, Window> _floating = [];
    private readonly Dictionary<Pane, PanePlacement> _placements = [];
    private bool _timelineTop, _outputRight;
    private Toolbar _toolbar;
    private double _leftWidth = 268, _rightWidth = 250, _trackHeight = 240, _exportWidth = 360;
    private readonly Button _dockAll = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<TextBlock> _toolbarChecks = [];
    private readonly Dictionary<Pane, Border> _grips = [];

    private Control ContentOf(Pane pane) => pane switch
    {
        Pane.Inspector => InspectorPane, Pane.Board => PlayfieldPane, Pane.Simai => CodePane,
        Pane.Timeline => TimelineHost, Pane.Tools => ToolsPane, _ => ExportHost
    };

    private static string PaneName(Pane pane) => pane switch
    {
        Pane.Inspector => Tr("工程与属性"), Pane.Board => Tr("圆盘"), Pane.Simai => Tr("Simai 编辑页"),
        Pane.Timeline => Tr("时间轴"), Pane.Tools => Tr("快捷工具栏"), _ => Tr("输出设置")
    };

    private IInputElement? WorkspaceFocus() =>
        (_floating.Values.FirstOrDefault(w => w.IsActive) ?? this).FocusManager?.GetFocusedElement();

    private void WireDocking()
    {
        Grid.SetColumn(_dockAll, 3);
        _dockAll.Click += (_, _) => DockAll();
        Workspace.Children.Add(_dockAll);
        _grips.Add(Pane.Inspector, InspectorGrip);
        _grips.Add(Pane.Board, FieldGrip);
        _grips.Add(Pane.Simai, CodeGrip);
        _grips.Add(Pane.Timeline, TimelineGrip);
        _grips.Add(Pane.Output, ExportGrip);
        _grips.Add(Pane.Tools, ToolGrip);
        foreach (var (pane, grip) in _grips)
        {
            grip.Child = new PathIcon
            {
                Width = 7, Height = 13, Foreground = Palette.Muted, IsHitTestVisible = false,
                Data = Geometry.Parse("M0 0H2V2H0Z M5 0H7V2H5Z M0 5H2V7H0Z M5 5H7V7H5Z M0 10H2V12H0Z M5 10H7V12H5Z")
            };
            WireGrip(grip, pane);
        }
        void Refresh()
        {
            _dockAll.Content = Tr("收回所有面板");
            foreach (var (pane, grip) in _grips)
            {
                string text = PaneName(pane) + "  ·  " + Tr("拖动排布，拖出窗口独立显示，双击切换停靠");
                ToolTip.SetTip(grip, text);
                AutomationProperties.SetName(grip, text);
                if (_floating.TryGetValue(pane, out var window)) window.Title = PaneName(pane) + " · MaiForge";
            }
        }
        Refresh();
        _refreshLanguage += Refresh;
        Layout.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsEnabledProperty) return;
            foreach (var window in _floating.Values)
            {
                window.IsEnabled = Layout.IsEnabled;
                if (!Layout.IsEnabled && window.IsActive) Activate();
            }
        };
        WireResize(LeftSplit, 0);
        WireResize(RightSplit, 2);
        WireResize(BottomSplit, -1);
        TransportBar.SizeChanged += (_, _) => FitTransport();
        PlayfieldPane.SizeChanged += (_, _) => FitTools();
        ToolScroll.PointerWheelChanged += (_, e) =>
        {
            if (VerticalTools || ToolScroll.Extent.Width <= ToolScroll.Viewport.Width || e.Delta.Y == 0) return;
            ToolScroll.Offset = new Vector(ToolScroll.Offset.X - 32 * e.Delta.Y, 0);
            e.Handled = true;
        };
    }

    private void FitTransport()
    {
        double width = TransportBar.Bounds.Width;
        FitWarningNav();
        AxisTitle.IsVisible = Timeline.IsVisible && width >= 1110;
        Answer.IsVisible = Tick.IsVisible = width >= 1130;
    }

    private void AddDockCommands(MenuItem menu)
    {
        menu.Items.Add(new Separator());
        var bar = new MenuItem { Header = Tr("快捷工具栏") };
        _toolbarChecks.Clear();
        foreach (var (mode, label) in new[] {
            (Toolbar.Floating, Tr("横排 · 圆盘下方")), (Toolbar.Left, Tr("竖排 · 窗口左侧")), (Toolbar.Right, Tr("竖排 · 窗口右侧")),
            (Toolbar.BoardTop, Tr("横排 · 圆盘上方")), (Toolbar.WindowTop, Tr("横排 · 窗口上方")),
            (Toolbar.WindowBottom, Tr("横排 · 窗口下方")), (Toolbar.AfterLeft, Tr("竖排 · 左栏右侧")),
            (Toolbar.BeforeRight, Tr("竖排 · 右栏左侧")) })
        {
            var item = CheckMenuItem(label, out var check);
            _toolbarChecks.Add(check);
            check.IsVisible = _toolbar == mode;
            item.Click += (_, _) =>
            {
                _placements.Remove(Pane.Tools);
                Reattach(Pane.Tools);
                SetToolbar(mode);
                ApplyPanels();
            };
            bar.Items.Add(item);
        }
        menu.Items.Add(bar);
        var separate = new MenuItem { Header = Tr("独立窗口") };
        foreach (var pane in Enum.GetValues<Pane>())
        {
            var item = CheckMenuItem(PaneName(pane), out var check);
            void Update()
            {
                check.IsVisible = _placements.ContainsKey(pane);
                item.IsEnabled = ContentOf(pane).IsVisible && (pane != Pane.Board || !OutputView)
                    && (pane != Pane.Timeline || Timeline.IsVisible);
            }
            item.Click += (_, _) => { ToggleDock(pane); Update(); };
            separate.SubmenuOpened += (_, _) => Update();
            separate.Items.Add(item);
        }
        menu.Items.Add(separate);
        var dock = new MenuItem { Header = Tr("收回所有面板") };
        dock.Click += (_, _) => DockAll();
        menu.Items.Add(dock);
    }

    private void SetToolbar(Toolbar mode)
    {
        _toolbar = mode;
        bool horizontal = !VerticalTools;
        var home = Home(Pane.Tools);
        if (ToolsPane.Parent is Grid old && old != home)
        {
            old.Children.Remove(ToolsPane);
            home.Children.Add(ToolsPane);
        }
        ToolGrid.ColumnDefinitions = new ColumnDefinitions(horizontal ? "Auto,*,Auto" : "*");
        ToolGrid.RowDefinitions = new RowDefinitions(horizontal ? "*" : "Auto,*,Auto");
        Grid.SetColumn(ToolScroll, horizontal ? 1 : 0);
        Grid.SetRow(ToolScroll, horizontal ? 0 : 1);
        Grid.SetColumn(Locks, horizontal ? 2 : 0);
        Grid.SetRow(Locks, horizontal ? 0 : 2);
        ToolGrip.Height = horizontal ? 26 : 17;
        ToolGrip.Width = horizontal ? 19 : 32;
        ToolGrip.Child!.RenderTransform = horizontal ? null : new RotateTransform(90);
        Grid.SetColumn(ToolsPane, mode switch { Toolbar.Right => 6, Toolbar.AfterLeft => 2, Toolbar.BeforeRight => 4, _ => 0 });
        Grid.SetRow(ToolsPane, WindowTools ? 2 : 0);
        Grid.SetRowSpan(ToolsPane, WindowTools ? 4 : 1);
        ToolsPane.Margin = horizontal ? new Thickness(4) : new Thickness(1, 0);
        Rail.Orientation = _alphaRail.Orientation = Locks.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        ToolRule.Width = horizontal ? 1 : 25;
        ToolRule.Height = horizontal ? 22 : 1;
        ToolRule.Margin = horizontal ? new Thickness(4, 0) : new Thickness(0, 4);
        ToolScroll.HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        ToolScroll.VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ToolScroll.Offset = default;
        ToolsPane.HorizontalAlignment = HorizontalAlignment.Center;
        ToolsPane.VerticalAlignment = mode is Toolbar.BoardTop or Toolbar.WindowTop ? VerticalAlignment.Top :
            horizontal ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        for (int i = 0; i < _toolbarChecks.Count; i++) _toolbarChecks[i].IsVisible = (int)mode == i;
        FitTools();
    }

    private void FitTools()
    {
        if (!ToolsPane.IsVisible)
        {
            Field.Margin = default;
            return;
        }
        bool horizontal = !VerticalTools;
        bool detached = _floating.TryGetValue(Pane.Tools, out var host);
        double width = detached ? host!.Bounds.Width : WindowTools ? Bounds.Width : PlayfieldPane.Bounds.Width;
        double height = detached ? host!.Bounds.Height : Workspace.Bounds.Height;
        int count = 11 + (_alphaRail.IsVisible ? _alphaRail.Children.Count : 0);
        double size = horizontal ? Math.Clamp(Math.Floor((width - 60) / count), 26, 36) : 34;
        double buttonHeight = horizontal ? 29 : Math.Clamp(Math.Floor((height - 49) / count), 23, 32);
        foreach (var button in _buttons) { button.Width = size; button.Height = buttonHeight; }
        foreach (var button in _alphaRail.Children) { button.Width = size; button.Height = buttonHeight; }
        BreakLock.Width = ExLock.Width = size;
        BreakLock.Height = ExLock.Height = buttonHeight;
        double pad = BoardTools && !detached ? (width < 350 ? 60 : 46) : 0;
        double top = _toolbar == Toolbar.BoardTop ? pad : 0;
        double bottom = _toolbar == Toolbar.Floating ? pad : 0;
        Field.Margin = new Thickness(0, top, 0, bottom);
        Overlay.Margin = new Thickness(7, top + 6, 7, width < 795 ? bottom + 3 : 6);
    }

    private void WireResize(Border handle, int side)
    {
        Point start = default;
        double initial = 0;
        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(this);
            initial = side < 0 ? TimelinePane.Bounds.Height :
                Workspace.ColumnDefinitions[Grid.GetColumn(handle) + (side == 0 ? -1 : 1)].ActualWidth;
            e.Pointer.Capture(handle);
        };
        handle.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != handle) return;
            var delta = e.GetPosition(this) - start;
            if (side < 0)
                _trackHeight = Math.Clamp(initial + delta.Y * (_timelineTop ? 1 : -1), 130, Math.Max(130, Bounds.Height - 356));
            else
            {
                double next = initial + delta.X * (side == 0 ? 1 : -1);
                if (OutputView) _exportWidth = Math.Clamp(next, 336, Bounds.Width * .63);
                else if (side == 0) _leftWidth = Math.Clamp(next, 182, Bounds.Width * .62);
                else _rightWidth = Math.Clamp(next, 182, Bounds.Width * .62);
            }
            ApplyPanels();
        };
        handle.PointerReleased += (_, e) => e.Pointer.Capture(null);
    }

    private void ArrangeWorkspace(bool timeline, bool strip)
    {
        // During preview the editor board returns to the main window. Its saved
        // placement, like the other editors, survives the temporary mode change.
        foreach (var pane in _placements.Keys.ToArray())
        {
            if (!LibraryHost.IsVisible && ContentOf(pane).IsVisible && !(pane == Pane.Board && OutputView) &&
                !(pane == Pane.Timeline && !timeline))
                Float(pane);
            else Reattach(pane);
        }

        bool top = _timelineTop && timeline && !_floating.ContainsKey(Pane.Timeline);
        bool floatingTrack = _floating.ContainsKey(Pane.Timeline);
        int trackRow = top ? 2 : 5, editorRow = top ? 5 : 2;
        Grid.SetRow(Workspace, editorRow);
        Grid.SetRow(TimelineHost, trackRow);
        bool dockTools = ToolsPane.IsVisible && !_floating.ContainsKey(Pane.Tools);
        double header = dockTools && _toolbar == Toolbar.WindowTop ? 47 : 0;
        double footer = dockTools && _toolbar == Toolbar.WindowBottom ? 47 : 0;
        bool trackLast = !top && !floatingTrack;
        double trackPadding = top ? header : trackLast ? footer : 0;
        Workspace.Margin = _full ? default : new Thickness(9, top ? 0 : header + 7, 9, trackLast ? 0 : footer);
        TimelineHost.Margin = floatingTrack ? default : new Thickness(9, top ? header + 7 : 0, 9, trackLast ? footer : 0);
        BottomSplit.IsVisible = timeline && !floatingTrack;
        double height = Math.Clamp(_trackHeight, 130, Math.Max(130, Bounds.Height - 356));
        double trackSize = strip ? 106 : OutputView || floatingTrack ? 0 : 41 + (timeline ? height : 0) + (top ? 7 : 0) + trackPadding;
        var rows = Layout.RowDefinitions;
        rows[editorRow].Height = GridLength.Star;
        rows[trackRow].Height = new GridLength(trackSize);
        rows[3].Height = new GridLength(BottomSplit.IsVisible || strip ? 8 : 0);
        rows[4].MaxHeight = strip ? 38 : 0;

        Pane?[] slots = OutputView
            ? [_outputRight ? null : Pane.Output, Pane.Board, _outputRight ? Pane.Output : null]
            : [_order[0], _order[1], _order[2]];
        for (int i = 0; i < 3; i++)
            if (slots[i] is Pane pane && (!ContentOf(pane).IsVisible || _floating.ContainsKey(pane)))
                slots[i] = null;
        if (slots[1] == null)
        {
            int fill = slots[0] == Pane.Board || slots[2] == null ? 0 : 2;
            slots[1] = slots[fill];
            slots[fill] = null;
        }
        _dockAll.IsVisible = slots[1] == null;
        double Minimum(Pane? pane) => pane switch
        {
            Pane.Output => MediaRail.IsVisible ? 406 : 336, Pane.Inspector => 236, Pane.Board => 230, Pane.Simai => 182, _ => 0
        };
        double Size(int slot, double desired) => slots[slot] == null ? 0 :
            Math.Max(Minimum(slots[slot]), OutputView ? _exportWidth : desired);
        double left = Size(0, _leftWidth), right = Size(2, _rightWidth);
        double rail = dockTools && VerticalTools ? 54 : 0;
        double available = Math.Max(0, Bounds.Width - 18 - rail - (left > 0 ? 8 : 0) - (right > 0 ? 8 : 0)
            - Math.Max(Minimum(slots[1]), MediaRail.IsVisible ? 444 : 280));
        if (left + right > available)
        {
            double minLeft = Minimum(slots[0]), minRight = Minimum(slots[2]);
            double spare = Math.Max(0, available - minLeft - minRight);
            double ratio = spare / Math.Max(1, left + right - minLeft - minRight);
            left = minLeft + (left - minLeft) * ratio;
            right = minRight + (right - minRight) * ratio;
        }
        for (int i = 0; i < 3; i++)
            if (slots[i] is Pane pane) Grid.SetColumn(ContentOf(pane), i * 2 + 1);
        var columns = Workspace.ColumnDefinitions;
        columns[0].Width = new GridLength(_toolbar == Toolbar.Left ? rail : 0);
        columns[6].Width = new GridLength(_toolbar == Toolbar.Right ? rail : 0);
        columns[1].Width = new GridLength(left);
        columns[2].Width = new GridLength((left > 0 ? 8 : 0) + (_toolbar == Toolbar.AfterLeft ? rail : 0));
        columns[4].Width = new GridLength((right > 0 ? 8 : 0) + (_toolbar == Toolbar.BeforeRight ? rail : 0));
        LeftSplit.Width = RightSplit.Width = 8;
        LeftSplit.HorizontalAlignment = HorizontalAlignment.Left;
        RightSplit.HorizontalAlignment = HorizontalAlignment.Right;
        columns[5].Width = new GridLength(right);
        // The preparation and export panels span the full height next to the player.
        bool besidePlayer = MediaRail.IsVisible && strip && !_floating.ContainsKey(Pane.Output);
        Grid.SetRowSpan(Workspace, besidePlayer ? 4 : 1);
        PlayfieldPane.Margin = besidePlayer ? new Thickness(0, 0, 0, trackSize + rows[3].Height.Value + rows[4].MaxHeight) : default;
        OutputBar.Margin = OutputTimeline.Margin = besidePlayer
            ? new Thickness(9 + left + columns[2].Width.Value, 0, 9 + right + columns[4].Width.Value, 0) : default;
        if (_floating.TryGetValue(Pane.Output, out var output)) output.MinWidth = Math.Max(360, Minimum(Pane.Output));
        LeftSplit.IsVisible = left > 0;
        RightSplit.IsVisible = right > 0;
        PlayfieldPane.CornerRadius = _full ? default : new CornerRadius(12);
        PlayfieldPane.BorderThickness = _full ? default : new Thickness(1);
        FitTools();
    }

    private DockState CaptureDocking()
    {
        foreach (var (pane, win) in _floating) Remember(pane, win);
        return new(_order, _timelineTop, _outputRight, _exportWidth, _toolbar, [.. _placements.Values]);
    }

    private void RestoreDocking(DockState? state)
    {
        _placements.Clear();
        foreach (var pane in _floating.Keys.ToArray()) Reattach(pane);
        _order = state?.Order is { Length: 3 } order && order.Order().SequenceEqual(DefaultOrder) ?
            [.. order] : [.. DefaultOrder];
        _timelineTop = state?.TimelineTop ?? false;
        _outputRight = state?.OutputRight ?? false;
        if (state != null) _exportWidth = Math.Clamp(state.OutputWidth, 336, 1800);
        foreach (var place in state?.Windows ?? [])
            if (Enum.IsDefined(place.Pane)) _placements[place.Pane] = place;
        SetToolbar(state != null && Enum.IsDefined(state.Toolbar) ? state.Toolbar : Toolbar.Floating);
    }

    private void DockAll()
    {
        _placements.Clear();
        foreach (var pane in _floating.Keys.ToArray()) Reattach(pane);
        ApplyPanels();
    }

    private void ToggleDock(Pane pane)
    {
        if (_placements.Remove(pane)) Reattach(pane);
        else Detach(pane, this.PointToScreen(new Point(64, 88)));
        ApplyPanels();
    }

    private void Detach(Pane pane, PixelPoint position)
    {
        var bounds = ContentOf(pane).Bounds;
        if (pane == Pane.Tools)
        {
            _placements[pane] = new(pane, position.X, position.Y, VerticalTools ? 68 : 482, VerticalTools ? 430 : 56);
            return;
        }
        _placements[pane] = new(pane, position.X, position.Y,
            Math.Max(pane == Pane.Timeline ? 920 : 335, bounds.Width),
            Math.Max(pane == Pane.Timeline ? 245 : 400, bounds.Height));
    }

    private void Remember(Pane pane, Window win)
    {
        if (_placements.ContainsKey(pane) && win.WindowState == WindowState.Normal && win.Bounds.Width > 0)
            _placements[pane] = new(pane, win.Position.X, win.Position.Y, win.Bounds.Width, win.Bounds.Height);
    }

    private Grid Home(Pane pane) => pane switch
    {
        Pane.Timeline => Layout, Pane.Tools when BoardTools => BoardGrid,
        Pane.Tools when WindowTools => Layout, _ => Workspace
    };

    private void Float(Pane pane)
    {
        if (_floating.ContainsKey(pane)) return;
        var saved = _placements[pane];
        var requested = new PixelPoint(saved.X, saved.Y);
        var screen = Screens.ScreenFromPoint(requested) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        double minWidth = pane switch { Pane.Timeline => 920, Pane.Output => 360, Pane.Board => 320, Pane.Simai => 205, _ => 246 };
        double minHeight = pane == Pane.Timeline ? 190 : 260;
        if (pane == Pane.Tools) (minWidth, minHeight) = VerticalTools ? (54, 200) : (260, 51);
        double scale = screen?.Scaling ?? RenderScaling;
        var area = screen?.WorkingArea ?? new PixelRect(Position, PixelSize.FromSize(Bounds.Size, scale));
        double width = Math.Clamp(saved.Width, minWidth, Math.Max(minWidth, area.Width / scale - 20));
        double height = Math.Clamp(saved.Height, minHeight, Math.Max(minHeight, area.Height / scale - 60));
        var pos = new PixelPoint(
            Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - (int)(width * scale) - 12)),
            Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)(height * scale) - 48)));
        var win = new Window
        {
            Title = PaneName(pane) + " · MaiForge", Icon = Icon, ShowInTaskbar = false,
            ShowActivated = ShowActivated, FontSize = FontSize, Foreground = Palette.Text, Background = Palette.Panel,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = pos, MinWidth = minWidth, MinHeight = minHeight,
            Width = width, Height = height, IsEnabled = Layout.IsEnabled
        };
        if (pane == Pane.Tools) win.SizeChanged += (_, _) => FitTools();
        WireWorkspaceKeys(win);
        bool closingOwner = false;
        win.Closing += (_, e) => closingOwner = e.CloseReason is WindowCloseReason.OwnerWindowClosing
            or WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        win.Closed += (_, _) =>
        {
            if (!_floating.Remove(pane)) return;
            _placements.Remove(pane);
            win.Content = null;
            Home(pane).Children.Add(ContentOf(pane));
            if (!closingOwner && IsVisible) ApplyPanels();
        };
        var content = ContentOf(pane);
        Home(pane).Children.Remove(content);
        _floating[pane] = win;
        win.Content = content;
        try { win.Show(this); }
        catch
        {
            _placements.Remove(pane);
            Reattach(pane);
            throw;
        }
    }

    private void Reattach(Pane pane)
    {
        if (!_floating.Remove(pane, out var win)) return;
        Remember(pane, win);
        win.Content = null;
        Home(pane).Children.Add(ContentOf(pane));
        win.Close();
    }

    private void WireGrip(Border grip, Pane pane)
    {
        PixelPoint start = default;
        bool dragging = false, toggle = false;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            toggle = e.ClickCount == 2;
            start = grip.PointToScreen(e.GetPosition(grip));
            dragging = false;
            e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != grip) return;
            var at = grip.PointToScreen(e.GetPosition(grip));
            if (!dragging && Math.Abs(at.X - start.X) + Math.Abs(at.Y - start.Y) < 6 * RenderScaling) return;
            dragging = true;
            Point local = this.PointToClient(at);
            if (!new Rect(Bounds.Size).Contains(local))
            {
                DropHint.IsVisible = false;
                Info(Tr("松开以独立显示"));
                return;
            }
            var (_, rect, label) = DockTarget(pane, local);
            DropText.Text = label;
            Canvas.SetLeft(DropHint, rect.X);
            Canvas.SetTop(DropHint, rect.Y);
            DropHint.Width = rect.Width;
            DropHint.Height = rect.Height;
            DropHint.IsVisible = true;
        };
        grip.PointerCaptureLost += (_, _) => { DropHint.IsVisible = false; dragging = false; };
        grip.PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured != grip) return;
            var at = grip.PointToScreen(e.GetPosition(grip));
            bool commit = dragging;
            e.Pointer.Capture(null);
            if (!commit)
            {
                if (toggle) ToggleDock(pane);
                return;
            }
            var local = this.PointToClient(at);
            if (!new Rect(Bounds.Size).Contains(local))
            {
                if (_floating.TryGetValue(pane, out var win)) win.Position = at;
                else Detach(pane, at);
            }
            else
            {
                int slot = DockTarget(pane, local).Slot;
                _placements.Remove(pane);
                Reattach(pane);
                if (pane == Pane.Tools) SetToolbar((Toolbar)slot);
                else if (pane == Pane.Timeline) _timelineTop = slot == 0;
                else if (pane == Pane.Output) _outputRight = slot == 2;
                else
                {
                    int previous = Array.IndexOf(_order, pane);
                    (_order[previous], _order[slot]) = (_order[slot], _order[previous]);
                }
            }
            ApplyPanels();
            ShowOutputHint();
        };
    }

    private (int Slot, Rect Hint, string Title) DockTarget(Pane pane, Point cursor)
    {
        var bounds = new Rect(9, 83, Bounds.Width - 18, Bounds.Height - 106);
        if (pane == Pane.Tools) return ToolTarget(bounds, cursor);
        if (pane == Pane.Timeline)
        {
            bool top = cursor.Y < bounds.Center.Y;
            double height = Math.Min(bounds.Height * .44, _trackHeight + 41);
            return (top ? 0 : 2, new(bounds.X, top ? bounds.Top : bounds.Bottom - height, bounds.Width, height),
                top ? Tr("停靠到顶部") : Tr("停靠到底部"));
        }
        double edge = pane == Pane.Output ? bounds.Width / 2 : bounds.Width * .26;
        int slot = cursor.X < bounds.Left + edge ? 0 : cursor.X >= bounds.Right - edge ? 2 : 1;
        double x = bounds.X, width = bounds.Width;
        if (pane != Pane.Output && LeftSplit.IsVisible && RightSplit.IsVisible)
        {
            // When all three panels are visible use their actual splitter positions.
            slot = cursor.X < bounds.X + LeftSplit.Bounds.Center.X ? 0 :
                cursor.X > bounds.X + RightSplit.Bounds.Center.X ? 2 : 1;
            var target = ContentOf(_order[slot]).Bounds;
            x += target.Left;
            width = target.Width;
        }
        else
        {
            if (slot != 0) x += slot == 1 ? edge : width - edge;
            width = slot == 1 ? width - 2 * edge : edge;
        }
        double y = Workspace.TranslatePoint(default, this)?.Y ?? bounds.Y;
        return (slot, new(x, y, width, Workspace.Bounds.Height),
            slot == 0 ? Tr("停靠到左侧") : slot == 1 ? Tr("停靠到中间") : Tr("停靠到右侧"));
    }

    private (int Slot, Rect Hint, string Title) ToolTarget(Rect bounds, Point cursor)
    {
        var work = new Rect(Workspace.TranslatePoint(default, this) ?? bounds.TopLeft, Workspace.Bounds.Size);
        if (VerticalTools)
        {
            (Toolbar mode, double x)[] stops = [
                (Toolbar.Left, work.Left), (Toolbar.Right, work.Right),
                (Toolbar.AfterLeft, work.Left + LeftSplit.Bounds.Center.X),
                (Toolbar.BeforeRight, work.Left + RightSplit.Bounds.Center.X)];
            var target = stops.Where(s => s.mode switch
            {
                Toolbar.AfterLeft => LeftSplit.IsVisible, Toolbar.BeforeRight => RightSplit.IsVisible, _ => true
            }).MinBy(s => Math.Abs(cursor.X - s.x));
            return ((int)target.mode, new(Math.Clamp(target.x - 30, work.Left, work.Right - 60), work.Top, 60, work.Height),
                Tr("竖排"));
        }
        var board = new Rect(PlayfieldPane.TranslatePoint(default, this) ?? work.TopLeft, PlayfieldPane.Bounds.Size);
        bool onBoard = !_floating.ContainsKey(Pane.Board) && board.Contains(cursor) &&
            cursor.Y > bounds.Top + 25 && cursor.Y < bounds.Bottom - 25;
        var zone = onBoard ? board : bounds;
        bool above = cursor.Y < zone.Center.Y;
        var mode = onBoard ? above ? Toolbar.BoardTop : Toolbar.Floating
            : above ? Toolbar.WindowTop : Toolbar.WindowBottom;
        double width = Math.Min(470, zone.Width);
        return ((int)mode, new(zone.Center.X - width / 2, above ? zone.Top : zone.Bottom - 48, width, 48),
            onBoard ? (above ? Tr("横排 · 圆盘上方") : Tr("横排 · 圆盘下方")) :
                (above ? Tr("横排 · 窗口上方") : Tr("横排 · 窗口下方")));
    }
}
