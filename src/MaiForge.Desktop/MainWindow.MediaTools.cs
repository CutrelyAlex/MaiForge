// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private int _mediaMode;
    private CancellationTokenSource? _analysisStop;
    private void OpenMediaTools()
    {
        if (!ExportPane.IsVisible) ToggleExport();
        StopAudition();
        _layerWindow?.Close();
        _tryout = false;
        _band = null;
        _refreshExport = null;
        _refreshBatch = null;
        Overlay.IsVisible = !_full;
        _exportTab = -1;
        UpdatePreviewAspect();
        BuildMediaPanel();
        Redraw();
    }

    private void BuildMediaPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(12, 9), Spacing = 7 };
        var mode = Choice([Tr("处理原曲"), Tr("处理视频"), Tr("批量压缩 PV"), Tr("音画对齐")], _mediaMode);
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex < 0) return;
            _mediaMode = mode.SelectedIndex;
            BuildMediaPanel();
        };
        panel.Children.Add(Pair(Heading(Tr("音视频工具")), Btn(Tr("返回导出"), () =>
        {
            _exportTab = 1;
            BuildExportPanel();
        }), "*,Auto"));
        panel.Children.Add(mode);
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        ExportPane.Child = scroll;
        panel.DetachedFromVisualTree += (_, _) => _analysisStop?.Cancel();
        bool video = _mediaMode > 0, batch = _mediaMode == 2, align = _mediaMode == 3;
        var clip = _videoSelection ?? _editor.Video.Clips.FirstOrDefault();
        string? path = batch ? null : video ? clip?.Source ?? VideoPath : AudioPath;
        var source = new TextBox { Text = path, IsReadOnly = true, PlaceholderText = Tr("选择素材") };
        var result = Label("", 12, "#8ADDC7");
        result.IsVisible = false;
        void Report(string message) { result.IsVisible = true; result.Text = message; }
        if (!align)
        {
            panel.Children.Add(Pair(source, Btn(Tr("选择"), () => Run(async () =>
            {
                var file = batch ? await ChooseFolder(Tr("选择视频目录")) :
                    await ChooseFile(Tr("选择素材"), video ? VideoExtensions : AudioExtensions);
                if (file == null) return;
                source.Text = path = file;
                source.CaretIndex = file.Length;
                result.IsVisible = false;
            })), "*,Auto"));
        }
        else
        {
            panel.Children.Add(Label(Path.GetFileName(AudioPath) ?? Tr("未载入音频")));
            panel.Children.Add(source);
        }
        source.CaretIndex = path?.Length ?? 0;
        var begin = new TextBox { Text = "0" };
        var end = new TextBox { PlaceholderText = Tr("至末尾") };
        var prepend = new TextBox { Text = "0" };
        var unit = Choice([Tr("秒"), Tr("拍")]);
        var fadeIn = new TextBox { Text = "0" };
        var fadeOut = new TextBox { Text = "0" };
        var gain = new TextBox { Text = "0" };
        var rate = Choice(["48 kHz", "44.1 kHz"]);
        var loudness = new TextBox { PlaceholderText = Tr("不调整") };
        var target = new TextBox { Text = batch ? "19.5" : "", PlaceholderText = "CRF 18" };
        if (!batch && !align)
        {
            panel.Children.Add(Heading(Tr("裁切") + "   ·   s"));
            panel.Children.Add(Pair(begin, end));
            panel.Children.Add(Btn(Tr("使用 A/B 区间"), () =>
            {
                if (_loopB <= _loopA) throw new InvalidOperationException(Tr("请先设置 A/B 区间。"));
                begin.Text = RangeTime(Math.Max(0, _loopA)); end.Text = RangeTime(_loopB);
            }));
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
            ToolTip.SetTip(loudness, Tr("目标响度，真峰值限制为 −1 dBTP。手动增益在此之后叠加。"));
        }
        else if (!align)
        {
            panel.Children.Add(Heading(Tr("静音视频") + "   ·   MP4"));
            panel.Children.Add(RowOf(Tr("上限") + " MB", target));
            ToolTip.SetTip(target, Tr("输入目标体积以启用两遍编码。"));
        }
        double Read(TextBox box) => TryNumber(box.Text ?? "", out var n) ? (double)n :
            throw new ArgumentException(Tr("请检查裁切范围、淡入淡出和输出参数。"));
        var action = Btn(align ? Tr("分析对齐") : Tr("导出副本"), () => Run(async () =>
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
                double pad = Read(prepend) * (unit.SelectedIndex == 1 ? 60 / (double)Chart.Tempo.TempoAtSeconds((decimal)_seconds).Bpm : 1);
                string? folder = batch ? await ChooseFolder(Tr("选择输出目录")) : null;
                if (batch && folder == null) return;
                string[] sources = batch ? await Task.Run(() => Directory.EnumerateFiles(path, "*",
                    new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Where(p => VideoExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Order().ToArray()) : [path];
                int queued = 0, skipped = 0;
                foreach (var file in sources)
                {
                    var edit = new MediaEdit(ExportFile.Capture(file)!, video, Read(begin), string.IsNullOrWhiteSpace(end.Text) ? null : Read(end),
                        pad, Read(gain), Read(fadeIn), Read(fadeOut), rate.SelectedIndex == 0 ? 48000 : 44100,
                        string.IsNullOrWhiteSpace(loudness.Text) ? null : Read(loudness), string.IsNullOrWhiteSpace(target.Text) ? null : Read(target));
                    string name = Path.GetFileNameWithoutExtension(file) + (video ? "-pv.mp4" : "-edit.wav");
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
        }), true);
        panel.Children.Add(action);
        panel.Children.Add(result);
    }
}
