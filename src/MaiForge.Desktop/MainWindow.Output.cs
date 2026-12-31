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
    private string? _leadCaption;
    private double? _introSource;
    private double TrailerStart => Math.Clamp(_introSource ?? (BatchVideo ? 0 : _seconds), 0, OutputDuration - .001);
    private bool _leadIn = true, _freezeStart = true, _countBeats;
    private double _countdown = 2;
    private WipeStyle _wipeStyle;
    private IntroSound _introSound;
    private AudioTrack? _customIntro;
    private TransitionPack? _transitionPack;
    private (string Path, TransitionPack Pack)? _presetWipe;
    private IntroSettings Opening => new(_wipeStyle, _introSound, _introSound == IntroSound.Custom ? _customIntro : null,
        _wipeStyle == WipeStyle.External ? _presetWipe?.Pack ?? _transitionPack : null);
    private LeadIn WholeLead => _leadIn ? new(_countdown, false) : default;
    private bool WholeMovie => BatchVideo || _rangeMode == 0;
    private LeadIn MovieLead => WholeMovie ? WholeLead : (_freezeStart ? LeadIn.Excerpt : default);
    private IntroSequence MovieIntro => WholeMovie ? new(_introSeconds, _introTrailer ? TrailerStart : null, Opening) : default;
    private CountInPlacement _countIn;
    private bool CountInActive => _countBeats && (_leadIn || _countIn != CountInPlacement.Countdown);
    private bool MovieClock => WholeMovie && CountInActive && ClockCues.For(OutputDocument, OutputScene.Chart).Count > 0;
    private LeadIn OutputLead => MovieView ? MovieLead : default;
    private bool UseClock => MovieView && MovieClock;
    private IntroSequence OutputIntro => MovieView ? MovieIntro : default;
    private double AfterIntro => (_band?.Start ?? 0) - OutputLead.Duration;
    private double OutputStart => AfterIntro - OutputIntro.Duration - (_trim?.Padding ?? 0);
    private bool Ranged => !BatchVideo && ExportPane.IsVisible && _exportTab is 1 or 2 or 3;
    private double OutputVideoTime => OutputIntro.IsPreview && _outputPosition < AfterIntro
        ? OutputIntro.MediaTime(_outputPosition - OutputStart)
        : OutputLead.Frozen && _band is { } r ? Math.Max(r.Start, _outputPosition) : _outputPosition;
    private int OutputRate => IsGif ? 24 : VideoFps;
    private bool SquareBackground => MovieView && !_videoLayers.ExtendBackground &&
        !(OutputIntro.IsPreview && _outputPosition < AfterIntro);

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
        if (Trimming) { Info(Tr("拖动选区移动裁切范围，拖动两端调整长度。")); return; }
        var steps = new[] { _shortcuts[Shortcut.Previous].Display, _shortcuts[Shortcut.Next].Display };
        Info(_shortcuts.Caption(Shortcut.Play) +
            (steps.All(s => s.Length > 0) ? "   ·   " + Tr("逐帧") + "  " + string.Join(" ", steps) : "") +
            (Ranged ? "   ·   " + Tr("拖动波形两端调整范围") : ""));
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
        var lead = OutputLead;
        _leadCaption = lead.Duration > 0 ? $"{(lead.Frozen ? Tr("定格") : Tr("倒数"))} {lead.Duration:0.###} s" : null;
        if (ToolTip.GetTip(OutputTimeline) != null) ToolTip.SetTip(OutputTimeline, null);
        if (RhythmView)
        {
            _band = _track is { Duration: > 0 } audio ? new ExportRange(0, audio.Duration) : null;
            UpdateOutput();
            return;
        }
        if (Trimming) { _band = _trim?.Range; UpdateOutput(); return; }
        if (BatchVideo)
        {
            RefreshBatchPrompt();
            if (_batchPreview == null) { _band = null; UpdateOutput(); return; }
        }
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
        if (_timer.IsEnabled)
        {
            double remaining = AfterIntro - _outputPosition;
            var intro = OutputIntro;
            double wipe = intro.IsForge ? IntroSequence.ForgeDuration :
                intro.Settings.Pack is { Layers: not null } pack ? pack.Duration : 0;
            _timer.SetDoubleRate(OutputRate == 120 && intro.Duration > 0 && wipe > 0 &&
                remaining > 0 && remaining <= wipe + 1d / PlaybackClock.FramesPerSecond);
        }
        bool valid = _band.HasValue;
        OutputPlay.IsEnabled = OutputHome.IsEnabled = OutputMain.IsEnabled = valid;
        OutputTimeline.IsEnabled = valid;
        OutputTriangle.IsVisible = !_transport.Running;
        OutputPause.IsVisible = _transport.Running;
        OutputMain.IsVisible = OutputIntro.Duration + OutputLead.Duration > 0;
        OutputClock.Text = _band is { } r ? Clock(_outputPosition - OutputStart) + "   /   " + Clock(r.End - OutputStart)
            : RhythmView ? Tr("未载入音频") : Trimming ? (_trimDuration > 0 ? Tr("请检查标出的参数") : Tr("选择素材")) : BatchVideo ? "" : Tr("请检查导出区间");
        var (w, h) = OutputFrameSize;
        OutputFormat.Text = MovieView || IsGif ? $"{w} × {h}    ·    {OutputRate} fps"
            : _exportTab == 4 ? $"{w} × {h}" : _exportTab == 2 ? "WAV   ·   48 kHz" : "";
        if (Trimming)
        {
            if (_trim is { } trim && _outputPosition >= trim.Range.Start)
                _trimFrames?.Seek(_trimVideo, _outputPosition, _transport.Running);
        }
        else if (BatchVideo)
        {
            if (_batchPreview is { } preview) preview.Art.Video?.Seek(preview.Video, OutputVideoTime, _transport.Running, SquareBackground);
        }
        else if (!RhythmView) _art.Video?.Seek(_editor.Video, OutputVideoTime, _transport.Running, SquareBackground);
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
    private double SourceSpan => RhythmView ? _track?.Duration ?? 0 : Trimming ? _trimDuration : Math.Max(OutputDuration, _band?.End ?? 0) - SourceLeft;
    private double SourceX(double t) => OutputLeft + (t - SourceLeft) / SourceSpan *
        (OutputTimeline.Bounds.Width - OutputLeft - OutputRight);

    private string? LeadHint(Point p)
    {
        if (_leadCaption == null || _band is not { } range || p.Y is < 24 or > 50) return null;
        double length = OutputTimeline.Bounds.Width - OutputLeft - OutputRight;
        if (length <= 0 || p.X < OutputLeft || p.X > OutputLeft + length) return null;
        double seconds = (p.X - OutputLeft) * (range.End - OutputStart) / length - OutputIntro.Duration;
        return seconds >= 0 && seconds < OutputLead.Duration ? _leadCaption : null;
    }

    private void WireOutput()
    {
        BatchAction.Click += (_, _) => Guard(BatchPromptClick);
        OutputPlay.Click += (_, _) => TogglePlay();
        OutputHome.Click += (_, _) => SeekOutput(OutputStart);
        OutputMain.Click += (_, _) => SeekOutput(_band?.Start ?? 0);
        OutputTimeline.Draw = DrawOutputTimeline;
        bool dragging = false, waveform = false, resume = false;
        Drag? edge = null;
        ExportRange initial = default;
        double pressX = 0;
        bool moved = false;
        var move = new Cursor(StandardCursorType.SizeAll);
        Drag? Handle(Point p)
        {
            if ((!Ranged && !Trimming) || p.Y < 56 || _band is not { } r) return null;
            double a = Math.Abs(p.X - SourceX(r.Start)), b = Math.Abs(p.X - SourceX(r.End));
            if (Math.Min(a, b) <= 9) return a < b ? Drag.InPoint : Drag.OutPoint;
            return Trimming && p.X > SourceX(r.Start) && p.X < SourceX(r.End) ? Drag.Move : null;
        }
        void Scrub(Point p)
        {
            if (_band is not { } r) return;
            double pct = Math.Clamp((p.X - OutputLeft) / Math.Max(1, OutputTimeline.Bounds.Width - OutputLeft - OutputRight), 0, 1);
            double time = SourceLeft + pct * SourceSpan;
            if (_trim is { } cut && edge != null)
            {
                double length = Math.Max(.001, Math.Max(cut.FadeIn, cut.FadeOut));
                if (edge == Drag.Move)
                {
                    if (Math.Abs(p.X - pressX) < 3 && !moved) return;
                    moved = true;
                    double delta = (p.X - pressX) * SourceSpan / Math.Max(1, OutputTimeline.Bounds.Width - OutputLeft - OutputRight);
                    double start = Math.Clamp(initial.Start + delta, 0, Math.Max(0, SourceSpan - initial.Duration));
                    _moveCut?.Invoke(start, start + initial.Duration);
                }
                else if (edge == Drag.InPoint) _moveCut?.Invoke(Math.Clamp(time, 0, Math.Max(0, r.End - length)), r.End);
                else
                {
                    _moveCut?.Invoke(r.Start, Math.Min(SourceSpan, Math.Max(time, r.Start + length)));
                    if (_band is { } next) SeekOutput(Math.Max(next.Start, next.End - 1d / 30));
                }
            }
            else if (edge == Drag.InPoint) SetExportRange(Math.Min(time, r.End - .001), r.End);
            else if (edge == Drag.OutPoint) SetExportRange(r.Start, Math.Max(time, r.Start + .001));
            else SeekOutput(waveform ? Math.Max(time, r.Start) : OutputStart + pct * (r.End - OutputStart));
        }
        OutputTimeline.PointerExited += (_, _) => ToolTip.SetTip(OutputTimeline, null);
        OutputTimeline.PointerPressed += (_, e) =>
        {
            ToolTip.SetTip(OutputTimeline, null);
            var buttons = e.GetCurrentPoint(OutputTimeline).Properties;
            if (buttons.IsRightButtonPressed && Ranged && _band is { } selected)
            {
                e.Handled = OpenShareMenu(OutputTimeline, selected);
                return;
            }
            if (!buttons.IsLeftButtonPressed || _band == null) return;
            var p = e.GetPosition(OutputTimeline);
            if (p.X < OutputLeft - 9) return;
            initial = _band.Value;
            pressX = p.X;
            moved = false;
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
            else
            {
                var tip = LeadHint(p);
                if (!Equals(ToolTip.GetTip(OutputTimeline), tip)) ToolTip.SetTip(OutputTimeline, tip);
                OutputTimeline.Cursor = Handle(p) switch { null => Cursor.Default, Drag.Move => move, _ => _audioCursor };
            }
        };
        OutputTimeline.PointerCaptureLost += (_, _) => dragging = false;
        OutputTimeline.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            Scrub(e.GetPosition(OutputTimeline));
            if (edge == Drag.Move && !moved) { edge = null; Scrub(e.GetPosition(OutputTimeline)); }
            else if (Trimming && edge != null) SeekOutput(OutputStart);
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
        d.Label(RhythmView ? Tr("节拍") : Tr("输出"), new(18, 37), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
        d.Label(Trimming ? Tr("素材") : Tr("原曲"), new(18, 77), 12, Palette.Rgb(Palette.Secondary), SKTextAlign.Left);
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
        if (_leadCaption != null && lead > 30)
        {
            var caption = lead >= d.TextWidth(_leadCaption, 12) + 10 ? _leadCaption : OutputLead.Frozen ? Tr("定格") : Tr("倒数");
            if (lead >= d.TextWidth(caption, 12) + 6)
                d.Label(caption, new(OutputLeft + split + lead / 2, 37), 12, Palette.Rgb(Palette.Info));
        }
        split += lead;
        if (_trim is { } edit)
        {
            split = (float)(span * edit.Padding / total);
            if (split > 0) d.Box(OutputLeft, 24, split, 26, Palette.Rgb(Palette.Edge), 3);
            if (split > 64) d.Label(_mediaMode == 1 ? Tr("补黑屏") : Tr("补静音"), new(OutputLeft + split / 2, 37), 11, Palette.Rgb(Palette.Text));
            float fi = (float)(span * edit.FadeIn / total), fo = (float)(span * edit.FadeOut / total);
            if (fi > 0) d.Line(new(OutputLeft + split, 49), new(OutputLeft + split + fi, 25), Palette.Rgb(Palette.Accent), 2);
            if (fo > 0) d.Line(new(width - OutputRight - fo, 25), new(width - OutputRight, 49), Palette.Rgb(Palette.Accent), 2);
        }
        if (RhythmView)
        {
            DrawRhythmGrid(d, 0, total, OutputLeft, span, 24, 50, false);
            float start = (float)SourceX(RhythmLeft), end = (float)SourceX(RhythmLeft + RhythmSpan);
            d.Box(start, 23, end - start, 74, 0x1FFFFFFF);
            d.Box(start, 23, end - start, 2, Palette.Rgb(Palette.Info));
        }
        else if (span - split > 60) d.Label(MovieView ? Tr("正片") : Tr("选段"), new(OutputLeft + (split + span) / 2, 37), 12, Palette.Rgb(Palette.Accent));
        d.Box(x - 1, 19, 2, 35, Palette.Rgb(Palette.Text));
        d.Box(x - 4, 19, 8, 5, Palette.Rgb(Palette.Text), 1);
        float left = (float)SourceX(r.Start), right = (float)SourceX(r.End);
        d.Box(OutputLeft, 58, span, 38, Palette.Rgb(Palette.Raised), 4);
        d.Box(left, 58, right - left, 38, Palette.Rgb(Palette.InfoTint), 3);
        if ((Trimming ? _trimAudio : OutputTrack) is { } track)
        {
            var key = (track, (int)span, SourceLeft, SourceSpan);
            if (_peakKey != key)
            {
                _peakKey = key;
                _outputPeaks = new float[(int)span];
                for (int i = 0; i < _outputPeaks.Length; i++)
                {
                    float peak = Peak(track, SourceLeft + SourceSpan * i / span, SourceLeft + SourceSpan * (i + 1) / span);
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
        if (Trimming)
        {
            d.Box(OutputLeft, 58, Math.Max(0, left - OutputLeft), 38, 0x88101822);
            d.Box(right, 58, Math.Max(0, width - OutputRight - right), 38, 0x88101822);
            d.Box(left, 57, right - left, 2, Palette.Rgb(Palette.Primary));
            d.Box(left, 95, right - left, 2, Palette.Rgb(Palette.Primary));
            float mid = (left + right) / 2;
            if (right - left > 48)
            {
                d.Box(mid - 14, 67, 28, 20, 0xDC1D232D, 5);
                for (int i = -1; i <= 1; ++i) d.Box(mid + i * 5, 72, 2, 10, 0xFFFFFF, 1);
            }
        }
        if (Ranged || Trimming)
            foreach (float p in new[] { left, right })
            {
                d.Box(p - 5, 57, 10, 40, Palette.Rgb(Palette.Primary), 3);
                d.Box(p - 1, 71, 2, 12, Palette.Rgb(Palette.OnPrimary));
            }
        if (_outputPosition >= r.Start) d.Box((float)SourceX(_outputPosition) - 1, 57, 2, 40, Palette.Rgb(Palette.Text));
    }
}
