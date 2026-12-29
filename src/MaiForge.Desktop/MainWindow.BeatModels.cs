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

    private Control BeatModelPanel(BeatEngine selection, TextBlock summary, out Func<BeatEngine> current,
        out Action reset, out Action unsubscribe)
    {
        var title = SettingTitle(Tr("节拍检测"));
        title.FontSize = 18;
        var selected = Label("", 12, Palette.Accent);
        var engineLabel = Label("", 13, Palette.Muted);
        var panel = Section(title, Pair(engineLabel,
            new Border { Background = Palette.Tint, Child = selected, Padding = new Thickness(8, 3), CornerRadius = new(6) },
            "*,Auto"), Rule());
        panel.Spacing = 13;
        var rows = new List<Action>();
        var notice = Label("", 12, Palette.Warning);
        var progress = new ProgressBar { Height = 4, Maximum = 100 };
        void Refresh()
        {
            foreach (var row in rows) row();
            engineLabel.Text = (selection == BeatEngine.Signal ? "" : "Beat This!   /   ") + Tr("默认引擎");
            selected.Text = BeatModel.For(selection)?.Id ?? Tr("常规检测");
            summary.Text = _installingBeat != null ? $"{_installingBeat.Id}  ·  {_beatPercent}%" : selected.Text;
            progress.IsVisible = _beatTransfer != null;
            progress.Value = _beatPercent;
            notice.IsVisible = _beatError != null || BeatModel.For(selection) is { Location: null };
            notice.Text = _beatError ?? Tr("缺少模型，已使用常规检测。");
        }

        foreach (var engine in new[] { BeatEngine.Small, BeatEngine.Final, BeatEngine.Signal })
        {
            var model = BeatModel.For(engine);
            string name = model?.Id ?? Tr("常规检测");
            var select = Btn("", () => { selection = engine; Refresh(); });
            select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            select.Tag = "beat-" + (model?.Id ?? "signal");
            select.Classes.Add("engine");
            select.Padding = new Thickness(14, 11);
            select.MinHeight = 70;
            var dot = new Border { Background = Palette.Accent, CornerRadius = new(5), Width = 8, Height = 8 };
            var radio = new Border
            {
                Width = 16, Height = 16, CornerRadius = new(8), BorderThickness = new(1.5),
                VerticalAlignment = VerticalAlignment.Center, Child = dot
            };
            var heading = SettingTitle(name);
            var marker = Label("", 11, Palette.Accent);
            var badge = new Border { Background = Palette.Tint, Child = marker, Padding = new Thickness(7, 3), CornerRadius = new(5) };
            var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { heading, badge } };
            var state = Label("", 12, Palette.Muted);
            var copy = Pair(radio, Section(caption, state), "16,*");
            copy.ColumnSpacing = 12;
            select.Content = copy;
            var action = Btn("", () =>
            {
                if (model == null) return;
                if (_installingBeat == model) _beatTransfer?.Cancel();
                else _ = InstallBeats(model);
            });
            action.Tag = "install-" + model?.Id;
            action.Padding = new Thickness(10, 6);
            action.Margin = new Thickness(0, 0, 12, 0);
            action.IsVisible = model != null;
            var actionText = new TextBlock { FontSize = 13 };
            var install = LineIcon("M12 2V15 M7 10L12 15 17 10 M4 15V20H20V15", size: 14);
            var reinstall = LineIcon("M20 10A8 8 0 1 0 19 17 M20 3V10H13", size: 14);
            var symbols = new Grid { Children = { install, reinstall } };
            action.Content = Pair(symbols, actionText, "Auto,Auto");
            var tint = new Border { Background = Palette.Tint, Opacity = .34, CornerRadius = new(9), IsHitTestVisible = false };
            var card = new Border
            {
                Child = new Grid { Children = { tint, Pair(select, action, "*,Auto") } },
                BorderThickness = new(1), CornerRadius = new(10)
            };
            panel.Children.Add(card);
            rows.Add(() =>
            {
                bool active = selection == engine;
                bool loading = model != null && _installingBeat == model;
                string? path = model?.Location;
                select.IsEnabled = model == null || path != null;
                tint.IsVisible = dot.IsVisible = active;
                badge.IsVisible = active && select.IsEnabled;
                marker.Text = selection == _settings.RhythmEngine ? Tr("使用中") : Tr("待应用");
                radio.BorderBrush = active ? Palette.Accent : Palette.Muted;
                card.BorderBrush = active ? Palette.Outline : Palette.Line;
                state.Text = model == null ? Tr("分析音频起音") + "   ·   " + Tr("无需下载") :
                    (engine == BeatEngine.Small ? Tr("轻量模型") : Tr("完整模型")) + "   ·   " +
                    (loading ? _beatPercent + "%" : path == null ? Tr("未安装") :
                    path == model.Bundled ? Tr("内置") : Tr("已安装")) + $"   ·   {model.Package.Bytes / 1048576d:0.0} MiB";
                ToolTip.SetTip(select, path);
                Avalonia.Automation.AutomationProperties.SetName(select, name + (badge.IsVisible ? "  " + marker.Text : "") + "  " + state.Text);
                if (model == null) return;
                action.IsEnabled = loading || _beatTransfer == null;
                install.IsVisible = !loading && path == null;
                reinstall.IsVisible = !loading && path != null;
                symbols.IsVisible = !loading;
                action.Classes.Set("flat", path != null && !loading);
                actionText.Text = loading ? Tr("取消下载") : path == null ? Tr("下载") : Tr("重新安装");
                Avalonia.Automation.AutomationProperties.SetName(action, actionText.Text + "  " + name);
                ToolTip.SetTip(action, model.Package.Url);
            });
        }
        panel.Children.Add(progress);
        panel.Children.Add(notice);
        var hint = Pair(LineIcon("M12 2A10 10 0 1 0 12.01 2 M12 11V17 M12 7V8", size: 15),
            Label(Tr("下载后可离线使用，音频仅在本机处理。"), 12, Palette.Muted), "20,*");
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 18 };
        layout.Children.Add(panel);
        Grid.SetRow(hint, 1);
        layout.Children.Add(hint);
        current = () => selection;
        reset = () => { selection = BeatEngine.Small; Refresh(); };
        BeatStatusChanged += Refresh;
        unsubscribe = () => BeatStatusChanged -= Refresh;
        Refresh();
        return layout;
    }
}
