// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Control AlphaComponentPanel()
    {
        var title = SettingTitle("MajdataViewAlpha");
        if (!OperatingSystem.IsWindows()) return Section(title, Label(Tr("原版 MajdataViewAlpha 仅支持 Windows。")));
        var status = Label("");
        var location = Label("", 12);
        var choose = new Button { Content = Tr("选择发行包目录…") };
        var releases = Btn(Tr("查看发布版本"), () => Process.Start(new ProcessStartInfo(
            "https://github.com/Jian04/MajdataViewAlpha/releases") { UseShellExecute = true }));
        var rollback = new Button { Content = Tr("切回上一版本") };
        var clear = new Button { Content = Tr("取消绑定") };
        rollback.Click += (_, _) => Apply(AlphaComponent.Previous);
        clear.Click += (_, _) => Apply(null);
        var buttons = new WrapPanel();
        foreach (var button in new[] { choose, releases, rollback, clear })
        {
            button.Margin = new Thickness(0, 0, 7, 4);
            button.Padding = new Thickness(11, 6);
            buttons.Children.Add(button);
        }
        void Refresh()
        {
            var current = AlphaComponent.Current;
            status.Text = current?.Version ?? Tr("未配置");
            clear.IsVisible = current != null;
            rollback.IsVisible = AlphaComponent.Previous != null;
            ToolTip.SetTip(rollback, AlphaComponent.Previous?.Root);
            location.Text = current?.Root ?? Tr("用于 Alpha 原版校验、播放和录制。");
            try { current?.Verify(); }
            catch (Exception e) { location.Text = e.Message; }
        }
        void Apply(AlphaComponent? component)
        {
            try { AlphaComponent.Select(component); Refresh(); _refreshExport?.Invoke(); }
            catch (Exception e) { location.Text = e.Message; }
        }
        choose.Click += async (_, _) =>
        {
            try
            {
                var path = await ChooseFolder(Tr("选择可信的 MajdataAlpha 发行包目录"), AlphaComponent.Current?.Root);
                if (path != null && choose.IsEffectivelyVisible) Apply(AlphaComponent.Inspect(path));
            }
            catch (Exception e) { location.Text = e.Message; }
        };
        Refresh();
        return Section(Pair(title, status, "*,Auto"), location, buttons);
    }

    private CancellationTokenSource? _alphaStop;
    private Task _alphaWork = Task.CompletedTask;
    private void StopAlpha()
    {
        var stop = _alphaStop;
        _alphaStop = null;
        stop?.Cancel();
        if (stop != null && OutputView) ShowOutputHint();
    }

    private ExportSnapshot CaptureAlphaPreview(AlphaComponent component)
    {
        var batch = BatchVideo ? _batchPreview : null;
        var audio = batch == null ? AudioPath : batch.Audio?.Path;
        var image = batch == null ? _background : batch.Image;
        var track = batch?.Video ?? _editor.Video;
        var video = track.Visible ? track.Clips[0].Source : batch == null && !track.Hidden ? _pendingVideo : null;
        var extras = batch == null ? AlphaFiles() : CaptureAlphaFiles(batch.Document, batch.Root, audio, image, video);
        var composition = track.Visible ? ExportVideo.Capture(track) : null;
        var audioFile = ExportFile.Capture(audio);
        // A newer component may accept syntax that the local editing index cannot
        // model yet. Pass the actual draft to the native validator, never the last good body.
        string? raw = batch == null && Drafts.TryGetValue(_id, out var body)
            ? ChartEdit.ReplaceBody(Doc, SourceChart, body) : null;
        var imageFile = ExportFile.Capture(image);
        var pv = composition == null ? ExportFile.Capture(video) : null;
        return new(batch?.Document ?? Doc, batch?.Scene.Chart.Id ?? _id, _display,
            composition is { Track.CanCopy: false } ? (batch?.Art ?? _art).Snapshot() : null,
            null, audioFile, imageFile, pv, _components.Active, batch == null ? _archive?.Retain() : null,
            composition, batch == null ? Duration : OutputDuration, extras, component, raw);
    }

    private void StartAlpha(bool validate, double from, double end)
    {
        if (_alphaStop != null) { Pause(); return; }
        if (AlphaComponent.Current == null) { Run(() => ShowPreferences(3)); return; }
        var snapshot = CaptureAlphaPreview(AlphaComponent.Require());
        var stop = _alphaStop = new CancellationTokenSource();
        _alphaWork = RunAlpha(_alphaWork, snapshot, validate, from, end, stop);
    }

    private async Task RunAlpha(Task previous, ExportSnapshot snapshot, bool validate, double from, double end,
        CancellationTokenSource stop)
    {
        using (snapshot)
        using (stop)
        try
        {
            Info(Tr("正在用原版组件解析谱面…"));
            if (OutputView) UpdateOutput();
            var token = stop.Token;
            await previous;
            await using var session = await Task.Run(() => AlphaSession.Open(snapshot, token), token);
            var player = session.Player;
            if (validate)
            {
                await player.Prepare(from, token);
                var parsed = await Task.Run(() => player.ReadTiming(token), token);
                token.ThrowIfCancellationRequested();
                Info(Fmt($"原版已解析 · {parsed.Count} 个音符"));
                return;
            }
            await player.Play(from, token);
            token.ThrowIfCancellationRequested();
            Info(Tr("正在独立窗口播放 · 空格停止"));
            while (true)
            {
                await Task.Delay(180, token);
                var state = await player.Status(token);
                token.ThrowIfCancellationRequested();
                _outputPosition = Math.Clamp(state.Position, 0, end);
                UpdateOutput();
                if (state.Ended || !state.Playing || _outputPosition >= end) break;
            }
            await player.Stop(token);
            if (!token.IsCancellationRequested) ShowOutputHint();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { if (!stop.IsCancellationRequested) Error(ex.Message); }
        finally
        {
            if (_alphaStop == stop)
            {
                _alphaStop = null;
                if (OutputView) UpdateOutput();
            }
        }
    }
}
