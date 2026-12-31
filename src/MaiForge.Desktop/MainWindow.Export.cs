// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Text.Json;
using Avalonia.Input;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record PreviewOptions(double Speed, double TouchSpeed, double Lead, double Offset,
        double AnswerDelay, double AnswerGain, int Brightness, LayerOptions? Layers = null);
    private static string PreviewPath => Path.Combine(Path.GetDirectoryName(LayoutPath)!, "preview.json");
    private void SavePreviewSettings()
    {
        var config = new PreviewOptions(_display.Speed, _display.TouchSpeed, _display.StarLead, _offsetMs,
            _answerDelayMs, _mix.Answer, _display.Brightness,
            _display.Layers with { FramePath = BoardThemes.Remember(_display.Layers.FramePath) });
        Directory.CreateDirectory(Path.GetDirectoryName(PreviewPath)!);
        File.WriteAllText(PreviewPath, JsonSerializer.Serialize(config));
    }
    private void LoadPreviewSettings()
    {
        if (!File.Exists(PreviewPath) || JsonSerializer.Deserialize<PreviewOptions>(File.ReadAllText(PreviewPath)) is not { } p) return;
        _offsetMs = Math.Clamp(p.Offset, -1000, 1000);
        _answerDelayMs = Math.Clamp(p.AnswerDelay, -1000, 1000);
        _mix = _mix with { Answer = (float)Math.Clamp(p.AnswerGain, 0, 1) };
        SetDisplay(_display with
        {
            Speed = Math.Clamp(p.Speed, 1, 20),
            TouchSpeed = Math.Clamp(p.TouchSpeed, 1, 20),
            StarLead = Math.Clamp(p.Lead, Display.MinStarLead, Display.MaxStarLead),
            Zones = p.Layers?.Zones ?? _display.Zones, Guides = p.Layers?.Guides ?? _display.Guides,
            Brightness = Math.Clamp(p.Brightness, 0, 95),
            Layers = (p.Layers ?? new()) with { FramePath = _boardThemes.Restore(p.Layers?.FramePath) }
        });
    }

    private IInputElement? _exportFocus;
    private Action? _refreshExport;
    private readonly Dictionary<ExportKind, string> _destinations = [];
    private static string OutputDirectory => Path.Combine(Environment.CurrentDirectory, "outputs");
    private string? _chosenOutputDirectory;
    private static ExportKind PathKind(ExportKind kind) => kind == ExportKind.Mp4AndWav ? ExportKind.Mp4 : kind;
    private string Destination(ExportKind kind)
    {
        kind = PathKind(kind);
        if (_destinations.TryGetValue(kind, out var selected)) return selected;
        var title = Doc.Metadata.Title;
        if (string.IsNullOrWhiteSpace(title))
            title = _session != null ? Path.GetFileName(_session.RootDirectory) : Path.GetFileNameWithoutExtension(_openedSource);
        var stem = FileStem(title ?? "");
        if (stem.Length == 0) stem = "MaiForge";
        string directory = _chosenOutputDirectory ?? OutputDirectory;
        if (kind == ExportKind.Folder) return Path.Combine(directory, stem);
        string name = kind switch
        {
            ExportKind.Text => "maidata.txt",
            ExportKind.Png => stem + "-cover.png",
            ExportKind.Jpeg => stem + "-cover.jpg",
            _ => stem + "." + kind.ToString().ToLowerInvariant()
        };
        return Path.Combine(_chosenOutputDirectory ?? Path.Combine(OutputDirectory, stem), name);
    }
    private int _exportTab, _chartFormat, _videoSize, _videoFps;
    private bool _alsoWave, _mixAnswer = true, _mixNotes;
    private static readonly (int Width, int Height)[] Resolutions = [(1920,1080), (1280,720), (1080,1080), (720,720),
        (2560,1440), (1440,1080), (1280,960), (960,720), (1440,1440)];
    private static readonly (int Width, int Height)[] CoverResolutions = [.. Resolutions, (832, 1288)];
    private int VideoFps => _videoFps switch { 1 => 30, 2 => 120, _ => 60 };
    private double? _videoTargetMB;
    private int? _videoRate;
    private int _rateMode;
    private bool _badRate;
    private ExportEncoder _videoEncoder = ExportEncoder.Automatic;
    private int _videoQuality = 18, _aacKbps = 192;
    private string? _exportError;

    private ExportKind OutputKind => _exportTab switch
    {
        0 => (ExportKind)_chartFormat, 1 => _alsoWave ? ExportKind.Mp4AndWav : ExportKind.Mp4,
        2 => ExportKind.Wav, 3 => ExportKind.Gif, 4 => _coverJpeg ? ExportKind.Jpeg : ExportKind.Png, _ => ExportKind.Mp4
    };

    private (int Width, int Height) OutputSize => _exportTab == 3 ? (480, 270) : _exportTab == 4 ? CoverResolutions[_coverSize] : Resolutions[_videoSize];

    private SoundMix? OutputMix => !_mixAnswer && !_mixNotes ? null :
        _mix with { Answer = _mixAnswer ? _mix.Answer : 0, Notes = _mixNotes ? _mix.Notes : 0 };

    private void OpenExport()
    {
        HideLibrary();
        if (ExportPane.IsVisible)
        {
            if (_exportTab == -1) { _exportTab = 1; BuildExportPanel(); }
            else Export.IsChecked = true;
            return;
        }
        Pause();
        FlushText();
        CancelGesture();
        Record.IsChecked = false;
        if (_preview) _exportTab = 1;
        _exportFocus = WorkspaceFocus();
        ExportPane.IsVisible = true;
        if (_exportFocus is Control c && InspectorPane.IsVisualAncestorOf(c)) Field.Focus();
        Export.IsChecked = true;
        EditMode.IsChecked = ViewMode.IsChecked = false;
        ApplyPanels();
        BuildExportPanel();
    }

    private void CloseExport()
    {
        HideLibrary();
        if (!ExportPane.IsVisible) return;
        StopAudition();
        ClearTrim();
        _layerWindow?.Close();
        if (_exportTab < 0) _exportTab = 1;
        ExportPane.IsVisible = false;
        CloseBatchPreview();
        ExportPane.Child = null;
        VideoHeader.Child = null;
        _refreshExport = null;
        _refreshBatch = null;
        _band = null;
        PrepareMode.IsChecked = Export.IsChecked = false;
        ViewMode.IsChecked = _preview;
        EditMode.IsChecked = !_preview;
        ApplyPanels();
        if (_preview) ResetOutput(); else UpdateCursor(false);
        ShowOutputHint();
        UpdatePreviewAspect();
        if (_exportFocus is Control { IsEffectivelyVisible: true } c && c.IsAttachedToVisualTree()) c.Focus();
        else Field.Focus();
        _exportFocus = null;
    }

    private void ResetExportSong()
    {
        _introSource = null;
        _previousAudio = null;
        _peakKey = default;
        _destinations.Clear();
        _chosenOutputDirectory = null;
        _exportError = null;
        _rangeMode = 0;
        _customStart = _customEnd = "";
        if (ExportPane.IsVisible) BuildExportPanel();
    }

    private async Task PickExportPath()
    {
        var kind = PathKind(OutputKind);
        string target = Destination(kind);
        string? folder = Path.GetDirectoryName(target);
        _exportError = null;
        try
        {
            string? selected = kind == ExportKind.Folder
                ? await ChooseDestinationFolder(Tr("导出谱面到文件夹"), folder, export: true)
                : await ChooseOutput(Path.GetFileName(target), folder);
            if (selected == null) return;
            _destinations[kind] = selected;
            _chosenOutputDirectory = Path.GetDirectoryName(selected);
        }
        catch (Exception e) { _exportError = e.Message; }
        finally { _refreshExport?.Invoke(); }
    }

    // Also used in the editor, where the preview-only OutputIntro and
    // OutputLead are deliberately hidden.
    private ExportOptions MovieOptions()
    {
        var (width, height) = Resolutions[_videoSize];
        var intro = MovieIntro;
        return new(_alsoWave ? ExportKind.Mp4AndWav : ExportKind.Mp4, width, height, VideoFps,
            OutputMix, _rangeMode == 0 ? null : ResolveRange(), Encoder: _videoEncoder,
            Quality: _videoQuality, AudioKbps: _aacKbps, TargetMegabytes: _rateMode == 2 ? _videoTargetMB : null,
            FrameSeconds: intro.IsPreview ? TrailerStart : 0, VideoKbps: _rateMode == 1 ? _videoRate : null,
            Card: _videoOverlay || intro.Duration > 0 ? CoverData() : null, Overlay: _videoOverlay,
            Intro: intro.Duration, Trailer: intro.IsPreview, Lead: MovieLead, CountBeats: MovieClock,
            Opening: intro.Settings, GpuComposition: _settings.GpuComposition, Incremental: _settings.IncrementalRendering,
            Layers: OutputLayers, CountIn: _countIn);
    }

    private async Task QueueOutput()
    {
        _exportError = null;
        try
        {
            CheckDrafts();
            var target = Destination(OutputKind);
            var (width, height) = OutputSize;
            var options = _exportTab == 1 ? MovieOptions() :
                new ExportOptions(OutputKind, width, height, _exportTab == 3 ? 24 : VideoFps,
                    _exportTab == 2 ? OutputMix : null, _exportTab is 0 or 4 || _rangeMode == 0 ? null : ResolveRange(),
                    CopyGif: _exportTab == 3, Encoder: _videoEncoder, Quality: _videoQuality, AudioKbps: _aacKbps,
                    FrameSeconds: _outputPosition, Card: _exportTab == 4 ? CoverData() : null);
            await SubmitExport(target, options);
            Info(Tr("正在导出") + "   ·   " + Path.GetFileName(target));
        }
        catch (OperationCanceledException) { Info(Tr("已取消")); }
        catch (Exception e) { _exportError = e.Message; }
        finally { _refreshExport?.Invoke(); }
    }

    private static StackPanel ResolutionPicker(int selected, bool cover, Action<int> changed)
    {
        // Keep the resolution tier when switching aspect ratios. The portrait card has one native size.
        int[][] presets = [[1, 0, 4], [3, 2, 8], [7, 6, 5]];
        string[] ratios = ["16 ∶ 9", "1 ∶ 1", "4 ∶ 3"];
        int aspect = selected == PortraitSize ? 3 : Array.FindIndex(presets, p => p.Contains(selected));
        int tier = aspect == 3 ? 1 : Array.IndexOf(presets[aspect], selected);
        string Dimension(int column)
        {
            var (width, height) = Resolutions[presets[aspect == 3 ? 0 : aspect][column]];
            return $"{width} × {height}";
        }
        var sizes = Options([Dimension(0), Dimension(1), Dimension(2)], tier, i =>
        {
            tier = i;
            changed(presets[aspect][tier]);
        });
        sizes.IsVisible = aspect != 3;
        var formats = Options(cover ? [.. ratios, "832 × 1288"] : ratios, aspect, i =>
        {
            aspect = i;
            sizes.IsVisible = aspect != 3;
            if (aspect != 3)
                for (int j = 0; j < 3; j++) ((ToggleButton)sizes.Children[j]).Content = Dimension(j);
            changed(aspect == 3 ? PortraitSize : presets[aspect][tier]);
        });
        return new StackPanel { Spacing = 5, Children = { formats, sizes } };
    }

    private void BuildExportPanel()
    {
        VideoHeader.Child = null;
        _refreshSources = null;
        if (!BatchVideo) CloseBatchPreview();
        _refreshBatch = null;
        _refreshExport = null;
        ClearTrim();
        if (_exportTab != 4) _layerWindow?.Close();
        PrepareMode.IsChecked = _exportTab == -1;
        Export.IsChecked = _exportTab != -1;
        ApplyPanels();
        ResetOutput();
        ShowOutputHint();
        if (_exportTab == -1) { BuildMediaPanel(); return; }
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        MediaRail.Child = ExportNavigation(out var title);
        title.Margin = new Thickness(2, 0, 14, 0);
        title.Height = 42;
        var top = new StackPanel { Children = { title } };
        layout.Children.Add(top);
        var body = new StackPanel { Margin = new Thickness(2, 4, 14, 12), Spacing = 5 };
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        if (BatchVideo)
        {
            BuildBatchPanel(layout, body, scroll);
            LoadBatchIndex();
            if (_batchRequest != null)
            {
                ExportPane.Child = layout;
                UpdatePreviewAspect();
                Redraw();
                return;
            }
        }
        var summary = Label("", 12, Palette.Accent);
        summary.Tag = "export-summary";
        var problem = Label("", 12, Palette.Warning);
        problem.MaxLines = 2;
        problem.TextTrimming = TextTrimming.CharacterEllipsis;
        Action<string> updatePath;
        Control destination;
        if (_exportTab == 1) destination = VideoDestination(out updatePath);
        else
        {
            var location = new TextBox { IsReadOnly = true, PlaceholderText = Tr("请先选择输出位置"), FontSize = 12,
                Padding = new Thickness(6, 3), MinHeight = 27 };
            destination = Pair(location, Btn(Tr("选择位置"), () => Run(PickExportPath)), "*,Auto");
            updatePath = path =>
            {
                if (location.Text != path) { location.Text = path; location.CaretIndex = path.Length; }
                ToolTip.SetTip(location, path);
            };
        }
        var submit = Btn(Tr("导出"), () => Run(QueueOutput), true);
        submit.MinHeight = 31;
        submit.MinWidth = 98;
        var footer = Section(problem, destination, Pair(summary, submit, "*,Auto"));
        if (_exportTab == 1 && !BatchVideo)
        {
            footer.Children.Insert(0, BatchEntry());
            footer.Children.Insert(1, Rule());
        }
        var bottom = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Palette.Line,
            Padding = new Thickness(12, 7, 12, 9) };
        Grid.SetRow(bottom, 2);
        if (!BatchVideo) layout.Children.Add(bottom);

        void Changed() { _exportError = null; _refreshExport?.Invoke(); Redraw(); }
        Control Switch(string name, bool value, Action<bool> update) =>
            VideoSwitch(name, value, on => { update(on); StopAudition(); Changed(); });

        if (_exportTab == 4) BuildCoverPanel(body, Changed);
        var details = Label("", 12);
        var header = Label("", 13, Palette.Text);
        var levels = new StackPanel { Spacing = 4 };
        Action? updateRange = null, updateIntro = null, updateHeader = null, updateLayers = null;
        if (_exportTab == 0)
        {
            body.Children.Add(Heading(Tr("格式")));
            body.Children.Add(Options([Tr("文件夹"), "ZIP", "ADX", "TXT"], _chartFormat, i => { _chartFormat = i; Changed(); }));
            body.Children.Add(Heading(Tr("全部难度")));
            body.Children.Add(levels);
            body.Children.Add(Rule());
            body.Children.Add(details);
        }
        else if (_exportTab != 4)
        {
            var picture = BatchVideo ? new StackPanel() : body;
            var intro = new StackPanel();
            var mixer = _exportTab == 1 ? new StackPanel() : body;
            var encoding = new StackPanel();
            Action<int> showPage = _ => { };
            if (_exportTab == 1)
                updateHeader = VideoPages(layout, top, scroll, [picture, intro, mixer, encoding, body], out showPage);
            if (!BatchVideo)
            {
                body.Children.Add(Pair(Heading(Tr("范围")), header, "*,Auto"));
                updateRange = BuildRangeControls(body, Changed);
            }
            if (_exportTab == 1)
            {
                picture.Children.Add(Heading(Tr("画面")));
                picture.Children.Add(ResolutionPicker(_videoSize, false, i =>
                {
                    _videoSize = i;
                    UpdatePreviewAspect();
                    Changed();
                }));
                var frames = Options(["30 fps", "60 fps", "120 fps"], _videoFps switch { 0 => 1, 1 => 0, _ => 2 },
                    i => { _videoFps = i switch { 0 => 1, 1 => 0, _ => 2 }; Changed(); });
                picture.Children.Add(frames);
                updateLayers = ConfigureVideoLayers(picture, Changed);
                updateIntro = ConfigureVideoCover(intro, Changed, () => showPage(0));
            }
            if (_exportTab == 3)
            {
                body.Children.Add(Heading(Tr("分享")));
                var info = Label("480 × 270    ·    24 fps    ·    " + Tr("保存后复制 GIF"));
                ToolTip.SetTip(info, Tr("右键单击波形上的选段可直接复制 GIF。"));
                body.Children.Add(info);
            }
            else
            {
                var audio = Heading(_exportTab == 2 ? "WAV   ·   48 kHz   /   16 bit" : Tr("混音"));
                ToolTip.SetTip(audio, Tr("混音沿用配置中的音量。两项都关闭时保留原曲音量。节拍器和延迟不写入视频。"));
                mixer.Children.Add(audio);
                var notes = Switch(Tr("音符音"), _mixNotes, value => _mixNotes = value);
                var answer = Switch(Tr("正解音"), _mixAnswer, value => _mixAnswer = value);
                answer.IsEnabled = LocalMedia.Answer.Length > 0;
                mixer.Children.Add(notes);
                mixer.Children.Add(answer);
                mixer.Children.Add(Btn(Tr("音量设置"), () => Run(VolumeSettings)));
                if (_exportTab == 1)
                {
                    if (!BatchVideo)
                    {
                        mixer.Children.Add(Rule());
                        mixer.Children.Add(Switch(Tr("同时输出 WAV"), _alsoWave, value => _alsoWave = value));
                    }
                    encoding.Children.Add(Heading(Tr("编码")));
                    encoding.Children.Add(EncodingControls(Changed));
                }
            }
        }
        SimaiDocument? shown = null;
        _refreshExport = () =>
        {
            updateLayers?.Invoke();
            if (BatchVideo)
            {
                updateIntro?.Invoke();
                SyncOutputRange();
                _refreshBatch?.Invoke();
                updateHeader?.Invoke();
                return;
            }
            updatePath(Destination(OutputKind));
            string? reason = Drafts.Count > 0 ? Tr("请先修正以下难度的草稿 ") + string.Join("、", Drafts.Keys.Select(Difficulty)) : null;
            if (_exportTab == 0)
            {
                if (shown != Doc)
                {
                    shown = Doc;
                    levels.Children.Clear();
                    foreach (var d in Doc.Difficulties)
                        levels.Children.Add(Pair(Label(Difficulty(d.Id) + "   " + d.Level, 12, Palette.Violet),
                            Label(d.Notes.Count + Tr(" 个音符"), 12), "*,Auto"));
                }
                summary.Text = Doc.Difficulties.Count + Tr(" 个难度");
                if (Doc.MajdataAlpha && _chartFormat == 2)
                    try { Doc.ConvertMode(false); }
                    catch (SimaiParseException) { reason = Tr("ADX 不支持扩展语法，请使用 ZIP 或文件夹。"); }
                details.Text = _chartFormat switch
                {
                    2 => Tr("含 maidata.txt、chart.json 和已载入素材。保留 MP3 和 OGG，其他音频转为 OGG。"),
                    3 => Tr("仅输出所有难度的 Simai 文本，不含媒体剪辑。"),
                    _ => Tr("包含 maidata.txt 和已载入素材，不含编辑器草稿。")
                };
                if (_chartFormat != 3 && _editor.Video.Visible && !_editor.Video.CanCopy)
                    details.Text += "  " + Tr("视频轨将合成为静音 pv.mp4。");
            }
            else if (_exportTab == 4)
            {
                var (w, h) = OutputSize;
                summary.Text = $"{w} × {h}   ·   {(_coverJpeg ? "JPEG" : "PNG")}";
                if (!HasVisibleCover) reason = Tr("请至少显示一个图层。");
            }
            else
            {
                header.Text = Difficulty(_id) + "   " + Chart.Level;
                updateRange?.Invoke();
                updateIntro?.Invoke();
                updateHeader?.Invoke();
                ToolTip.SetTip(summary, null);
                try
                {
                    var range = ResolveRange();
                    var seconds = range.Duration + OutputIntro.Duration + OutputLead.Duration;
                    bool loading = _alphaMediaCancel is { IsCancellationRequested: false };
                    bool unknown = loading || (_rangeMode == 0 && _pendingAudio != null && !IsGif);
                    summary.Text = unknown ? Tr("载入媒体后计算时长和体积") : Clock(seconds);
                    if (_exportTab == 1 && _badRate) reason = Tr("请检查输出码率或体积。");
                    else if (!unknown && _exportTab == 1)
                    {
                        var size = MovieSize(range);
                        summary.Text += "  ·  " + (_alsoWave ? "MP4 + WAV" : "MP4") + "\n" + size.Text;
                        ToolTip.SetTip(summary, size.Tip);
                    }
                    else if (!unknown && _exportTab == 2)
                        summary.Text += $"  ·  {SizeMB(ExportSize.WaveBytes(range) / 1e6)} MB";
                    if ((_exportTab == 2 || _exportTab == 1 && _alsoWave) && AudioPath == null && OutputTrack == null &&
                        !_mixAnswer && !_mixNotes && !loading)
                        reason = Tr("请载入原曲或开启混音。");
                }
                catch (ArgumentException e) { reason = e.Message; summary.Text = ""; }
                catch (InvalidOperationException e) { reason = e.Message; summary.Text = ""; }
            }
            var missing = _scene.Alpha?.Unrendered;
            problem.Text = reason ?? _exportError ?? (_exportTab is 1 or 2 or 3 or 4 && missing is { Length: > 0 }
                ? "⚠  " + Tr("仅保留原文，暂未完整渲染") + " · " + string.Join(", ", missing)
                : null);
            problem.IsVisible = problem.Text != null;
            ToolTip.SetTip(problem, problem.Text);
            submit.IsEnabled = reason == null;
        };
        ExportPane.Child = layout;
        UpdatePreviewAspect();
        _refreshExport();
        Redraw();
    }
}
