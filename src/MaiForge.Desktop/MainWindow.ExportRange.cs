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

    private bool HasLoopRange => _loopA >= StartTime && _loopB <= Duration &&
        Math.Round(_loopB * AudioTrack.Rate) > Math.Round(_loopA * AudioTrack.Rate);

    private ExportRange ResolveRange() => (BatchVideo ? 0 : _rangeMode) switch
    {
        1 when Selection.Length > 0 => ExportRange.Selection(Selection, Duration),
        2 => HasLoopRange ? new(_loopA, _loopB) : throw new InvalidOperationException(Tr("请先设置 A/B 区间。")),
        3 => CustomRange(),
        _ => ExportRange.Whole(OutputScene, OutputTrack)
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
        OutputTimeline.InvalidateVisual();
    }

    private Action BuildRangeControls(StackPanel body, Action changed)
    {
        var choice = Options([Tr("整曲"), Tr("当前选区"), Tr("A/B 区间"), Tr("自定义")], _rangeMode, SwitchRange);
        ToolTip.SetTip(choice, Tr("当前选区包含完整尾部，并保留 0.25 秒尾音。可拖动波形上的两端调整范围。"));
        ToolTip.SetTip(choice.Children[1], Tr("未选择音符时使用全曲，可拖动波形两端调整。"));
        ToolTip.SetTip(choice.Children[2], Tr("在制谱时间轴设置 A 和 B 后可用。"));
        body.Children.Add(choice);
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
                double at = Math.Max(_outputPosition, _band?.Start ?? StartTime);
                if (_rangeMode == 3)
                {
                    if (start) _customStart = RangeTime(at);
                    else _customEnd = RangeTime(at);
                    StopAudition();
                    changed();
                }
                else SetExportRange(start ? at : range.Start, start ? range.End : at);
            });
            string hint = start ? Tr("以播放头为起点") : Tr("以播放头为终点");
            ToolTip.SetTip(set, hint);
            Avalonia.Automation.AutomationProperties.SetName(set, hint);
            return Pair(box, set, "*,27");
        }
        var times = Pair(Endpoint(from, true), Endpoint(to, false));
        body.Children.Add(times);
        void SwitchRange(int mode)
        {
            StopAudition();
            if (mode == 3 && (_rangeMode != 0 || _customStart.Length == 0))
            {
                var source = _band ?? ExportRange.Whole(_scene, _track);
                _customStart = RangeTime(source.Start);
                _customEnd = RangeTime(source.End);
            }
            bool switchLead = (_rangeMode == 0) != (mode == 0);
            _rangeMode = mode;
            if (switchLead) _band = null;
            changed();
        }
        return () =>
        {
            syncing = true;
            choice.Children[2].IsEnabled = HasLoopRange;
            if (!HasLoopRange && _rangeMode == 2) _rangeMode = 0;
            SelectOption(choice, _rangeMode);
            times.IsVisible = _rangeMode != 0;
            from.IsReadOnly = to.IsReadOnly = _rangeMode != 3;
            SyncOutputRange();
            string a = _rangeMode == 3 ? _customStart : _band is { } first ? Clock(first.Start) : "";
            string b = _rangeMode == 3 ? _customEnd : _band is { } last ? Clock(last.End) : "";
            if (from.Text != a) from.Text = a;
            if (to.Text != b) to.Text = b;
            syncing = false;
        };
    }

    private void StopAudition()
    {
        if (_auditionEnd != null || _alphaStop != null) Pause();
    }

    private async Task Audition()
    {
        DeferPreRender();
        if (_auditionEnd != null || _alphaStop != null) { Pause(); return; }
        if (Trimming)
        {
            if (_trim is not { } cut) return;
            if (_outputPosition >= cut.Range.End || _outputPosition < OutputStart) _outputPosition = OutputStart;
            _auditionEnd = cut.Range.End;
            var error = _transport.Start(_outputPosition, 1, _trimAudio, Chart, ExportRange.Original, false, 0,
                0, 0, _meter, trim: cut);
            if (error != null) Error(error);
            _timer.Start();
            UpdateOutput();
            return;
        }
        if (BatchVideo && _batchPreview == null) return;
        if (!BatchVideo)
        {
            if ((MovieView || IsGif) && Doc.MajdataAlpha) FlushText();
            else CheckDrafts();
        }
        if (Record.IsChecked == true) throw new InvalidOperationException(Tr("请先结束实时录入。"));
        if ((MovieView || IsGif) && OutputDocument.MajdataAlpha)
        {
            SyncOutputRange();
            var selection = _band ?? ResolveRange();
            var start = _outputPosition >= selection.End ? selection.Start : Math.Max(_outputPosition, selection.Start);
            if (AlphaComponent.Current == null) { await ShowPreferences(3); if (AlphaComponent.Current == null) return; }
            StartAlpha(false, start, selection.End);
            return;
        }
        if (!BatchVideo && _pendingVideo != null && !_editor.Video.Hidden)
        {
            await RequireMedia(MediaFeature.Video);
            await SetVideo(_pendingVideo);
        }
        if (!BatchVideo && !IsGif && _pendingAudio != null)
        {
            await RequireMedia(MediaFeature.Audio);
            _track = await AudioTrack.Load(_pendingAudio, _components.Tool);
            _pendingAudio = null;
            RefreshHeader();
        }
        SyncOutputRange();
        var range = _band ?? ResolveRange();
        if (_outputPosition >= range.End || _outputPosition < OutputStart) _outputPosition = OutputStart;
        _auditionEnd = range.End;
        var warning = _transport.Start(_outputPosition, 1, IsGif ? null : OutputTrack, OutputScene.Chart, FinalMix, false, 0,
            0, 0, _meter, range.Limit, OutputIntro, range.First, OutputLead, UseClock ? ClockCues.For(OutputDocument, OutputScene.Chart) : default);
        if (warning != null) Error(warning);
        _timer.Start();
        UpdateOutput();
    }

    private bool OutputView => _preview || ExportPane.IsVisible;
    private bool MovieView => ExportPane.IsVisible ? _exportTab == 1 : _preview;
    private bool IsGif => ExportPane.IsVisible && _exportTab == 3;
    private bool HasExportFrame => OutputView;
    private (int Width, int Height) OutputFrameSize => MovieView ? Resolutions[_videoSize] : OutputSize;
    private SoundMix FinalMix => IsGif || !MovieView && _exportTab != 2 ? ExportRange.Original : OutputMix ?? ExportRange.Original;

    // Draw, hit testing and clean preview all use the same centered crop.
    private SKRect FieldFrame(float w, float h)
    {
        if (!HasExportFrame) return SKRect.Create(w, h);
        var (width, height) = OutputFrameSize;
        float scale = Math.Min(w / width, h / height);
        return SKRect.Create((w - width * scale) / 2, (h - height * scale) / 2, width * scale, height * scale);
    }

    private bool ShareMenu(Point point)
    {
        if (point.X < Gutter || point.Y < Ruler || point.Y >= AudioBottom) return false;
        double time = Time(point.X);
        ExportRange range;
        if (Selection.Length != 0 && ExportRange.Selection(Selection, Duration) is var selected &&
            time >= selected.Start && time < selected.End) range = selected;
        else if (_loopB > _loopA && time >= _loopA && time < _loopB) range = new(_loopA, _loopB);
        else return false;
        return OpenShareMenu(Timeline, range);
    }

    private bool OpenShareMenu(Control host, ExportRange range)
    {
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
        menu.Open(host);
        return true;
    }
}
