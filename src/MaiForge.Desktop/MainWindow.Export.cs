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
            _answerDelayMs, _mix.Answer, _display.Brightness, _display.Layers);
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
            Brightness = Math.Clamp(p.Brightness, 0, 95), Layers = p.Layers ?? new()
        });
    }

    private GridLength? _inspectorWidth;
    private IInputElement? _exportFocus;
    private Action? _refreshExport;
    private readonly Dictionary<ExportKind, string> _destinations = [];
    private readonly Dictionary<ExportKind, string?> _exportFolders = [];
    private int _exportTab, _chartFormat, _videoSize, _videoFps;
    private bool _alsoWave, _mixAnswer, _mixNotes, _tryout;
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

    private void ToggleExport()
    {
        if (ExportPane.IsVisible) { CloseExport(); return; }
        _exportFocus = FocusManager?.GetFocusedElement();
        _inspectorWidth = Workspace.ColumnDefinitions[5].Width;
        Workspace.ColumnDefinitions[5].Width = new GridLength(Math.Clamp(Bounds.Width * .26, 304, 360));
        ExportPane.IsVisible = true;
        if (_exportFocus is Control c && InspectorPane.IsVisualAncestorOf(c)) Field.Focus();
        Export.IsChecked = true;
        EditMode.IsChecked = ViewMode.IsChecked = false;
        ApplyPanels();
        BuildExportPanel();
    }

    private void CloseExport()
    {
        if (!ExportPane.IsVisible) return;
        StopAudition();
        _layerWindow?.Close();
        if (_exportTab < 0) _exportTab = 1;
        _tryout = false;
        Overlay.IsVisible = !_full;
        ExportPane.IsVisible = false;
        ExportPane.Child = null;
        _refreshExport = null;
        _refreshBatch = null;
        _band = null;
        Export.IsChecked = false;
        ViewMode.IsChecked = _preview;
        EditMode.IsChecked = !_preview;
        if (_inspectorWidth is { } width) Workspace.ColumnDefinitions[5].Width = width;
        _inspectorWidth = null;
        ApplyPanels();
        UpdatePreviewAspect();
        if (_exportFocus is Control { IsEffectivelyVisible: true } c && c.IsAttachedToVisualTree()) c.Focus();
        else Field.Focus();
        _exportFocus = null;
    }

    private void ResetExportSong()
    {
        _destinations.Clear();
        _exportError = null;
        _rangeMode = 0;
        _customStart = _customEnd = "";
        _tryout = false;
        Overlay.IsVisible = !_full;
        if (ExportPane.IsVisible) BuildExportPanel();
    }

    private async Task PickExportPath()
    {
        var kind = OutputKind;
        string? folder = _exportFolders.GetValueOrDefault(kind);
        _exportError = null;
        try
        {
            string? selected = kind switch
            {
                ExportKind.Folder => await ChooseDestinationFolder(Tr("导出谱面到文件夹"), folder),
                ExportKind.Text => await ChooseOutput("maidata.txt", folder),
                ExportKind.Png => await ChooseOutput(SafeName() + "-cover.png", folder),
                ExportKind.Jpeg => await ChooseOutput(SafeName() + "-cover.jpg", folder),
                _ => await ChooseOutput(SafeName() + (kind == ExportKind.Mp4AndWav ? ".mp4" : "." + kind.ToString().ToLowerInvariant()), folder)
            };
            if (selected == null) return;
            if (kind == ExportKind.Mp4AndWav && Path.Exists(Path.ChangeExtension(selected, ".wav")))
                throw new IOException(Tr("同名 WAV 已存在，请更换名称。"));
            _destinations[kind] = selected;
            _exportFolders[kind] = Path.GetDirectoryName(selected);
        }
        catch (Exception e) { _destinations.Remove(kind); _exportError = e.Message; }
        finally { _refreshExport?.Invoke(); }
    }

    private async Task QueueOutput()
    {
        _exportError = null;
        try
        {
            CheckDrafts();
            if (!_destinations.ContainsKey(OutputKind)) await PickExportPath();
            if (!_destinations.TryGetValue(OutputKind, out var target)) return;
            var (width, height) = OutputSize;
            var options = new ExportOptions(OutputKind, width, height, _exportTab == 3 ? 24 : VideoFps,
                _exportTab is 1 or 2 ? OutputMix : null, _exportTab is 0 or 4 || _rangeMode == 0 ? null : ResolveRange(),
                CopyGif: _exportTab == 3, Encoder: _videoEncoder, Quality: _videoQuality, AudioKbps: _aacKbps,
                TargetMegabytes: _exportTab == 1 && _rateMode == 2 ? _videoTargetMB : null, FrameSeconds: _seconds,
                VideoKbps: _rateMode == 1 ? _videoRate : null,
                Card: _exportTab == 4 || _exportTab == 1 && (_videoOverlay || _introSeconds > 0) ? CoverData() : null,
                Overlay: _exportTab == 1 && _videoOverlay, Intro: _exportTab == 1 ? _introSeconds : 0,
                Trailer: _introTrailer);
            await SubmitExport(target, options);
            _destinations.Remove(options.Kind);
            Info(Tr("已加入导出队列") + "   ·   " + Path.GetFileName(target));
        }
        catch (OperationCanceledException) { Info(Tr("已取消")); }
        catch (Exception e) { _exportError = e.Message; }
        finally { _refreshExport?.Invoke(); }
    }

    private void BuildExportPanel()
    {
        _refreshBatch = null;
        if (_exportTab != 4) _layerWindow?.Close();
        if (_exportTab == -1) { BuildMediaPanel(); return; }
        Overlay.IsVisible = !_full && !_tryout && _exportTab != 4;
        var layout = new Grid { RowDefinitions = new RowDefinitions("34,*,Auto") };
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*"), Margin = new Thickness(10, 0) };
        string[] names = [Tr("谱面"), Tr("视频"), Tr("音频"), "GIF", Tr("封面"), Tr("批量")];
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var tab = new ToggleButton { Content = names[i], IsChecked = index == _exportTab,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 33, Padding = new Thickness(1, 0), FontSize = 12, Margin = new Thickness(1, 0) };
            tab.Classes.Add("category");
            tab.Click += (_, _) =>
            {
                if (_exportTab == index) { tab.IsChecked = true; return; }
                StopAudition();
                _exportTab = index;
                _tryout = false;
                Overlay.IsVisible = !_full;
                _exportError = null;
                BuildExportPanel();
            };
            Grid.SetColumn(tab, index);
            tabs.Children.Add(tab);
        }
        layout.Children.Add(tabs);
        var body = new StackPanel { Margin = new Thickness(13, 5, 13, 5), Spacing = 4 };
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        if (_exportTab == 5)
        {
            BuildBatchPanel(layout, body, scroll);
            ExportPane.Child = layout;
            UpdatePreviewAspect();
            Redraw();
            return;
        }
        var summary = Label("", 12, "#A9DCD1");
        var problem = Label("", 12, "#FFB78F");
        problem.MaxLines = 2;
        problem.TextTrimming = TextTrimming.CharacterEllipsis;
        var location = new TextBox { IsReadOnly = true, PlaceholderText = Tr("请先选择输出位置"), FontSize = 12,
            Padding = new Thickness(6, 3), MinHeight = 27 };
        var browse = Btn(Tr("选择位置"), () => Run(PickExportPath));
        var submit = Btn(Tr("加入队列"), () => Run(QueueOutput), true);
        submit.MinHeight = 31;
        submit.MinWidth = 98;
        var footer = Section(problem, Pair(location, browse, "*,Auto"), Pair(summary, submit, "*,Auto"));
        var bottom = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Brush.Parse("#393D47"),
            Padding = new Thickness(12, 7, 12, 9) };
        Grid.SetRow(bottom, 2);
        layout.Children.Add(bottom);

        void Changed() { _exportError = null; _refreshExport?.Invoke(); Redraw(); }
        Control Switch(string name, bool value, Action<bool> update)
        {
            var check = new CheckBox { IsChecked = value, MinHeight = 24, Height = 25, Padding = default, HorizontalAlignment = HorizontalAlignment.Right };
            Avalonia.Automation.AutomationProperties.SetName(check, name);
            check.Click += (_, _) => { update(check.IsChecked == true); StopAudition(); Changed(); };
            return Pair(Label(name), check, "*,Auto");
        }

        if (_exportTab == 4) BuildCoverPanel(body, Changed);
        var details = Label("", 12);
        var header = Label("", 13, "#DDE5EE");
        var levels = new StackPanel { Spacing = 4 };
        Action? updateRange = null;
        if (_exportTab == 0)
        {
            var format = Choice([Tr("文件夹"), "ZIP   ·   .zip", "ADX   ·   .adx", Tr("仅谱面文本   ·   .txt")], _chartFormat);
            format.SelectionChanged += (_, _) => { _chartFormat = format.SelectedIndex; Changed(); };
            body.Children.Add(RowOf(Tr("格式"), format));
            body.Children.Add(Heading(Tr("全部难度")));
            body.Children.Add(levels);
            body.Children.Add(Rule());
            body.Children.Add(details);
        }
        else if (_exportTab != 4)
        {
            var audition = Btn(Tr("试听区间"), () => Run(Audition));
            var tryout = new ToggleButton { Content = Tr("试看"), IsChecked = _tryout, IsVisible = _exportTab is 1 or 3 };
            tryout.Click += (_, _) =>
            {
                _tryout = tryout.IsChecked == true;
                Overlay.IsVisible = !_tryout;
                Redraw();
            };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            controls.Children.Add(tryout); controls.Children.Add(audition);
            body.Children.Add(Pair(header, controls, "*,Auto"));
            updateRange = BuildRangeControls(body, audition, Changed);
            if (_exportTab == 1)
            {
                var size = Choice(Resolutions.Select(r => $"{r.Width} × {r.Height}").ToArray(), _videoSize);
                var fps = Choice(["60 fps", "30 fps", "120 fps"], _videoFps);
                size.SelectionChanged += (_, _) => { if (size.SelectedIndex >= 0) { _videoSize = size.SelectedIndex; UpdatePreviewAspect(); Changed(); } };
                fps.SelectionChanged += (_, _) => { if (fps.SelectedIndex >= 0) { _videoFps = fps.SelectedIndex; Changed(); } };
                ToolTip.SetTip(size, Tr("画面"));
                ToolTip.SetTip(fps, Tr("帧率"));
                body.Children.Add(Rule());
                body.Children.Add(Pair(size, fps, "*,100"));
                body.Children.Add(EncodingControls(Changed));
                body.Children.Add(Switch(Tr("同时输出 WAV"), _alsoWave, value => _alsoWave = value));
                ConfigureVideoCover(body, Changed);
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
                body.Children.Add(audio);
                var notes = Switch(Tr("音符音"), _mixNotes, value => _mixNotes = value);
                var answer = Switch(Tr("正解音"), _mixAnswer, value => _mixAnswer = value);
                answer.IsEnabled = LocalMedia.Answer.Length > 0;
                var switches = Pair(notes, answer);
                switches.ColumnSpacing = 19;
                body.Children.Add(switches);
            }
        }
        SimaiDocument? shown = null;
        _refreshExport = () =>
        {
            string? path = _destinations.GetValueOrDefault(OutputKind);
            if (location.Text != path) { location.Text = path; location.CaretIndex = path?.Length ?? 0; }
            ToolTip.SetTip(location, path ?? Tr("请先选择输出位置"));
            string? reason = Drafts.Count > 0 ? Tr("请先修正以下难度的草稿 ") + string.Join("、", Drafts.Keys.Select(Difficulty)) : null;
            if (_exportTab == 0)
            {
                if (shown != Doc)
                {
                    shown = Doc;
                    levels.Children.Clear();
                    foreach (var d in Doc.Difficulties)
                        levels.Children.Add(Pair(Label(Difficulty(d.Id) + "   " + d.Level, 12, "#D4C7FF"),
                            Label(d.Notes.Count + Tr(" 个音符"), 12), "*,Auto"));
                }
                summary.Text = Doc.Difficulties.Count + Tr(" 个难度");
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
                try
                {
                    var range = ResolveRange();
                    var seconds = range.Duration + (_exportTab == 1 ? _introSeconds : 0);
                    string size = _exportTab == 2 ? $"  ·  {seconds * 192000 / 1048576:0.0} MiB" : "";
                    if (_exportTab == 1)
                    {
                        double mb = EstimateMB(seconds);
                        size = $"  ·  ≈ {mb:0.0} MB";
                        if (_badRate) reason = Tr("请检查输出码率或体积。");
                        else if (_rateMode == 2 && _videoTargetMB * 7800 / seconds < 40 + (HasAudioOutput ? _aacKbps : 0))
                            reason = Tr("目标体积不足以容纳输出音频。");
                    }
                    summary.Text = Clock(seconds) + size;
                    ToolTip.SetTip(summary, _exportTab == 1 ? Tr("估算体积会随画面复杂度变化。") : null);
                    if ((_exportTab == 2 || _exportTab == 1 && _alsoWave) && AudioPath == null && !_mixAnswer && !_mixNotes)
                        reason = Tr("请载入原曲或开启混音。");
                }
                catch (ArgumentException e) { reason = e.Message; summary.Text = ""; }
                catch (InvalidOperationException e) { reason = e.Message; summary.Text = ""; }
            }
            problem.Text = reason ?? _exportError;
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
