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
        float LaneHeight = DefaultLaneHeight, DockState? Docking = null, int OnsetDensity = 5);

    private bool _showCode = true, _showInspector = true, _showTimeline = true;

    private void WireCaption()
    {
        UpdateAvailable.Click += (_, _) =>
        {
            if (_availableRelease is { } release) Run(() => ShowUpdates(release));
        };
        if (OperatingSystem.IsMacOS())
        {
            // Keep the native traffic lights in the extended title bar.
            CaptionBrandMenu.Margin = new Thickness(MacCaptionInset, 0, 0, 0);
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
            CloseWindow.Classes.Set("maximized", large);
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

    internal const double MacCaptionInset = 84;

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
        AddDockCommands(menu);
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
        bool library = LibraryHost.IsVisible;
        Workspace.IsVisible = !library;
        bool editing = !OutputView && !library;
        bool timeline = _showTimeline && !_full && editing;
        bool still = ExportPane.IsVisible && _exportTab == 4 && !_coverLayout.UsesFrame &&
            !_coverLayout.Layers.Any(l => l.Visible && l.Text.Contains("{time}"));
        bool strip = !_full && OutputView && !still && (MovieView || _exportTab is -1 or 2 or 3 or 4);
        OutputBar.IsVisible = OutputTimeline.IsVisible = strip;
        NewLevel.IsVisible = editing;
        BatchTitle.IsVisible = BatchVideo;
        if (!BatchVideo) BatchPrompt.IsVisible = false;
        SongName.IsVisible = !BatchVideo && !(library && _source == "新工程" && !Dirty);
        LevelArea.IsVisible = !library && !BatchVideo && (editing || _preview || _exportTab is 1 or 2 or 3 or 4);
        TransportBar.IsVisible = SelectionCount.IsVisible = editing && !_full;
        Overlay.IsVisible = EditSettings.IsVisible = editing && !_full;
        CodePane.IsVisible = editing && _showCode;
        InspectorPane.IsVisible = editing && _showInspector;
        FlushInspector();
        ExportHost.IsVisible = ExportPane.IsVisible;
        MediaRail.IsVisible = ExportPane.IsVisible;
        if (!MediaRail.IsVisible) MediaRail.Child = null;
        if (!MediaRail.IsVisible || _exportTab != -1) ClearRhythmPanel();
        ToolsPane.IsVisible = editing;
        TimelineHost.IsVisible = editing && !_full;
        TimelineGrip.IsVisible = TimelinePane.IsVisible = Timeline.IsVisible = TimelineZoom.IsVisible = timeline;
        ArrangeWorkspace(timeline, strip);
        ByKey.IsVisible = ByType.IsVisible = timeline;
        FitTransport();
        if (timeline) Timeline.InvalidateVisual();
        else { PlaybackCursor.IsVisible = TempoPopup.IsVisible = false; SetRulerPointer(null); SetTimelinePointer(null); }
        Field.InvalidateVisual();
    }

    private void ResetLayoutNow()
    {
        if (_full) ToggleFull();
        CloseExport();
        if (_preview) SetPreview(false);
        _showCode = _showInspector = _showTimeline = true;
        _density = 5;
        _rangeDensity = 0;
        RefreshOnsets();
        MarkerSnap.IsChecked = true;
        RestoreDocking(null);
        _leftWidth = Math.Clamp(Bounds.Width * .205, 244, 390);
        _rightWidth = Math.Clamp(Bounds.Width * .19, 196, 360);
        // Leave room for the ruler, the audio waveform and ten unscaled key lanes.
        _trackHeight = Math.Clamp(Bounds.Height * .31, 240, 370);
        _exportWidth = Math.Clamp(Bounds.Width * .28, 352, 416);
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
        var state = new WorkspaceSettings(_leftWidth, _rightWidth, _trackHeight,
            _display, Types, Division, _pps, Volume.Value, _mix.Answer, _offsetMs, _advance, _answerDelayMs,
            _showCode, _showInspector, _showTimeline, MarkerSnap.IsChecked == true, RowHeight, CaptureDocking(), _density);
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
        // Previous workspaces used the reverse order for the two side panels.
        _leftWidth = Math.Clamp(state.Docking == null ? state.Right : state.Left, 180, 1600);
        _rightWidth = Math.Clamp(state.Docking == null ? state.Left : state.Right, 180, 1600);
        _trackHeight = Math.Clamp(state.Bottom, 130, 1200);
        RestoreDocking(state.Docking);
        MarkerSnap.IsChecked = state.SnapMarkers;
        _density = Densities.Contains(state.OnsetDensity) ? state.OnsetDensity : 5;
        if (_onsets != null) RefreshOnsets();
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
