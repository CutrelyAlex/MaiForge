// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    // Project seconds, including a virtual pre-roll. Never write the pre-roll to the editor cursor.
    private double _outputPosition;
    private double? _introSource;
    private double TrailerStart => Math.Clamp(_introSource ?? _seconds, 0, Duration - .001);
    private bool _leadIn = true, _freezeStart = true, _countBeats;
    private LeadIn OutputLead => !MovieView ? default : _rangeMode == 0
        ? (_leadIn ? LeadIn.Whole : default) : (_freezeStart ? LeadIn.Excerpt : default);
    private bool UseClock => MovieView && _rangeMode == 0 && _countBeats && Doc.ClockCount > 0;
    private IntroSequence OutputIntro => MovieView && _rangeMode == 0 ? new(_introSeconds, _introTrailer ? TrailerStart : null) : default;
    private double AfterIntro => (_band?.Start ?? 0) - OutputLead.Duration;
    private double OutputStart => AfterIntro - OutputIntro.Duration;
    private bool Ranged => ExportPane.IsVisible && _exportTab is 1 or 2 or 3;
    private double OutputVideoTime => OutputIntro.IsPreview && _outputPosition < AfterIntro
        ? OutputIntro.MediaTime(_outputPosition - OutputStart)
        : OutputLead.Frozen && _band is { } r ? Math.Max(r.Start, _outputPosition) : _outputPosition;
    private int OutputRate => IsGif ? 24 : VideoFps;

    private static Grid Options(string[] labels, int selected, Action<int> changed, int columns = 0)
    {
        if (columns == 0) columns = labels.Length;
        var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int i = 0; i < labels.Length; i++)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            int index = i;
            var button = new ToggleButton
            {
                Content = labels[i], IsChecked = selected == i, Padding = new Thickness(2, 1),
                HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = labels[i].Length > 12 ? 11 : 12,
                MinHeight = 28, CornerRadius = new CornerRadius(7)
            };
            button.Click += (_, _) =>
            {
                if (button.IsChecked != true) { button.IsChecked = true; return; }
                SelectOption(grid, index);
                changed(index);
            };
            Grid.SetColumn(button, i % columns);
            Grid.SetRow(button, i / columns);
            grid.Children.Add(button);
        }
        return grid;
    }

    private static void SelectOption(Grid group, int index)
    {
        for (int i = 0; i < group.Children.Count; i++) ((ToggleButton)group.Children[i]).IsChecked = i == index;
    }

    private void ShowOutputHint()
    {
        if (!OutputView) { ShowToolHint(); return; }
        if (!OutputBar.IsVisible && !_full) { Info(""); return; }
        Info(Tr("空格播放或暂停   ·   ← → 逐帧") + (Ranged ? "   ·   " + Tr("拖动波形两端调整范围") : ""));
    }

    private void ResetOutput()
    {
        StopAudition();
        _band = null;
        SyncOutputRange();
        if (!MovieView && _exportTab is -1 or 4) SeekOutput(_seconds);
    }

    private void SyncOutputRange()
    {
        ExportRange? next;
        try
        {
            next = MovieView || Ranged ? ResolveRange() : _exportTab is -1 or 4 && _editor.Video.Clips.Length > 0
                ? new ExportRange(0, Math.Max(Duration, _editor.Video.Clips[^1].EndMs / 1000d))
                : ExportRange.Whole(_scene, _track);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { next = null; }
        if (_band != next)
        {
            StopAudition();
            _band = next;
            _outputPosition = OutputStart;
        }
        UpdateOutput();
    }

    private void UpdateOutput()
    {
        bool valid = _band.HasValue;
        OutputPlay.IsEnabled = OutputHome.IsEnabled = OutputMain.IsEnabled = valid;
        OutputTimeline.IsEnabled = valid;
        OutputTriangle.IsVisible = !_transport.Running;
        OutputPause.IsVisible = _transport.Running;
        OutputMain.IsVisible = OutputIntro.Duration + OutputLead.Duration > 0;
        OutputClock.Text = _band is { } r ? Clock(_outputPosition - OutputStart) + "   /   " + Clock(r.End - OutputStart)
            : Tr("请检查导出区间");
        var (w, h) = OutputFrameSize;
        OutputFormat.Text = MovieView || IsGif ? $"{w} × {h}    ·    {OutputRate} fps"
            : _exportTab == 4 ? $"{w} × {h}" : _exportTab == 2 ? "WAV   ·   48 kHz" : "";
        _art.Video?.Seek(_editor.Video, OutputVideoTime, _transport.Running);
        OutputTimeline.InvalidateVisual();
        Field.InvalidateVisual();
    }

    private void SeekOutput(double position)
    {
        StopAudition();
        if (_band is not { } r) return;
        _outputPosition = Math.Clamp(position, OutputStart, r.End);
        UpdateOutput();
    }

    private void OutputKey(Key key)
    {
        if (!_full && !OutputBar.IsVisible) return;
        if (key == Key.Space) { TogglePlay(); return; }
        if (_band is not { } r) return;
        SeekOutput(key switch
        {
            Key.Home => OutputStart,
            Key.End => r.End,
            _ => _outputPosition + (key == Key.Left ? -1d : 1d) / OutputRate
        });
    }

    private const int OutputLeft = 104, OutputRight = 20;
    private double SourceLeft => Math.Min(0, _band?.Start ?? 0);
    private double SourceSpan => Math.Max(Duration, _band?.End ?? 0) - SourceLeft;
    private double SourceX(double t) => OutputLeft + (t - SourceLeft) / SourceSpan *
        (OutputTimeline.Bounds.Width - OutputLeft - OutputRight);

    private void WireOutput()
    {
        OutputPlay.Click += (_, _) => TogglePlay();
        OutputHome.Click += (_, _) => SeekOutput(OutputStart);
        OutputMain.Click += (_, _) => SeekOutput(_band?.Start ?? 0);
        OutputTimeline.Draw = DrawOutputTimeline;
        bool dragging = false, waveform = false, resume = false;
        Drag? edge = null;
        Drag? Handle(Point p)
        {
            if (!Ranged || p.Y < 56 || _band is not { } r) return null;
            double a = Math.Abs(p.X - SourceX(r.Start)), b = Math.Abs(p.X - SourceX(r.End));
            return Math.Min(a, b) <= 9 ? a < b ? Drag.InPoint : Drag.OutPoint : null;
        }
        void Scrub(Point p)
        {
            if (_band is not { } r) return;
            double pct = Math.Clamp((p.X - OutputLeft) / Math.Max(1, OutputTimeline.Bounds.Width - OutputLeft - OutputRight), 0, 1);
            double time = SourceLeft + pct * SourceSpan;
            if (edge == Drag.InPoint) SetExportRange(Math.Min(time, r.End - .001), r.End);
            else if (edge == Drag.OutPoint) SetExportRange(r.Start, Math.Max(time, r.Start + .001));
            else SeekOutput(waveform ? Math.Max(time, r.Start) : OutputStart + pct * (r.End - OutputStart));
        }
        OutputTimeline.PointerPressed += (_, e) =>
        {
            var buttons = e.GetCurrentPoint(OutputTimeline).Properties;
            if (buttons.IsRightButtonPressed && Ranged && _band is { } selected)
            {
                e.Handled = OpenShareMenu(OutputTimeline, selected);
                return;
            }
            if (!buttons.IsLeftButtonPressed || _band == null) return;
            var p = e.GetPosition(OutputTimeline);
            if (p.X < OutputLeft - 9) return;
            edge = Handle(p);
            waveform = p.Y >= 56;
            resume = _transport.Running && edge == null;
            dragging = true;
            OutputTimeline.Focus();
            e.Pointer.Capture(OutputTimeline);
            Scrub(p);
            e.Handled = true;
        };
        OutputTimeline.PointerMoved += (_, e) =>
        {
            var p = e.GetPosition(OutputTimeline);
            if (dragging) Scrub(p);
            else OutputTimeline.Cursor = Handle(p) == null ? Cursor.Default : _audioCursor;
        };
        OutputTimeline.PointerCaptureLost += (_, _) => dragging = false;
        OutputTimeline.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            Scrub(e.GetPosition(OutputTimeline));
            dragging = false;
            e.Pointer.Capture(null);
            if (resume && _outputPosition < _band?.End) TogglePlay();
        };
    }

    private float[] _outputPeaks = [];
    private (AudioTrack? Track, int Width, double Left, double Span) _peakKey;
    private void DrawOutputTimeline(Ink d, float width, float height)
    {
        d.C.Clear(new SKColor(0xff000000 | Palette.Rgb(Palette.Input)));
        float span = width - OutputLeft - OutputRight;
        if (_band is not { } r || span <= 0) return;
        var intro = OutputIntro;
        double total = r.End - OutputStart;
        float split = (float)(span * intro.Duration / total);
        float lead = (float)(span * OutputLead.Duration / total);
        float x = OutputLeft + (float)(span * (_outputPosition - OutputStart) / total);
        d.Label(Tr("输出"), new(18, 37), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
        d.Label(Tr("原曲"), new(18, 77), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
        int divisions = Math.Max(2, (int)(span / 130));
        for (int i = 0; i <= divisions; i++)
        {
            float at = OutputLeft + span * i / divisions;
            d.Label(Clock(total * i / divisions), new(at, 12), 10, Palette.Rgb(Palette.Muted),
                i == 0 ? SKTextAlign.Left : i == divisions ? SKTextAlign.Right : SKTextAlign.Center);
            d.Line(new(at, 20), new(at, 53), Palette.Rgb(Palette.Edge), 1);
        }
        d.Box(OutputLeft, 24, span, 26, Palette.Rgb(Palette.Tint), 4);
        if (split > 0) d.Box(OutputLeft, 24, split, 26, 0x674992, 3);
        if (split > 64) d.Label(Tr("片头"), new(OutputLeft + split / 2, 37), 12, 0xF0DAFF);
        if (lead > 0) d.Box(OutputLeft + split, 24, lead, 26, Palette.Rgb(Palette.InfoTint), 3);
        if (lead > 54) d.Label(OutputLead.Frozen ? Tr("定格") : Tr("倒数"), new(OutputLeft + split + lead / 2, 37), 12, Palette.Rgb(Palette.Info));
        split += lead;
        if (span - split > 60) d.Label(MovieView ? Tr("正片") : Tr("选段"), new(OutputLeft + (split + span) / 2, 37), 12, Palette.Rgb(Palette.Accent));
        d.Box(x - 1, 19, 2, 35, Palette.Rgb(Palette.Text));
        d.Box(x - 4, 19, 8, 5, Palette.Rgb(Palette.Text), 1);
        float left = (float)SourceX(r.Start), right = (float)SourceX(r.End);
        d.Box(OutputLeft, 58, span, 38, Palette.Rgb(Palette.Raised), 4);
        d.Box(left, 58, right - left, 38, Palette.Rgb(Palette.InfoTint), 3);
        if (_track is { } track)
        {
            var key = (track, (int)span, SourceLeft, SourceSpan);
            if (_peakKey != key)
            {
                _peakKey = key;
                _outputPeaks = new float[(int)span];
                for (int i = 0; i < _outputPeaks.Length; i++)
                {
                    int from = Math.Max(0, (int)((SourceLeft + SourceSpan * i / span) * 200));
                    int to = Math.Min(track.Peaks.Length, Math.Max(from + 1, (int)((SourceLeft + SourceSpan * (i + 1) / span) * 200)));
                    float peak = 0;
                    for (int j = from; j < to; j++) peak = Math.Max(peak, track.Peaks[j]);
                    _outputPeaks[i] = MathF.Sqrt(peak) * 16;
                }
            }
            uint wave = Palette.Rgb(Palette.Info), inactive = Palette.Rgb(Palette.Disabled);
            for (int i = 0; i < _outputPeaks.Length; i++)
            {
                float p = OutputLeft + i, h = Math.Max(.6f, _outputPeaks[i]);
                d.Line(new(p, 77 - h), new(p, 77 + h), p >= left && p <= right ? wave : inactive, 1);
            }
        }
        if (Ranged)
            foreach (float p in new[] { left, right })
            {
                d.Box(p - 5, 57, 10, 40, Palette.Rgb(Palette.Primary), 3);
                d.Box(p - 1, 71, 2, 12, Palette.Rgb(Palette.OnPrimary));
            }
        if (_outputPosition >= r.Start) d.Box((float)SourceX(_outputPosition) - 1, 57, 2, 40, Palette.Rgb(Palette.Text));
    }
}
