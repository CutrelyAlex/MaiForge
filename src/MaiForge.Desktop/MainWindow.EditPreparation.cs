// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool LargeEdit => Doc.Text.Length >= 80000 || SourceChart.Notes.Count >= 1500 || SourceChart.Events.Count >= 500;
    private sealed record EditJob(Task<Action> Work, bool Text)
    {
        public Exception? Failure { get; set; }

        // Observe failures even for superseded text. Only the UI consumer of
        // the current job reports its error, once.
        public ConfiguredTaskAwaitable Ready => ((Task)Work).ConfigureAwait(
            ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
    }
    private EditJob? _editJob;
    private object? _textTicket;
    private Task _lastParse = Task.CompletedTask;

    // The worker reads only immutable inputs and returns a UI commit. A dependent
    // synchronous gesture can consume the same result without pumping the dispatcher.
    private void PrepareEdit(Func<Action> prepare, bool text = false)
    {
        if (_editJob != null) throw new InvalidOperationException(Tr("正在解析…"));
        if (!LargeEdit && (!text || Code.Document.TextLength < 80000))
        {
            prepare()();
            return;
        }
        var editor = _editor;
        var document = Doc;
        long revision = editor.Revision;
        string id = _id;
        var ticket = _textTicket;
        var prior = text ? _lastParse : Task.CompletedTask;
        var job = _editJob = new(Task.Run(async () =>
        {
            // At most one speculative parse runs even when a chart takes
            // longer than the debounce interval to validate.
            if (!prior.IsCompleted) await prior.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (text && !ReferenceEquals(Volatile.Read(ref _textTicket), ticket)) return (Action)(() => { });
            var apply = prepare();
            return (Action)(() =>
            {
                if (editor != _editor || _id != id || _closeAllowed) return;
                if (editor.Revision != revision || !ReferenceEquals(Doc, document))
                    throw new InvalidOperationException(Tr("谱面已更新，请重新选择音符。"));
                apply();
            });
        }), text);
        if (text) _lastParse = job.Work;
        else Info(Tr("正在解析…"));
        _ = Observe();

        async Task Observe()
        {
            await job.Ready;
            if (_lastParse == job.Work) _lastParse = Task.CompletedTask;
            if (_editJob == job) Guard(CompleteEdit);
        }
    }

    private void CompleteEdit()
    {
        if (_editJob is not { } job) return;
        _editJob = null;
        try { job.Work.GetAwaiter().GetResult()(); }
        catch (Exception ex) { job.Failure = ex; throw; }
    }

    private async Task AwaitEdits()
    {
        if (_preparingCue != null) await _cueReady;
        while (_editJob != null || _pendingText)
        {
            if (_editJob == null) BeginTextEdit();
            if (_editJob is not { } job) continue;
            await job.Ready;
            if (_editJob == job) CompleteEdit();
            else if (job.Failure != null) throw new InvalidOperationException(job.Failure.Message, job.Failure);
        }
    }

    private void BeginTextEdit()
    {
        _debounce.Stop();
        if (!_pendingText || _editJob is { Text: true }) return;
        CompleteEdit();
        var snapshot = Code.Document.CreateSnapshot();
        var doc = Doc;
        var chart = SourceChart;
        var display = _display;
        bool types = Types;
        PrepareEdit(() =>
        {
            string body = snapshot.Text;
            SimaiDocument? next = null;
            DraftAnalysis? analysis = null;
            string? error = null;
            try { next = doc.Reparse(ChartEdit.ReplaceBody(doc, chart, body)); }
            catch (Exception ex)
            {
                error = ex is SimaiParseException parse ? parse.Reason : ex.Message;
                try { analysis = doc.AnalyzeBody(chart.Id, body); }
                catch (Exception failure) when (failure is FormatException or ArithmeticException or ArgumentException)
                {
                    analysis = new(chart, []);
                    error = failure.Message;
                }
            }
            var preview = next?.Difficulties.Single(c => c.Id == chart.Id) ??
                (analysis is { Errors.Count: > 0 } ? analysis.Preview : chart);
            var scene = PrepareScene(preview, display, types);
            return () =>
            {
                using var update = new InspectorUpdate(this);
                _pendingText = false;
                _presenter.AcceptSnapshot(body);
                if (next == null)
                {
                    Drafts[_id] = body;
                    _draftFailure = error!;
                    Reload(true, prepared: scene, analysis: analysis);
                    Error(ErrorDetail.Text ?? _draftFailure);
                    return;
                }
                _editor.Apply(next, [], Tr("Simai 文本"), _editor.RepairBody(_id) == null ? null : _id);
                Drafts.Remove(_id);
                Reload(true, prepared: scene);
                if (Code.IsKeyboardFocusWithin) FollowText();
                Info(Tr("文本已同步到圆盘和时间轴"));
            };
        }, text: true);
    }

    private static Scene PrepareScene(SimaiDifficulty chart, Display display, bool types)
    {
        var result = new Scene(chart);
        result.Visible(0, display);
        IndexFor(chart).Layout(types);
        return result;
    }

    private void EditMetadata(string key, string value, Action refreshCaption)
    {
        BeforeEdit();
        var doc = Doc;
        var previous = _scene;
        var display = _display;
        bool types = Types;
        string id = _id;
        PrepareEdit(() =>
        {
            var next = doc.Reparse(ChartEdit.Field(doc.Text, key, value));
            var chart = next.Difficulties.Single(c => c.Id == id);
            var scene = ReferenceEquals(previous.Chart, chart) ? previous : PrepareScene(chart, display, types);
            return () =>
            {
                if (!_editor.Apply(next, _selected.ToArray(), Tr("修改工程信息"))) return;
                _draftRedo = null;
                _applyingProperty = true;
                try { Reload(keepCode: true, followCursor: false, prepared: scene); }
                finally { _applyingProperty = false; }
                refreshCaption();
                Info(Tr("修改工程信息"));
            };
        });
    }
}
