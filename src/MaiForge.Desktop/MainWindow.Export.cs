// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.Json;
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

    private async Task ExportDialog()
    {
        CheckDrafts(); Pause();
        var chart = new ToggleButton { Content = Tr("导出谱面"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var video = new ToggleButton { Content = Tr("导出视频"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var format = Choice([Tr("文件夹"), "ZIP   ·   .zip", "ADX   ·   .adx", Tr("仅谱面文本   ·   .txt")]);
        var size = Choice(["1920 × 1080", "1280 × 720", "1080 × 1080", "720 × 720"]);
        var fps = Choice(["60 fps", "30 fps"]);
        var settings = new StackPanel { Spacing = 16 };
        var track = AudioPath == null ? Tr("无音频") : Path.GetFileName(AudioPath);
        var preview = new StudioCanvas
        {
            Height = Math.Clamp(Bounds.Height - 300, 200, 440),
            Draw = (ink, w, h) => Playfield.Draw(ink, w, h, _scene, _seconds, _display, _art)
        };
        var description = Label("", 13);
        var chartPane = new StackPanel { Spacing = 14 };
        chartPane.Children.Add(RowOf(Tr("格式"), format));
        chartPane.Children.Add(description);
        foreach (var diff in Doc.Difficulties)
            chartPane.Children.Add(Pair(Label(Difficulty(diff.Id) + "    " + diff.Level, 13, "#CAB9FF"), Label(diff.Notes.Count + Tr(" 个音符"))));
        var videoPane = new StackPanel { Spacing = 14 };
        videoPane.Children.Add(Label(Difficulty(_id) + "   " + Chart.Level + "      ·      " + Clock(Duration), 15, "#CAB9FF"));
        videoPane.Children.Add(RowOf(Tr("画面"), size));
        videoPane.Children.Add(RowOf(Tr("帧率"), fps));
        videoPane.Children.Add(Label("H.264  ·  MP4     " + (AudioPath == null ? Tr("无原曲") : Tr("AAC  ·  原速原曲"))));
        var mix = new CheckBox
        {
            Content = LocalMedia.Answer.Length > 0 ? Fmt($"混入正解音    {_mix.Answer:P0}") : Tr("未安装正解音"),
            IsEnabled = LocalMedia.Answer.Length > 0 && _mix.Answer > 0
        };
        var notes = new CheckBox { Content = Fmt($"混入音符音    {_mix.Notes:P0}"), IsEnabled = _mix.Notes > 0 };
        videoPane.Children.Add(Pair(mix, notes));
        videoPane.Children.Add(Label(Tr("混音沿用配置中的音量。两项都关闭时保留原曲音量。节拍器和延迟不写入视频。"), 12));
        settings.Children.Add(Pair(chart, video));
        settings.Children.Add(chartPane);
        settings.Children.Add(videoPane);
        var location = new TextBox { IsReadOnly = true, Text = "", PlaceholderText = Tr("请先选择输出位置"), TextWrapping = TextWrapping.Wrap };
        string? destination = null;
        var pathError = Label("", 12, "#FFB78F");
        pathError.IsVisible = false;
        async Task PickDestination()
        {
            pathError.IsVisible = false;
            try
            {
                var path = video.IsChecked == true ? await ChooseOutput(SafeName() + ".mp4") : format.SelectedIndex switch
                {
                    0 => await ChooseDestinationFolder(Tr("导出谱面到文件夹")),
                    1 => await ChooseOutput(SafeName() + ".zip"),
                    2 => await ChooseOutput(SafeName() + ".adx"),
                    _ => await ChooseOutput("maidata.txt")
                };
                if (path != null) destination = location.Text = path;
            }
            catch (Exception ex)
            {
                destination = location.Text = null;
                pathError.Text = ex.Message;
                pathError.IsVisible = true;
            }
        }
        var choose = new Button { Content = Tr("选择位置"), HorizontalAlignment = HorizontalAlignment.Stretch };
        choose.Click += async (_, _) => await PickDestination();
        settings.Children.Add(Pair(location, choose, "*,88"));
        settings.Children.Add(pathError);
        void SetMode(bool render)
        {
            video.IsChecked = videoPane.IsVisible = render;
            chart.IsChecked = chartPane.IsVisible = !render;
            pathError.IsVisible = false;
            destination = location.Text = null;
            description.Text = format.SelectedIndex switch
            {
                2 => Tr("含 maidata.txt、chart.json 和已载入素材。保留 MP3 和 OGG，其他音频转为 OGG。"),
                3 => Tr("仅输出所有难度的 Simai 文本。"),
                _ => Tr("包含 maidata.txt 和已载入素材，不含编辑器草稿。")
            };
        }
        chart.Click += (_, _) => SetMode(false);
        video.Click += (_, _) => SetMode(true);
        format.SelectionChanged += (_, _) => SetMode(false);
        SetMode(false);
        var left = new StackPanel { Spacing = 11, Margin = new Thickness(0, 0, 25, 0) };
        left.Children.Add(preview);
        left.Children.Add(Label(Doc.Metadata.Title ?? SafeName(), 19, "#E9EDF4"));
        left.Children.Add(Label(track + "     ·     " + Doc.Difficulties.Count + Tr(" 个难度")));
        var content = Pair(left, settings, "*,380");
        content.Margin = new Thickness(24, 8);
        do
        {
            if (await Sheet(Tr("导出"), content, [Tr("开始导出"), _preview ? Tr("返回预览") : Tr("返回制谱")], page: true) != 1) return;
            if (destination == null) await PickDestination();
        } while (destination == null);
        if (video.IsChecked == true)
        {
            var (width, height) = new[] { (1920, 1080), (1280, 720), (1080, 1080), (720, 720) }[size.SelectedIndex];
            var levels = mix.IsChecked == true || notes.IsChecked == true
                ? _mix with { Answer = mix.IsChecked == true ? _mix.Answer : 0, Notes = notes.IsChecked == true ? _mix.Notes : 0 }
                : null;
            await RenderMovie(destination, width, height, fps.SelectedIndex == 0 ? 60 : 30, levels);
        }
        else
        {
            Layout.IsEnabled = false;
            if (format.SelectedIndex == 0) await ExportFolder(destination);
            else await WriteChart(destination, format.SelectedIndex != 3);
        }
        Info(Tr("已导出   ·   ") + destination);
    }

    private async Task RenderMovie(string file, int width, int height, int fps, SoundMix? levels)
    {
        var needs = MediaFeature.H264;
        if (AudioPath != null || levels != null) needs |= MediaFeature.Aac;
        if (VideoPath != null) needs |= MediaFeature.Video;
        if (_pendingAudio != null) needs |= MediaFeature.Audio;
        await RequireMedia(needs);
        await RestorePendingMedia();
        var tool = _components.Tool;
        using var cts = new CancellationTokenSource();
        var panel = new StackPanel { Spacing = 14 };
        var bar = new ProgressBar { Maximum = 100, Height = 7 };
        var label = Label(Tr("正在准备编码器…"));
        panel.Children.Add(label);
        panel.Children.Add(bar);
        var progress = new Progress<int>(v => { bar.Value = v; label.Text = $"{width} × {height}     {fps} fps     {v}%"; });
        var modal = Sheet(Tr("视频导出"), panel, [Tr("取消导出")], accept: choice =>
        {
            if (choice == 1) { cts.Cancel(); return false; }
            return true;
        }, cancel: cts.Cancel);
        try { await Task.Run(() => VideoExporter.Export(file, _scene, _display, _art, _track, width, height, fps, progress, cts.Token, tool, levels)); }
        finally { _finishSheet?.Invoke(); await modal; }
    }
}
