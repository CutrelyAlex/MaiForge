// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Core;
using MaiForge.Simai;
using Transform = MaiForge.Simai.Transform;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private Placement[] _clipboard = [];
    private (string Id, string Body)? _draftRedo;
    private bool MatchesBody()
    {
        var span = SourceChart.BodySpan;
        return _presenter.Matches(Doc.Text.AsSpan(span.Start, span.Length));
    }

    private object? _caretFollow;
    private void WireCode()
    {
        _presenter = new SimaiPresenter(Code);
        WireSimaiInput();
        WireSimaiTools();
        WireSearch();
        WireDiagnosticFolds();
        AlphaTools.Click += (_, _) => Guard(OpenAlphaTools);
        LayerFilter.Click += (_, _) => Guard(() => OpenLayerMenu());
        LayerClear.Click += (_, _) => Guard(() => SetLayerScope(null));
        WriteStream.Click += (_, _) => Guard(() => OpenWriteStreams(CursorBeat));
        SuggestStream.Click += (_, _) => Guard(() => SetWriteStream(SuggestedStream(_alphaStart == null ? CursorBeat : _alphaOrigin)));
        AddStream.Click += (_, _) => Guard(() =>
        {
            if (Doc.MajdataAlpha && !_locked.Contains(EventLane)) InsertAlphaCommand("@*{8},*@", CursorBeat, 0);
        });
        PrevError.Click += (_, _) => JumpError(-1);
        NextError.Click += (_, _) => JumpError(1);
        ErrorJump.Click += (_, _) => JumpError(0);
        Code.GotFocus += (_, _) =>
        {
            if (_editJob is { Text: false }) Guard(CompleteEdit);
            _presenter?.Mark();
            if (_chain != null || _hold != null || _noise != null || _alphaStart != null) CancelGesture();
            if (_transport.Running && _take.Count > 0) Pause();
        };
        _debounce.Tick += (_, _) => Guard(BeginTextEdit);
        Code.TextChanged += (_, _) =>
        {
            _presenter.TextEdited();
            if (_sync) return;
            // A new keystroke supersedes only speculative text parsing, never a visual edit.
            if (_editJob is { Text: true })
            {
                _editJob = null;
                Volatile.Write(ref _textTicket, new object());
            }
            if (Drafts.TryGetValue(_id, out var draft) ? _presenter.Matches(draft) : MatchesBody())
            {
                _pendingText = false;
                Redraw();
                _debounce.Stop();
                ShowError();
                RefreshWarnings();
                RefreshHeader();
                return;
            }
            if (_transport.Running) Pause();
            _pendingText = true;
            RefreshWarnings();
            HoverWarning(null);
            Redraw();
            _presenter?.SetErrors([], -1);
            _presenter?.Track();
            _draftRedo = null;
            _debounce.Stop(); _debounce.Start();
            RefreshHeader();
        };
        Code.LostFocus += (_, _) =>
        {
            _caretFollow = null;
            if (_pendingText) Guard(BeginTextEdit);
        };
        Code.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_sync || !Code.IsKeyboardFocusWithin || _caretFollow != null) return;
            var follow = _caretFollow = new object();
            Dispatcher.UIThread.Post(Follow, DispatcherPriority.Background);

            void Follow()
            {
                if (!ReferenceEquals(_caretFollow, follow)) return;
                _caretFollow = null;
                if (_sync || !Code.IsKeyboardFocusWithin) return;
                if (!_pendingText && !Drafts.ContainsKey(_id)) FollowText();
                UpdateCaret();
            }
        };
    }

    private SimaiPresenter _presenter = null!;
    private void TrackPlayback()
    {
        if (!Code.IsEffectivelyVisible) return;
        if (_presenter == null) return;
        if (!_transport.Running || !_display.Layers.Follow || _pendingText || Drafts.ContainsKey(_id))
        {
            _presenter.Track();
            return;
        }
        var chart = _scene.Chart;
        var notes = _layerPlayback ?? _scene.PlaybackOrder;
        double time = _seconds + _offsetMs / 1000;
        int lo = 0, hi = notes.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if ((double)notes[mid].TimeSeconds <= time) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) { _presenter.Track(); return; }
        var last = notes[lo - 1];
        int first = lo - 1;
        while (first > 0 && notes[first - 1].TimeSeconds == last.TimeSeconds && notes[first - 1].Stream == last.Stream) first--;
        int start = notes[first].Span.Start;
        _presenter.Track(start - chart.BodySpan.Start, last.Span.End - start);
    }

    private void UpdateCaret()
    {
        var loc = Code.Document.GetLocation(Code.CaretOffset);
        Caret.Text = Fmt($"行 {loc.Line}   列 {loc.Column}");
        UpdateBeatStatus();
    }

    private void SelectSource(int start, int length)
    {
        int size = Code.Document.TextLength;
        start = Math.Clamp(start, 0, size);
        length = Math.Clamp(length, 0, size - start);
        if (Code.CaretOffset == start && Code.SelectionStart == start && Code.SelectionLength == length) return;
        Code.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(Code.TextArea, start + length, start);
        Code.CaretOffset = start;
        if (Code.IsEffectivelyVisible && !Code.IsKeyboardFocusWithin && length > 0) _presenter.Reveal(start);
    }

    private void FollowText()
    {
        int start = Chart.BodySpan.Start + Code.SelectionStart;
        int end = start + Code.SelectionLength;
        if (Chart.MajdataAlpha && Chart.Events.FirstOrDefault(e => InLayerCue(e) && !e.Name.StartsWith('@') &&
            e.Span.Start <= start && e.Span.End > start && end <= e.Span.End) is { } item)
        {
            if (!ReferenceEquals(item, _alphaSelection)) FocusEvent(item, false);
            return;
        }
        var match = Chart.Notes.Where(n => InLayer(n.Stream) && (start == end ? n.Span.Start <= start && n.Span.End >= start :
            n.Span.End > start && n.Span.Start < end)).ToArray();
        SelectNotes(match, false);
        if (match.Length > 0)
        {
            if (Chart.MajdataAlpha) RevealAlphaRow(Lane(match[0]));
            Seek((double)match[0].TimeSeconds);
        }
        else if (Chart.Events.FirstOrDefault(e => e.Name != "@OVERLAY" && e.Span.Start <= start && e.Span.End > start) is { } entry)
            Seek((double)entry.Seconds);
        else
        {
            var (stream, slot) = SlotAt(Chart, start);
            if (slot.Division != null) Seek((double)stream.Tempo.SecondsAt(slot.Beat));
        }
    }
    // Browsing a large chart should not move an existing editing selection.
    private bool MarkLargeSpan(int offset, int length)
    {
        if (Code.Document.TextLength <= SimaiPresenter.LargeText || Code.IsKeyboardFocusWithin || _presenter is not { } presenter)
            return false;
        presenter.Mark(offset, length);
        if (offset >= 0 && Code.IsEffectivelyVisible)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (presenter.MarkStart == offset && Code.IsEffectivelyVisible && !_transport.Running)
                    presenter.Reveal(offset);
            }, DispatcherPriority.Loaded);
        }
        return true;
    }

    private void Highlight()
    {
        if (Drafts.ContainsKey(_id) || _pendingText) return;
        var notes = Selection;
        int start = notes.Length == 0 ? -1 : notes[0].Span.Start - Chart.BodySpan.Start;
        int length = notes.Length == 0 ? 0 :
            notes.Length == 1 || notes.Length != Chart.Notes.Count(n => n.Span.Start >= notes[0].Span.Start && n.Span.End <= notes[^1].Span.End)
                ? notes[0].Span.Length : notes[^1].Span.End - notes[0].Span.Start;
        if (MarkLargeSpan(start, length)) return;
        _presenter?.Mark();
        bool syncing = _sync;
        _sync = true;
        try
        {
            SelectSource(start < 0 ? Code.CaretOffset : start, length);
        }
        finally { _sync = syncing; }
    }
    private void FlushText()
    {
        CompleteEdit();
        if (!_pendingText) return;
        BeginTextEdit();
        CompleteEdit();
    }
    private void BeforeEdit()
    {
        if (_preparingCue != null) throw new InvalidOperationException(Tr("正在解析…"));
        FlushText();
        if (Drafts.ContainsKey(_id)) throw new InvalidOperationException(Tr("请先修正本难度的文本，或撤销草稿。"));
        if (_transport.Running) { Pause(); CompleteEdit(); }
    }
    private void History(bool redo)
    {
        if (_chain != null) { if (!redo) UndoChain(); return; }
        FlushText();
        if (redo && _draftRedo is { } saved && saved.Id == _id)
        {
            Drafts[_id] = saved.Body;
            _draftRedo = null;
            Reload();
            return;
        }
        if (!redo && Drafts.TryGetValue(_id, out var draft) && draft != _editor.RepairBody(_id))
        {
            _draftRedo = (_id, draft);
            if (_editor.RepairBody(_id) is { } original) Drafts[_id] = original;
            else Drafts.Remove(_id);
            Reload();
            Info(Tr("已撤销"));
            return;
        }
        if (_transport.Running) { Pause(); CompleteEdit(); }
        if (!(redo && _editor.CanRedoDraft) && Drafts.Any(pair => pair.Value != _editor.RepairBody(pair.Key)))
            throw new InvalidOperationException(Tr("请先修复其他难度的草稿。"));
        if (LargeEdit && Drafts.Count == 0 && _editor.HistorySource(redo) is { } source)
        {
            var previous = _previousScene;
            var current = _scene;
            var display = _display;
            bool types = Types;
            string id = source.Difficulty ?? _id;
            PrepareEdit(() =>
            {
                var doc = source.Load();
                var chart = doc.Difficulties.FirstOrDefault(c => c.Id == id) ?? doc.Difficulties[0];
                var scene = ReferenceEquals(current.Chart, chart) ? current :
                    ReferenceEquals(previous?.Chart, chart) ? previous : PrepareScene(chart, display, types);
                var body = doc.Text[chart.BodySpan.Start..chart.BodySpan.End];
                return () => RestoreHistory(redo, doc, scene, body);
            });
            return;
        }
        RestoreHistory(redo);
    }

    private void RestoreHistory(bool redo, SimaiDocument? document = null, Scene? scene = null, string? body = null)
    {
        var previousTrack = _editor.Video;
        var oldFirst = Doc.Metadata.FirstBeatSeconds ?? 0;
        if (!(redo ? _editor.Redo(document) : _editor.Undo(document))) return;
        _draftRedo = null;
        if (previousTrack != _editor.Video)
        {
            _videoSelection = null;
            RefreshVideo();
            if (ExportPane.IsVisible && _exportTab == -1 && _mediaMode is 1 or 3) BuildMediaPanel();
            RefreshInspector();
            RefreshHeader();
            Info(redo ? Tr("已重做") : Tr("已撤销"));
            return;
        }
        if (_editor.ActiveDifficulty is { } id) _id = id;
        double? cursor = _editor.CursorSeconds;
        double shift = (double)((Doc.Metadata.FirstBeatSeconds ?? 0) - oldFirst);
        _origin += shift;
        if (cursor.HasValue) _seconds = Math.Max(StartTime, cursor.Value);
        Reload(followCursor: shift == 0, prepared: scene, body: body);
        Info(redo ? Tr("已重做") : Tr("已撤销"));
    }
    private void ReplaceDocument(string text, string description, string? difficulty = null)
    {
        BeforeEdit();
        var next = Doc.Reparse(text);
        if (_editor.Apply(next, [], description))
        {
            _draftRedo = null;
            if (difficulty != null) _id = difficulty;
            Reload();
            Info(description);
        }
    }
    private bool Change(IEnumerable<SimaiNote> remove, IEnumerable<Placement> insert, string message) =>
        ChangeNotes(remove, insert, message, null);

    private bool ChangeNotes(IEnumerable<SimaiNote> remove, IEnumerable<Placement> insert, string message, Action? committed)
    {
        BeforeEdit();
        var old = remove.ToArray();
        if (old.Any(n => !InLayer(n.Stream))) RequireAllLayers();
        if (old.Any(n => Locked(n))) throw new InvalidOperationException(Tr("选区中有锁定轨道，请先解锁。"));
        var additions = insert.ToArray();
        if (Doc.MajdataAlpha)
            foreach (var item in additions) CheckStream(item.Stream,item.Beat);
        if (additions.Any(p => IsLockedToken(p.Token))) throw new InvalidOperationException(Tr("目标轨道已锁定。"));
        bool replace = Doc.MajdataAlpha && old.Length == 1 && additions.Length == 1 &&
            old[0].At(additions[0].Token) == additions[0];
        var doc = Doc;
        string id = _id;
        var display = _display;
        bool types = Types;
        bool changed = false;
        PrepareEdit(() =>
        {
            var isolated = new SimaiDocumentEditor(doc, 1);
            if (!(replace ? isolated.Retoken(old[0], additions[0].Token, message)
                : isolated.Change(id, old, additions, message))) return () => Info(message);
            var next = isolated.Document;
            var selected = isolated.Selected;
            var target = next.Difficulties.Single(c => c.Id == id);
            var scene = PrepareScene(target, display, types);
            var body = next.Text[target.BodySpan.Start..target.BodySpan.End];
            return () =>
            {
                if (!_editor.Apply(next, selected, message)) return;
                changed = true;
                _draftRedo = null;
                Reload(prepared: scene, body: body);
                committed?.Invoke();
                Info(message + ShortcutHint(Shortcut.Undo));
            };
        });
        return changed || _editJob != null;
    }
    private SimaiNote[] RequireNotes()
    {
        BeforeEdit();
        return Selection.Length > 0 ? Selection : throw new InvalidOperationException(Tr("请先单击音符或在时间轴上拖框选择。"));
    }
    private void ApplyTo(Func<SimaiNote, Placement> action, string description)
    {
        var notes = RequireNotes();
        Change(notes, notes.Select(action), description);
    }
    private void Flags(NoteFlags flag, bool? enabled = null)
    {
        var notes = RequireNotes();
        Change(notes, NoteActions.Toggle(notes, flag, enabled), Fmt($"已转换 {notes.Length} 个音符"));
    }
    private void Map(Transform transform) => ApplyTo(n => n.At(Notation.Map(n, transform, Chart.Tempo.BpmAt(n.Beat))), Tr("已变换选区"));
    private void Move(int sign) => MoveSelection(n => n.Position() with { Beat = sign > 0 ? n.SlotBeat + Step : n.SlotBeat - Step }, Tr("移动一格"));
    private void MoveSelection(Func<SimaiNote, Placement> action, string description)
    {
        var notes = RequireNotes();
        MoveNotes(notes, notes.Select(action).ToArray(), description);
    }
    private void MoveNotes(SimaiNote[] notes, Placement[] moves, string description)
    {
        if (_settings.AutoMergeSlideHeads && SlideEditing.MergeMovedHeads(Chart, notes, moves) is { } merged)
            Change(merged.Remove, merged.Insert, Tr("合并同头星"));
        else
            Change(notes, moves, description);
    }
    private void DeleteNotes()
    {
        if (CueCount > 1 || _cueSet.Any(e => IntervalOf(e).Tail != null)) ChangeCueGroup(null);
        else if (_clipSelection != null) CommitClip(_clipSelection, null);
        else if (_alphaSelection is { } item) UpdateAlphaEvent(item, null);
        else if (_videoSelection != null) DeleteVideo();
        else Change(RequireNotes(), [], Tr("删除选区"));
    }
    private void Copy(bool cut)
    {
        _cueClipboard = null;
        if (CueCount > 0)
        {
            CopyCueGroup();
            if (cut) DeleteNotes();
            return;
        }
        if (_videoSelection != null)
        {
            if (cut && _videoLocked) return;
            _videoCopy = _videoSelection;
            if (cut) DeleteVideo();
            Info(Tr("已复制视频片段"));
            return;
        }
        var notes = RequireNotes();
        _videoCopy = null;
        var origin = notes.Min(n => n.SlotBeat);
        _clipboard = notes.Select(n => n.Position() with { Beat = n.SlotBeat - origin }).ToArray();
        if (cut) DeleteNotes();
        Info(Fmt($"{(cut ? Tr("已剪切") : Tr("已复制"))} {notes.Length} 个音符   ·   移动播放头后粘贴") + ShortcutHint(Shortcut.Paste));
    }
    private void Paste()
    {
        if (_cueClipboard != null && Doc.MajdataAlpha) { PasteCueGroup(); return; }
        if (_videoCopy != null) { PasteVideo(); return; }
        if (_clipboard.Length == 0) throw new ArgumentException(Tr("请先复制要粘贴的音符。"));
        BeforeEdit();
        var origin = CursorBeat;
        int source = _clipboard[0].Stream;
        bool singleStream = _clipboard.All(p => p.Stream == source);
        ChangeNotes([], _clipboard.Select(p => p with { Beat = p.Beat + origin,
                Stream = singleStream ? WriteLayer : p.Stream }), Tr("粘贴选区"),
            _settings.AutoAdvanceAfterPaste ? AdvanceAfterPaste : null);
    }

    private void AdvanceAfterPaste()
    {

        // A hold or slide can outlast later taps, including across tempo changes.
        var anchor = _settings.PasteFromEnd ? Selection.Max(n => n.EndSeconds) : Selection.Max(n => n.TimeSeconds);
        var grid = Chart.Tempo.NearestGridBeat(anchor, Step);
        // Treat sub-nanosecond rounding of fractional beats as an exact grid hit.
        if (Chart.Tempo.SecondsAt(grid) <= anchor + 0.000000001m) grid += Step;
        Seek(At(grid));
    }
    private void Jacks()
    {
        var notes = RequireNotes();
        Change(notes, notes.SelectMany(n => NoteActions.Jacks(n, Step, Chart.Tempo)), Tr("长按转连打"));
    }
    private void Stagger()
    {
        var notes = RequireNotes();
        Change(notes, NoteActions.PseudoEach(notes), Tr("切换伪双押"));
    }
    private void Merge(bool split)
    {
        var notes = RequireNotes();
        Change(notes, split ? notes.SelectMany(NoteActions.Split) : NoteActions.Merge(notes), split ? Tr("拆分同头星") : Tr("合并同头星"));
    }
    private void Quarter()
    {
        ApplyTo(n => !Notation.IsSlide(n) ? n.Position() : n.At(NoteActions.WithDuration(n,
            n.Branches[0].Segments[0].Duration.Seconds * Chart.Tempo.BpmAt(n.Beat) / 60m,
            15 / Chart.Tempo.BpmAt(n.Beat))), Tr("星星等待 ¼ 拍"));
    }
    private NoteFlags Modifiers(KeyModifiers mods) => Notation.Modifiers(mods.HasFlag(Primary),
        mods.HasFlag(KeyModifiers.Alt), (BreakLock.IsChecked == true ? NoteFlags.Break : 0) | (ExLock.IsChecked == true ? NoteFlags.Ex : 0));
    private string DurationCode(decimal? length, Beat start, bool slide)
    {
        var beats = length ?? _length.ToDecimal();
        if (beats < 0 || beats > 10000 || slide && beats == 0) throw new ArgumentException(Tr("请检查音符时长。"));
        var code = length == null || beats == Math.Round(_length.ToDecimal(),6)
            ? "[" + Notation.Ratio(_length) + "]" : Notation.Length(Notation.Beats(beats));
        return slide && _wait != new Beat(1,1) ? $"[{Num(_wait.ToDecimal() * 60 / WriteBpm(start))}##" + code[1..] : code;
    }

    private void PlaceSlide(Placement slide, string description)
    {
        if (_settings.AutoMergeSlideHeads && SlideEditing.MatchHead(Chart, slide) is { } match)
            Change([match.Head], [match.Replacement], Tr("合并同头星"));
        else
            Change([], [slide], description);
    }

    private void Place(Tool tool, Beat start, int key, string zone, NoteFlags flags, int end, decimal? length = null, bool next = false, string? drawnPath = null, int stagger = 0)
    {
        BeforeEdit();
        var token = tool switch
        {
            Tool.Hold => key + "h" + DurationCode(length, start, false),
            Tool.Touch => zone,
            Tool.TouchHold => zone + "h" + ((length ?? TouchHoldLength.ToDecimal()) == 0 ? "" : DurationCode(length, start, false)),
            Tool.Slide or Tool.Wifi => key + (drawnPath ?? Notation.Path(key, tool == Tool.Wifi ? "w" : _shape, end, _turn))
                + DurationCode(length, start, true),
            _ => key.ToString()
        };
        _key = key; _zone = zone; _endKey = end;
        token = Notation.SetFlags(token, flags);
        var placement = new Placement(start, token, stagger, WriteLayer);
        if (tool is Tool.Slide or Tool.Wifi) PlaceSlide(placement, Tr("放置 ") + token);
        else Change([], [placement], Tr("放置 ") + token);
        Seek(At(next || _advance ? start + Step : start));
    }
}
