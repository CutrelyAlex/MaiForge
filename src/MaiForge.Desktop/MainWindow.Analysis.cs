// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MaiForge.Simai;
using Avalonia.Threading;
using SkiaSharp;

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
        if (Drafts.ContainsKey(_id)) { Error("请先修正当前难度的 Simai 错误"); return; }
        _ = CheckChart(slot, true, false);
    }

    private async Task CheckChart(AnalysisSlot slot, bool manual, bool debounce)
    {
        var scene = _scene;
        slot.Pending?.Cancel();
        using var job = slot.Pending = new CancellationTokenSource();
        string name = slot.Dynamic ? "动态" : "静态";
        try
        {
            if (manual) Info($"正在进行{name}无理检测…");
            if (debounce) await Task.Delay(140, job.Token);
            var report = await Task.Run(() => MuriAnalysis.Run(scene, !slot.Dynamic, slot.Dynamic, job.Token), job.Token);
            if (job.IsCancellationRequested || _scene != scene || Drafts.ContainsKey(_id)) return;
            slot.Report = report;
            MergeWarnings();
            if (manual) Info($"{name}检测完成   ·   {report.Issues.Length} 处提示   ·   无理 → 问题列表查看详情");
            Redraw();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception e) { if (scene == _scene) Error($"{name}无理检测失败：{e.Message}"); }
        finally { if (slot.Pending == job) slot.Pending = null; }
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
            else items[candidate.i] = candidate.issue with { Actual = hit.Actual };
        }
        _warnings = items.OrderBy(x => x.Time).ThenBy(x => x.Kind).ToArray();
        _hoverWarning = null;
        if (_locatedWarning is { } previous)
            _locatedWarning = _warnings.FirstOrDefault(x => x.Target == previous.Target && x.Kind == previous.Kind && x.Time == previous.Time);
        RefreshWarnings();
    }

    private readonly TextBlock _warningCheck = Label("✓", 15, "#74DDC5");
    private static readonly IBrush RiskBrush = Brush.Parse("#FF8596"), CautionBrush = Brush.Parse("#FFB65E");

    private void WireWarningControls(MenuItem menu)
    {
        var toggle = new MenuItem { Header = Pair(Label("显示 / 隐藏提示", 13, "#EBEDF4"), _warningCheck, "140,20"), StaysOpenOnClick = true };
        Avalonia.Automation.AutomationProperties.SetName(toggle, "显示 / 隐藏提示");
        toggle.Click += (_, _) =>
        {
            _showWarnings = !_showWarnings;
            _hoverWarning = null;
            RefreshWarnings();
            Redraw();
        };
        menu.Items.Add(toggle);
        CodePane.SizeChanged += (_, _) => FitWarningNav();
        PrevWarning.Click += (_, _) => JumpWarning(-1);
        NextWarning.Click += (_, _) => JumpWarning(1);
        WarningJump.Click += (_, _) => { if (_warnings.Length > 0) LocateWarning(_locatedWarning ?? _warnings[0]); };
        EarlierWarning.Click += (_, _) => JumpWarning(-1);
        LaterWarning.Click += (_, _) => JumpWarning(1);
        OpenWarnings.Click += (_, _) => Run(WarningList);
    }

    private void FitWarningNav()
    {
        bool compact = WarningNav.IsVisible && Bounds.Width < 1250;
        Total.IsVisible = Bounds.Width >= (WarningNav.IsVisible ? 1340 : 1240);
        Volume.Width = compact ? 55 : 84;
        VolumeText.IsVisible = !compact;
        OpenWarnings.Content = compact ? "无理" : $"无理 {_warnings.Length}";
        PrevWarning.Content = CodePane.Bounds.Width is > 0 and < 208 ? "‹" : "上一个";
        NextWarning.Content = CodePane.Bounds.Width is > 0 and < 208 ? "›" : "下一个";
    }

    private void RefreshWarnings()
    {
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
        var loc = SimaiDocument.LocateInBody(Code.Text ?? "", item.Target.Span.Start - offset);
        OpenWarnings.Foreground = _warnings.Any(w => !w.Caution) ? RiskBrush : CautionBrush;
        WarningPanel.Background = Brush.Parse(item.Caution ? "#342B21" : "#35212A");
        WarningCount.Foreground = WarningDetail.Foreground = item.Caution ? CautionBrush : RiskBrush;
        WarningCount.Text = $"{item.Severity}  {Array.IndexOf(_warnings, item) + 1}/{_warnings.Length}";
        WarningDetail.Text = $"第 {loc.Line} 行 · 第 {loc.Column} 列　{item.Kind} {item.Pad}　{item.Delta}\n{item.HandHint ?? item.Reason}";
        ToolTip.SetTip(WarningJump, $"{WarningDetail.Text}\n{item.Detail}\n{EvidenceText(item)}");
        _presenter?.SetWarnings(_warnings.OrderByDescending(w => w.Caution).SelectMany(w =>
            (w.Participants.Length > 0 ? w.Participants : new[] { w.Target, w.Source }).Distinct()
            .Select(n => new WarningSpan(n.Span.Start - offset, n.Span.Length, w.Caution, w == item))).ToArray());
    }

    private static string WarningTitle(MuriIssue x) => $"{x.Kind}   {x.Pad}    {x.Delta}";
    private static string EvidenceText(MuriIssue x)
    {
        if (x.Kind == MuriKind.多押) return $"独立计数 {x.Hands} 押　·　模拟时间 {Clock(x.Time)}";
        var text = $"期望 {Clock(x.Expected)}";
        if (x.Candidate is double estimate) text += $"　静态 {(estimate - x.Expected) * 1000:+0;-0;0} ms";
        if (x.Actual is double actual) text += $"　模拟 {Clock(actual)}（{x.Delta}）";
        return text;
    }

    private async Task WarningList()
    {
        FlushText();
        if (Drafts.ContainsKey(_id)) { Error("请先修正当前难度的 Simai 错误"); return; }
        if (_warnings.Length == 0)
        {
            string message = _staticCheck.Pending != null || _dynamicCheck.Pending != null ? "检测中，请稍后查看。" :
                _staticCheck.Report == null && _dynamicCheck.Report == null ? "当前难度尚未检测。" : "已完成的检测没有发现风险。";
            await Dialog("无理检测", [Label(message), Label("可从「无理」菜单手动运行静态或动态检测。")], "关闭");
            return;
        }
        var scene = _scene;
        var items = _warnings;
        var list = new ListBox
        {
            ItemsSource = items.Select(x => $"{Clock(x.Time)}      {WarningTitle(x)}      {x.Evidence}").ToArray(),
            MaxHeight = 240, SelectedIndex = Math.Max(0, Array.IndexOf(items, _locatedWarning))
        };
        var detail = Label("", 13);
        void Update()
        {
            if (list.SelectedIndex < 0) return;
            var x = items[list.SelectedIndex];
            var loc = x.Target.Location;
            detail.Text = $"{x.Reason}　·　原谱第 {loc.Line} 行第 {loc.Column} 列\n{x.Detail}\n{EvidenceText(x)}";
        }
        list.SelectionChanged += (_, _) => Update();
        Update();
        int choice = await Sheet($"无理提示   ·   {items.Length} 处", Section(list, detail,
            Label("时间差为触发时间减去期望时间。模拟按双手操作估算，请结合实际手顺复核。", 12)),
            ["定位音符", "关闭"], 550);
        if (choice == 1 && list.SelectedIndex >= 0 && _scene == scene) LocateWarning(items[list.SelectedIndex]);
    }

    private void JumpWarning(int direction)
    {
        FlushText();
        if (_warnings.Length == 0) { Info("当前没有可定位的无理提示"); return; }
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
        _showCode = true;
        SetPreview(false);
        _locatedWarning = item;
        RefreshWarnings();
        _hoverWarning = null;
        SelectNotes([item.Target]);
        Seek(item.Time);
        if (_assigned.TryGetValue(item.Target.Id, out int row) && (Y(row) < Top || Y(row) > Timeline.Bounds.Height))
            LaneScroll.Value += Y(row) - (Top + Timeline.Bounds.Height) / 2;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_pendingText && _locatedWarning == item) _presenter?.Reveal(item.Target.Span.Start - Chart.BodySpan.Start);
        }, DispatcherPriority.Loaded);
        Info($"{WarningTitle(item)}   ·   {item.Reason}   ·   {item.Detail}", true);
    }

    // A separate row along the bottom of the waveform keeps purple markers and tempo changes draggable.
    private MuriIssue? WarningAt(Point p)
    {
        if (!_showWarnings || _pendingText || p.X < Gutter || Math.Abs(p.Y - (Top - 8)) > 7) return null;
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
            d.Ring(new(x, Top - 8), 7, issue.Caution ? 0x50391Du : 0x43151Eu);
            d.Ring(new(x, Top - 8), 6, issue.Caution ? 0xF2A039u : 0xEB495Bu);
            d.Label("!", new(x, Top - 8), 11, 0xFFFFFF);
        }
        if (_hoverWarning is not { } item || width < Gutter + 265) return;
        float left = Math.Clamp(X(item.Time) - 130, Gutter + 2, width - 262);
        d.Box(left, Top + 3, 260, 60, 0xFC211B24, 5);
        d.Label(item.Severity + "   " + WarningTitle(item) + "   ·   " + item.Evidence, new(left + 12, Top + 15), 12, item.Caution ? 0xFFB65Eu : 0xFF9199u, SKTextAlign.Left);
        var detail = item.Detail.Length > 29 ? item.Detail[..28] + "…" : item.Detail;
        d.Label(detail, new(left + 12, Top + 33), 11, 0xF6E8E9, SKTextAlign.Left);
        d.Label($"{Clock(item.Time)}   ·   单击定位音符", new(left + 12, Top + 50), 11, 0xC9BED0, SKTextAlign.Left);
    }

    private void DrawWarningCard(Ink d, float w, float h)
    {
        if (!_showWarnings || _pendingText || _warnings.Length == 0 || w < 300 || h < 160) return;
        var item = _hoverWarning ?? (_locatedWarning != null && Math.Abs(_locatedWarning.Time - _seconds) <= .15
            ? _locatedWarning : _warnings.Where(x => Math.Abs(x.Time - _seconds) <= .15).MinBy(x => Math.Abs(x.Time - _seconds)));
        if (item == null) return;
        var p = FieldGeometry.Zone(item.Pad);
        float scale = Playfield.Scale(w, h, _display.Zoom);
        var anchor = new SKPoint(w / 2 + p.X * scale, h / 2 + p.Y * scale);
        const float width = 149, height = 56;
        bool left = p.X <= 0;
        float x = left ? 10 : w - width - 10;
        float y = Math.Clamp(anchor.Y - height / 2, left ? 10 : Math.Min(86, h - height - 10), h - height - 10);
        if (anchor.X > x - 8 && anchor.X < x + width + 8) y = anchor.Y > h / 2 ? (left ? 10 : 82) : h - height - 10;
        var edge = new SKPoint(left ? x + width : x, y + height / 2);
        uint accent = item.Caution ? 0xFFB65Eu : 0xFF7E8Au;
        d.Line(anchor, edge, accent, 1.4f);
        d.Ring(anchor, 6, 0x3F1924);
        d.Ring(anchor, 4, accent);
        d.Box(x, y, width, height, item.Caution ? 0xF12E251Au : 0xF1261B25u, 6);
        d.Box(x, y + 7, 3, height - 14, accent, 1);
        d.Label($"{item.Severity}  {item.Kind}  {item.Delta}", new(x + 10, y + 16), 11, accent, SKTextAlign.Left);
        d.Label(item.Pad + " · " + item.Reason, new(x + 10, y + 37), 11, 0xFFEAF0, SKTextAlign.Left);
    }
}
