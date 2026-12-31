// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private void OpenOnsetMenu()
    {
        if (_onsetPopup != null) { _onsetPopup.Hide(); return; }
        if (_full) ToggleFull();
        if (OutputView) SetPreview(false);
        if (!_showTimeline) { _showTimeline = true; ApplyPanels(); }
        if (_onsets is not { } session) { Run(Import); return; }
        var panel = new StackPanel { Spacing = 8, Width = 344 };
        var popup = _onsetPopup = new Flyout
        {
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(260, Bounds.Height - 100),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Placement = PlacementMode.TopEdgeAlignedLeft
        };
        var count = Label("", 12, Palette.Muted);
        var show = SettingCheck("onset-show", Tr("显示候选"), _showOnsets);
        var click = SettingCheck("onset-click", Tr("提示音"), _clickOnsets);
        var previous = Btn("‹  " + Tr("上一个"), () => StepOnset(-1));
        var next = Btn(Tr("下一个") + "  ›", () => StepOnset(1));
        var keep = Btn(Tr("标记最近点"), () =>
        {
            if (_suggestions.Length == 0) return;
            PauseAndUpdate(false);
            var nearest = _suggestions.MinBy(p => Math.Abs(p.Seconds - _seconds));
            Seek(nearest.Seconds);
            KeepOnset(nearest.Seconds);
        });
        var navigate = Pair(Pair(previous, keep, "*,132"), next, "*,92");
        var density = Options([Tr("稀疏"), Tr("标准"), Tr("密集")], Array.IndexOf(Densities, _density), i =>
        {
            _density = Densities[i];
            SelectOnsets();
        });
        density.Tag = "onset-density";
        var local = Options([Tr("跟随"), Tr("稀疏"), Tr("标准"), Tr("密集")],
            Array.IndexOf(Densities, _rangeDensity) + 1, i =>
            {
                _rangeDensity = i == 0 ? 0 : Densities[i - 1];
                SelectOnsets();
            });
        local.Tag = "onset-local";
        for (int i = 0; i < Densities.Length; ++i)
        {
            int rate = Densities[i];
            string rateHint = Fmt($"平均每秒最多 {rate} 个候选");
            ToolTip.SetTip(density.Children[i], rateHint);
            ToolTip.SetTip(local.Children[i + 1], rateHint);
        }
        var loop = Btn(Tr("循环试听 A/B"), () =>
        {
            if (!HasAudioLoop) return;
            popup.Hide();
            Pause();
            Seek(_loopA);
            Repeat.IsChecked = true;
            TogglePlay();
        });
        var wholeRow = RowOf(Tr("全曲"), density);
        var localRow = RowOf("A/B", local);
        var monitor = new StackPanel { Spacing = 6 };
        var source = new Border();
        var extract = Btn(Tr("提取打击声"), () =>
        {
            if (_stemJob != null) _stemJob.Cancel();
            else _ = AddListeningStem(null);
        });
        extract.Tag = "onset-extract";
        Describe(extract, Tr("本地提取短促打击声，也会保留部分非鼓乐器。"));
        var import = Btn("＋ " + Tr("导入分轨"), () =>
        {
            popup.Hide();
            Run(ImportListeningStem);
        });
        import.Tag = "onset-import";
        Describe(import, Tr("选择与原曲起点一致的音频，仅用于本次制谱试听。"));
        var actions = Pair(extract, import);
        var listen = Options([Tr("原曲"), Tr("独听"), Tr("去除此轨")], session.Listen, i =>
        {
            session.Listen = i;
            if (session.Source == 0) RefreshOnsets();
            else UpdateListening();
        });
        listen.Tag = "onset-listen";
        Describe(listen.Children[2], Tr("从原曲减去选中的分轨，未对齐的音频可能产生残留。"));
        var sources = Options([Tr("跟随试听"), Tr("原曲"), Tr("分轨"), Tr("融合")], session.Source, i =>
        {
            session.Source = i;
            RefreshOnsets();
        });
        sources.Tag = "onset-source";
        Describe(sources.Children[3], Tr("原曲与所选分轨的起音强度各占一半。"));
        source.Child = RowOf(Tr("提示来源"), sources);
        show.Click += (_, _) =>
        {
            _showOnsets = show.IsChecked == true;
            if (_showOnsets) _waveform = true;
            RefreshOnsets();
        };
        click.Click += (_, _) =>
        {
            _clickOnsets = click.IsChecked == true;
            UpdateListening();
        };
        var status = Label("", 11, Palette.Warning);
        var header = Pair(SettingTitle(Tr("智能踩音")), count, "*,Auto");
        var hint = Label(Tr("单击短线定位，右键保留为紫色标记。"), 12, Palette.Muted);
        panel.Children.AddRange([header, Pair(show, click), wholeRow, localRow, source, navigate, hint, loop, Rule(),
            SettingTitle(Tr("分轨试听")), monitor, listen, actions, status]);

        OnsetSession.Stem? shown = null;
        void Refresh()
        {
            if (_onsets != session) return;
            count.Text = !_showOnsets ? "" : _onsetJob != null ? Tr("分析中…") : Fmt($"{_suggestions.Length} 个候选");
            click.IsEnabled = density.IsEnabled = local.IsEnabled = _showOnsets;
            navigate.IsEnabled = _suggestions.Length > 0;
            localRow.IsVisible = loop.IsVisible = HasAudioLoop;
            bool hasStem = session.Selected != null;
            listen.IsVisible = monitor.IsVisible = hasStem;
            SelectOption(listen, session.Listen);
            SelectOption(sources, session.Source);
            source.IsVisible = hasStem && _showOnsets;
            if (shown != session.Selected || monitor.Children.Count != session.Stems.Count)
            {
                shown = session.Selected;
                monitor.Children.Clear();
                foreach (var stem in session.Stems)
                {
                    var button = Btn("", () =>
                    {
                        session.Selected = stem;
                        session.Listen = 1;
                        RefreshOnsets();
                    });
                    var name = Label(StemName(stem), 13, shown == stem ? Palette.Accent : Palette.Text);
                    name.TextWrapping = TextWrapping.NoWrap;
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    button.Content = Pair(name, Label(Clock(stem.Audio.Duration), 11, Palette.Muted), "*,Auto");
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    Describe(button, Tr("独听") + "  ·  " + (stem.Extracted ? StemName(stem) : stem.Audio.Path));
                    var remove = Btn("×", () =>
                    {
                        session.Remove(stem);
                        RefreshOnsets();
                    });
                    remove.Classes.Add("flat");
                    Describe(remove, Tr("移除此分轨，不删除文件"));
                    monitor.Children.Add(Pair(button, remove, "*,28"));
                }
            }
            bool processing = _stemJob != null;
            import.IsEnabled = !processing;
            extract.IsEnabled = processing || !session.Stems.Any(s => s.Extracted);
            extract.Content = processing ? Tr("取消") + $"  {_stemPercent}%" : Tr("提取打击声");
            status.Text = _onsetFailure ?? (shown != null && Math.Abs(shown.Audio.Duration - session.Music.Duration) > .1
                ? Tr("分轨与原曲时长不同，请确认起点对齐。") : "");
            status.IsVisible = !string.IsNullOrEmpty(status.Text);
        }
        _onsetRefresh = Refresh;
        Refresh();
        popup.Closed += (_, _) =>
        {
            if (_onsetPopup != popup) return;
            _onsetPopup = null;
            _onsetRefresh = null;
        };
        popup.ShowAt(OnsetMenu);
    }
}
