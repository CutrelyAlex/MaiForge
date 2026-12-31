// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly ExportQueue _exports = new();
    private readonly Dictionary<ExportJob, (StackPanel Panel, TextBlock Label, ProgressBar Bar, ExportState State, bool Retry)> _jobRows = [];

    private void WireExports()
    {
        PrepareMode.Click += (_, _) => Guard(OpenMediaTools);
        Export.Click += (_, _) => Guard(ToggleExport);
        ExportStatus.Click += (_, _) =>
        {
            ExportTasks.IsVisible = !ExportTasks.IsVisible;
            RefreshJobs();
        };
        CloseJobs.Click += (_, _) => { ExportTasks.IsVisible = false; RefreshJobs(); };
        ClearJobs.Click += (_, _) => _exports.Clear();
        _exports.Changed += RefreshJobs;
        _exports.Finished += job =>
        {
            if (_batchJobs.Contains(job))
            {
                if (!_batchAdding) _refreshBatch?.Invoke();
                if (!_batchRows.Any(r => r.Active)) ReportBatch();
                return;
            }
            if (job.State == ExportState.Completed)
            {
                if (job.EstimateKey != null && !BatchVideo && _exportTab == 1) _refreshExport?.Invoke();
                if (job.Options.CopyGif) _ = CopyGifFile(job.Target);
                else Info(Tr("已导出   ·   ") + job.Target);
            }
            else if (job.Error != null) Error(job.Error);
        };
        _refreshLanguage += () =>
        {
            _jobRows.Clear();
            JobList.Children.Clear();
            BuildLayerWindow();
            RefreshJobs();
            if (ExportPane.IsVisible) BuildExportPanel();
        };
    }

    private async Task CopyGifFile(string path)
    {
        try
        {
            var file = await StorageProvider.TryGetFileFromPathAsync(path);
            if (file == null || Clipboard == null) throw new IOException();
            await Clipboard.SetFileAsync(file);
            Info(Tr("GIF 已复制") + "   ·   " + path);
        }
        catch { Error(Tr("剪贴板不可用，GIF 已保存。") + " " + path); }
    }

    private async Task ConfirmOverwrite(ExportFile[] files)
    {
        if (files.Length == 0) return;
        var paths = files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Protected(string? path) => path != null && paths.Contains(Path.GetFullPath(path));
        if (Protected(_session?.ChartPath) || Protected(_openedSource) || Protected(AudioPath) || Protected(_background) ||
            Protected(VideoPath) || _editor.Video.Clips.Any(clip => Protected(clip.Source)))
            throw new IOException(Tr("不能覆盖当前工程的源文件。"));
        var message = Label(string.Join(Environment.NewLine, paths), 12);
        if (await Dialog(Tr("目标已存在，是否覆盖？"), [message], Tr("取消"), Tr("覆盖")) != 2)
            throw new OperationCanceledException();
    }

    private async Task<ExportJob> SubmitExport(string path, ExportOptions options)
    {
        if (options.Edit == null) CheckDrafts();
        if (_take.Count > 0) throw new InvalidOperationException(Tr("请先结束实时录入。"));
        var submitted = (Doc, Chart, _editor.Sheet, AlphaRoot);
        var extras = Doc.MajdataAlpha && options.Package ? AlphaFiles() : null;
        bool hasVideo = VideoPath != null && !_editor.Video.Hidden;
        bool drawsVideo = options.UsesVideo;
        bool compose = options.Package && hasVideo && (_editor.Video.Visible ? !_editor.Video.CanCopy :
            !Path.GetExtension(VideoPath!).Equals(".mp4", StringComparison.OrdinalIgnoreCase));
        var needs = options.Needs(AudioPath, _pendingAudio != null, hasVideo);
        var inputs = ExportAlpha.Capture(Chart, AlphaRoot, options, _editor.Sheet);
        needs |= inputs?.Needs ?? MediaFeature.None;
        if (compose) needs |= MediaFeature.Video | MediaFeature.H264;
        if (needs != MediaFeature.None && !_components.Ready(needs))
        {
            var enabled = Layout.IsEnabled;
            try { await RequireMedia(needs); }
            finally { Layout.IsEnabled = enabled; }
        }
        if (options.Edit == null) CheckDrafts();
        if (Doc.MajdataAlpha && !options.Chart && options.Edit == null)
        {
            PrepareAlphaMedia();
            var media = _alphaMediaReady;
            await media;
            if (media != _alphaMediaReady || submitted != (Doc, Chart, _editor.Sheet, AlphaRoot))
                throw new InvalidOperationException(Tr("另存时谱面已发生变化。"));
        }
        if (Doc.MajdataAlpha && options.UsesVideo)
        {
            await _alphaReady;
            if (_art.MissingAlpha.Length > 0) throw new IOException(Tr("缺少素材") + "  " + _art.MissingAlpha[0]);
        }
        if (hasVideo && (drawsVideo || compose) && !_editor.Video.Visible)
            await SetVideo(VideoPath);
        // Freeze the same whole-song duration the sidebar displays, even for
        // a silent GIF. A pending audio stream is measured after decoding.
        if (!options.Chart && options.Range == null && (_pendingAudio == null || options.Kind == ExportKind.Gif))
            options = options with { Range = new(0, Duration) };
        bool sound = options.Edit == null && !options.Chart && !options.Still && options.Kind != ExportKind.Gif;
        var audio = ExportFile.Capture(options.Package ? AudioPath : sound ? _pendingAudio : null);
        var image = ExportFile.Capture(options.Package ? _background : null);
        var video = ExportFile.Capture(options.Package && !compose && hasVideo ? VideoPath : null);
        var composition = (compose || drawsVideo && hasVideo) ? ExportVideo.Capture(_editor.Video) : null;
        double end = compose ? Math.Max(_editor.Video.Clips[^1].EndMs / 1000d,
            Math.Max(_track?.Duration ?? 0, (double)Doc.Difficulties.SelectMany(d => d.Notes).Select(n => n.EndSeconds).DefaultIfEmpty().Max() + 1)) : 0;
        var snapshot = new ExportSnapshot(Doc, _id, options.Still && options.Card?.Layout.Brightness is int brightness ? _display with { Brightness = brightness } : _display, drawsVideo || options.Still || compose ? _art.Snapshot() : null,
            sound ? _track : null, audio, image, video, needs == MediaFeature.None ? null : _components.Tool,
            options.Edit != null || audio != null || image != null || video != null || composition != null || extras != null || Doc.MajdataAlpha ? _archive?.Retain() : null,
            composition, end, extras, Doc.MajdataAlpha ? AlphaRoot : null, inputs, options.Package ? CurrentSheet : null);
        try
        {
            int? estimateKey = options.Kind is ExportKind.Mp4 or ExportKind.Mp4AndWav && options.Range is { } range
                ? MovieEstimateKey(options, range) : null;
            if (options.Mix is { } mix) options = options with { Mix = mix with { Detail = [.. mix.Detail] } };
            var job = new ExportJob(snapshot, options, Path.GetFullPath(path)) { EstimateKey = estimateKey };
            var existing = job.Outputs.Where(File.Exists).Select(p => ExportFile.Capture(p)!).ToArray();
            if (options.Edit != null && existing.Any(f => f.Path.Equals(options.Edit.Source.Path, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(Tr("不能覆盖当前工程的源文件。"));
            if (snapshot.ExtraFiles != null && existing.Any(f => snapshot.ExtraFiles.Values.Contains(f)) ||
                inputs != null && existing.Any(inputs.Files.Contains))
                throw new IOException(Tr("不能覆盖当前工程的源文件。"));
            if (snapshot.PackageSheet != null && AlphaRoot != null &&
                existing.Any(f => f.Path.Equals(Path.Combine(AlphaRoot, MaiForge.Simai.AlphaAssets.Timeline), StringComparison.OrdinalIgnoreCase)))
                throw new IOException(Tr("不能覆盖当前工程的源文件。"));
            await ConfirmOverwrite(existing);
            job.Replacements = existing;
            _exports.Add(job);
            return job;
        }
        catch { snapshot.Dispose(); throw; }
    }

    private static string JobText(ExportJob job) => job.State switch
    {
        ExportState.Waiting => Tr("等待中"),
        ExportState.Completed => Tr("已完成"),
        ExportState.Failed => Tr("失败"),
        ExportState.Cancelled => Tr("已取消"),
        _ when job.Stop?.IsCancellationRequested == true => Tr("正在取消"),
        _ => (job.Progress.Step switch
        {
            ExportStep.Mix => Tr("混音中"),
            ExportStep.Render => Tr("渲染中"),
            ExportStep.Publish => Tr("正在写入"),
            ExportStep.Package => Tr("打包中"),
            _ => Tr("准备中")
        }) + $"  {job.Progress.Percent}%"
    };

    private void RefreshJobs()
    {
        if (_batchAdding) return;
        var jobs = _exports.Jobs;
        if (jobs.Count == 0)
        {
            ExportStatus.IsVisible = ExportTasks.IsVisible = false;
            _jobRows.Clear();
            JobList.Children.Clear();
            return;
        }
        var current = jobs.FirstOrDefault(j => j.Active) ?? jobs.LastOrDefault(j => j.State == ExportState.Failed) ?? jobs[^1];
        var waiting = jobs.Count(j => j.Active) - 1;
        ExportStatus.IsVisible = true;
        ExportStatus.Foreground = current.State == ExportState.Failed ? Palette.Danger : Palette.Accent;
        ExportStatus.Content = Tr("导出") + "  ·  " + JobText(current) + (waiting > 0 ? $"   +{waiting}" : "") + (ExportTasks.IsVisible ? "  ⌄" : "  ⌃");
        ClearJobs.IsEnabled = jobs.Any(j => !j.Active);
        if (!ExportTasks.IsVisible)
        {
            if (_jobRows.Count != 0) { _jobRows.Clear(); JobList.Children.Clear(); }
            return;
        }
        // Keep stable controls (especially the cancel buttons) while another
        // job finishes. Do not rebuild the flyout for individual frame updates.
        foreach (var key in _jobRows.Keys.Except(jobs).ToArray())
        {
            JobList.Children.Remove(_jobRows[key].Panel);
            _jobRows.Remove(key);
        }
        int index = 0;
        foreach (var job in jobs.Where(j => j.Active).Concat(jobs.Reverse().Where(j => !j.Active)))
        {
            if (!_jobRows.TryGetValue(job, out var row) || row.State != job.State || row.Retry != job.CanRetry)
            {
                if (row.Panel != null) JobList.Children.Remove(row.Panel);
                AddJobRow(job);
                row = _jobRows[job];
            }
            int before = JobList.Children.IndexOf(row.Panel);
            if (before != index)
            {
                if (before >= 0) JobList.Children.RemoveAt(before);
                JobList.Children.Insert(index, row.Panel);
            }
            index++;
            row.Label.Text = JobText(job);
            row.Bar.Value = job.Progress.Percent;
        }
    }

    private void AddJobRow(ExportJob job)
    {
        var status = Label("", 12, job.State == ExportState.Failed ? Palette.Danger : Palette.Accent);
        var bar = new ProgressBar { Maximum = 100, Height = 3, IsVisible = job.Active, Foreground = Palette.Accent };
        var title = Label(job.Title, 14, Palette.Text);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        void ActionButton(string text, Action onClick)
        {
            var button = Btn(text, onClick);
            button.Focusable = false;
            button.FontSize = 12;
            actions.Children.Add(button);
        }
        if (job.Active) ActionButton(Tr("取消"), () => _exports.Cancel(job));
        else
        {
            if (job.CanRetry) ActionButton(Tr("重试"), () => { _exports.Add(job); _refreshBatch?.Invoke(); });
            if (job.State == ExportState.Completed && job.Options.Kind == ExportKind.Gif)
                ActionButton(Tr("复制 GIF"), () => { _ = CopyGifFile(job.Target); });
            ActionButton(Tr("打开目录"), () =>
            {
                string dir = Directory.Exists(job.Target) ? job.Target : Path.GetDirectoryName(job.Target)!;
                if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            });
        }
        var name = Label(string.Join("  +  ", job.Paths.Select(Path.GetFileName)), 12);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(name, string.Join(Environment.NewLine, job.Paths));
        var level = job.Options.Edit != null ? Tr("音视频工具") : job.Options.Chart ? Tr("全部难度") : Difficulty(job.Difficulty);
        if (job.State == ExportState.Completed)
            level += (job.Codec == null ? "" : "  ·  " + job.Codec) +
                (job.OutputBytes is > 0 and < 1000 ? $"  ·  {job.OutputBytes} B" : $"  ·  {job.OutputBytes / 1_000_000d:0.###} MB");
        var content = Section(Rule(), Pair(title, status, "*,Auto"),
            Pair(Section(Label(level, 11, Palette.Muted), name), actions, "*,Auto"), bar);
        if (job.Error != null)
        {
            var error = Label(job.Error.Replace(Path.GetDirectoryName(job.Target)! + Path.DirectorySeparatorChar, ""), 12, Palette.Warning);
            error.MaxLines = 3;
            ToolTip.SetTip(error, job.Error);
            content.Children.Add(error);
        }
        _jobRows[job] = (content, status, bar, job.State, job.CanRetry);
    }
}
