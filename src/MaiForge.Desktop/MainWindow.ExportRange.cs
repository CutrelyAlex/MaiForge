// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private int _rangeMode;
    private string _customStart = "", _customEnd = "";
    private double? _auditionEnd;
    private ExportRange? _band;

    private static double ParseExportTime(string value)
    {
        var parts = value.Trim().Replace('−', '-').Split(':');
        if (parts.Length == 1 && TryNumber(parts[0], out var seconds)) return (double)seconds;
        if (parts.Length == 2 && int.TryParse(parts[0], out int mins) && TryNumber(parts[1], out var tail) && tail is >= 0 and < 60)
            return mins * 60d + (parts[0].StartsWith('-') ? -1 : 1) * (double)tail;
        throw new ArgumentException(Tr("请输入秒数或 分:秒.毫秒。"));
    }

    private ExportRange ResolveRange() => _rangeMode switch
    {
        1 => ExportRange.Selection(Selection, Duration),
        2 => _loopB > _loopA ? new(_loopA, _loopB) : throw new InvalidOperationException(Tr("请先设置 A/B 区间。")),
        3 => CustomRange(),
        _ => ExportRange.Whole(_scene, _track)
    };

    private ExportRange CustomRange()
    {
        var range = new ExportRange(ParseExportTime(_customStart), ParseExportTime(_customEnd));
        if (range.First < Math.Round(StartTime * AudioTrack.Rate) ||
            _pendingAudio == null && range.Limit > Math.Round(Duration * AudioTrack.Rate))
            throw new ArgumentException(Tr("区间超出工程时长。"));
        return range;
    }

    private static string RangeTime(double time) => Num(Math.Round((decimal)time, 6));

    private void SetExportRange(double start, double end)
    {
        StopAudition();
        _rangeMode = 3;
        _customStart = RangeTime(start);
        _customEnd = RangeTime(end);
        _exportError = null;
        _refreshExport?.Invoke();
        Timeline.InvalidateVisual();
    }

    private Action BuildRangeControls(StackPanel body, Button audition, Action changed)
    {
        var choice = Choice([Tr("整曲"), Tr("当前选区"), Tr("A/B 区间"), Tr("自定义")], _rangeMode);
        var row = Pair(Label(Tr("范围")), choice, "58,*");
        ToolTip.SetTip(choice, Tr("当前选区包含完整尾部，并保留 0.25 秒尾音。可拖动波形上的两端调整范围。"));
        body.Children.Add(row);
        var from = new TextBox();
        var to = new TextBox();
        bool syncing = false;
        Control Endpoint(TextBox box, bool start)
        {
            var title = start ? Tr("开始") : Tr("结束");
            box.FontSize = 12;
            box.Padding = new Thickness(5, 3);
            box.PlaceholderText = title;
            Avalonia.Automation.AutomationProperties.SetName(box, title);
            ToolTip.SetTip(box, title + "   ·   " + Tr("秒数或 分:秒.毫秒"));
            box.TextChanging += (_, _) =>
            {
                if (syncing || _rangeMode != 3 || !box.IsAttachedToVisualTree()) return;
                if (start) _customStart = box.Text ?? "";
                else _customEnd = box.Text ?? "";
                StopAudition();
                changed();
            };
            var set = Btn(start ? "↤" : "↦", () =>
            {
                var range = _band ?? ExportRange.Whole(_scene, _track);
                if (_rangeMode == 3)
                {
                    if (start) _customStart = RangeTime(_seconds);
                    else _customEnd = RangeTime(_seconds);
                    StopAudition();
                    changed();
                }
                else SetExportRange(start ? _seconds : range.Start, start ? range.End : _seconds);
            });
            string hint = start ? Tr("以播放头为起点") : Tr("以播放头为终点");
            ToolTip.SetTip(set, hint);
            Avalonia.Automation.AutomationProperties.SetName(set, hint);
            return Pair(box, set, "*,27");
        }
        var times = Pair(Endpoint(from, true), Endpoint(to, false));
        body.Children.Add(times);
        choice.SelectionChanged += (_, _) =>
        {
            if (syncing || choice.SelectedIndex < 0) return;
            var mode = choice.SelectedIndex;
            StopAudition();
            if (mode == 3 && (_rangeMode != 0 || _customStart.Length == 0))
            {
                var source = _band ?? ExportRange.Whole(_scene, _track);
                _customStart = RangeTime(source.Start);
                _customEnd = RangeTime(source.End);
            }
            _rangeMode = mode;
            changed();
        };
        return () =>
        {
            syncing = true;
            choice.SelectedIndex = _rangeMode;
            times.IsVisible = _rangeMode != 0;
            from.IsReadOnly = to.IsReadOnly = _rangeMode != 3;
            audition.Content = _auditionEnd == null ? Tr("试听区间") : Tr("停止");
            try { _band = ResolveRange(); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { _band = null; }
            audition.IsEnabled = _band.HasValue;
            string a = _rangeMode == 3 ? _customStart : _band is { } first ? Clock(first.Start) : "";
            string b = _rangeMode == 3 ? _customEnd : _band is { } last ? Clock(last.End) : "";
            if (from.Text != a) from.Text = a;
            if (to.Text != b) to.Text = b;
            syncing = false;
        };
    }

    private void StopAudition()
    {
        if (_auditionEnd != null) Pause();
    }

    private async Task Audition()
    {
        if (_auditionEnd != null) { Pause(); return; }
        CheckDrafts();
        if (Record.IsChecked == true) throw new InvalidOperationException(Tr("请先结束实时录入。"));
        if (_pendingAudio != null)
        {
            await RequireMedia(MediaFeature.Audio);
            _track = await AudioTrack.Load(_pendingAudio, _components.Tool);
            _pendingAudio = null;
            RefreshHeader();
        }
        var range = ResolveRange();
        Pause();
        _seconds = range.Start;
        _auditionEnd = range.End;
        var warning = _transport.Start(_seconds, 1, _track, Chart, OutputMix ?? ExportRange.Original, false, 0,
            0, 0, _meter, range.Limit);
        if (warning != null) Error(warning);
        PlaySymbol.IsVisible = false;
        PauseSymbol.IsVisible = true;
        _timer.Start();
        _refreshExport?.Invoke();
        UpdateCursor();
    }

    private bool HasExportFrame => ExportPane.IsVisible && _exportTab is 1 or 3 or 4;

    // Draw, hit testing and clean preview all use the same centered crop.
    private SKRect FieldFrame(float w, float h)
    {
        if (!HasExportFrame) return SKRect.Create(w, h);
        var (width, height) = OutputSize;
        float scale = Math.Min(w / width, h / height);
        return SKRect.Create((w - width * scale) / 2, (h - height * scale) / 2, width * scale, height * scale);
    }

    private bool ShowBand => ExportPane.IsVisible && _exportTab is >= 1 and <= 3 && _rangeMode > 0 && _band.HasValue;
    private Drag? RangeHandle(Point p)
    {
        if (!ShowBand || p.X < Gutter || p.Y < Ruler || p.Y >= AudioBottom) return null;
        var range = _band!.Value;
        double a = Math.Abs(X(range.Start) - p.X), b = Math.Abs(X(range.End) - p.X);
        return Math.Min(a, b) <= 8 ? a < b ? Drag.InPoint : Drag.OutPoint : null;
    }

    private ExportRange AdjustRange(Gesture g, ExportRange range)
    {
        double time = g.ToTime(g.To.X);
        return g.Mode == Drag.InPoint
            ? new(Math.Min(range.End - .001, Math.Max(StartTime, time)), range.End)
            : new(range.Start, Math.Max(range.Start + .001, Math.Min(Duration, time)));
    }

    private void DrawExportBand(Ink ink, float height)
    {
        if (!ShowBand || _band is not { } range) return;
        if (_gesture is { Mode: Drag.InPoint or Drag.OutPoint } gesture) range = AdjustRange(gesture, range);
        float left = X(range.Start), right = X(range.End);
        const uint color = 0xFFBF72;
        ink.Box(left, Ruler, right - left, height - Ruler, 0x13FFB561);
        ink.Box(left, AudioBottom - 3, right - left, 3, color);
        foreach (float x in new[] { left, right })
        {
            ink.Line(new(x, Ruler), new(x, height), color, 1.3f);
            ink.Box(x - 5, AudioBottom - 18, 10, 18, color, 2);
            ink.Line(new(x, AudioBottom - 14), new(x, AudioBottom - 5), 0x483828, 1.5f);
        }
    }

    private bool ShareMenu(Point point)
    {
        if (point.X < Gutter || point.Y < Ruler || point.Y >= AudioBottom) return false;
        double time = Time(point.X);
        ExportRange range;
        if (ShowBand && _band is { } band && time >= band.Start && time < band.End) range = band;
        else if (Selection.Length != 0 && ExportRange.Selection(Selection, Duration) is var selected &&
            time >= selected.Start && time < selected.End) range = selected;
        else if (_loopB > _loopA && time >= _loopA && time < _loopB) range = new(_loopA, _loopB);
        else return false;
        var editor = _editor;
        long revision = editor.Revision;
        var difficulty = _id;
        var item = new MenuItem { Header = Tr("复制选段为 GIF") };
        item.Click += (_, _) => Run(async () =>
        {
            if (_editor != editor || revision != editor.Revision || difficulty != _id) throw new OperationCanceledException();
            string folder = Path.Combine(LocalMedia.Root, "GIF");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"MaiForge-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.gif");
            await SubmitExport(path, new(ExportKind.Gif, 480, 270, 24, Range: range, CopyGif: true));
        });
        var menu = new ContextMenu();
        menu.Items.Add(item);
        menu.Open(Timeline);
        return true;
    }
}
