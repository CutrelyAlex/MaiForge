// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _beatTransfer;
    private BeatModel? _installingBeat;
    private int _beatPercent;
    private string? _beatError;
    private event Action? BeatStatusChanged;

    private async Task InstallBeats(BeatModel model)
    {
        if (_beatTransfer != null) return;
        using var stop = _beatTransfer = new();
        _installingBeat = model;
        _beatError = null;
        _beatPercent = 0;
        void Refresh() { BeatStatusChanged?.Invoke(); RefreshComponentStatus(); }
        Refresh();
        try
        {
            await model.Install(new Progress<InstallProgress>(p =>
            {
                if (_beatTransfer != stop) return;
                _beatPercent = (int)(100 * p.Bytes / model.Package.Bytes);
                Refresh();
            }), stop.Token);
            if (BeatModel.For(_settings.RhythmEngine) == model)
            {
                ForgetRhythm(keepTempoLock: true);
                if (RhythmView) BuildMediaPanel();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) { _beatError = model.Id + "  ·  " + e.Message; }
        finally
        {
            _installingBeat = null;
            _beatTransfer = null;
            Refresh();
        }
    }

    private Control BeatModelPanel(BeatEngine selection, out Func<BeatEngine> current, out Action reset, out Action unsubscribe)
    {
        var panel = Section(SettingTitle(Tr("节拍检测")));
        var rows = new List<Action>();
        var notice = Label("", 12, Palette.Warning);
        var progress = new ProgressBar { Height = 4, Maximum = 100 };
        void Refresh()
        {
            foreach (var row in rows) row();
            progress.IsVisible = _beatTransfer != null;
            progress.Value = _beatPercent;
            notice.IsVisible = _beatError != null || BeatModel.For(selection) is { Location: null };
            notice.Text = _beatError ?? Tr("缺少模型，已使用常规检测。");
        }

        foreach (var engine in new[] { BeatEngine.Small, BeatEngine.Final, BeatEngine.Signal })
        {
            var model = BeatModel.For(engine);
            string name = model == null ? Tr("常规检测") : "Beat This!  ·  " + model.Id;
            var select = Btn(name, () => { selection = engine; Refresh(); });
            select.HorizontalContentAlignment = HorizontalAlignment.Left;
            select.Tag = "beat-" + (model?.Id ?? "signal");
            var state = Label("", 12);
            var action = Btn("", () =>
            {
                if (model == null) return;
                if (_installingBeat == model) _beatTransfer?.Cancel();
                else _ = InstallBeats(model);
            });
            action.MinWidth = 92;
            var row = Pair(select, Pair(state, action, "*,Auto"), "1.05*,1.3*");
            panel.Children.Add(row);
            rows.Add(() =>
            {
                bool active = selection == engine;
                select.Content = (active ? "✓   " : "     ") + name;
                select.Background = active ? Palette.Tint : Palette.Input;
                select.Foreground = active ? Palette.Accent : Palette.Secondary;
                bool loading = model != null && _installingBeat == model;
                string? path = model?.Location;
                select.IsEnabled = model == null || path != null;
                state.Text = model == null ? Tr("无需下载") :
                    (loading ? _beatPercent + "%" : path == null ? Tr("未安装") :
                    path == model.Bundled ? Tr("内置") : Tr("已安装")) + $"   ·   {model.Package.Bytes / 1048576d:0.0} MiB";
                ToolTip.SetTip(state, path ?? model?.Package.Url);
                action.IsVisible = model != null;
                action.IsEnabled = loading || _beatTransfer == null;
                action.Content = loading ? Tr("取消下载") : path == null ? Tr("下载安装") : Tr("重新安装");
            });
        }
        panel.Children.Add(progress);
        panel.Children.Add(notice);
        current = () => selection;
        reset = () => { selection = BeatEngine.Small; Refresh(); };
        BeatStatusChanged += Refresh;
        unsubscribe = () => BeatStatusChanged -= Refresh;
        Refresh();
        return new Border { Child = panel, Padding = new Thickness(14, 12), Background = Palette.Input, CornerRadius = new(8) };
    }
}
