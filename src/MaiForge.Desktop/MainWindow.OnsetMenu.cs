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
        var analyze = Btn(Tr("分析起音"), () =>
        {
            session.ShowDrums = false;
            session.RegularVisible = _waveform = true;
            RefreshOnsets();
        });
        analyze.Tag = "onset-analyze";
        var show = InstantSwitch("onset-show", Tr("显示候选"), session.Showing);
        var click = InstantSwitch("onset-click", Tr("提示音"), _clickOnsets);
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
        var navigate = Pair(Pair(previous, keep, "*,122"), next, "*,86");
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
        var wholeRow = RowOf(Tr("疏密"), density);
        var localRow = RowOf("A/B", local);
        var monitor = new Border();
        var manage = new StackPanel { Spacing = 4 };
        var source = new Border();
        var extract = Btn(Tr("提取打击声"), () =>
        {
            _ = AddListeningStem(null);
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
        void Listen(int mode, OnsetSession.Stem? stem = null)
        {
            var reference = session.Reference;
            if (stem != null) session.Selected = stem;
            session.Listen = mode;
            if (session.Reference != reference && !session.ShowDrums) RefreshOnsets();
            else UpdateListening();
        }
        var subtract = InstantSwitch("onset-subtract", Tr("去除此轨"), session.Listen == 2);
        Describe(subtract, Tr("从原曲减去选中的分轨，未对齐的音频可能产生残留。"));
        subtract.Click += (_, _) => Listen(subtract.IsChecked == true ? 2 : 1);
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
            if (session.ShowDrums) session.DrumsVisible = show.IsChecked == true;
            else if (session.RegularVisible != null) session.RegularVisible = show.IsChecked == true;
            if (session.Showing) _waveform = true;
            RefreshOnsets();
        };
        click.Click += (_, _) =>
        {
            _clickOnsets = click.IsChecked == true;
            UpdateListening();
        };
        var status = Label("", 11, Palette.Warning);
        var header = Pair(SettingTitle(Tr("智能踩音")), count, "*,Auto");
        Describe(count, Tr("单击短线定位，右键保留为紫色标记。"));
        var separate = Btn(Tr("AI 分音"), () => ActivateAudioModel(AudioModel.Demucs));
        separate.Tag = "onset-separate";
        var drums = new ToggleButton { Tag = "onset-drums", HorizontalAlignment = HorizontalAlignment.Stretch };
        var ai = Pair(separate, drums);
        var cancel = Btn(Tr("取消"), () => _stemJob?.Cancel());
        var progress = Label("", 12, Palette.Accent);
        var running = Pair(progress, cancel, "*,70");
        var advanced = Section(localRow, loop, source, subtract, manage, actions);
        advanced.IsVisible = false;
        var more = Btn("", () =>
        {
            advanced.IsVisible = !advanced.IsVisible;
            _onsetRefresh?.Invoke();
        });
        more.Tag = "onset-more";
        more.Classes.Add("flat");
        var footer = Pair(new Grid { Children = { analyze, navigate } }, more, "*,36");
        var visibility = Pair(show, click);
        var body = Section(header, visibility, wholeRow, Rule(), ai, running, monitor,
            status, footer, advanced);
        panel.Children.Add(body);

        Control ActionLabel(string label, bool ready)
        {
            if (ready) return Label(label);
            var icon = LineIcon("M12 2V15 M7 10L12 15 17 10 M4 15V20H20V15", size: 13);
            return Pair(icon, Label(label), "Auto,Auto");
        }
        var parts = new List<OnsetSession.Stem>();
        Grid? tracks = null;
        void UpdateStems()
        {
            bool available = session.Stems.Count > 0;
            monitor.IsVisible = available;
            subtract.IsVisible = session.Selected != null && session.Listen > 0;
            subtract.IsChecked = session.Listen == 2;
            if (!parts.SequenceEqual(session.Stems))
            {
                parts = [..session.Stems];
                manage.Children.Clear();
                tracks = null;
                monitor.Child = null;
                if (available)
                {
                    string[] names = [Tr("原曲"), ..parts.Select(StemName)];
                    tracks = Options(names, 0, i => Listen(i > 0 ? 1 : 0, i > 0 ? parts[i - 1] : null),
                        names.Length <= 5 ? names.Length : 3);
                    tracks.Tag = "onset-listen";
                    monitor.Child = tracks;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        var stem = parts[i];
                        var label = Label(names[i + 1], 12);
                        label.TextWrapping = TextWrapping.NoWrap;
                        label.TextTrimming = TextTrimming.CharacterEllipsis;
                        var button = (ToggleButton)tracks.Children[i + 1];
                        button.Content = label;
                        Describe(button, Tr("独听") + "  ·  " + names[i + 1]);
                        if (stem.Separated) continue;
                        var name = Label(names[i + 1], 12);
                        name.TextWrapping = TextWrapping.NoWrap;
                        name.TextTrimming = TextTrimming.CharacterEllipsis;
                        var remove = Btn("×", () => { session.Remove(stem); RefreshOnsets(); });
                        remove.Classes.Add("flat");
                        Describe(remove, Tr("移除此分轨，不删除文件"));
                        manage.Children.Add(Pair(Pair(name, Label(Clock(stem.Audio.Duration), 11, Palette.Muted),
                            "*,Auto"), remove, "*,30"));
                    }
                    if (parts.Any(s => s.Separated))
                    {
                        var clear = Btn(Tr("移除 AI 分轨"), () =>
                        {
                            foreach (var part in parts.Where(s => s.Separated)) session.Remove(part);
                            RefreshOnsets();
                        });
                        clear.Classes.Add("flat");
                        manage.Children.Add(clear);
                    }
                }
            }
            if (tracks != null)
                SelectOption(tracks, session.Listen == 0 || session.Selected == null ? 0 : parts.IndexOf(session.Selected) + 1);
        }

        void RefreshProgress() =>
            progress.Text = (_activeModel?.ToString() ?? Tr("分轨试听")) + "  ·  " +
                (_stemDevice == null || _stemPercent < 0 ? "" : _stemDevice + "  ·  ") +
                (_stemPercent < 0 ? Tr("切换到 CPU") : _stemPercent == 0 ? Tr("分析中…") : $"{_stemPercent}%");

        (bool Separate, bool Drums, bool Hits)? buttons = null;
        void Refresh()
        {
            if (_onsets != session) return;
            count.Text = !session.Showing ? "" : _onsetJob != null ? Tr("分析中…") :
                session.ShowDrums ? Fmt($"{_suggestions.Length} 个鼓击") : Fmt($"{_suggestions.Length} 个候选");
            analyze.IsVisible = session.RegularVisible == null && !session.ShowDrums;
            visibility.IsVisible = navigate.IsVisible = !analyze.IsVisible;
            show.IsChecked = session.Showing;
            click.IsEnabled = session.Showing;
            navigate.IsEnabled = _suggestions.Length > 0;
            wholeRow.IsVisible = session.Showing && !session.ShowDrums;
            localRow.IsVisible = HasAudioLoop && wholeRow.IsVisible;
            loop.IsVisible = HasAudioLoop;
            source.IsVisible = session.Selected != null && wholeRow.IsVisible;
            SelectOption(sources, session.Source);
            UpdateStems();
            bool processing = _stemJob != null;
            bool separated = parts.Any(s => s.Separated);
            bool detected = session.DrumHits != null;
            actions.IsEnabled = !processing;
            extract.IsEnabled = !parts.Any(s => s.Extracted);
            ai.IsVisible = !processing;
            separate.IsVisible = !separated;
            Grid.SetColumn(drums, separated ? 0 : 1);
            Grid.SetColumnSpan(drums, separated ? 2 : 1);
            drums.IsChecked = session.ShowDrums && session.Showing;
            bool canSplit = separated || _audioAi.Ready(AudioModel.Demucs);
            bool canDetect = detected || _audioAi.Ready(AudioModel.Dettato);
            if (buttons != (canSplit, canDetect, detected))
            {
                buttons = (canSplit, canDetect, detected);
                separate.Content = ActionLabel(Tr("AI 分音"), canSplit);
                Describe(separate, canSplit ? Tr("分离鼓组、贝斯、人声和其他声部") : Tr("下载组件") + "  ·  Demucs");
                drums.Content = ActionLabel(detected ? Tr("仅看鼓击") : Tr("提取鼓击"), canDetect);
                Describe(drums, detected ? Tr("切换鼓击与常规起音提示") : canDetect
                    ? Tr("识别鼓击，在时间轴上标出落点") : Tr("下载组件") + "  ·  Dettato");
            }
            running.IsVisible = processing;
            if (processing) RefreshProgress();
            more.Content = advanced.IsVisible ? "⌃" : "•••";
            Describe(more, advanced.IsVisible ? Tr("收起") : Tr("更多选项"));
            status.Text = _stemError ?? _onsetFailure ?? (session.Selected is { } selected &&
                Math.Abs(selected.Audio.Duration - session.Music.Duration) > .1
                ? Tr("分轨与原曲时长不同，请确认起点对齐。") : "");
            status.IsVisible = !string.IsNullOrEmpty(status.Text);
        }
        drums.Click += (_, _) =>
        {
            ActivateAudioModel(AudioModel.Dettato);
            drums.IsChecked = session.ShowDrums && session.Showing;
        };
        _onsetRefresh = Refresh;
        _onsetProgress = RefreshProgress;
        Refresh();
        popup.Closed += (_, _) =>
        {
            if (_onsetPopup != popup) return;
            _onsetPopup = null;
            _onsetRefresh = null;
            _onsetProgress = null;
        };
        popup.ShowAt(OnsetMenu);
    }
}
