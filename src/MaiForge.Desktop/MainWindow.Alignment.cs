// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void BuildAlignmentPanel(StackPanel panel, Grid grid, VideoClip? clip)
    {
        var editor = _editor;
        var clips = editor.Video.Clips;
        var audio = AudioPath;
        static TextBlock FileLabel(string path)
        {
            var label = Label(Path.GetFileName(path), 13, Palette.Text);
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(label, path);
            return label;
        }
        Button ImportButton(string title, Func<Task> import) => Btn(title, () => Run(async () =>
        {
            await import();
            if (ExportPane.Child == grid) BuildMediaPanel();
        }));

        async Task LoadSong()
        {
            var path = await ChooseFile(Tr("导入音频"), AudioExtensions);
            if (path == null) return;
            await RequireMedia(MediaFeature.Audio);
            var track = await AudioTrack.Load(path, _components.Tool);
            if (editor == _editor && AudioPath == audio) UseAudio(track);
        }

        panel.Children.Add(Heading(Tr("对齐目标")));
        panel.Children.Add(RowOf(Tr("原曲"), File.Exists(audio) ? FileLabel(audio) :
            ImportButton(Tr("导入音频"), LoadSong)));
        Control target;
        if (clip == null)
            target = _pendingVideo != null ? ImportButton(Tr("重新载入音视频"), ReloadMedia)
                : ImportButton(Tr("导入背景视频"), BackgroundVideo);
        else if (clips.Length > 1)
        {
            var choice = Choice(clips.Select(c => Clock(c.StartMs / 1000d) + "  " + Path.GetFileName(c.Source)).ToArray(),
                clips.IndexOf(clip));
            ToolTip.SetTip(choice, clip.Source);
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0 || ExportPane.Child != grid || clips != _editor.Video.Clips) return;
                var selected = clips[choice.SelectedIndex];
                if (selected == clip) return;
                SelectVideo(selected);
                BuildMediaPanel();
                SeekOutput(selected.StartMs / 1000d);
            };
            target = choice;
        }
        else
        {
            var name = FileLabel(clip.Source);
            if (clip.Origin != null && Guid.TryParseExact(Path.GetFileNameWithoutExtension(clip.Source), "N", out _))
                name.Text = Tr("已预处理") + "  ·  " + Clock(clip.DurationMs / 1000d);
            target = name;
        }
        panel.Children.Add(RowOf(Tr("视频片段"), target));

        var footer = new StackPanel { Margin = new Thickness(15, 9, 15, 12), Spacing = 7 };
        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);
        var result = Label("", 12, Palette.Accent);
        result.IsVisible = false;
        footer.Children.Add(result);
        void Report(string text, bool error = false)
        {
            result.Text = text;
            result.Foreground = error ? Palette.Danger : Palette.Accent;
            result.IsVisible = true;
        }
        var analyze = new Button
        {
            Content = Tr("分析对齐"), IsEnabled = false, MinHeight = 34,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        analyze.Classes.Add("primary");
        footer.Children.Add(analyze);
        if (_videoLocked) { Report(Tr("请先解锁视频轨。"), true); return; }
        if (clip == null) return;
        if (!File.Exists(clip.Source)) { Report(Tr("缺少素材") + "  " + Path.GetFileName(clip.Source), true); return; }

        // A silent render has a timeline of its own. The reference supplies sound only.
        string? original = clip.Origin == null ? clip.Source : clip.Origin.Source;
        if (!_mediaInputs.TryGetValue(_mediaMode, out var inputs) || inputs.Clip != clip)
            _mediaInputs[_mediaMode] = inputs = new MediaInputs(original, clip, false);
        var reference = inputs.Source;
        panel.Children.Add(Heading(Tr("对齐参考")));
        if (File.Exists(reference)) panel.Children.Add(FileLabel(reference));
        else panel.Children.Add(Label(Tr("请选择带原声的视频或对应音频。"), 13, Palette.Warning));
        var choose = Btn(Tr("选择对齐文件"), () => Run(async () =>
        {
            var file = await ChooseFile(Tr("选择对齐文件"), [.. VideoExtensions, .. AudioExtensions]);
            if (file == null || ExportPane.Child != grid) return;
            inputs.Source = file;
            if (clip.Origin == null && file == clip.Source) inputs.Compensation = "0";
            BuildMediaPanel();
        }));
        ToolTip.SetTip(choose, Tr("只用音轨计算偏移，保留当前视频画面。"));
        var restore = Btn(clip.Origin == null ? Tr("使用片段音轨") : Tr("使用视频原件"), () =>
        {
            _mediaInputs.Remove(_mediaMode);
            BuildMediaPanel();
        });
        restore.IsEnabled = File.Exists(original);
        panel.Children.Add(Pair(choose, restore));
        var compensation = new TextBox { Text = inputs.Compensation, Tag = "alignment-offset" };
        var correction = Pair(Label(Tr("裁切补偿") + " / ms"), compensation, "*,106");
        correction.IsVisible = clip.Origin != null || reference != clip.Source;
        ToolTip.SetTip(correction, Tr("裁切起点减去补黑屏时长。参考文件与当前视频同步时填 0。"));
        panel.Children.Add(correction);
        VideoClip? candidate = null;
        var apply = Btn(Tr("应用对齐"), Apply, true);
        apply.MinHeight = 34;
        footer.Children.Add(apply);
        CancellationTokenSource? running = null;
        panel.DetachedFromVisualTree += (_, _) => running?.Cancel();
        void Invalidate()
        {
            candidate = null;
            apply.IsVisible = result.IsVisible = false;
            analyze.Classes.Set("primary", true);
            running?.Cancel();
            bool valid = int.TryParse(compensation.Text, out _);
            compensation.Classes.Set("invalidValue", !valid);
            analyze.IsEnabled = valid && File.Exists(reference) && File.Exists(audio);
            if (!valid) Report(Tr("请输入整数毫秒。"), true);
        }
        compensation.TextChanging += (_, _) =>
        {
            inputs.Compensation = compensation.Text ?? "";
            Invalidate();
        };
        analyze.Click += (_, _) => Run(Analyze);
        Invalidate();

        bool Current() => ExportPane.Child == grid && !_videoLocked && editor == _editor &&
            AudioPath == audio && editor.Video.Clips.Contains(clip);
        async Task Analyze()
        {
            if (reference == null || audio == null || !int.TryParse(compensation.Text, out int shift)) return;
            Invalidate();
            using var stop = running = new CancellationTokenSource();
            try
            {
                if (!Current()) throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
                await RequireMedia(MediaFeature.Audio);
                stop.Token.ThrowIfCancellationRequested();
                Layout.IsEnabled = true;
                Report(Tr("正在分析…"));
                var (offset, score) = await Task.Run(() => MediaProcessing.Align(audio, reference, _components.Tool, stop.Token));
                stop.Token.ThrowIfCancellationRequested();
                if (!Current()) throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
                long position = clip.InMs - clip.BlackLeadMs + shift + offset;
                if (position <= -clip.DurationMs) throw new IOException(Tr("匹配不确定，请手动对齐。"));
                var next = position < 0 ? clip.Trim(clip.StartMs - position, clip.EndMs) with { StartMs = 0 }
                    : clip with { StartMs = position };
                editor.Video.Replace(clip, next); // Check for overlaps before offering the change.
                Report($"{clip.StartMs} → {next.StartMs} ms   ·   {score:P0}\n" + Tr("素材入点") + $"   {clip.InMs} → {next.InMs} ms");
                candidate = next;
                analyze.Classes.Set("primary", false);
                apply.IsVisible = true;
            }
            catch (OperationCanceledException) { if (!stop.IsCancellationRequested) Report(Tr("已取消")); }
            catch (Exception ex) { Report(ex.Message, true); }
            finally { running = null; }
        }
        void Apply()
        {
            if (candidate is not { } next || !Current())
                throw new InvalidOperationException(Tr("谱面已更新，请重新操作。"));
            CommitVideo(editor.Video.Replace(clip, next), next);
            CloseExport();
            Seek(next.StartMs / 1000d);
        }
    }
}
