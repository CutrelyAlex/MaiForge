// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed class MediaInputs(string? original, VideoClip? clip, bool batch)
    {
        public string? Original { get; } = original;
        public VideoClip? Clip { get; } = clip;
        public string? Source = original;
        public string Compensation = (clip?.Origin?.OffsetMs ?? 0).ToString();
        public string Begin = clip == null ? "0" : RangeTime(clip.InMs / 1000d);
        public string End = clip == null || clip.SourceMs == clip.InMs + clip.ContentMs
            ? "" : RangeTime((clip.InMs + clip.ContentMs) / 1000d);
        public string Prepend = RangeTime((clip?.BlackLeadMs ?? 0) / 1000d);
        public string FadeIn = RangeTime((clip?.FadeInMs ?? 0) / 1000d);
        public string FadeOut = RangeTime((clip?.FadeOutMs ?? 0) / 1000d);
        public string Gain = "0", Loudness = "", Target = batch ? "19.5" : "";
        public int Units, Rate = 48000;
    }
    private readonly Dictionary<int, MediaInputs> _mediaInputs = [];
    private int _mediaMode;
    private AudioTrack? _previousAudio;
    private bool _applyingMedia;
    private Button? _activeApply;

    private void UseAudio(AudioTrack track)
    {
        Pause();
        _previousAudio = _track;
        ForgetRhythm();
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
        // Only a requested size budget requires baking a new video during editing.
        if (video && edit.LimitMB == null)
        {
            if (!_components.Ready(MediaFeature.Video)) await RequireMedia(MediaFeature.Video);
            long ms = _trimVideo.Clips.FirstOrDefault(c => c.Source == file)?.SourceMs
                ?? await BackgroundReader.DurationMs(file, _components.Tool);
            if (owner != _editor || _videoLocked || oldTrack != owner.Video || oldVideo != VideoPath ||
                _activeApply != apply || clip != null && !oldTrack.Clips.Contains(clip))
                throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
            var next = edit.ApplyTo(clip, ms);
            if (next != clip)
            {
                var updated = oldTrack.Replace(clip, next);
                StopAudition();
                CommitVideo(updated, next, property: true);
                _pendingVideo = null;
                RefreshVideo();
                RefreshInspector();
                BuildMediaPanel();
            }
            Info(Tr("已应用到工程") + "  ·  " + Path.GetFileName(file));
            return;
        }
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
                    next = next with { Origin = edit.OriginalFor(clip), BlackLeadMs = 0, FadeInMs = 0, FadeOutMs = 0,
                        FadeInElapsedMs = 0, FadeOutRemainingMs = 0 };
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
                    if (applied && owner == _editor && (_mediaMode == 3 || RhythmView || mode == _mediaMode && _activeApply == apply))
                        BuildMediaPanel();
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
        ClearRhythmPanel();
        ClearTrim();
        if (!Trimming) ResetOutput();
        var panel = new StackPanel { Margin = new Thickness(2, 10, 14, 10), Spacing = 9 };
        MediaRail.Child = MediaNavigation(out var title);
        panel.Children.Add(title);
        Field.InvalidateVisual();
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(scroll);
        ExportPane.Child = grid;
        panel.DetachedFromVisualTree += (_, _) => _activeApply = null;
        if (RhythmView) { BuildRhythmPanel(panel, grid); return; }
        bool video = _mediaMode > 0, batch = _mediaMode == 2;
        var clip = _videoSelection ?? _editor.Video.Clips.FirstOrDefault(c =>
            c.StartMs <= _outputPosition * 1000 && c.EndMs > _outputPosition * 1000) ?? _editor.Video.Clips.FirstOrDefault();
        if (_mediaMode == 3)
        {
            BuildAlignmentPanel(panel, grid, clip);
            return;
        }
        string? path = batch ? null : video ? clip?.Source ?? VideoPath : AudioPath;
        var linkedClip = video && !batch ? clip : null;
        if (!_mediaInputs.TryGetValue(_mediaMode, out var inputs) || inputs.Original != path || inputs.Clip != linkedClip)
            _mediaInputs[_mediaMode] = inputs = new MediaInputs(path, linkedClip, batch);
        path = inputs.Source;
        TextBox FieldBox(string value, Action<string> save, string? hint = null)
        {
            var box = new TextBox { Text = value, PlaceholderText = hint };
            box.TextChanging += (_, _) => save(box.Text ?? "");
            return box;
        }
        var source = new TextBox { Text = path, IsReadOnly = true, PlaceholderText = Tr("选择素材") };
        var result = Label("", 12, Palette.Accent);
        result.MaxLines = 3;
        result.IsVisible = false;
        void Report(string message) { result.IsVisible = true; result.Text = message; }
        var begin = FieldBox(inputs.Begin, v => inputs.Begin = v);
        var end = FieldBox(inputs.End, v => inputs.End = v, Tr("至末尾"));
        var prepend = FieldBox(inputs.Prepend, v => inputs.Prepend = v);
        Action reload = () => { };
        Action sync = () => { };
        panel.Children.Add(Heading(Tr("选择素材")));
        panel.Children.Add(Pair(source, Btn(Tr("选择"), () => Run(async () =>
        {
            var file = batch ? await ChooseFolder(Tr("选择视频目录")) :
                await ChooseFile(Tr("选择素材"), video ? VideoExtensions : AudioExtensions);
            if (file == null) return;
            begin.Text = "0";
            end.Text = "";
            source.Text = path = inputs.Source = file;
            ToolTip.SetTip(source, path);
            source.CaretIndex = file.Length;
            result.IsVisible = false;
            reload();
        })), "*,Auto"));
        source.CaretIndex = path?.Length ?? 0;
        ToolTip.SetTip(source, path);
        var unit = Options([Tr("秒"), Tr("拍"), RatioUnit], inputs.Units, v =>
        {
            if (TryNumber(begin.Text, out var a) && a is >= 0 and <= 86400)
            {
                decimal bpm = Chart.Tempo.TempoAtSeconds(a).Bpm;
                var raw = prepend.Text?.Trim() ?? "";
                Beat? beats = inputs.Units == 2 ? Notation.TryRatio(raw,out var ratio) ? ratio : null :
                    TryNumber(raw,out var n) && n is >= 0 and <= 10000
                        ? inputs.Units == 1 ? Notation.Beats(n) : TimeEdit.At(new(null,n),bpm).Beats : null;
                if (beats.HasValue)
                    prepend.Text = v == 2 ? Notation.Ratio(beats.Value) : Num(beats.Value.ToDecimal() * (v == 1 ? 1 : 60 / bpm));
            }
            inputs.Units = v;
            sync();
        });
        var fadeIn = FieldBox(inputs.FadeIn, v => inputs.FadeIn = v);
        var fadeOut = FieldBox(inputs.FadeOut, v => inputs.FadeOut = v);
        var gain = FieldBox(inputs.Gain, v => inputs.Gain = v);
        var rate = Options(["48 kHz", "44.1 kHz"], inputs.Rate == 48000 ? 0 : 1, v => inputs.Rate = v == 0 ? 48000 : 44100);
        var loudness = FieldBox(inputs.Loudness, v => inputs.Loudness = v, Tr("不调整"));
        var target = FieldBox(inputs.Target, v => inputs.Target = v, Tr("不限制"));
        if (!batch)
        {
            panel.Children.Add(Heading(Tr("裁切") + "   ·   s"));
            panel.Children.Add(Pair(Pair(Label(Tr("开始")), begin, "Auto,*"), Pair(Label(Tr("结束")), end, "Auto,*")));
            double SourceTime(double at) => video && clip != null && path == clip.Source
                ? Math.Clamp(at + (clip.InMs - clip.BlackLeadMs - clip.StartMs) / 1000d, 0, clip.SourceMs / 1000d) : Math.Max(0, at);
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
            panel.Children.Add(RowOf(video ? Tr("补黑屏") : Tr("补静音"), Pair(prepend, unit, "*,120")));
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
        else
        {
            panel.Children.Add(Heading(Tr("静音视频") + "   ·   MP4"));
            panel.Children.Add(RowOf(Tr("上限") + " MB", target));
            ToolTip.SetTip(target, Tr("输入目标体积以启用两遍编码。"));
        }
        var problem = Label("", 12, Palette.Danger);
        problem.IsVisible = false;
        TextBox? invalid = null;
        (double Start, double? End, double Pad, double Gain, double In, double Out, double? Lufs, double? Limit) Parameters()
        {
            invalid?.Classes.Remove("invalidValue");
            invalid = null;
            problem.IsVisible = false;
            ArgumentException Invalid(TextBox box, string name, string reason)
            {
                invalid = box;
                box.Classes.Set("invalidValue", true);
                problem.Text = name + "  ·  " + reason;
                problem.IsVisible = true;
                return new ArgumentException(problem.Text);
            }
            double Read(TextBox box, string name, double min, double max, string suffix = "")
            {
                if (!TryNumber(box.Text, out var n))
                    throw Invalid(box, name, Tr("请填写有效数字，小数使用 . 分隔。"));
                if ((double)n < min || (double)n > max)
                    throw Invalid(box, name, MediaEdit.N(min) + " – " + MediaEdit.N(max) + suffix);
                return (double)n;
            }
            double duration = _trimDuration > 0 ? _trimDuration : 86400;
            double a = Read(begin, Tr("开始"), 0, duration, " s");
            double? b = string.IsNullOrWhiteSpace(end.Text) ? null : Read(end, Tr("结束"), 0, duration, " s");
            if (a >= duration) throw Invalid(begin, Tr("开始"), Tr("开始时间需早于素材末尾。"));
            double length = (b ?? duration) - a;
            if (Math.Round((b ?? duration) * AudioTrack.Rate) <= Math.Round(a * AudioTrack.Rate))
                throw Invalid(end, Tr("结束"), Tr("结束时间需晚于开始时间。"));
            if (length > 86400) throw Invalid(end, Tr("裁切"), "≤ 86400 s");
            double scale = inputs.Units != 0 ? 60 / (double)Chart.Tempo.TempoAtSeconds((decimal)a).Bpm : 1;
            string padName = video ? Tr("补黑屏") : Tr("补静音");
            double pad;
            if (inputs.Units == 2)
            {
                if (!Notation.TryRatio(prepend.Text?.Trim().Replace('：',':') ?? "",out var ratio))
                    throw Invalid(prepend,padName,RatioHint);
                pad = (double)ratio.ToDecimal() * scale;
                if (pad > 3600) throw Invalid(prepend,padName,"≤ 3600 s");
            }
            else pad = Read(prepend,padName,0,3600 / scale,inputs.Units == 1 ? Tr("拍") : " s") * scale;
            return (a, b, pad, Read(gain, Tr("增益"), -96, 24, " dB"), Read(fadeIn, Tr("淡入"), 0, length, " s"),
                Read(fadeOut, Tr("淡出"), 0, length, " s"),
                string.IsNullOrWhiteSpace(loudness.Text) ? null : Read(loudness, "LUFS", -70, -5),
                string.IsNullOrWhiteSpace(target.Text) ? null : Read(target, Tr("上限"), .1, 4096, " MB"));
        }
        var apply = new Button { Content = Tr("应用到工程"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        _activeApply = batch ? null : apply;
        apply.Classes.Add("primary");
        apply.Click += (_, _) => Run(() => ProcessMedia(true));
        var action = Btn(Tr("导出副本"), () => Run(() => ProcessMedia(false)), batch);
        if (video) ToolTip.SetTip(action, Tr("沿用视频导出的编码器设置。指定体积上限时使用两遍软件编码。"));
        apply.IsEnabled = !_applyingMedia && (!video || !_videoLocked);
        ToolTip.SetTip(apply, video ? Tr("直接编辑视频轨并保留原件。设置体积上限时生成压缩副本。") : Tr("使用处理后的新文件，保留原素材。"));
        void Validate()
        {
            try { Parameters(); }
            catch (ArgumentException) { }
        }
        if (batch)
        {
            target.TextChanging += (_, _) => Validate();
            Validate();
        }
        if (!batch)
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
                if (moving || !Trimming) return;
                if (_trimDuration <= 0) { Validate(); return; }
                StopAudition();
                _moveCut = Move;
                try
                {
                    var values = Parameters();
                    var range = new ExportRange(values.Start, values.End ?? _trimDuration);
                    _trim = new(range, values.Pad, values.In, values.Out, Math.Pow(10, values.Gain / 20));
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
            foreach (var input in new[] { begin, end, prepend, fadeIn, fadeOut, gain, loudness, target })
                input.TextChanging += (_, _) => sync();
            reload = () => { _ = LoadTrim(path, clip, sync, Report); Validate(); };
            reload();
        }
        async Task ProcessMedia(bool bind)
        {
            try
            {
                if (path == null) throw new ArgumentException(Tr("选择素材"));
                var values = Parameters();
                string? folder = batch ? await ChooseFolder(Tr("选择输出目录")) : null;
                if (batch && folder == null) return;
                string[] sources = batch ? await Task.Run(() => Directory.EnumerateFiles(path, "*",
                    new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Where(p => VideoExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Order().ToArray()) : [path];
                int queued = 0, skipped = 0;
                foreach (var file in sources)
                {
                    var edit = new MediaEdit(ExportFile.Capture(file)!, video, values.Start, values.End, values.Pad, values.Gain,
                        values.In, values.Out, inputs.Rate, values.Lufs, values.Limit);
                    string name = Path.GetFileNameWithoutExtension(file) + (video ? "-pv.mp4" : "-edit.wav");
                    if (bind)
                    {
                        if (_applyingMedia) return;
                        await ApplyProcessed(edit, video, clip, file, apply, Report);
                        return;
                    }
                    string? output = batch ? Path.Combine(folder!, Path.GetDirectoryName(Path.GetRelativePath(path, file))!, name)
                        : await ChooseOutput(name, _chosenOutputDirectory ?? OutputDirectory);
                    if (output == null) return;
                    if (batch && (File.Exists(output) || Directory.Exists(output)) || _exports.Jobs.Any(j => j.Active && j.Target == output))
                    { skipped++; continue; }
                    await SubmitExport(output, new(ExportKind.Media, Edit: edit, Encoder: _videoEncoder));
                    Layout.IsEnabled = true;
                    queued++;
                }
                Report(Tr("正在导出") + $"   {queued}   ·   " + Tr("跳过") + $"   {skipped}");
            }
            catch (OperationCanceledException) { Report(Tr("已取消")); }
            catch (ArgumentException) when (invalid != null)
            {
                invalid.Focus();
                invalid.BringIntoView();
                result.IsVisible = false;
            }
            catch (Exception ex) { Report(ex.Message); }
        }
        var actions = new StackPanel { Margin = new Thickness(2, 9, 14, 12), Spacing = 7 };
        actions.Children.Add(problem);
        actions.Children.Add(result);
        if (!video && _previousAudio is { } previous)
            actions.Children.Add(Btn(Tr("恢复上一版原曲"), () => { UseAudio(previous); BuildMediaPanel(); }));
        action.MinHeight = apply.MinHeight = 34;
        actions.Children.Add(batch ? action : Pair(action, apply));
        Grid.SetRow(actions, 1);
        grid.Children.Add(actions);
    }
}
