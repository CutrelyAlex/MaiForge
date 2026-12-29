// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
        panel.Spacing = 6;
        string name = BeatModel.For(engine) is { } model ? "Beat This!  ·  " + model.Id : Tr("常规检测");
        panel.Children.Add(Pair(Heading(Tr("节拍检测")), Btn(name, () => Run(() => ShowPreferences(3))), "*,Auto"));
        if (_track is not { Duration: > 0 } audio)
        {
            if (_pendingAudio != null)
                panel.Children.Add(Btn(Tr("载入音频"), () => Run(async () =>
                {
                    await RequireMedia(MediaFeature.Audio);
                    await RestorePendingMedia();
                }), true));
            else panel.Children.Add(Btn(Tr("导入音频"), () => Run(Import), true));
            return;
        }

        var source = Label(Path.GetFileName(audio.Path), 13);
        ToolTip.SetTip(source, audio.Path);
        panel.Children.Add(source);
        var status = Label("", 12, Palette.Warning);
        var progress = new ProgressBar { Height = 4, Maximum = 100, IsVisible = false };
        var bpm = new TextBox { Text = Num(_beatBpm > 0 ? _beatBpm : Chart.Tempo.BpmAt(default)), Tag = "rhythm-bpm" };
        var first = new TextBox { Text = Num(_beatBpm > 0 ? _beatFirst : Doc.Metadata.FirstBeatSeconds ?? 0), Tag = "rhythm-first" };
        var locked = SettingCheck("rhythm-lock", Tr("锁定 BPM，仅推算首拍"), _beatLock);
        var tick = SettingCheck("rhythm-click", Tr("节拍器试听"), _beatClick);
        var analyze = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rhythm-analyze" };
        var controls = Section(locked, Pair(bpm, Pair(Btn("÷ 2", () => Scale(.5m)), Btn("× 2", () => Scale(2))), "*,112"));
        panel.Children.Add(Heading(Tr("起始 BPM")));
        panel.Children.Add(controls);
        panel.Children.Add(analyze);
        panel.Children.Add(progress);
        panel.Children.Add(status);
        var firstControls = Section(Heading(Tr("首拍 / 秒")),
            Pair(first, Btn(Tr("此处设首拍"), () => first.Text = Num(Math.Round((decimal)_outputPosition, 5))), "*,Auto"),
            Pair(Pair(Btn("−1 ms", () => Shift(-.001m)), Btn("+1 ms", () => Shift(.001m))),
                 Pair(Btn("−1 " + Tr("拍"), () => ShiftBeat(-1)), Btn("+1 " + Tr("拍"), () => ShiftBeat(1)))),
            Pair(Btn(Tr("前移一小节"), () => ShiftBeat(-_meter.Numerator)), Btn(Tr("后移一小节"), () => ShiftBeat(_meter.Numerator))),
            Pair(tick, Btn(Tr("定位首拍"), () => SeekOutput((double)_beatFirst)), "*,Auto"));
        panel.Children.Add(firstControls);
        if (Chart.Tempo.Changes.Count > 1)
            panel.Children.Add(Label(Tr("按恒定速度试听。应用时保留后续变速点。"), 12, Palette.Warning));
        var apply = new Button { Content = Tr("应用节奏变化"), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "rhythm-apply" };
        apply.Classes.Add("primary");
        apply.Click += (_, _) => Guard(Apply);
        analyze.Click += (_, _) =>
        {
            if (_analyzingRhythm is { } current) current.Cancel();
            else _ = Analyze();
        };
        var footer = Section(Label(Tr("BPM 用于当前难度，首拍用于全部难度。"), 12, Palette.Muted), apply);
        footer.Margin = new Thickness(16, 8, 16, 14);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);

        void Apply()
        {
            if (audio.Pcm != _track?.Pcm || !Valid(out var tempo, out var offset)) return;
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
            status.Text = !busy && badTempo ? Tr("BPM 范围为 20–600。") :
                !busy && !valid ? Tr("请检查首拍位置。") : _beatHint;
            status.IsVisible = !string.IsNullOrWhiteSpace(status.Text);
            progress.IsVisible = busy;
            controls.IsEnabled = firstControls.IsEnabled = !busy;
            analyze.Content = busy ? Tr("取消检测") : _beatLock ? Tr("推算首拍") : Tr("推算 BPM 和首拍");
            analyze.IsEnabled = busy || !_beatLock || !badTempo;
            apply.IsEnabled = valid && !busy && (tempo != Chart.Tempo.BpmAt(default) || offset != (Doc.Metadata.FirstBeatSeconds ?? 0));
            Field.InvalidateVisual();
            OutputTimeline.InvalidateVisual();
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
        panel.DetachedFromVisualTree += (_, _) =>
        {
            if (_refreshRhythm != Refresh) return;
            _refreshRhythm = null;
            _analyzingRhythm?.Cancel();
            _analyzingRhythm = null;
        };
        locked.IsCheckedChanged += (_, _) => { _beatLock = locked.IsChecked == true; Refresh(); };
        tick.IsCheckedChanged += (_, _) =>
        {
            _beatClick = tick.IsChecked == true;
            if (_auditionEnd != null) { StopAudition(); AuditionRhythm(); }
        };
        bpm.TextChanging += (_, _) => { StopAudition(); Refresh(); };
        first.TextChanging += (_, _) => { StopAudition(); Refresh(); };
        Refresh();
        if (_beatResult == null) _ = Analyze();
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

    private double RhythmSpan => Math.Min(_track?.Duration ?? 0, _beatBpm > 0 ? Math.Clamp(480 / (double)_beatBpm, 1.2, 8) : 4);
    private double RhythmLeft => Math.Clamp(_outputPosition - RhythmSpan * .3, 0, Math.Max(0, (_track?.Duration ?? 0) - RhythmSpan));

    private void DrawRhythm(Ink ink, float width, float height)
    {
        ink.Box(0, 0, width, height, Palette.Rgb(Palette.Input));
        if (_track is not { } audio || RhythmSpan <= 0) return;
        double span = RhythmSpan, left = RhythmLeft;
        float center = height * .53f;
        float play = width * (float)((_outputPosition - left) / span);
        ink.Label(Clock(_outputPosition), new(width / 2, height * .11f), Math.Clamp(height * .057f, 14, 32), Palette.Rgb(Palette.Text));
        ink.Line(new(0, center), new(width, center), Palette.Rgb(Palette.Edge), 1);
        for (int x = 0; x < width; x += 2)
        {
            float size = Peak(audio, left + span * x / width, left + span * (x + 2) / width) * height * .26f;
            ink.Line(new(x, center - size), new(x, center + size), Palette.Rgb(x < play ? Palette.Accent : Palette.Info), 1.5f);
        }
        DrawRhythmGrid(ink, left, span, 0, width, height * .26f, height * .81f, true);
        ink.Box(play - 1, height * .2f, 2, height * .66f, Palette.Rgb(Palette.Text));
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
            if (labels && (strong || width * period / span > 48))
                ink.Label($"{1 + i / _meter.Numerator}.{1 + i % _meter.Numerator}", new(px, top - 16), 12,
                    Palette.Rgb(strong ? Palette.Accent : Palette.Secondary));
        }
    }
}
