// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MaiForge.Simai;
using Avalonia.Threading;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed class AnalysisSlot(bool dynamicCheck)
    {
        public bool Dynamic { get; } = dynamicCheck;
        public CancellationTokenSource? Pending;
        public MuriReport? Report;
        public void Clear()
        {
            Pending?.Cancel();
            Pending = null;
            Report = null;
        }
    }
    private readonly AnalysisSlot _staticCheck = new(false), _dynamicCheck = new(true);
    private MuriIssue[] _warnings = [];
    private MuriIssue? _hoverWarning, _locatedWarning;
    private bool _showWarnings = true;

    private void ClearAnalysis()
    {
        _staticCheck.Clear();
        _dynamicCheck.Clear();
        _warnings = [];
        _hoverWarning = _locatedWarning = null;
        RefreshWarnings();
    }

    private void AnalyzeOn(CheckTiming trigger)
    {
        if (trigger == CheckTiming.Edit) ClearAnalysis();
        if (_pendingText || Drafts.ContainsKey(_id)) return;
        if (_settings.Static >= trigger) _ = CheckChart(_staticCheck, false, trigger == CheckTiming.Edit);
        if (_settings.Dynamic >= trigger) _ = CheckChart(_dynamicCheck, false, trigger == CheckTiming.Edit);
    }

    private void ManualCheck(AnalysisSlot slot)
    {
        FlushText();
        if (Drafts.ContainsKey(_id)) { Error(Tr("请先修正当前难度的 Simai 错误")); return; }
        _ = CheckChart(slot, true, false);
    }

    private void RefreshAnalysisLimits()
    {
        var active = new[] { _staticCheck, _dynamicCheck }.Where(s => s.Pending != null || s.Report != null).ToArray();
        if (active.Length == 0) return;
        foreach (var slot in active) slot.Clear();
        MergeWarnings();
        Redraw();
        if (_pendingText || Drafts.ContainsKey(_id)) return;
        foreach (var slot in active) _ = CheckChart(slot, false, false);
    }

    private async Task CheckChart(AnalysisSlot slot, bool manual, bool debounce)
    {
        var scene = _scene;
        slot.Pending?.Cancel();
        using var job = slot.Pending = new CancellationTokenSource();
        RefreshWarningList();
        string name = slot.Dynamic ? Tr("动态") : Tr("静态");
        var limits = _settings.Reach;
        try
        {
            if (manual) Info(Fmt($"正在进行{name}无理检测…"));
            if (debounce) await Task.Delay(140, job.Token);
            var report = await Task.Run(() => MuriAnalysis.Run(scene, !slot.Dynamic, slot.Dynamic, job.Token, limits), job.Token);
            if (job.IsCancellationRequested || _scene != scene || Drafts.ContainsKey(_id)) return;
            slot.Report = report;
            MergeWarnings();
            if (manual) Info(Fmt($"{name}检测完成   ·   {report.Issues.Length} 处提示   ·   无理 → 问题列表查看详情"));
            Redraw();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception e) { if (scene == _scene) Error(Fmt($"{name}无理检测失败：{e.Message}")); }
        finally
        {
            if (slot.Pending == job) { slot.Pending = null; RefreshWarningList(); }
        }
    }

    private void MergeWarnings()
    {
        var items = new List<MuriIssue>(_staticCheck.Report?.Issues ?? []);
        var index = items.Select((issue, i) => (issue, i)).ToLookup(x => (x.issue.Kind, x.issue.Target.Id, x.issue.Source.Id, x.issue.Pad));
        foreach (var hit in _dynamicCheck.Report?.Issues ?? [])
        {
            var candidate = index[(hit.Kind, hit.Target.Id, hit.Source.Id, hit.Pad)]
                .FirstOrDefault(x => Math.Abs(x.issue.Candidate!.Value - hit.Actual!.Value) < .006);
            if (candidate.issue == null) items.Add(hit);
            else items[candidate.i] = candidate.issue with
            {
                Actual = hit.Actual,
                Severe = hit.Severe,
                Informational = candidate.issue.Informational || hit.Informational,
                Hint = hit.Hint ?? candidate.issue.Hint,
                ReachRisk = candidate.issue.ReachRisk || hit.ReachRisk,
                Participants = hit.Participants.Length > 0 ? hit.Participants : candidate.issue.Participants
            };
        }
        _warnings = items.OrderBy(x => x.Time).ThenBy(x => x.Kind).ToArray();
        _hoverWarning = null;
        if (_locatedWarning is { } previous)
            _locatedWarning = _warnings.FirstOrDefault(x => x.Target == previous.Target && x.Kind == previous.Kind && x.Time == previous.Time);
        RefreshWarnings();
    }

    private TextBlock _warningCheck = null!;
    private static readonly IBrush RiskBrush = Palette.Danger, CautionBrush = Palette.Warning,
        InformationBrush = Palette.Info;

    private void BuildWarningMenu(MenuItem menu)
    {
        var toggle = CheckMenuItem(Tr("显示 / 隐藏提示"), out _warningCheck);
        _warningCheck.IsVisible = _showWarnings;
        toggle.Click += (_, _) =>
        {
            _showWarnings = !_showWarnings;
            _hoverWarning = null;
            RefreshWarnings();
            Redraw();
        };
        menu.Items.Add(toggle);
    }

    private void WireWarningControls()
    {
        CodePane.SizeChanged += (_, _) => FitWarningNav();
        PrevWarning.Click += (_, _) => StepWarningPanel(-1);
        NextWarning.Click += (_, _) => StepWarningPanel(1);
        WarningJump.Click += (_, _) => { if (_warnings.Length > 0) LocateWarning(_locatedWarning ?? _warnings[0]); };
        EarlierWarning.Click += (_, _) => JumpWarning(-1);
        LaterWarning.Click += (_, _) => JumpWarning(1);
        OpenWarnings.Click += (_, _) => Guard(WarningList);
    }

    private void FitWarningNav()
    {
        double width = TransportBar.Bounds.Width;
        bool compact = width < 1020 || WarningNav.IsVisible && width < 1250;
        Total.IsVisible = width >= (WarningNav.IsVisible ? 1340 : 1240);
        bool tight = WarningNav.IsVisible && width < 1020;
        PlaybackButtons.Spacing = tight ? 1 : 3;
        SoundButtons.Spacing = tight ? 1 : 5;
        Less.Width = More.Width = tight ? 24 : 30;
        Volume.Width = tight ? 45 : compact ? 55 : 84;
        VolumeText.IsVisible = !compact;
        OpenWarnings.Content = compact ? Tr("无理") : Fmt($"无理 {_warnings.Length}");
        bool narrow = CodePane.Bounds.Width is > 0 and < 222;
        PrevError.Content = PrevWarning.Content = narrow ? "‹" : Tr("上一个");
        NextError.Content = NextWarning.Content = narrow ? "›" : Tr("下一个");
    }

    private void RefreshWarnings()
    {
        RefreshWarningList();
        _warningCheck.IsVisible = _showWarnings;
        bool show = _showWarnings && !_pendingText && _draftAnalysis == null && _warnings.Length > 0;
        WarningNav.IsVisible = WarningPanel.IsVisible = show;
        FitWarningNav();
        if (!show)
        {
            _presenter?.SetWarnings([]);
            return;
        }
        var item = _locatedWarning ?? _warnings[0];
        int offset = Chart.BodySpan.Start;
        var loc = Code.Document.GetLocation(Math.Clamp(item.Target.Span.Start - offset, 0, Code.Document.TextLength));
        OpenWarnings.Foreground = _warnings.Any(w => !w.Caution && !w.Informational) ? RiskBrush :
            _warnings.Any(w => w.Caution) ? CautionBrush : InformationBrush;
        WarningPanel.Background = item.Informational ? Palette.InfoTint : item.Caution ? Palette.WarningTint : Palette.DangerTint;
        WarningChevron.Foreground = WarningCount.Foreground = WarningDetail.Foreground = item.Informational ? InformationBrush :
            item.Caution ? CautionBrush : RiskBrush;
        WarningCount.Text = $"{item.Severity}  {Array.IndexOf(_warnings, item) + 1}/{_warnings.Length}";
        string detail = Fmt($"第 {loc.Line} 行 · 第 {loc.Column} 列　{item.KindLabel} {item.Pad}　{item.Delta}\n{item.HandHint ?? item.Reason}");
        if (item.Informational)
        {
            string action = item.SwipeRoute == null ? item.KindLabel : Tr("快速横扫");
            string location = Fmt($"第 {loc.Line} 行 · 第 {loc.Column} 列　{action}");
            string instruction = item.MovementRoute == null ? item.HandHint ?? item.Reason : $"{item.MovementRoute}  ·  {item.Delta}";
            WarningDetail.Text = $"{location}\n{instruction}";
            detail = $"{location}\n{item.HandHint ?? item.Reason}";
        }
        else WarningDetail.Text = detail;
        ToolTip.SetTip(WarningJump, item.Brush == null ? $"{detail}\n{item.Detail}\n{EvidenceText(item)}" :
            $"{item.Explanation}\n{item.Detail}\n{EvidenceText(item)}");
        _presenter?.SetWarnings(_warnings.OrderByDescending(w => w.Informational).ThenByDescending(w => w.Caution).SelectMany(w =>
            (w.Participants.Length > 0 ? w.Participants : new[] { w.Target, w.Source }).Distinct()
            .Select(n => new WarningSpan(n.Span.Start - offset, n.Span.Length, w.Caution, w == item, w.Informational))).ToArray());
    }

    private static string WarningTitle(MuriIssue x) => $"{x.KindLabel}   {x.Pad}    {x.Delta}";
    internal static string EvidenceText(MuriIssue x)
    {
        if (x.Informational && x.Kind == MuriKind.多押) return Clock(x.Actual ?? x.Time);
        if (x.ReachRisk || x.Hint != null && x.Kind == MuriKind.多押) return Fmt($"{x.Delta}　·　模拟时间 {Clock(x.Actual ?? x.Time)}");
        if (x.Kind == MuriKind.多押) return Fmt($"独立计数 {x.Hands} 押　·　模拟时间 {Clock(x.Actual ?? x.Time)}");
        var text = Fmt($"期望 {Clock(x.Expected)}");
        if (x.Candidate is double estimate) text += Fmt($"　静态 {(estimate - x.Expected) * 1000:+0;-0;0} ms");
        if (x.Actual is double actual) text += Fmt($"　模拟 {Clock(actual)}（{x.Delta}）");
        return text;
    }

    private WarningWindow? _warningWindow;

    private void WarningList()
    {
        FlushText();
        if (_warningWindow == null)
        {
            var window = _warningWindow = new WarningWindow { ShowActivated = ShowActivated };
            window.Locate += item =>
            {
                if (!_busy && !_pendingText && _warnings.Contains(item)) Guard(() => LocateWarning(item));
            };
            window.Check += dynamicCheck =>
            {
                if (!_busy) Guard(() => ManualCheck(dynamicCheck ? _dynamicCheck : _staticCheck));
            };
            window.Closed += (_, _) => _warningWindow = null;
            // Keep the centre of the judgement ring visible and let the user move the list to another display.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = this.PointToScreen(new Point(Math.Max(0, Bounds.Width - window.Width - 14), 78));
            window.Show(this);
        }
        else _warningWindow.Activate();
        RefreshWarningList();
    }

    private void RefreshWarningList()
    {
        if (_warningWindow == null) return;
        bool ready = !_pendingText && _draftAnalysis == null && !Drafts.ContainsKey(_id);
        string status = _pendingText ? Tr("正在解析 Simai…") :
            !ready ? Tr("请先修正当前难度的 Simai 错误") :
            _staticCheck.Pending != null || _dynamicCheck.Pending != null ? Tr("检测中…") :
            _staticCheck.Report == null && _dynamicCheck.Report == null ? Tr("当前难度尚未检测") : Tr("已完成的检测没有发现风险");
        _warningWindow.Refresh(Difficulty(_id), ready ? _warnings : [], ready ? _locatedWarning : null, status, ready);
    }

    private void StepWarningPanel(int direction)
    {
        if (_warnings.Length == 0) return;
        int index = Math.Max(0, Array.IndexOf(_warnings, _locatedWarning));
        LocateWarning(_warnings[(index + direction + _warnings.Length) % _warnings.Length]);
    }

    private void JumpWarning(int direction)
    {
        FlushText();
        if (_warnings.Length == 0) { Info(Tr("当前没有可定位的无理提示")); return; }
        int i = _locatedWarning != null && Math.Abs(_seconds - _locatedWarning.Time) < .001
            ? Array.IndexOf(_warnings, _locatedWarning) : -1;
        if (i >= 0) i = (i + direction + _warnings.Length) % _warnings.Length;
        else i = direction > 0 ? Array.FindIndex(_warnings, x => x.Time > _seconds + .001) :
            Array.FindLastIndex(_warnings, x => x.Time < _seconds - .001);
        LocateWarning(_warnings[i >= 0 ? i : direction > 0 ? 0 : _warnings.Length - 1]);
    }

    private void LocateWarning(MuriIssue item)
    {
        if (_pendingText || Drafts.ContainsKey(_id) || _scene.Chart != Chart) return;
        if (_transport.Running) Pause();
        if (_full) ToggleFull();
        TempoPopup.IsVisible = false;
        _showCode = _showTimeline = true;
        SetPreview(false);
        _locatedWarning = item;
        RefreshWarnings();
        _hoverWarning = null;
        Field.Focus();
        SelectNotes([item.Target]);
        Seek(item.Time);

        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingText || _locatedWarning != item) return;
            if (_assigned.TryGetValue(item.Target.Id, out int row) && (Y(row) < Top || Y(row) > Timeline.Bounds.Height))
                LaneScroll.Value += Y(row) - (Top + Timeline.Bounds.Height) / 2;
            _presenter?.Reveal(item.Target.Span.Start - Chart.BodySpan.Start);
        }, DispatcherPriority.Loaded);
        Info($"{WarningTitle(item)}   ·   {item.Reason}   ·   {item.Detail}", true);
    }

    // A separate row along the bottom of the waveform keeps purple markers and tempo changes draggable.
    private MuriIssue? WarningAt(Point p)
    {
        if (!_showWarnings || _pendingText || p.X < Gutter || Math.Abs(p.Y - (AudioBottom - 8)) > 7) return null;
        return _warnings.Where(x => Math.Abs(X(x.Time) - p.X) <= 8).MinBy(x => Math.Abs(X(x.Time) - p.X));
    }

    private void HoverWarning(MuriIssue? issue)
    {
        if (_hoverWarning == issue) return;
        _hoverWarning = issue;
        Redraw();
    }

    private void DrawWarnings(Ink d, float width)
    {
        if (!_showWarnings || _pendingText || _warnings.Length == 0) return;
        foreach (var issue in _warnings)
        {
            float x = X(issue.Time);
            if (x < Gutter || x > width) continue;
            uint noteAccent = issue.Informational ? 0x83CFFFu : issue.Caution ? 0xF2A039u : 0xEB495Bu;
            uint fill = issue.Informational ? 0x40304455u : issue.Caution ? 0x50391Du : 0x43151Eu;
            d.Ring(new(x, AudioBottom - 8), 7, fill);
            d.Ring(new(x, AudioBottom - 8), 6, noteAccent);
            d.Label(issue.Informational ? "i" : "!", new(x, AudioBottom - 8), 11, 0xFFFFFF);
        }
        if (_hoverWarning is not { } item || width < Gutter + 265) return;
        float left = Math.Clamp(X(item.Time) - 130, Gutter + 2, width - 262);
        d.Box(left, Top + 3, 260, 60, 0xFC211B24, 5);
        uint accent = item.Informational ? 0x83CFFFu : item.Caution ? 0xFFB65Eu : 0xFF9199u;
        d.Label(item.Informational ? item.Severity + "   " + WarningTitle(item) : item.Severity + "   " + WarningTitle(item) + "   ·   " + item.Evidence, new(left + 12, Top + 15), 12, accent, SKTextAlign.Left);
        var detail = item.Brush != null ? item.Reason : item.MovementRoute ?? item.Detail;
        if (detail.Length > 29) detail = detail[..28] + "…";
        d.Label(detail, new(left + 12, Top + 33), 11, 0xF6E8E9, SKTextAlign.Left);
        d.Label(Fmt($"{Clock(item.Time)}   ·   单击定位音符"), new(left + 12, Top + 50), 11, 0xC9BED0, SKTextAlign.Left);
    }

    private void DrawWarningCard(Ink d, float w, float h)
    {
        if (!_showWarnings || _pendingText || _warnings.Length == 0 || w < 300 || h < 160) return;
        var item = _hoverWarning ?? (_locatedWarning != null && Math.Abs(_locatedWarning.Time - _seconds) <= .15
            ? _locatedWarning : _warnings.Where(x => Math.Abs(x.Time - _seconds) <= .15).MinBy(x => Math.Abs(x.Time - _seconds)));
        if (item == null) return;
        var p = FieldGeometry.Zone(item.Pad);
        float scale = _display.FieldScale(w, h, _scene.Alpha != null);
        var pose = _scene.Alpha?.Frame(_seconds);
        if (pose.HasValue)
        {
            scale *= pose.Value.Scale;
            p = SKMatrix.CreateRotationDegrees(-pose.Value.Rotation).MapPoint(p);
        }
        var anchor = new SKPoint(w / 2 + p.X * scale + (pose?.X ?? 0) * w, h / 2 + p.Y * scale - (pose?.Y ?? 0) * h);
        string title = $"{item.Severity}  {item.KindLabel}  {item.Delta}";
        string text = item.Informational ? item.MovementRoute ?? item.HandHint ?? item.Reason : item.Pad + " · " + item.Reason;
        float width = Math.Clamp(Math.Max(d.TextWidth(title, 11), d.TextWidth(text, 11)) + 22, 149, Math.Min(260, w - 24));
        string Fit(string value)
        {
            if (d.TextWidth(value, 11) <= width - 20) return value;
            while (value.Length > 0 && d.TextWidth(value + "…", 11) > width - 20) value = value[..^1];
            return value + "…";
        }
        const float height = 56;
        bool left = p.X <= 0;
        float x = left ? 10 : w - width - 10;
        float y = Math.Clamp(anchor.Y - height / 2, left ? 10 : Math.Min(86, h - height - 10), h - height - 10);
        if (anchor.X > x - 8 && anchor.X < x + width + 8) y = anchor.Y > h / 2 ? (left ? 10 : 82) : h - height - 10;
        var edge = new SKPoint(left ? x + width : x, y + height / 2);
        uint accent = item.Informational ? 0x83CFFFu : item.Caution ? 0xFFB65Eu : 0xFF7E8Au;
        d.Line(anchor, edge, accent, 1.4f);
        d.Ring(anchor, 6, 0x3F1924);
        d.Ring(anchor, 4, accent);
        d.Box(x, y, width, height, item.Informational ? 0xF1212D39u : item.Caution ? 0xF12E251Au : 0xF1261B25u, 6);
        d.Box(x, y + 7, 3, height - 14, accent, 1);
        d.Label(Fit(title), new(x + 10, y + 16), 11, accent, SKTextAlign.Left);
        d.Label(Fit(text), new(x + 10, y + 37), 11, 0xFFEAF0, SKTextAlign.Left);
    }
}
