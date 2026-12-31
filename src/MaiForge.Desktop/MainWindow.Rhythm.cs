// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const int RhythmMode = 4;
    private bool RhythmView => ExportPane.IsVisible && _exportTab == -1 && _mediaMode == RhythmMode;
    private TrackedRhythm? _beatResult;
    private CancellationTokenSource? _analyzingRhythm;
    private decimal _beatBpm, _beatFirst;
    private bool _beatLock, _beatClick = true;
    private string? _beatHint;
    private Action? _refreshRhythm;
    private int _beatZoom;

    private void ClearRhythmPanel()
    {
        // Reparenting a docked pane must not interrupt detection or disconnect the player.
        if (_refreshRhythm == null) return;
        _refreshRhythm = null;
        _analyzingRhythm?.Cancel();
        _analyzingRhythm = null;
        RhythmHeader.Child = RhythmPrevious.Child = RhythmNext.Child = RhythmPlayback.Child = null;
        RhythmPrevious.IsVisible = RhythmNext.IsVisible = false;
        OutputHome.IsVisible = true;
        OutputPlay.Classes.Remove("primary");
    }

    private void ForgetRhythm(bool keepTempoLock = false)
    {
        _analyzingRhythm?.Cancel();
        _analyzingRhythm = null;
        _beatResult = null;
        _beatHint = null;
        if (keepTempoLock && _beatLock) return;
        _beatBpm = _beatFirst = 0;
        _beatLock = false;
    }

    private void OpenRhythm()
    {
        _mediaMode = RhythmMode;
        if (RhythmView) BuildMediaPanel();
        else OpenMediaTools();
    }

    private void BuildRhythmPanel(StackPanel panel, Grid layout)
    {
        var engine = _settings.RhythmEngine;
        panel.Spacing = 9;
        string name = BeatModel.For(engine) is { } model ? "Beat This!  ·  " + model.Id : Tr("常规检测");
        var options = Btn("", () => Run(() => ShowPreferences(3)));
        options.Tag = "rhythm-engine";
        options.Classes.Add("flat");
        options.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        options.Content = Pair(Pair(LineIcon(RhythmIcon, Palette.Accent), Label(name, 13, Palette.Accent), "20,*"),
            LineIcon("M3 7H8 M12 7H21 M3 17H13 M17 17H21 M8 4H12V10H8Z M13 14H17V20H13Z"), "*,20");
        Describe(options, Tr("节拍检测") + "  ·  " + Tr("组件"));
        if (_track is not { Duration: > 0 } audio)
        {
            panel.Children.Add(options);
            if (_pendingAudio != null)
                panel.Children.Add(Btn(Tr("载入音频"), () => Run(async () =>
                {
                    await RequireMedia(MediaFeature.Audio);
                    await RestorePendingMedia();
                }), true));
            else panel.Children.Add(Btn(Tr("导入音频"), () => Run(ImportHere), true));
            return;
        }

        async Task ImportHere()
        {
            var previous = _track;
            await Import();
            if (!RhythmView && _track != previous) OpenRhythm();
        }
        var source = new TextBlock { Text = Path.GetFileName(audio.Path), FontWeight = FontWeight.SemiBold };
        var file = Btn("", () => Run(ImportHere));
        file.Background = Palette.Input;
        file.BorderBrush = Palette.Line;
        file.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        file.Padding = new Thickness(10, 9);
        file.Content = Pair(Pair(new Border
        {
            Background = Palette.InfoTint, CornerRadius = new CornerRadius(8), Height = 34,
            Child = LineIcon(MusicIcon, Palette.Info)
        }, Section(source, Label($"48 kHz  ·  {Clock(audio.Duration)}", 11, Palette.Muted)), "34,*"),
            LineIcon("M9 5L16 12 9 19", Palette.Muted, 12), "*,16");
        Describe(file, Tr("导入音频") + "  ·  " + audio.Path);
        panel.Children.Add(file);
        panel.Children.Add(Rule());
        panel.Children.Add(options);
        var refreshPlayer = BuildRhythmPlayback(audio);
        var status = Label("", 12, Palette.Warning);
        var progress = new ProgressBar { Height = 4, Maximum = 100, IsVisible = false };
        var bpm = new TextBox { Text = Num(_beatBpm > 0 ? _beatBpm : Chart.Tempo.BpmAt(default)), Tag = "rhythm-bpm" };
        var first = new TextBox { Text = Num(_beatBpm > 0 ? _beatFirst : Doc.Metadata.FirstBeatSeconds ?? 0), Tag = "rhythm-first" };
        var locked = InstantSwitch("rhythm-lock", Tr("锁定 BPM"), _beatLock);
        locked.HorizontalAlignment = HorizontalAlignment.Right;
        Describe(locked, Tr("锁定 BPM，仅推算首拍"));
        bpm.FontSize = first.FontSize = 17;
        Describe(bpm, Tr("起始 BPM"));
        Describe(first, Tr("首拍 / 秒"));
        var analyze = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rhythm-analyze" };
        var controls = Section(Pair(SettingTitle(Tr("起始 BPM")), locked, "*,Auto"),
            Pair(bpm, Pair(Btn("÷ 2", () => Scale(.5m)), Btn("× 2", () => Scale(2))), "*,100"));
        panel.Children.Add(controls);
        panel.Children.Add(analyze);
        panel.Children.Add(progress);
        panel.Children.Add(status);
        panel.Children.Add(Rule());
        var locate = Btn(Tr("定位首拍"), () => SeekOutput((double)_beatFirst));
        locate.Classes.Add("flat");
        var nudges = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*"), ColumnSpacing = 4 };
        void Nudge(string text, Action adjust, string? tip = null)
        {
            var button = Btn(text, adjust);
            button.FontSize = 11;
            button.Padding = new Thickness(1, 4);
            if (tip != null) Describe(button, tip);
            Grid.SetColumn(button, nudges.Children.Count);
            nudges.Children.Add(button);
        }
        Nudge(Tr("−1小节"), () => ShiftBeat(-_meter.Numerator), Tr("前移一小节"));
        Nudge(Tr("−1拍"), () => ShiftBeat(-1));
        Nudge("−1 ms", () => Shift(-.001m));
        Nudge("+1 ms", () => Shift(.001m));
        Nudge(Tr("+1拍"), () => ShiftBeat(1));
        Nudge(Tr("+1小节"), () => ShiftBeat(_meter.Numerator), Tr("后移一小节"));
        var firstControls = Section(Pair(SettingTitle(Tr("首拍偏移")), locate, "*,Auto"),
            Pair(Pair(first, Label("s", 12, Palette.Muted), "*,14"),
                Btn(Tr("此处设首拍"), () => first.Text = Num(Math.Round((decimal)_outputPosition, 5))), "*,Auto"),
            nudges);
        panel.Children.Add(firstControls);
        panel.Children.Add(Rule());
        var oldTempo = Label("", 12, Palette.Text);
        var oldOffset = Label("", 12, Palette.Text);
        var newTempo = Label("", 12, Palette.Accent);
        var newOffset = Label("", 12, Palette.Accent);
        Grid Comparison(string text, TextBlock before, TextBlock after) =>
            Pair(Label(text, 12), Pair(before, Pair(Label("→", 12), after, "18,Auto"), "Auto,Auto"), "*,Auto");
        panel.Children.Add(new Border
        {
            Padding = new Thickness(12, 10), Background = Palette.Input, CornerRadius = new(8),
            Child = Section(Comparison(Tr("起始 BPM"), oldTempo, newTempo), Comparison(Tr("首拍偏移"), oldOffset, newOffset))
        });
        if (Chart.Tempo.Changes.Count > 1)
            panel.Children.Add(Label(Tr("按恒定速度试听。应用时保留后续变速点。"), 12, Palette.Warning));
        var apply = new Button { Content = Tr("应用节奏变化"), MinHeight = 36, HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rhythm-apply" };
        apply.Classes.Add("primary");
        apply.Click += (_, _) => Guard(Apply);
        analyze.Click += (_, _) =>
        {
            if (_analyzingRhythm is { } current) current.Cancel();
            else _ = Analyze();
        };
        var footer = Section(Label(Tr("BPM 用于当前难度，首拍用于全部难度。"), 12, Palette.Muted), apply);
        footer.Margin = new Thickness(2, 8, 14, 14);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);

        void Apply()
        {
            if (audio.Pcm != _track?.Pcm || !Valid(out var tempo, out var offset)) return;
            RequireAllLayers();
            BeforeEdit();
            var text = Doc.Text;
            if (tempo != Chart.Tempo.BpmAt(default)) text = ChartEdit.TempoAt(Doc, Chart, default, tempo);
            if (offset != (Doc.Metadata.FirstBeatSeconds ?? 0)) text = ChartEdit.Field(text, "first", Num(offset));
            if (text != Doc.Text) ReplaceDocument(text, Tr("应用节奏变化"));
            Refresh();
        }
        void Scale(decimal factor)
        {
            if (TryNumber(bpm.Text, out var value) && value is >= 20 and <= 600 && value * factor is >= 20 and <= 600)
                bpm.Text = Num(value * factor);
        }
        void Shift(decimal delta)
        {
            if (TryNumber(first.Text, out var value) && value is >= -86400 and <= 86400)
                first.Text = Num(Math.Round(value + delta, 5));
        }
        void ShiftBeat(int direction)
        {
            if (TryNumber(bpm.Text, out var value) && value is >= 20 and <= 600) Shift(direction * 240m / value / _meter.Denominator);
        }
        bool Valid(out decimal tempo, out decimal offset)
        {
            bool validBpm = TryNumber(bpm.Text, out tempo) && tempo is >= 20 and <= 600;
            bool validFirst = TryNumber(first.Text, out offset) && offset >= -86400 && offset < (decimal)audio.Duration;
            bpm.Classes.Set("invalidValue", !validBpm);
            first.Classes.Set("invalidValue", !validFirst);
            return validBpm && validFirst;
        }
        void Refresh()
        {
            bool busy = _analyzingRhythm != null;
            bool valid = Valid(out var tempo, out var offset);
            if (valid) { _beatBpm = tempo; _beatFirst = offset; }
            bool badTempo = bpm.Classes.Contains("invalidValue");
            locate.IsEnabled = valid;
            oldTempo.Text = Num(Chart.Tempo.BpmAt(default));
            oldOffset.Text = Num(Doc.Metadata.FirstBeatSeconds ?? 0);
            newTempo.Text = badTempo ? "—" : Num(tempo);
            newOffset.Text = first.Classes.Contains("invalidValue") ? "—" : Num(offset) + " s";
            refreshPlayer();
            status.Text = !busy && badTempo ? Tr("BPM 范围为 20–600。") :
                !busy && !valid ? Tr("请检查首拍位置。") : _beatHint;
            status.IsVisible = !string.IsNullOrWhiteSpace(status.Text);
            progress.IsVisible = busy;
            controls.IsEnabled = firstControls.IsEnabled = !busy;
            analyze.Content = busy ? Tr("取消检测") : _beatLock ? Tr("推算首拍") : Tr("推算 BPM 和首拍");
            analyze.IsEnabled = busy || !_beatLock || !badTempo;
            apply.IsEnabled = valid && !busy && (tempo != Chart.Tempo.BpmAt(default) || offset != (Doc.Metadata.FirstBeatSeconds ?? 0));
        }
        async Task Analyze()
        {
            if (_analyzingRhythm != null) return;
            StopAudition();
            double? known = _beatLock ? (double)Number(bpm.Text) : null;
            using var stop = _analyzingRhythm = new();
            bool Current() => _analyzingRhythm == stop && _track?.Pcm == audio.Pcm && RhythmView;
            var report = new Progress<int>(n => { if (Current()) progress.Value = n; });
            progress.Value = 0;
            _beatHint = null;
            Refresh();
            var cached = _beatResult;
            try
            {
                var (result, grid) = await Task.Run(() =>
                {
                    var data = cached ?? BeatTracker.Analyze(audio, engine, stop.Token, report);
                    return (data, data.Rhythm.Estimate(known, stop.Token));
                }, stop.Token);
                if (!Current() || stop.IsCancellationRequested) return;
                _beatResult = result;
                string? hint = grid == null ? Tr("节拍不足，请手动设置或锁定 BPM 再试。") :
                    grid.Value.Unstable ? Tr("节拍不稳定，请试听确认。") : null;
                _beatHint = string.Join("  ", new[] { result.Warning, hint }.Where(s => s != null));
                if (grid is { } estimate)
                {
                    if (!known.HasValue) bpm.Text = Num((decimal)estimate.Bpm);
                    first.Text = Num((decimal)estimate.First);
                    SeekOutput(Math.Max(0, estimate.First - .25));
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { if (Current()) _beatHint = ex.Message; }
            finally
            {
                if (_analyzingRhythm == stop) { _analyzingRhythm = null; Refresh(); }
            }
        }

        _refreshRhythm = Refresh;
        locked.IsCheckedChanged += (_, _) => { _beatLock = locked.IsChecked == true; Refresh(); };
        bpm.TextChanging += (_, _) => { StopAudition(); Refresh(); };
        first.TextChanging += (_, _) => { StopAudition(); Refresh(); };
        Refresh();
        if (_beatResult == null) _ = Analyze();
    }

    private Action BuildRhythmPlayback(AudioTrack audio)
    {
        Button Command(string tag, string tip, string icon, Action click)
        {
            var button = Btn("", click);
            button.Content = LineIcon(icon, Palette.Text, 14);
            button.Tag = "rhythm-" + tag;
            button.Classes.Add("flat");
            button.Width = 32;
            Describe(button, tip);
            return button;
        }
        var tempo = Label("", 13, Palette.Accent);
        var track = new TextBlock { Text = Path.GetFileName(audio.Path), FontWeight = FontWeight.SemiBold };
        ToolTip.SetTip(track, audio.Path);
        var zoomOut = new Button { Content = "−" };
        var zoomIn = new Button { Content = "+" };
        zoomOut.Click += (_, _) => Zoom(-1);
        zoomIn.Click += (_, _) => Zoom(1);
        zoomOut.Tag = "rhythm-zoom-out";
        zoomIn.Tag = "rhythm-zoom-in";
        Describe(zoomOut, Tr("缩小波形"));
        Describe(zoomIn, Tr("放大波形"));
        foreach (var button in new[] { zoomOut, zoomIn })
        {
            button.Width = 32;
            button.FontSize = 17;
            button.Classes.Add("flat");
        }
        void Zoom(int step)
        {
            _beatZoom = Math.Clamp(_beatZoom + step, -3, 3);
            zoomOut.IsEnabled = _beatZoom > -3 && RhythmSpan < audio.Duration;
            zoomIn.IsEnabled = _beatZoom < 3;
            Field.InvalidateVisual();
            OutputTimeline.InvalidateVisual();
        }
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 10, 0) };
        foreach (var (text, color) in new[] { (Tr("小节线"), Palette.Accent), (Tr("波形"), Palette.Info), (Tr("播放头"), Palette.Text) })
            legend.Children.Add(Pair(new Border { Width = 6, Height = 6, Background = color, CornerRadius = new(3) },
                Label(text, 11, Palette.Muted), "Auto,Auto"));
        var toolbar = Pair(Pair(LineIcon(MusicIcon), Pair(track, tempo, "*,Auto"), "24,*"),
            Pair(legend, Pair(zoomOut, zoomIn, "Auto,Auto"), "Auto,Auto"), "*,Auto");
        tempo.Margin = new Thickness(8, 0, 20, 0);
        toolbar.SizeChanged += (_, _) => legend.IsVisible = toolbar.Bounds.Width >= 690;
        toolbar.Margin = new Thickness(12, 6);
        RhythmHeader.Child = toolbar;

        void Step(int direction)
        {
            if (_beatBpm <= 0) return;
            double beat = 240 / (double)_beatBpm / _meter.Denominator;
            double index = (_outputPosition - (double)_beatFirst) / beat;
            double next = direction > 0 ? Math.Floor(index + .00001) + 1 : Math.Ceiling(index - .00001) - 1;
            SeekOutput(next < 0 && direction < 0 ? 0 : (double)_beatFirst + Math.Max(0, next) * beat);
        }
        RhythmPrevious.Child = Command("previous", Tr("上一拍"), "M5 5V19 M19 5L8 12 19 19Z", () => Step(-1));
        RhythmNext.Child = Command("next", Tr("下一拍"), "M19 5V19 M5 5L16 12 5 19Z", () => Step(1));
        RhythmPrevious.IsVisible = RhythmNext.IsVisible = true;
        OutputHome.IsVisible = false;
        OutputPlay.Classes.Add("primary");
        var tick = new Avalonia.Controls.Primitives.ToggleButton
        {
            IsChecked = _beatClick, Tag = "rhythm-click", FontSize = 12, Padding = new Thickness(7, 4),
            Content = Pair(LineIcon("M4 20L10 4H14L20 20Z M9 16L17 5 M7 16H17", size: 13),
                new TextBlock { Text = Tr("节拍器"), FontSize = 12 }, "Auto,Auto")
        };
        tick.Classes.Add("flat");
        Describe(tick, Tr("节拍器试听"));
        tick.IsCheckedChanged += (_, _) =>
        {
            _beatClick = tick.IsChecked == true;
            if (_auditionEnd != null) { StopAudition(); AuditionRhythm(); }
        };
        var volume = Command("volume", Tr("音量设置"), "M3 9H7L12 4V20L7 15H3Z M16 8Q21 12 16 16 M19 5Q27 12 19 19",
            () => Run(VolumeSettings));
        RhythmPlayback.Child = Pair(tick, volume, "Auto,Auto");
        return () =>
        {
            tempo.Text = $"{Num(_beatBpm)} BPM    ·    {_meter.Numerator}/{_meter.Denominator}";
            Zoom(0);
        };
    }

    private void AuditionRhythm()
    {
        if (_track is not { Duration: > 0 } track || _beatBpm <= 0) return;
        if (_outputPosition >= track.Duration) _outputPosition = 0;
        var preview = Chart with
        {
            Tempo = new TempoMap(_beatFirst, [new TempoChange(default, _beatBpm)]),
            Notes = [], Layers = [], Events = []
        };
        _auditionEnd = track.Duration;
        var error = _transport.Start(_outputPosition, 1, track, preview, PlaybackMix, _beatClick, 0, 0, 0, _meter);
        if (error != null) Error(error);
        _timer.Start();
        UpdateOutput();
    }

    private double RhythmSpan => Math.Min(_track?.Duration ?? 0, (_beatBpm > 0 ? Math.Clamp(480 / (double)_beatBpm, 1.2, 8) : 4) / Math.Pow(2, _beatZoom));
    private double RhythmLeft => Math.Clamp(_outputPosition - RhythmSpan * .3, 0, Math.Max(0, (_track?.Duration ?? 0) - RhythmSpan));

    private void DrawRhythm(Ink ink, float width, float height)
    {
        ink.Box(0, 0, width, height, Palette.Rgb(Palette.Input));
        if (_track is not { } audio || RhythmSpan <= 0) return;
        double span = RhythmSpan, left = RhythmLeft;
        float center = height * .51f;
        float play = width * (float)((_outputPosition - left) / span);
        ink.Box(0, 0, width, 32, Palette.Rgb(Palette.Panel));
        ink.Box(0, 31, width, 1, Palette.Rgb(Palette.Line));
        DrawRhythmGrid(ink, left, span, 0, width, 32, height - 25, true);
        float start = width * (float)(((double)_beatFirst - left) / span);
        if (start >= 0 && start < width && height > 210)
        {
            string label = Tr("首拍") + "  " + Num(_beatFirst) + " s";
            float badge = ink.TextWidth(label, 11) + 16;
            float x = Math.Min(start, width - badge);
            ink.Box(x, 37, badge, 21, Palette.Rgb(Palette.Tint), 4);
            ink.Label(label, new(x + badge / 2, 47), 11, Palette.Rgb(Palette.Accent));
        }
        ink.Line(new(0, center), new(width, center), Palette.Rgb(Palette.Edge), 1);
        for (int x = 0; x < width; x += 2)
        {
            float size = Peak(audio, left + span * x / width, left + span * (x + 2) / width) * height * .36f;
            ink.Line(new(x, center - size), new(x, center + size), Palette.Rgb(x < play ? Palette.Accent : Palette.Info), 1.5f);
        }
        ink.Box(play - 1, 1, 2, height - 26, Palette.Rgb(Palette.Text));
        ink.Box(play - 4, 1, 8, 7, Palette.Rgb(Palette.Text), 1);
    }

    private void DrawRhythmGrid(Ink ink, double left, double span, float x, float width, float top, float bottom, bool labels)
    {
        if (_beatBpm <= 0 || span <= 0) return;
        double period = 240 / (double)_beatBpm / _meter.Denominator;
        int first = Math.Max(0, (int)Math.Ceiling((left - (double)_beatFirst) / period));
        int stride = width * period / span < 5 ? _meter.Numerator *
            Math.Max(1, (int)Math.Ceiling(3 * span / (Math.Max(1, width) * period * _meter.Numerator))) : 1;
        if (stride > 1) first = (first + stride - 1) / stride * stride;
        for (int i = first; ; i += stride)
        {
            double at = (double)_beatFirst + i * period;
            if (at > left + span) break;
            float px = x + width * (float)((at - left) / span);
            bool strong = i % _meter.Numerator == 0;
            uint color = Palette.Rgb(strong ? Palette.Accent : Palette.Edge);
            ink.Line(new(px, top), new(px, bottom), color, strong ? 2 : 1);
            if (labels && px > 15 && px < width - 15 && (strong ? width * period * _meter.Numerator / span > 42 : width * period / span > 48))
                ink.Label($"{1 + i / _meter.Numerator}.{1 + i % _meter.Numerator}", new(px, top - 16), 12,
                    Palette.Rgb(strong ? Palette.Accent : Palette.Secondary));
            if (labels && strong && px > 32 && px < width - 32 && width * period * _meter.Numerator / span > 80)
                ink.Label(Clock(at), new(px, bottom + 12), 10, Palette.Rgb(Palette.Muted));
        }
    }
}
