// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private int _mediaMode;
    private CancellationTokenSource? _analysisStop;
    private AudioTrack? _previousAudio;
    private bool _applyingMedia;
    private Button? _activeApply;

    private void UseAudio(AudioTrack track)
    {
        Pause();
        _previousAudio = _track;
        _track = track;
        _pendingAudio = null;
        _mediaDirty = true;
        RefreshHeader();
        RefreshInspector();
        if (OutputView) ResetOutput();
        Redraw();
    }

    private async Task ApplyProcessed(MediaEdit edit, bool video, VideoClip? clip, string file, Button apply, Action<string> Report)
    {
        var owner = _editor;
        int mode = _mediaMode;
        var oldTrack = owner.Video;
        var oldAudio = AudioPath;
        var oldVideo = VideoPath;
        string directory = Directory.CreateDirectory(Path.Combine(LocalMedia.Root, "Processed")).FullName;
        var targetPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + (video ? ".mp4" : ".wav"));
        _applyingMedia = true;
        apply.IsEnabled = false;
        Report(Tr("正在处理…"));
        try
        {
            var job = await SubmitExport(targetPath, new(ExportKind.Media, Edit: edit));
            Layout.IsEnabled = true;
            _ = BindResult(job);
        }
        catch { _applyingMedia = false; apply.IsEnabled = true; throw; }
        async Task BindResult(ExportJob job)
        {
            bool applied = false;
            try
            {
                await _exports.WaitFor(job);
                if (job.State != ExportState.Completed) throw new IOException(job.Error ?? Tr("已取消"));
                void CheckOwner()
                {
                    if (owner != _editor || !IsVisible || (video
                        ? _videoLocked || oldTrack != owner.Video || oldVideo != VideoPath
                        : oldAudio != AudioPath))
                        throw new InvalidOperationException(Tr("工程或素材已更改，处理结果保留在任务列表。"));
                }
                CheckOwner();
                if (video)
                {
                    long ms = await BackgroundReader.DurationMs(job.Target, _components.Tool);
                    CheckOwner();
                    var next = clip == null ? new VideoClip(job.Target, ms, 0, 0, ms, VideoTail.Hold)
                        : clip with { Source = job.Target, SourceMs = ms, InMs = 0, DurationMs = ms };
                    var track = owner.Video.Replace(clip, next);
                    CommitVideo(track, next, property: true);
                    _pendingVideo = null;
                    RefreshVideo(true);
                    if (_exportTab == -1) { SyncOutputRange(); SeekOutput(next.StartMs / 1000d); }
                }
                else
                {
                    var decoded = await AudioTrack.Load(job.Target, _components.Tool);
                    CheckOwner();
                    UseAudio(decoded);
                }
                applied = true;
                Info(Tr("已应用到工程") + "  ·  " + Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                if (_activeApply == apply) Report(ex.Message);
                Error(ex.Message);
            }
            finally
            {
                _applyingMedia = false;
                if (ExportPane.IsVisible && _exportTab == -1)
                {
                    if (applied && owner == _editor && mode == _mediaMode && _activeApply == apply) BuildMediaPanel();
                    else if (_activeApply != null) _activeApply.IsEnabled = _mediaMode == 0 || !_videoLocked;
                }
            }
        }
    }

    private void OpenMediaTools()
    {
        if (ExportPane.IsVisible && _exportTab == -1) { PrepareMode.IsChecked = true; return; }
        if (!ExportPane.IsVisible) ToggleExport();
        _refreshExport = null;
        _exportTab = -1;
        UpdatePreviewAspect();
        BuildExportPanel();
    }

    private void BuildMediaPanel()
    {
        StopAudition();
        ClearTrim();
        if (!Trimming) ResetOutput();
        var panel = new StackPanel { Margin = new Thickness(16, 12), Spacing = 9 };
        panel.Children.Add(Heading(Tr("预处理")));
        Field.InvalidateVisual();
        panel.Children.Add(Options([Tr("处理原曲"), Tr("处理视频"), Tr("批量压缩 PV"), Tr("音画对齐")], _mediaMode, i =>
        {
            _mediaMode = i;
            BuildMediaPanel();
        }, 2));
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(scroll);
        ExportPane.Child = grid;
        panel.DetachedFromVisualTree += (_, _) =>
        {
            _analysisStop?.Cancel();
            _activeApply = null;
        };
        bool video = _mediaMode > 0, batch = _mediaMode == 2, align = _mediaMode == 3;
        var clip = _videoSelection ?? _editor.Video.Clips.FirstOrDefault(c =>
            c.StartMs <= _outputPosition * 1000 && c.EndMs > _outputPosition * 1000) ?? _editor.Video.Clips.FirstOrDefault();
        string? path = batch ? null : video ? clip?.Source ?? VideoPath : AudioPath;
        var source = new TextBox { Text = path, IsReadOnly = true, PlaceholderText = Tr("选择素材") };
        var result = Label("", 12, Palette.Accent);
        result.MaxLines = 3;
        result.IsVisible = false;
        void Report(string message) { result.IsVisible = true; result.Text = message; }
        var begin = new TextBox { Text = "0" };
        var end = new TextBox { PlaceholderText = Tr("至末尾") };
        var prepend = new TextBox { Text = "0" };
        Action reload = () => { };
        Action sync = () => { };
        panel.Children.Add(Heading(Tr("选择素材")));
        if (!align)
        {
            panel.Children.Add(Pair(source, Btn(Tr("选择"), () => Run(async () =>
            {
                var file = batch ? await ChooseFolder(Tr("选择视频目录")) :
                    await ChooseFile(Tr("选择素材"), video ? VideoExtensions : AudioExtensions);
                if (file == null) return;
                begin.Text = "0";
                end.Text = "";
                source.Text = path = file;
                ToolTip.SetTip(source, path);
                source.CaretIndex = file.Length;
                result.IsVisible = false;
                reload();
            })), "*,Auto"));
        }
        else
        {
            panel.Children.Add(Label(Path.GetFileName(AudioPath) ?? Tr("未载入音频")));
            panel.Children.Add(source);
        }
        source.CaretIndex = path?.Length ?? 0;
        ToolTip.SetTip(source, path);
        int units = 0, sampleRate = 48000;
        var unit = Options([Tr("秒"), Tr("拍")], 0, v => { units = v; sync(); });
        var fadeIn = new TextBox { Text = "0" };
        var fadeOut = new TextBox { Text = "0" };
        var gain = new TextBox { Text = "0" };
        var rate = Options(["48 kHz", "44.1 kHz"], 0, v => sampleRate = v == 0 ? 48000 : 44100);
        var loudness = new TextBox { PlaceholderText = Tr("不调整") };
        var target = new TextBox { Text = batch ? "19.5" : "", PlaceholderText = "CRF 18" };
        if (!batch && !align)
        {
            panel.Children.Add(Heading(Tr("裁切") + "   ·   s"));
            if (video && clip != null && (clip.InMs != 0 || clip.SourceMs != clip.DurationMs))
            {
                begin.Text = RangeTime(clip.InMs / 1000d);
                end.Text = RangeTime((clip.InMs + clip.DurationMs) / 1000d);
            }
            panel.Children.Add(Pair(Pair(Label(Tr("开始")), begin, "Auto,*"), Pair(Label(Tr("结束")), end, "Auto,*")));
            double SourceTime(double at) => video && clip != null && path == clip.Source
                ? Math.Clamp(at + (clip.InMs - clip.StartMs) / 1000d, 0, clip.SourceMs / 1000d) : Math.Max(0, at);
            double Playhead() => Math.Max(_band?.Start ?? 0, _outputPosition);
            panel.Children.Add(Pair(Btn(Tr("以播放头为起点"), () => begin.Text = RangeTime(Playhead())),
                Btn(Tr("以播放头为终点"), () => end.Text = RangeTime(Playhead()))));
            var loop = Btn(Tr("使用 A/B 区间"), () =>
            {
                if (_loopB <= _loopA) throw new InvalidOperationException(Tr("请先设置 A/B 区间。"));
                begin.Text = RangeTime(SourceTime(_loopA)); end.Text = RangeTime(SourceTime(_loopB));
            });
            loop.IsEnabled = HasLoopRange;
            panel.Children.Add(Pair(loop, Btn(Tr("重置裁切"), () => { begin.Text = "0"; end.Text = ""; })));
            panel.Children.Add(Heading(Tr("片头与渐变")));
            panel.Children.Add(RowOf(video ? Tr("补黑屏") : Tr("补静音"), Pair(prepend, unit)));
            panel.Children.Add(RowOf(Tr("淡入") + " / s", fadeIn));
            panel.Children.Add(RowOf(Tr("淡出") + " / s", fadeOut));
        }
        if (!video)
        {
            panel.Children.Add(Heading(Tr("输出音频") + "   ·   WAV"));
            panel.Children.Add(RowOf(Tr("采样率"), rate));
            panel.Children.Add(RowOf(Tr("增益") + " dB", gain));
            panel.Children.Add(RowOf("LUFS", loudness));
            ToolTip.SetTip(loudness, Tr("目标响度，真峰值限制为 −1 dBTP。手动增益在此之后叠加。") + " " +
                Tr("响度归一化和采样率转换仅在输出时应用。"));
        }
        else if (!align)
        {
            panel.Children.Add(Heading(Tr("静音视频") + "   ·   MP4"));
            panel.Children.Add(RowOf(Tr("上限") + " MB", target));
            ToolTip.SetTip(target, Tr("输入目标体积以启用两遍编码。"));
        }
        double Read(TextBox box) => TryNumber(box.Text ?? "", out var n) ? (double)n :
            throw new ArgumentException(Tr("请检查裁切范围、淡入淡出和输出参数。"));
        var apply = new Button { Content = Tr("应用到工程"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        _activeApply = batch || align ? null : apply;
        apply.Classes.Add("primary");
        apply.Click += (_, _) => Run(() => ProcessMedia(true));
        var action = Btn(align ? Tr("分析对齐") : Tr("导出副本"), () => Run(() => ProcessMedia(false)), batch || align);
        apply.IsEnabled = !_applyingMedia && (!video || !_videoLocked);
        ToolTip.SetTip(apply, Tr("使用处理后的新文件，保留原素材。"));
        // Beat padding is anchored to the cut, never to the moving preview cursor.
        double Padding() => Read(prepend) * (units == 1
            ? 60 / (double)Chart.Tempo.TempoAtSeconds((decimal)Read(begin)).Bpm : 1);
        if (!batch && !align)
        {
            bool moving = false;
            void Move(double a, double b)
            {
                moving = true;
                begin.Text = RangeTime(a);
                end.Text = RangeTime(b);
                moving = false;
                sync();
            }
            sync = () =>
            {
                if (moving || !Trimming || _trimDuration <= 0) return;
                StopAudition();
                _moveCut = Move;
                try
                {
                    double a = Read(begin), b = string.IsNullOrWhiteSpace(end.Text) ? _trimDuration : Read(end);
                    double pad = Padding(), fi = Read(fadeIn), fo = Read(fadeOut), db = Read(gain);
                    if (a < 0 || b > _trimDuration + .00001 || pad is < 0 or > 3600 || fi < 0 || fo < 0 ||
                        Math.Max(fi, fo) > b - a || db is < -96 or > 24) throw new ArgumentException();
                    var range = new ExportRange(a, b);
                    _trim = new(range, pad, fi, fo, Math.Pow(10, db / 20));
                    _band = range;
                    _outputPosition = OutputStart;
                }
                catch (Exception ex) when (ex is ArgumentException or ArithmeticException)
                {
                    _trim = null;
                    _band = null;
                }
                UpdateOutput();
            };
            foreach (var input in new[] { begin, end, prepend, fadeIn, fadeOut, gain })
                input.TextChanging += (_, _) => sync();
            reload = () => { _ = LoadTrim(path, clip, sync, Report); };
            reload();
        }
        async Task ProcessMedia(bool bind)
        {
            try
            {
                if (path == null) throw new ArgumentException(Tr("选择素材"));
                if (align)
                {
                    if (_videoLocked || clip == null || AudioPath is not { } audio || !_editor.Video.Clips.Contains(clip))
                        throw new InvalidOperationException(Tr("请选择未锁定的视频片段并载入原曲。"));
                    await RequireMedia(MediaFeature.Audio);
                    Layout.IsEnabled = true;
                    using var stop = _analysisStop = new CancellationTokenSource();
                    var editor = _editor;
                    Report(Tr("正在分析…"));
                    var (offset, score) = await Task.Run(() => MediaProcessing.Align(audio, path, _components.Tool, stop.Token));
                    stop.Token.ThrowIfCancellationRequested();
                    long position = offset + clip.InMs;
                    if (position <= -clip.DurationMs) throw new IOException(Tr("匹配不确定，请手动对齐。"));
                    var next = position < 0 ? clip.Trim(clip.StartMs - position, clip.EndMs) with { StartMs = 0 } : clip with { StartMs = position };
                    Report($"{clip.StartMs} → {next.StartMs} ms   ·   {score:P0}\n" + Tr("素材入点") + $"   {clip.InMs} → {next.InMs} ms");
                    if (panel.Children.LastOrDefault() is Button old && old.Tag is VideoClip) panel.Children.Remove(old);
                    var confirm = Btn(Tr("应用对齐"), () =>
                    {
                        if (_videoLocked || editor != _editor || audio != AudioPath || !_editor.Video.Clips.Contains(clip))
                            throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
                        CommitVideo(_editor.Video.Replace(clip, next), next);
                        CloseExport();
                        Seek(next.StartMs / 1000d);
                    });
                    confirm.Tag = next;
                    panel.Children.Add(confirm);
                    return;
                }
                if (!batch && _trimDuration > 0 && _trim == null)
                    throw new ArgumentException(Tr("请检查裁切范围、淡入淡出和输出参数。"));
                double pad = Padding();
                string? folder = batch ? await ChooseFolder(Tr("选择输出目录")) : null;
                if (batch && folder == null) return;
                string[] sources = batch ? await Task.Run(() => Directory.EnumerateFiles(path, "*",
                    new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Where(p => VideoExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Order().ToArray()) : [path];
                int queued = 0, skipped = 0;
                foreach (var file in sources)
                {
                    var edit = new MediaEdit(ExportFile.Capture(file)!, video, Read(begin), string.IsNullOrWhiteSpace(end.Text) ? null : Read(end),
                        pad, Read(gain), Read(fadeIn), Read(fadeOut), sampleRate,
                        string.IsNullOrWhiteSpace(loudness.Text) ? null : Read(loudness), string.IsNullOrWhiteSpace(target.Text) ? null : Read(target));
                    string name = Path.GetFileNameWithoutExtension(file) + (video ? "-pv.mp4" : "-edit.wav");
                    if (bind)
                    {
                        if (_applyingMedia) return;
                        await ApplyProcessed(edit, video, clip, file, apply, Report);
                        return;
                    }
                    string? output = batch ? Path.Combine(folder!, Path.GetDirectoryName(Path.GetRelativePath(path, file))!, name)
                        : await ChooseOutput(name, Path.GetDirectoryName(path));
                    if (output == null) return;
                    if (File.Exists(output) || Directory.Exists(output) || _exports.Jobs.Any(j => j.Active && j.Target == output))
                    { skipped++; continue; }
                    await SubmitExport(output, new(ExportKind.Media, Edit: edit));
                    Layout.IsEnabled = true;
                    queued++;
                }
                Report(Tr("已加入导出队列") + $"   {queued}   ·   " + Tr("跳过") + $"   {skipped}");
            }
            catch (OperationCanceledException) { Report(Tr("已取消")); }
            catch (Exception ex) { Report(ex.Message); }
            finally { _analysisStop = null; }
        }
        var actions = new StackPanel { Margin = new Thickness(15, 9, 15, 12), Spacing = 7 };
        actions.Children.Add(result);
        if (!video && _previousAudio is { } previous)
            actions.Children.Add(Btn(Tr("恢复上一版原曲"), () => { UseAudio(previous); BuildMediaPanel(); }));
        action.MinHeight = apply.MinHeight = 34;
        actions.Children.Add(batch || align ? action : Pair(action, apply));
        Grid.SetRow(actions, 1);
        grid.Children.Add(actions);
    }
}
