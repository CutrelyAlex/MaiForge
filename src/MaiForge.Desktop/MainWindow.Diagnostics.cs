// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private DraftAnalysis? _draftAnalysis;
    private string _draftFailure = Tr("请检查谱面正文。");
    private int _issueIndex;

    // Preserve each fold across reparses without making a collapsed warning hide a new syntax error.
    private void WireDiagnosticFolds()
    {
        void Wire(Button header, PathIcon chevron, Button details, string name)
        {
            void Update()
            {
                chevron.RenderTransform = new RotateTransform(details.IsVisible ? 0 : -90);
                string action = (details.IsVisible ? Tr("收起") : Tr("展开")) + Tr(name);
                AutomationProperties.SetName(header, action);
                ToolTip.SetTip(header, action);
            }
            header.Click += (_, _) =>
            {
                details.IsVisible = !details.IsVisible;
                Update();
            };
            _refreshLanguage += Update;
            Update();
        }
        Wire(FoldError, ErrorChevron, ErrorJump, "错误详情");
        Wire(FoldWarning, WarningChevron, WarningJump, "无理详情");
    }

    private void AnalyzeDraft(string? body, bool first, DraftAnalysis? analyzed = null)
    {
        _draftAnalysis = null;
        _issueIndex = 0;
        if (body != null)
        {
            try { _draftAnalysis = analyzed ?? Doc.AnalyzeBody(_id, Code.Text ?? body); }
            catch (Exception ex) when (ex is FormatException or ArithmeticException or ArgumentException)
            {
                _draftFailure = ex.Message;
            }
            if (_draftAnalysis == null || _draftAnalysis.Errors.Count == 0)
            {
                int at = Math.Clamp(Code.CaretIndex, 0, body.Length);
                _draftAnalysis = new(SourceChart, [new(new(at, 0), SimaiDocument.LocateInBody(body, at), _draftFailure)]);
            }
            else if (!first)
            {
                var issues = _draftAnalysis.Errors;
                _issueIndex = Enumerable.Range(0, issues.Count).MinBy(i => Math.Abs(issues[i].Span.Start - Code.CaretIndex));
            }
        }
        ShowError();
    }

    private void ShowError()
    {
        _presenter ??= Code.GetVisualDescendants().OfType<SimaiPresenter>().FirstOrDefault();
        ErrorPanel.IsVisible = _draftAnalysis != null;
        _presenter?.SetErrors(_draftAnalysis?.Errors ?? [], _issueIndex);
        if (_draftAnalysis == null) { ToolTip.SetTip(Syntax, null); return; }
        _presenter?.Track();
        var issues = _draftAnalysis.Errors;
        var issue = issues[_issueIndex];
        ErrorCount.Text = Fmt($"错误 {_issueIndex + 1}/{issues.Count}");
        ErrorDetail.Text = Fmt($"第 {issue.Location.Line} 行 · 第 {issue.Location.Column} 列　{issue.Message}");
        ToolTip.SetTip(Syntax, ErrorDetail.Text);
    }

    private void JumpError(int delta)
    {
        FlushText();
        if (_draftAnalysis is not { } draft) return;
        if (delta != 0 && !CodePane.IsVisible)
        {
            _showCode = true;
            SetPreview(false);
        }
        _issueIndex = (_issueIndex + delta + draft.Errors.Count) % draft.Errors.Count;
        ShowError();
        var span = draft.Errors[_issueIndex].Span;
        if (!_busy) Code.Focus();
        Code.CaretIndex = Code.SelectionStart = span.Start;
        Code.SelectionEnd = span.End;
        UpdateCaret();
        Dispatcher.UIThread.Post(() =>
        {
            if (_draftAnalysis == draft && !_pendingText) _presenter?.Reveal(span.Start);
        }, DispatcherPriority.Loaded);
    }
}
