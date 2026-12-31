// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private readonly MediaComponents _components;

    private enum ComponentCategory { Beats, Media, Transition, AudioAi }

    private Control ComponentSettings(ComponentCategory initial, BeatEngine engine,
        out Func<BeatEngine> current, out Action reset, out Action unsubscribe)
    {
        var index = new StackPanel { Spacing = 7 };
        var content = new Border();
        var entries = new Dictionary<ComponentCategory, (Button Button, Control Page)>();
        void Select(ComponentCategory key)
        {
            if (content.Child == entries[key].Page) return;
            foreach (var (category, entry) in entries)
                entry.Button.Background = category == key ? Palette.Raised : Brushes.Transparent;
            content.Child = entries[key].Page;
        }
        void AddPage(ComponentCategory key, string id, string name, TextBlock summary, string icon,
            IBrush foreground, IBrush background, Control page)
        {
            var button = Btn("", () => Select(key));
            button.Classes.Add("flat");
            button.Tag = "component-" + id;
            button.Padding = new Thickness(7, 12);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var symbol = new Border
            {
                Child = LineIcon(icon, foreground), Background = background,
                Height = 32, CornerRadius = new(8), VerticalAlignment = VerticalAlignment.Center
            };
            var title = Label(name, 13, Palette.Text);
            title.FontWeight = FontWeight.SemiBold;
            title.TextWrapping = TextWrapping.NoWrap;
            var labels = Section(new Viewbox
            {
                Child = title, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left
            }, summary);
            labels.Spacing = 3;
            button.Content = Pair(symbol, labels, "32,*");
            AutomationProperties.SetName(button, name);
            entries.Add(key, (button, page));
            index.Children.Add(button);
        }
        var model = Label("", 12, Palette.Muted);
        var beats = BeatModelPanel(engine, model, out current, out reset, out var endBeats);
        AddPage(ComponentCategory.Beats, "beats", Tr("节拍检测"), model, RhythmIcon, Palette.Accent, Palette.Tint, beats);
        var audio = Label("", 12, Palette.Muted);
        AddPage(ComponentCategory.AudioAi, "audio-ai", Tr("智能踩音"), audio, MusicIcon, Palette.Aqua, Palette.Raised,
            AudioModelPanel(audio, out var endAudio));
        unsubscribe = () => { endBeats(); endAudio(); };
        AddPage(ComponentCategory.Media, "media", Tr("音视频"), Label("FFmpeg", 12, Palette.Muted),
            FilmIcon, Palette.Info, Palette.InfoTint, ComponentPanel(manage: true));
        var transition = Label("", 12, Palette.Muted);
        AddPage(ComponentCategory.Transition, "transition", Tr("外置转场"), transition,
            "M5 4H12L7 20H1Z M16 4H23L17 20H11Z", Palette.Violet, Palette.Raised, TransitionPanel(transition));
        Select(initial);
        var sidebar = new Border { Background = Palette.Input, Child = index, CornerRadius = new(10), Padding = new Thickness(8) };
        var layout = Pair(sidebar, content, "184,*");
        layout.MinHeight = 388;
        layout.ColumnSpacing = 18;
        return layout;
    }

    private void WireComponentStatus()
    {
        ComponentStatus.Click += (_, _) => Run(() => OpenPreferences(3, ShowingAudioStatus ? ComponentCategory.AudioAi :
            ShowingBeatStatus ? ComponentCategory.Beats : ComponentCategory.Media));
        _components.Changed += RefreshComponentStatus;
    }

    private bool ShowingBeatStatus => _installingBeat != null || _beatError != null && _components.Progress == null;
    private bool ShowingAudioStatus => _audioInstall != null || _audioInstallError != null && !ShowingBeatStatus && _components.Progress == null;

    private void RefreshComponentStatus()
    {
        if (ShowingAudioStatus)
        {
            ComponentStatus.IsVisible = true;
            ComponentStatus.Content = _audioInstallError == null ? "AI  ·  " + _audioInstallStatus : "AI  ·  " + Tr("查看问题");
            ComponentStatus.Foreground = _audioInstallError == null ? Palette.Accent : Palette.Danger;
            ToolTip.SetTip(ComponentStatus, _audioInstallError ?? Tr("智能踩音"));
            return;
        }
        if (ShowingBeatStatus)
        {
            ComponentStatus.IsVisible = true;
            ComponentStatus.Content = "Beat This!  ·  " + (_beatError != null ? Tr("查看问题") : _beatPercent + "%");
            ComponentStatus.Foreground = _beatError != null ? Palette.Danger : Palette.Accent;
            ToolTip.SetTip(ComponentStatus, _beatError ?? Tr("组件"));
            return;
        }
        var progress = _components.Progress;
        ComponentStatus.IsVisible = progress != null || _components.Failed;
        if (!ComponentStatus.IsVisible) return;
        ComponentStatus.Content = progress switch
        {
            { Stage: InstallStage.Download } p => $"FFmpeg  ↓  {p.Bytes * 100d / ComponentPackage.Current.Bytes:0}%",
            { Stage: InstallStage.Reconnecting } => "FFmpeg  ·  " + Tr("正在重连"),
            null => "FFmpeg  ·  " + Tr("查看问题"),
            _ => "FFmpeg  ·  " + Tr("验证组件")
        };
        ComponentStatus.Foreground = _components.Failed ? Palette.Danger : Palette.Accent;
        ToolTip.SetTip(ComponentStatus, _components.Message ?? Tr("组件"));
    }

    private void Persist(StudioSettings next)
    {
        next.Save();
        _settings = next;
    }

    // A missing component must not turn a save-as or a ZIP export into a chart-only copy.
    private string? _pendingAudio, _pendingVideo;
    private string? AudioPath => _track?.Path ?? _pendingAudio;

    private static string Capabilities(MediaFeature features)
    {
        var names = new List<string>();
        if (features.HasFlag(MediaFeature.Audio)) names.Add(Tr("音频解码"));
        if (features.HasFlag(MediaFeature.Video)) names.Add(Tr("视频解码"));
        if (features.HasFlag(MediaFeature.H264)) names.Add("libx264");
        if (features.HasFlag(MediaFeature.Aac)) names.Add("AAC");
        if (features.HasFlag(MediaFeature.Gif)) names.Add("GIF");
        if (features.HasFlag(MediaFeature.Vorbis)) names.Add("libvorbis");
        return string.Join(" · ", names);
    }

    private static string ComponentSource(ToolSource source) => source switch
    {
        ToolSource.Selected => Tr("手动选择"),
        ToolSource.Managed => "MaiForge",
        ToolSource.Environment => "MAIFORGE_FFMPEG",
        _ => "PATH"
    };

    private Control ComponentPanel(bool manage = false, MediaFeature? request = null)
    {
        var title = SettingTitle(Tr("FFmpeg 音视频组件"));
        var state = Label("", 13);
        var info = Label("", 13, Palette.Text);
        var detail = Label("", 12);
        var location = Label("", 12, Palette.Muted);
        location.TextWrapping = TextWrapping.Wrap;
        var progress = new ProgressBar { Height = 5, Maximum = ComponentPackage.Current.Bytes };
        var notice = Label("", 13);
        var download = Btn("", () => _ = _components.Install());
        var choose = new Button { Content = Tr("选择本地文件…") };
        var cancel = Btn(Tr("取消下载"), () => _ = _components.Cancel());
        var scan = Btn(Tr("重新检测"), () => _ = _components.Scan());
        var update = Btn(Tr("检查更新"), () => _ = _components.Scan(updates: true));
        ToolTip.SetTip(update, Tr("与此版本 MaiForge 内置的已校验版本清单比较。"));
        var reset = Btn(Tr("自动查找"), () => _ = _components.Scan(automatic: true));
        var reveal = Btn(Tr("打开目录"), () =>
        {
            string directory = Path.GetDirectoryName(_components.Tool.Executable)!;
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        });
        var buttons = new WrapPanel();
        var maintenance = new WrapPanel();
        foreach (var button in new[] { download, choose, cancel, scan, update, reset, reveal })
        {
            button.Margin = new Thickness(0, 0, 7, 6);
            button.Padding = new Thickness(11, 6);
            (!manage || button == download || button == choose || button == cancel ? buttons : maintenance).Children.Add(button);
        }
        string? pickerError = null;
        choose.Click += async (_, _) =>
        {
            pickerError = null;
            try
            {
                var path = OperatingSystem.IsWindows()
                    ? await ChooseFile(Tr("选择可信的 ffmpeg.exe"), [".exe"])
                    : await PickPath(new Avalonia.Platform.Storage.FilePickerOpenOptions
                    {
                        Title = Tr("选择可信的 ffmpeg"), AllowMultiple = false
                    });
                if (path != null && choose.IsEffectivelyVisible) await _components.Select(path);
            }
            catch (Exception e) { pickerError = e.Message; Refresh(); }
        };
        var statusBox = Section(Pair(title, state, "*,Auto"), info, detail, location);
        statusBox.Spacing = 8;
        var panel = Section(new Border
        {
            Background = Palette.Input, Padding = new Thickness(16, 14), CornerRadius = new CornerRadius(7),
            Child = statusBox
        }, progress, notice, Section(buttons, maintenance));
        panel.Spacing = 11;
        ToolTip.SetTip(reset, Tr("自动查找顺序为环境变量、MaiForge 目录、系统 PATH。"));

        void Refresh()
        {
            var tool = _components.Active;
            var activity = _components.Progress;
            var needs = (request ?? MediaFeature.All) & ~(tool?.Features ?? MediaFeature.None);
            bool ready = tool != null && needs == MediaFeature.None;
            bool busy = _components.Busy;
            var package = ComponentPackage.Current;
            state.Text = busy ? activity?.Stage switch
            {
                InstallStage.Download => Tr("正在下载"),
                InstallStage.Reconnecting => Tr("正在重连"),
                InstallStage.Verify => Tr("校验并解压"),
                InstallStage.Validate => Tr("验证组件"),
                _ => Tr("正在检测")
            } : ready ? Tr("已就绪") : tool == null ? Tr("未安装") : Tr("部分可用");
            state.Foreground = busy ? Palette.Muted : ready ? Palette.Accent : Palette.Warning;
            info.Text = tool == null ? Tr("导入音乐、预览背景视频和导出 MP4 时需要 FFmpeg。")
                : $"{tool.Version}   ·   {ComponentSource(tool.Source)}   ·   {tool.Size / 1048576d:0.0} MiB";
            detail.Text = tool == null ? request == null ? Tr("仅编辑谱面和使用内置练习时可跳过。")
                    : Tr("安装或选择可用的 FFmpeg 后会自动继续。")
                : ready ? Capabilities(tool.Features) : Tr("缺少能力  ") + Capabilities(needs);
            detail.Foreground = tool != null && !ready ? Palette.Warning : Palette.Muted;
            location.IsVisible = tool != null && manage;
            location.Text = tool?.Executable;
            progress.IsVisible = activity != null;
            progress.Value = activity?.Bytes ?? 0;
            if (busy) pickerError = null;
            string? message = pickerError ?? _components.Message;
            if (activity is { Stage: InstallStage.Download } transfer)
                message = $"{transfer.Bytes * 100d / package.Bytes:0}%    {transfer.Bytes / 1048576d:0.0} / {package.Bytes / 1048576d:0.0} MiB     {transfer.Rate / 1048576d:0.00} MiB/s";
            else if (busy) message = null;
            notice.Text = message;
            notice.IsVisible = !string.IsNullOrEmpty(message);
            notice.Foreground = _components.Failed || pickerError != null ? Palette.Danger : Palette.Secondary;
            download.IsVisible = !busy && (manage || !ready) && ComponentPackage.Supported;
            download.Content = (_components.Failed && !ready ? Tr("重试下载") : tool?.Source == ToolSource.Managed
                ? Tr("重新安装") : Tr("下载安装")) + $"  ·  {package.Bytes / 1048576d:0.0} MiB";
            download.Classes.Set("primary", !ready);
            choose.IsVisible = !busy && (manage || !ready);
            cancel.IsVisible = activity != null;
            scan.IsVisible = !busy && (manage || !ready);
            reset.IsVisible = !busy && _components.Selected != null && (manage || !ready);
            update.IsVisible = !busy && manage && tool != null && ComponentPackage.Supported;
            reveal.IsVisible = !busy && manage && tool != null;
            buttons.IsVisible = buttons.Children.Any(b => b.IsVisible);
            maintenance.IsVisible = maintenance.Children.Any(b => b.IsVisible);
            if (download.IsVisible)
                location.Text = (location.IsVisible ? tool?.Executable + "\n" : "") + $"PyPI   ·   imageio-ffmpeg   /   FFmpeg {package.Version}   ·   SHA-256";
            location.IsVisible |= download.IsVisible;
        }

        panel.AttachedToVisualTree += (_, _) =>
        {
            _components.Changed += Refresh;
            if (!_components.Busy && (!_components.Checked || _components.Active is { } active && !active.Unchanged()))
                _ = _components.Scan();
            Refresh();
        };
        panel.DetachedFromVisualTree += (_, _) => _components.Changed -= Refresh;
        Refresh();
        return panel;
    }

    // Only the explicit chart-only action returns false. Closing the prompt cancels the initiating command.
    private async Task<bool> RequireMedia(MediaFeature required, bool chartOnly = false)
    {
        if (required == MediaFeature.None) return true;
        var editor = _editor;
        Layout.IsEnabled = false;
        if (!_components.Busy && !_components.Ready(required)) await _components.Scan();
        if (editor != _editor) throw new OperationCanceledException();
        if (_components.Ready(required)) return true;
        var content = Section(Label(Tr("本次操作需要  ") + Capabilities(required)), ComponentPanel(request: required));
        content.Spacing = 14;
        Action<int>? finish = null;
        var prompt = Sheet(Tr("需要音视频组件"), content,
            chartOnly ? [Tr("仅打开谱面"), Tr("取消")] : [Tr("取消")], 586, onOpen: action => finish = action, primaryFirst: false);
        void ContinueWhenReady()
        {
            if (!_components.Busy && _components.Ready(required) && !prompt.IsCompleted)
                finish?.Invoke(3);
        }
        _components.Changed += ContinueWhenReady;
        try
        {
            int result = await prompt;
            if (editor != _editor) throw new OperationCanceledException();
            if (result == 3) return true;
            if (chartOnly && result == 1) return false;
            throw new OperationCanceledException();
        }
        finally
        {
            _components.Changed -= ContinueWhenReady;
            Layout.IsEnabled = false;
        }
    }

    private async Task ReloadMedia()
    {
        Pause();
        var needs = (AudioPath == null ? MediaFeature.None : MediaFeature.Audio)
            | (VideoPath == null ? MediaFeature.None : MediaFeature.Video);
        if (needs == MediaFeature.None) { Info(Tr("工程中没有音视频素材。")); return; }
        await RequireMedia(needs);
        if (AudioPath is { } track) _pendingAudio = track;
        if (VideoPath is { } clip) _pendingVideo = clip;
        await RestorePendingMedia();
        Info(Tr("音视频已重新载入。"));
    }

    private async Task RestorePendingMedia()
    {
        if (_pendingAudio != null)
        {
            _track = await AudioTrack.Load(_pendingAudio, _components.Tool);
            _pendingAudio = null;
            ForgetRhythm();
            if (RhythmView) BuildMediaPanel();
        }
        if (_pendingVideo != null) await SetVideo(_pendingVideo);
        RefreshHeader();
        Redraw();
    }
}
