// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using System.Globalization;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal enum Tool { Select, Tap, Hold, Slide, Wifi, Touch, TouchHold, Erase, Pan }

public sealed partial class MainWindow : Window
{
    private static string Blank => "&title=" + Tr("新谱面") + "\n&artist=\n&first=0\n&lv_5=\n&inote_5=(150){16}\nE\n";
    private SimaiDocumentEditor _editor;
    private MaiForgeProjectSession? _session;
    private string _id = "5", _source = "新工程";
    private Scene _scene = null!;
    private Scene? _previousScene;
    private readonly Transport _transport = new();
    private AudioTrack? _track;
    private string? _background;
    private readonly Artwork _art = new();
    private Display _display = new();
    private readonly PlaybackClock _timer;
    private readonly PreviewRenderer _renderer = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private readonly DispatcherTimer _recovery = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _autosave = new();
    private Task _autoWrite = Task.CompletedTask;
    private Dictionary<string, string> Drafts => _editor.TextDrafts;
    private bool _sync, _pendingText, _mediaDirty, _preview, _full, _busy, _closeAllowed;
    private WindowState _previousState;
    private double _seconds, _pps = 175, _origin = -.15, _loopA, _loopB;
    private double _offsetMs, _answerDelayMs;
    private SoundMix _mix = SoundMix.Default;
    private SoundMix PlaybackMix => _auditionEnd.HasValue ? FinalMix : Answer.IsChecked == true ? _mix : _mix with { Answer = 0 };
    private readonly double[] _rates = [.25, .5, .75, .9, 1, 1.25, 1.5, 2];
    private const int WholeBar = 0, WholePulse = -1;
    private TimeSignature _meter = TimeSignature.CommonTime;
    private int[] _divs = [];
    private static readonly int[] Divisions = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192];
    private readonly List<double> _marks = [];
    private readonly List<Placement> _take = [];
    private readonly HashSet<Key> _held = [];
    private readonly HashSet<string> _selected = [];
    private readonly HashSet<int> _hidden = [], _locked = [];
    private Tool _tool;
    private int _tab, _key = 1, _endKey = 5, _turn;
    private string _shape = "-", _zone = "C";
    private Beat _length = new(1,1), _wait = new(1,1);
    private bool _advance, _drawSlides = true, _waveform = true;
    private int Division => GridSize.SelectedIndex is >= 0 and var index && index < _divs.Length ? _divs[index] : 16;
    private Beat Step => Division switch
    {
        WholeBar => _meter.AtPulse(_meter.Numerator),
        WholePulse => _meter.AtPulse(1),
        _ => new Beat(4, Division)
    };

    private void SetGridMeter(TimeSignature meter, bool refreshLabels = false)
    {
        if (!meter.IsValid()) meter = TimeSignature.CommonTime;
        if (!refreshLabels && _meter == meter && _divs.Length != 0) return;
        int previous = Division;
        _meter = meter;
        // Only offer note values that divide the bar exactly, so stepping never skips a downbeat.
        _divs = [.. Divisions.Where(meter.FitsBar), WholePulse, WholeBar];
        GridSize.ItemsSource = _divs.Select(x => x switch
        {
            WholeBar => Tr("整小节"), WholePulse => Tr("整拍"), _ => "1/" + x
        }).ToArray();
        int index = Array.IndexOf(_divs, previous);
        GridSize.SelectedIndex = index >= 0 ? index : Array.FindIndex(_divs, d => d >= previous);
        ToolTip.SetTip(GridSize, Fmt($"拍号 {meter}   ·   整拍为 1/{meter.Denominator}，每小节 {meter.Numerator} 拍"));
    }
    private SimaiDocument Doc => _editor.Document;
    private SimaiDifficulty SourceChart => Doc.Difficulties.First(d => d.Id == _id);
    private SimaiDifficulty Chart => _draftAnalysis?.Preview ?? SourceChart;
    private SimaiNote[] Selection { get; set; } = [];
    private void SyncSelection(bool clear = false)
    {
        _videoSelection = null;
        _clipSelection = null;
        _alphaSelection = null;
        _noisePeers = []; _addingNoise = false;
        _cueSet.Clear();
        _linkedNotes = [];
        _affected.Clear();
        _linksPending = false;
        if (_linkIndex?.Alpha != _scene.Alpha) _linkIndex = null;
        _clipSet.Clear();
        _selected.Clear();
        if (!clear) _selected.UnionWith(_editor.Selected);
        Selection = _selected.Count == 0 ? [] : Chart.Notes.Where(n => InLayer(n.Stream) && _selected.Contains(n.Id)).ToArray();
        if (_layers != null && _selected.Count != Selection.Length) _selected.IntersectWith(Selection.Select(n => n.Id));
    }
    private bool Dirty => _editJob != null || (_session?.IsDirty ?? _editor.IsDirty) || VideoDirty || _mediaDirty || _pendingText;
    private double Duration => ExportRange.WholeEnd(_scene.End, _art.Media?.Mix ?? _track, _art.Media?.End ?? 0);
    private double StartTime => Math.Min(0, (double)Chart.Tempo.SecondsAt(default));
    private Beat CursorBeat => SnapAt(_seconds);
    private Beat SnapAt(double t) => Chart.Tempo.NearestGridBeat((decimal)t, Step);
    private double At(Beat b) => (double)Chart.Tempo.SecondsAt(b);
    private string Body => Doc.Text[SourceChart.BodySpan.Start..SourceChart.BodySpan.End];
    private static string Num(decimal v) => Notation.Decimal(v);
    internal static string Clock(double s) => $"{(s < 0 ? "−" : "")}{(int)(Math.Abs(s) / 60):00}:{Math.Abs(s) % 60:00.000}";
    private static bool TryNumber(string? text, out decimal value) => decimal.TryParse(text?.Replace('−', '-'),
        NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
    private static decimal Number(string? text) => TryNumber(text, out var v) ? v :
        throw new FormatException(Tr("请填写有效数字，小数使用 . 分隔。"));
    private static string Difficulty(string id) => id switch
    {
        "1" => "EASY",
        "2" => "BASIC",
        "3" => "ADVANCED",
        "4" => "EXPERT",
        "5" => "MASTER",
        "6" => "Re:MASTER",
        "7" => "UTAGE",
        _ => Tr("难度 ") + id
    };

    public MainWindow() : this(null, updates: AppUpdates.Shared) { }

    internal MainWindow(Func<PickerOptions, Task<string?>>? showPicker, ComponentInstaller? installer = null,
        Func<string, string?>? environment = null, AppUpdates? updates = null)
    {
        _updates = updates ?? AppUpdates.Shared;
        _showPicker = showPicker ?? ShowNativePicker;
        _timer = new PlaybackClock(PlaybackTick);
        try { _settings = StudioSettings.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Keep defaults if the settings file is unreadable.
            System.Diagnostics.Trace.TraceWarning(ex.Message);
        }
        _shortcuts = new ShortcutMap(_settings.Shortcuts);
        _components = new(LocalMedia.Root, _settings.FfmpegPath,
            path => Persist(_settings with { FfmpegPath = path }), installer, environment);
        Palette.Apply(_settings.Appearance);
        InterfaceLanguage.Apply(_settings.Language);
        _editor = new(SimaiDocument.Parse(Blank));
        InitializeComponent();
        SongArt.Draw = DrawJacket;
        WireComponentStatus();
        Speed.ItemsSource = _rates.Select(x => x.ToString("0.##", CultureInfo.InvariantCulture) + "×").ToArray();
        Speed.SelectedIndex = 4;
        SetGridMeter(TimeSignature.CommonTime);
        _scene = new Scene(Chart);
        ArrangeLanes();
        WireCommands();
        WireLibrary();
        WireGestures();
        WireTransport();
        WireCode();
        WireWorkspaceKeys(this);
        WirePreRender();
        _recovery.Tick += async (_, _) =>
        {
            if (!_busy && _editJob == null && !_pendingText && _autoWrite.IsCompleted && _session is { HasPendingRecovery: false } s)
                try { await s.SaveDraftAsync(); }
                catch (Exception ex) { if (_session == s) Error(ex.Message); }
        };
        _autosave.Tick += (_, _) =>
        {
            if (_autoWrite.IsCompleted) _autoWrite = AutoSaveProject();
        };
        Opened += (_, _) =>
        {
            ResetLayoutNow();
            Guard(LoadLayout);
            Guard(LoadPreviewSettings);
            Guard(LoadCoverSettings);
            Guard(LoadSoundSettings);
            Guard(() => _art.LoadSkin(LocalMedia.StartupSkin()));
            RefreshSkinIcons();
            Reload();
            SetTool(Tool.Select);
            _recovery.Start();
            ConfigureAutoSave();
            if (_settings.SetupComplete) Guard(ShowLibrary);
            else Run(SetupWizard);
            if (StagedUpdate.Failed) Run(() => Dialog(Tr("更新失败"),
                [Label(Tr("已恢复之前的版本。请关闭其他 MaiForge 窗口后重试。"))], Tr("关闭")));
            if (updates != null) _ = CheckStartupUpdate();
        };
        Closing += ClosingEditor;
        Closed += (_, _) =>
        {
            _startupCheck?.Cancel();
            ClearOnsets();
            ClearAnalysis();
            ForgetRhythm();
            _beatTransfer?.Cancel();
            _audioInstall?.Cancel();
            StopPressDelay();
            _timer.Stop(); _debounce.Stop(); _autosave.Stop(); _recovery.Stop();
            _renderer.Dispose();
            _audioCursor.Dispose();
            _batchStop?.Cancel();
            CloseBatchPreview();
            _batchSkin?.Dispose();
            SaveCoverSettings();
            _coverPreview?.Dispose();
            _exports.Clear();
            _transport.Dispose(); ClearTrim(); ClearThumbnails(); _alphaDecode?.Cancel(); _pendingAlphaStart = null; _alphaMediaCancel?.Cancel(); _art.Dispose(); ReleaseArchive();
        };
    }

    private void WireWorkspaceKeys(Window owner)
    {
        owner.AddHandler(KeyDownEvent, (_, _) => DeferPreRender(), RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(PointerPressedEvent, (_, _) => DeferPreRender(), RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(PointerWheelChangedEvent, (_, _) => DeferPreRender(), RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.AddHandler(KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        owner.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (!_held.Remove(e.Key)) return;
            if (e.Key == Key.D) ClearFreehandHint();
            if (PlacementModifier(e.Key) || e.Key == Key.D) RefreshModifierLights();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        owner.GotFocus += (_, _) => RefreshModifierLights();
        owner.Deactivated += (_, _) =>
        {
            SetTimelinePointer(null);
            _held.Clear();
            RefreshModifierLights();
            ClearFreehandHint();
            if (_gesture is { Mode: Drag.Draw }) CancelStroke();
            else if (_gesture != null) CancelGesture();
        };
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Error(e.Message); }
    }
    private void Info(string text, bool warning = false)
    {
        Status.Text = text.ReplaceLineEndings(" ");
        Status.Foreground = warning ? Palette.Warning : Palette.Muted;
        ToolTip.SetTip(Status, text);
    }
    private void Error(string message) => Info(message, true);
    private void Reload(bool keepCode = false, bool followCursor = true, Scene? prepared = null,
        string? body = null, DraftAnalysis? analysis = null) =>
        RefreshChart(keepCode, followCursor, prepared, null, body, analysis);

    private void RefreshChart(bool keepCode, bool followCursor, Scene? prepared, OpenedChart? opened,
        string? body = null, DraftAnalysis? analysis = null)
    {
        _caretFollow = null;
        _idleCleared = false;
        DeferPreRender();
        if (_chain != null || _hold != null || _noise != null || _alphaStart != null ||
            _gesture != null && (prepared == null || !BrowsingTimeline)) CancelGesture();
        TempoPopup.IsVisible = false;
        _sync = true;
        if (!Doc.Difficulties.Any(d => d.Id == _id)) _id = Doc.Difficulties[0].Id;
        var draft = Drafts.GetValueOrDefault(_id);
        _presenter.Mark();
        if (!keepCode)
        {
            bool newBody = opened != null || _scene.Chart.Id != _id || _streamEditor != _editor;
            if (newBody && SimaiSearch.IsVisible) CloseSearch(false);
            _presenter.Sync(opened?.Body ?? draft ?? body ?? Body);
            if (newBody) { Code.Select(0, 0); Code.ScrollToHome(); }
        }
        AnalyzeDraft(draft, !keepCode, opened?.Analysis ?? analysis);
        _filterPreview = null;
        var ready = opened?.Scene ?? prepared;
        bool sameProject = _streamEditor == _editor;
        if (!sameProject) _previousScene = null;
        if (!ReferenceEquals(_scene.Chart, Chart))
        {
            var nextScene = ReferenceEquals(ready?.Chart, Chart) ? ready :
                ReferenceEquals(_previousScene?.Chart, Chart) ? _previousScene : new Scene(Chart);
            if (sameProject) _previousScene = _scene;
            _scene = nextScene;
        }
        PrepareAlphaImages();
        PrepareAlphaMedia();
        AnalyzeOn(CheckTiming.Edit);
        ArrangeLanes();
        _editor.ActiveDifficulty = _id;
        RefreshDifficulties();
        _sync = false;
        SyncSelection(draft != null);
        if (!keepCode && draft == null) Highlight();
        RefreshHeader();
        if (SimaiSearch.IsVisible) QueueSearch();
        RefreshInspector();
        UpdateCursor(followCursor);
        if (RhythmView) _refreshRhythm?.Invoke();
        if (!keepCode && draft != null) JumpError(0);
    }

    private string SourceLabel => _source is "内置练习" or "新工程" ? Tr(_source) : _source;

    private void RefreshHeader()
    {
        SyncOnsetAudio();
        RefreshAlphaTools();
        RefreshWriteStream();
        SimaiHeading.Text = Doc.MajdataAlpha ? "AlphaSimai" : "Simai";
        AlphaTools.IsVisible = Doc.MajdataAlpha;
        string[] missing = _scene.Alpha == null ? [] : [.._scene.Alpha.Unrendered, .._art.MissingAlpha.Take(4), ..(_alphaMediaError == null ? Array.Empty<string>() : new[] { _alphaMediaError })];
        AlphaTools.Content = missing is { Length: > 0 } ? "＋ ⚠" : "＋";
        ToolTip.SetTip(AlphaTools, missing is { Length: > 0 }
            ? Tr("仅保留原文，暂未完整渲染") + " · " + string.Join(", ", missing)
            : Tr("在播放头插入演出指令"));
        Title = $"{Doc.Metadata.Title ?? SourceLabel}{(Doc.MajdataAlpha ? " · MajdataAlpha" : "")}{(Dirty ? " *" : "")} · MaiForge";
        SongName.Text = (Dirty ? "●  " : "") + (Doc.Metadata.Title ?? Tr("未命名")) + "  /  " + Difficulty(_id) + "   " + Chart.Level
            + (Doc.MajdataAlpha ? "   ·   MajdataAlpha" : "");
        ToolTip.SetTip(SongName, _session?.ChartPath ?? SourceLabel);
        Syntax.Text = _pendingText ? Tr("正在解析…") : Drafts.ContainsKey(_id) ? Tr("草稿 · 近似预览") : Tr("✓  语法正常");
        Syntax.Foreground = Drafts.ContainsKey(_id) ? Palette.Warning : Palette.Accent;
        AudioInfo.Text = _track == null ? Tr("未载入音频") : Path.GetFileName(_track.Path) + "   ·   48 kHz";
        AudioInfo.MaxWidth = 220;
        ToolTip.SetTip(AudioInfo, AudioPath);
        Total.Text = "/ " + Clock(Duration);
        if (_preview && !ExportPane.IsVisible) SyncOutputRange();
        _refreshExport?.Invoke();
        SelectionCount.Text = CueCount > 1 ? CueCountLabel : Chart.MajdataAlpha && _alphaSelection is { } entry
            ? AlphaLaneName(AlphaLane(entry.Name)) + "   ·   " + CueName(entry.Name)
            : Chart.MajdataAlpha && _clipSelection is { } clip
                ? ClipName(ClipLane(clip)) + "   ·   " + Clock(clip.Duration)
                : Fmt($"已选 {_selected.Count}  /  {Chart.Notes.Count} 音符");
        UpdateCaret();
    }

    private void SelectNotes(IEnumerable<SimaiNote> selection, bool reveal = true)
    {
        using var update = new InspectorUpdate(this);
        var notes = _layers == null ? selection as SimaiNote[] ?? selection.ToArray() : selection.Where(n => InLayer(n.Stream)).ToArray();
        if (_alphaTool == null && _alphaSelection == null && _videoSelection == null && _clipSelection == null &&
            _cueSet.Count == 0 && _clipSet.Count == 0 && _pickPath == null && _chain == null &&
            (notes.Length == 0 || _tab != 2) && notes.Length == Selection.Length &&
            notes.AsSpan().SequenceEqual(Selection))
        {
            if (reveal) Highlight();
            return;
        }
        if (notes.Length > 0 && _alphaTool != null) SetTool(Tool.Select);
        if (notes.Length > 0 && _tab == 2)
        {
            _tab = 0; Properties.IsChecked = true; Project.IsChecked = false;
            InspectorScroll.Offset = default;
        }
        _editor.SelectMany(notes.Select(n => n.Id));
        SyncSelection();
        if (reveal) Highlight();
        RefreshHeader();
        RefreshInspector();
        Redraw();
    }

    // During playback the playhead moves independently over the existing timeline
    // bitmap. All editor changes and scrolling still use the full redraw path.
    private readonly TranslateTransform _playheadOffset = new();
    private void Redraw() => RefreshCanvases(false);
    private void RefreshCanvases(bool playbackTick)
    {
        PositionTempo();
        Field.InvalidateVisual();
        if (!Timeline.IsVisible)
        {
            PlaybackCursor.IsVisible = false;
            return;
        }
        bool moving = _transport.Running && !OutputView && _gesture == null;
        if (moving) _playheadOffset.X = X(_seconds) - Gutter - 5;
        if (playbackTick && moving && PlaybackCursor.IsVisible) return;
        PlaybackCursor.IsVisible = moving;
        RefreshPlacementHover();
        Timeline.InvalidateVisual();
    }
    private void UpdateCursor(bool follow = true, bool playbackTick = false)
    {
        if (OutputView) { UpdateOutput(); return; }
        _editor.CursorSeconds = _seconds;
        if (Chart.MajdataAlpha) UpdateStreamHint();
        _updateVideoPanel?.Invoke();
        TrackPlayback();
        if (_art.Media != null) _art.Media.Playing = _transport.Running;
        _art.Video?.Seek(_editor.Video, _seconds, _transport.Running);
        var (bar, pulse) = _meter.Locate(Chart.Tempo.BeatAtSeconds((decimal)_seconds));
        MeasureText.Text = Fmt($"第 {bar} 小节  ·  {pulse:0.###} 拍    {_meter}");
        Bpm.Text = $"{Chart.Tempo.TempoAtSeconds((decimal)_seconds).Bpm:0.###} BPM";
        Timecode.Text = Clock(_seconds);
        double previousOrigin = _origin;
        if (follow && Timeline.Bounds.Width > Gutter)
        {
            double span = (Timeline.Bounds.Width - Gutter) / _pps;
            if (_seconds < _origin || _seconds > _origin + span * .9) _origin = _seconds - span * .25;
        }
        RefreshCanvases(playbackTick && previousOrigin == _origin);
    }

    private void WireTransport()
    {
        WireOutput();
        OnsetMenu.Click += (_, _) => OpenOnsetMenu();
        _refreshLanguage += UpdateListening;
        Play.Click += (_, _) => TogglePlay();
        Record.Click += (_, _) => Guard(() => Arm(Record.IsChecked == true));
        Previous.Click += (_, _) => Jump(-1);
        Next.Click += (_, _) => Jump(1);
        Speed.SelectionChanged += (_, _) => Restart();
        Tick.Click += (_, _) => Restart();
        Repeat.Click += (_, _) => { Restart(); Redraw(); };
        var on = Geometry.Parse("M1 7H5L10 3V17L5 13H1Z M13 6Q17 10 13 14 M16 3Q23 10 16 17");
        var off = Geometry.Parse("M1 7H5L10 3V17L5 13H1Z M13 6L20 14M20 6L13 14");
        void UpdateVolume()
        {
            VolumeText.Text = $"{Volume.Value:0}%";
            SpeakerIcon.Data = Volume.Value == 0 ? off : on;
            if (Volume.Value > 0) _previousVolume = Volume.Value;
            _mix = _mix with { Music = (float)Volume.Value / 100 };
            _transport.SetVolume(PlaybackMix);
            Timeline.InvalidateVisual();
        }
        Mute.Click += (_, _) => ToggleMute();
        Volume.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) UpdateVolume(); };
        UpdateVolume();
        Answer.Click += (_, _) => _transport.SetVolume(PlaybackMix);
        GridSize.SelectionChanged += (_, _) => { if (!_changingLanguage) { UpdateCursor(); RefreshBatch(); } };
        MarkerSnap.Click += (_, _) => Info(MarkerSnap.IsChecked == true
            ? Tr("紫色标记吸附已开启   ·   新增或移动时对齐最近的网格") : Tr("紫色标记吸附已关闭   ·   可自由定位"));
        MarkA.Click += (_, _) => SetLoop(true);
        MarkB.Click += (_, _) => SetLoop(false);
        More.Click += (_, _) => ZoomTimeline(1.25);
        Less.Click += (_, _) => ZoomTimeline(.8);
        Timeline.SizeChanged += (_, _) =>
        {
            OnsetMenu.Margin = new Thickness(37, Ruler + (AudioHeight - 20) / 2, 0, 0);
            UpdateLaneScroll();
            RefreshPlacementHover();
        };
        LaneScroll.ValueChanged += (_, _) =>
        {
            _hits.Clear();
            _holdBodies.Clear();
            RefreshPlacementHover();
            Timeline.InvalidateVisual();
        };
        JumpNotes.Click += (_, _) => LaneScroll.Value = 0;
        JumpCues.Click += (_, _) =>
        {
            int first = _rows.IndexOf(PerformanceLane);
            if (first >= 0) LaneScroll.Value = Math.Min(first * RowHeight, LaneScroll.Maximum);
        };
        ByKey.Click += (_, _) => GroupTracks(false);
        ByType.Click += (_, _) => GroupTracks(true);
        EditMode.Click += (_, _) =>
        {
            if (LibraryHost.IsVisible || ExportPane.IsVisible || _preview) SetPreview(false);
            else EditMode.IsChecked = true;
        };
        ViewMode.Click += (_, _) =>
        {
            if (LibraryHost.IsVisible || ExportPane.IsVisible || !_preview) SetPreview(true);
            else ViewMode.IsChecked = true;
        };
        Fullscreen.Click += (_, _) => ToggleFull();
        WireLayers();
        ZoomIn.Click += (_, _) => ZoomField(.1f);
        ZoomOut.Click += (_, _) => ZoomField(-.1f);
        ZoomReset.Click += (_, _) => SetDisplay(_display with { Zoom = 1 });
    }
    private void SetDisplay(Display display, bool loadFrame = false)
    {
        DeferPreRender();
        var layers = display.Layers with
        {
            Zones = display.Zones, Guides = display.Guides, Opacity = Math.Clamp(display.Layers.Opacity, 0, 100),
            Skin = Enum.IsDefined(display.Layers.Skin) ? display.Layers.Skin : BoardSkin.DotsAndRing
        };
        bool RestoreFrame(LayerOptions selection)
        {
            var source = _boardThemes.Source(selection);
            if (source == null && selection.Skin != BoardSkin.Custom)
            {
                _art.ShareBoardFrame(null);
                return true;
            }
            if (!loadFrame && _art.BoardFrame != null && _art.BoardFramePath == source) return true;
            try { _art.LoadBoardFrame(source ?? ""); return true; }
            catch (Exception ex) when (!loadFrame && ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }
        if (!RestoreFrame(layers))
        {
            // Prefer the original Line image even when a saved custom file has disappeared.
            bool wasLine = layers.Skin == BoardSkin.DotsAndRing;
            layers = layers with { Skin = BoardSkin.DotsAndRing, FramePath = null };
            if (wasLine || !RestoreFrame(layers)) _art.ShareBoardFrame(null);
            Error(Tr("无法载入圆框图片，已恢复默认圆框。"));
        }
        _batchPreview?.Art.ShareBoardFrame(_art);
        _display = display with { Layers = layers, WideFrame = _art.BoardFrame?.Width == 1300,
            ReverseTouchHold = _settings.ReverseTouchHold };
        SyncLayers();
        ZoomReset.Content = $"{display.Zoom:P0}";
        Field.InvalidateVisual();
    }
    private void ZoomField(float delta) => SetDisplay(_display with { Zoom = Math.Clamp(_display.Zoom + delta, .4f, 1.8f) });
    private void GroupTracks(bool type)
    {
        LaneScroll.Value = 0;
        ByType.IsChecked = type; ByKey.IsChecked = !type;
        ArrangeLanes();
        Redraw();
    }
    private void SetLoop(bool first)
    {
        if (first) _loopA = _seconds; else _loopB = _seconds;
        if (_rangeDensity > 0) SelectOnsets();
        TimelineChanged(); Restart();
        Info(Fmt($"循环 A  {Clock(_loopA)}      B  {Clock(_loopB)}") + (_loopA >= _loopB ? Tr("    ·    请将 B 设在 A 后方") : ""));
        Redraw();
    }
    private void Jump(int direction)
    {
        var times = Chart.Notes.Where(n => InLayer(n.Stream)).Select(n => (double)n.TimeSeconds);
        Seek(direction < 0 ? times.Where(t => t < _seconds - .001).DefaultIfEmpty(StartTime).Max()
            : times.Where(t => t > _seconds + .001).DefaultIfEmpty(Duration).Min());
    }
    private void Seek(double seconds, bool follow = true)
    {
        bool running = _transport.Running && _auditionEnd == null;
        StopAudition();
        if (running) Pause();
        _seconds = Math.Max(StartTime, seconds);
        UpdateCursor(follow);
        if (running) Start();
    }
    private void Pause() => PauseAndUpdate(true);
    private void PauseAndUpdate(bool follow)
    {
        _pendingAlphaStart = null;
        DeferPreRender();
        if (_transport.Running)
        {
            if (_auditionEnd is double limit) _outputPosition = Math.Min(_transport.Position, limit);
            else _seconds = _transport.Position;
        }
        _transport.Dispose(); _timer.Stop();
        _auditionEnd = null;
        PlaySymbol.IsVisible = true;
        PauseSymbol.IsVisible = false;
        if (_take.Count > 0)
        {
            var captured = _take.ToArray();
            _take.Clear();
            Guard(() => Change([], captured, Fmt($"实时录入 {captured.Length} 个音符")));
        }
        UpdateCursor(follow);
    }

    private void Arm(bool enabled)
    {
        Record.IsChecked = false;
        if (_hold != null) { Info(Tr("请先单击确认长条尾端，或按 Esc 取消")); return; }
        if (_chain != null) { Info(Tr("请先完成连续绘制")); return; }
        if (_transport.Running) Pause();
        if (enabled)
        {
            BeforeEdit();
            Record.IsChecked = true;
            Repeat.IsChecked = false;
            Field.Focus();
            Start();
        }
        Info(enabled ? Tr("录入中   ·   数字键 1–8 或点击框体，暂停提交，Esc 放弃") + ShortcutHint(Shortcut.Play) : Tr("实时录入已关闭"));
    }
    private void CaptureKey(string value, KeyModifiers modifiers)
    {
        var beat = SnapAt(_transport.Position);
        var token = Notation.SetFlags(value, Modifiers(modifiers));
        if (IsLockedToken(token)) { Error(Tr("目标轨道已锁定")); return; }
        if (!CanWrite(WriteLayer,beat)) { Error(Tr("目标位置早于叠加流起点。")); return; }
        var item = new Placement(beat, token, Stream: WriteLayer);
        if (!_take.Contains(item)) _take.Add(item);
        Info(Fmt($"录入中   ·   {_take.Count} 个音符    {token}    拍位 {beat}   ·   暂停提交，Esc 放弃") + ShortcutHint(Shortcut.Play));
        Timeline.InvalidateVisual();
    }
    private void Start()
    {
        if (Chart.MajdataAlpha && !_alphaMediaReady.IsCompleted) { Run(WaitForAlphaPlayback); return; }
        DeferPreRender();
        if (_seconds >= Duration) _seconds = StartTime;
        bool loop = Repeat.IsChecked == true;
        bool region = loop && _loopB > _loopA;
        double a = region ? _loopA : StartTime, b = region ? _loopB : Duration;
        if (loop && (_seconds < a || _seconds >= b)) _seconds = a;
        var warning = _transport.Start(_seconds, _rates[Math.Max(Speed.SelectedIndex, 0)], _art.Media?.Mix ?? _track, Chart,
            PlaybackMix, Tick.IsChecked == true, _answerDelayMs / 1000, loop ? a : 0, loop ? b : 0, _meter,
            guide: EditGuide);
        if (warning != null) Error(warning);
        _timer.Start();
        PlaySymbol.IsVisible = false;
        PauseSymbol.IsVisible = true;
        TrackPlayback();
    }
    private void Restart() { if (_transport.Running && !_auditionEnd.HasValue) { Pause(); Start(); } }
    private void TogglePlay()
    {
        if (_pendingAlphaStart != null) { Pause(); return; }
        if (OutputView) { Run(Audition); return; }
        if (_hold != null) { Info(Tr("请先单击确认长条尾端，或按 Esc 取消")); return; }
        if (_chain != null) { Info(Tr("请先完成连续绘制")); return; }
        FlushText();
        if (_transport.Running) Pause();
        else
        {
            if (Repeat.IsChecked == true && _loopB > _loopA && (_seconds < _loopA || _seconds >= _loopB)) _seconds = _loopA;
            AnalyzeOn(CheckTiming.PlayOrPreview);
            Start();
        }
    }
    private void PlaybackTick()
    {
        if (_auditionEnd is double end)
        {
            _outputPosition = _transport.Position;
            if (_outputPosition >= end) Pause();
            else UpdateOutput();
            return;
        }
        _seconds = _transport.Position;
        if (Repeat.IsChecked != true && _seconds >= Duration)
        {
            Pause();
            _seconds = Duration;
        }
        UpdateCursor(playbackTick: true);
    }
}
