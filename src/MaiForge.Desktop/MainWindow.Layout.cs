// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Data;
using Avalonia.Media;
using System.Text.Json;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record WorkspaceSettings(double Left, double Right, double Bottom, Display Display, bool Types,
        int Division, double Scale, double Volume, double ClickLevel, double Offset, bool Advance, double AnswerDelay = 0,
        bool ShowCode = true, bool ShowInspector = true, bool ShowTimeline = true, bool SnapMarkers = true,
        float LaneHeight = DefaultLaneHeight);

    private bool _showCode = true, _showInspector = true, _showTimeline = true;

    private void WireCaption()
    {
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = false;
            ExtendClientAreaTitleBarHeightHint = -1;
            MinimizeWindow.IsVisible = MaximizeWindow.IsVisible = CloseWindow.IsVisible = false;
            Code.FontFamily = new FontFamily("Menlo,PingFang SC,Hiragino Sans");
            Timecode.FontFamily = Total.FontFamily = new FontFamily("Menlo");
            return;
        }
        var maximize = Geometry.Parse("M0 0H11V11H0Z M1 1V10H10V1Z");
        var restore = Geometry.Parse("M0 2H9V11H0Z M1 3V10H8V3Z M2 0H11V9H10V1H2Z");
        void UpdateCaption()
        {
            bool large = WindowState == WindowState.Maximized;
            WindowSizeIcon.Data = large ? restore : maximize;
            string title = large ? Tr("还原窗口") : Tr("最大化");
            AutomationProperties.SetName(MaximizeWindow, title);
            ToolTip.SetTip(MaximizeWindow, title);
        }
        MinimizeWindow.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeWindow.Click += (_, _) => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal : WindowState.Maximized;
        CloseWindow.Click += (_, _) => Close();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateCaption(); };
        _refreshLanguage += UpdateCaption;
        UpdateCaption();
    }

    private static MenuItem CheckMenuItem(string title, out TextBlock check)
    {
        check = Label("✓", 15, Palette.Accent);
        var item = new MenuItem
        {
            Header = Pair(Label(title, 13, Palette.Text), check, "140,20"), StaysOpenOnClick = true
        };
        AutomationProperties.SetName(item, title);
        return item;
    }

    private MenuItem LayoutMenu()
    {
        var menu = new MenuItem { Header = Tr("布局") };
        void AddSwitch(string title, Control pane, Action<bool> set)
        {
            var item = CheckMenuItem(title, out var check);
            check.Bind(IsVisibleProperty, new Binding(nameof(IsVisible)) { Source = pane, Mode = BindingMode.OneWay });
            item.Click += (_, _) =>
            {
                bool show = !pane.IsVisible;
                CloseExport();
                set(show);
                if (_preview) SetPreview(false);
                else ApplyPanels();
                Info(title + (show ? Tr("已开启") : Tr("已关闭")));
            };
            menu.Items.Add(item);
        }
        AddSwitch(Tr("Simai 编辑页"), CodePane, show => _showCode = show);
        AddSwitch(Tr("属性页"), InspectorPane, show => _showInspector = show);
        AddSwitch(Tr("时间轴"), Timeline, show => _showTimeline = show);
        return menu;
    }

    private void ShowProject()
    {
        CloseExport();
        _showInspector = true;
        SelectTab(2);
        ApplyPanels();
    }

    private void ApplyPanels()
    {
        // Clamp the measured size only. The user's splitter positions stay in Width / Height.
        void Column(int index, Control control, bool visible, double minimum = 0)
        {
            var column = Workspace.ColumnDefinitions[index];
            column.MinWidth = visible ? minimum : 0;
            column.MaxWidth = visible ? double.PositiveInfinity : 0;
            control.IsVisible = visible;
        }
        bool editing = !OutputView;
        bool code = _showCode && editing, inspector = _showInspector && editing;
        bool timeline = _showTimeline && !_full && editing;
        bool still = ExportPane.IsVisible && _exportTab == 4 && !_coverLayout.UsesFrame &&
            !_coverLayout.Layers.Any(l => l.Visible && l.Text.Contains("{time}"));
        bool strip = !_full && OutputView && !still && (MovieView || _exportTab is -1 or 2 or 3 or 4);
        OutputBar.IsVisible = OutputTimeline.IsVisible = strip;
        NewLevel.IsVisible = editing;
        LevelArea.IsVisible = editing || _preview || _exportTab is 1 or 2 or 3 or 4;
        TransportBar.IsVisible = SelectionCount.IsVisible = editing && !_full;
        Overlay.IsVisible = EditSettings.IsVisible = editing && !_full;
        Column(0, ToolsPane, editing);
        Column(1, CodePane, code, 150);
        Column(2, LeftSplit, code);
        bool exporting = ExportPane.IsVisible;
        Column(4, RightSplit, inspector || exporting);
        Column(5, exporting ? ExportPane : InspectorPane, inspector || exporting, exporting ? 284 : 218);
        InspectorPane.IsVisible = inspector && !exporting;
        Layout.RowDefinitions[3].MaxHeight = timeline ? double.PositiveInfinity : 0;
        Layout.RowDefinitions[4].MaxHeight = strip || TransportBar.IsVisible ? double.PositiveInfinity : 0;
        Layout.RowDefinitions[5].MaxHeight = strip ? 106 : timeline ? double.PositiveInfinity : 0;
        BottomSplit.IsVisible = TimelinePane.IsVisible = Timeline.IsVisible = TimelineZoom.IsVisible = timeline;
        ByKey.IsVisible = ByType.IsVisible = timeline;
        AxisTitle.IsVisible = timeline && Bounds.Width >= 1100;
        if (timeline) Timeline.InvalidateVisual();
        else { TempoPopup.IsVisible = false; SetRulerPointer(null); }
        Field.InvalidateVisual();
    }

    private void ResetLayoutNow()
    {
        if (_full) ToggleFull();
        CloseExport();
        if (_preview) SetPreview(false);
        _showCode = _showInspector = _showTimeline = true;
        MarkerSnap.IsChecked = true;
        Workspace.ColumnDefinitions[1].Width = new GridLength(Math.Clamp(Bounds.Width * .205, 196, 390));
        Workspace.ColumnDefinitions[5].Width = new GridLength(Math.Clamp(Bounds.Width * .203, 237, 360));
        Workspace.ColumnDefinitions[3].MinWidth = 210;
        Layout.RowDefinitions[5].Height = new GridLength(Math.Clamp(Bounds.Height * .32, 190, 370));
        ApplyPanels();
        SetDisplay(_display with { Zoom = 1, Zones = true, Guides = false });
        ResetLaneHeight();
        GroupTracks(false);
    }

    private void SetPreview(bool preview)
    {
        bool restore = ExportPane.IsVisible && _preview == preview;
        CloseExport();
        if (_preview != preview)
        {
            Pause();
            if (preview) { FlushText(); AnalyzeOn(CheckTiming.PlayOrPreview); }
            Record.IsChecked = false;
            _preview = preview;
            if (preview) ResetOutput();
            else { _band = null; UpdateCursor(false); }
            UpdatePreviewAspect();
            RefreshModifierLights();
            CancelGesture();
        }
        ApplyPanels();
        ShowOutputHint();
        EditMode.IsChecked = !preview;
        ViewMode.IsChecked = preview;
        if (!restore) Field.Focus();
    }

    private void ToggleFull()
    {
        ExportTasks.IsVisible = false;
        if (!_full) { _previousState = WindowState; _beforeFull = _preview; }
        _full = !_full;
        foreach (var child in Layout.Children)
        {
            int row = Grid.GetRow(child);
            if (row is 2 or 3 or 5) continue;
            child.IsVisible = !_full;
            Layout.RowDefinitions[row].MaxHeight = _full ? 0 : double.PositiveInfinity;
        }
        Overlay.IsVisible = !_full;
        SetPreview(_full || _beforeFull);
        WindowState = _full ? WindowState.FullScreen : _previousState;
    }

    private static string LayoutPath => Path.Combine(LocalMedia.Root, "workspace.json");

    private void SaveLayout()
    {
        var cols = Workspace.ColumnDefinitions;
        var state = new WorkspaceSettings(cols[1].Width.Value, (_inspectorWidth ?? cols[5].Width).Value, Layout.RowDefinitions[5].Height.Value,
            _display, Types, Division, _pps, Volume.Value, _mix.Answer, _offsetMs, _advance, _answerDelayMs,
            _showCode, _showInspector, _showTimeline, MarkerSnap.IsChecked == true, RowHeight);
        Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
        string temp = LayoutPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state));
            File.Move(temp, LayoutPath, true);
        }
        finally { File.Delete(temp); }
        Info(Tr("已保存启动布局和预览设置"));
    }

    private void LoadLayout()
    {
        if (!File.Exists(LayoutPath)) return;
        var state = JsonSerializer.Deserialize<WorkspaceSettings>(File.ReadAllText(LayoutPath));
        if (state?.Display == null) return;
        Workspace.ColumnDefinitions[1].Width = new GridLength(Math.Clamp(state.Left, 150, Bounds.Width * .3));
        Workspace.ColumnDefinitions[5].Width = new GridLength(Math.Clamp(state.Right, 218, Bounds.Width * .3));
        Layout.RowDefinitions[5].Height = new GridLength(Math.Clamp(state.Bottom, 170, Bounds.Height * .45));
        MarkerSnap.IsChecked = state.SnapMarkers;
        (_showCode, _showInspector, _showTimeline) = (state.ShowCode, state.ShowInspector, state.ShowTimeline);
        ApplyPanels();
        SetDisplay(state.Display with
        {
            Zoom = Math.Clamp(state.Display.Zoom, .4f, 1.8f),
            Speed = Math.Clamp(state.Display.Speed, 1, 20),
            TouchSpeed = Math.Clamp(state.Display.TouchSpeed, 1, 20),
            StarLead = Math.Clamp(state.Display.StarLead, Display.MinStarLead, Display.MaxStarLead),
            Brightness = Math.Clamp(state.Display.Brightness, 0, 95), Layers = state.Display.Layers ?? new()
        });
        SetLaneHeight(state.LaneHeight, Top);
        GroupTracks(state.Types);
        _pps = Math.Clamp(state.Scale, 20, 2000);
        if (Array.IndexOf(_divs, state.Division) is >= 0 and var index) GridSize.SelectedIndex = index;
        Volume.Value = Math.Clamp(state.Volume, 0, 100);
        _mix = _mix with { Answer = (float)Math.Clamp(state.ClickLevel, 0, 1) };
        _offsetMs = Math.Clamp(state.Offset, -1000, 1000);
        _advance = state.Advance;
        _answerDelayMs = Math.Clamp(state.AnswerDelay, -1000, 1000);
    }
}
