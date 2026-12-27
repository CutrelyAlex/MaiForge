// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public sealed record SimaiEditResult(string Description, string NoteId, SourceSpan ChangedSpan, long Revision);

/// <summary>Both text and visual gestures commit immutable chart source and selection together.</summary>
public sealed class SimaiDocumentEditor
{
    private sealed record Snapshot(string Text, string[] Selection, string Description, string? Difficulty, double? Cursor, VideoTrack? Video = null);
    private readonly LinkedList<Snapshot> _undo = [];
    private readonly Stack<Snapshot> _redo = [];
    private readonly int _undoLimit;
    private string _saved;

    public SimaiDocumentEditor(SimaiDocument document, int undoLimit = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(undoLimit);
        _undoLimit = undoLimit;
        Document = document;
        _saved = document.Text;
    }

    public SimaiDocument Document { get; private set; }
    public IReadOnlyList<string> Selected { get; private set; } = [];
    public string? Selection => Selected.FirstOrDefault();
    public string? ActiveDifficulty { get; set; }
    public double? CursorSeconds { get; set; }
    public long Revision { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => Document.Text != _saved;
    public event Action<SimaiEditResult>? Changed;

    // Only video edits carry a track. This keeps media changes interleaved with
    // chart history without reparsing the chart or invalidating note selections.
    public VideoTrack Video { get; private set; } = VideoTrack.Empty;
    public void BindVideo(VideoTrack video) => Video = video.Validate();

    public void ApplyVideo(VideoTrack next, string description)
    {
        next.Validate();
        _undo.AddLast(Capture(description) with { Video = Video });
        if (_undo.Count > _undoLimit) _undo.RemoveFirst();
        _redo.Clear();
        Video = next;
        Revision++;
    }

    public void RemapVideos(Func<string, string> map)
    {
        Snapshot Remap(Snapshot s) => s.Video == null ? s : s with { Video = s.Video.MapSources(map) };
        Video = Video.MapSources(map);
        for (var node = _undo.First; node != null; node = node.Next) node.Value = Remap(node.Value);
        var entries = _redo.Reverse().Select(Remap).ToArray();
        _redo.Clear();
        foreach (var entry in entries) _redo.Push(entry);
    }

    public void Select(string? id)
    {
        if (id is not null) Document.FindNote(id);
        Selected = id is null ? [] : [id];
    }

    public void SelectMany(IEnumerable<string> ids) => Selected = ids.Distinct().ToArray();

    public bool MoveTap(string id, int key, long? expectedRevision = null)
    {
        if (expectedRevision.HasValue && expectedRevision != Revision)
            throw new InvalidOperationException(Tr("谱面已更新，请重新选择音符。"));
        var note = Document.FindNote(id);
        return Apply(Document.WithTapKey(note, key), [id], Fmt($"移动 Tap 到 {key} 号键"));
    }

    public bool Apply(SimaiDocument next, IEnumerable<string> selection, string description)
    {
        if (next.Text == Document.Text) return false;
        _undo.AddLast(Capture(description));
        if (_undo.Count > _undoLimit) _undo.RemoveFirst();
        _redo.Clear();
        Commit(next, selection, description);
        return true;
    }

    private Snapshot Capture(string action) => new(Document.Text, Selected.ToArray(), action, ActiveDifficulty, CursorSeconds);

    public bool Undo()
    {
        if (_undo.Last is not { Value: var old }) return false;
        if (old.Video != null)
        {
            _redo.Push(Capture(old.Description) with { Video = Video });
            _undo.RemoveLast();
            Video = old.Video;
            Revision++;
            return true;
        }
        var next = SimaiDocument.Parse(old.Text, Document.HasUtf8Bom);
        _redo.Push(Capture(old.Description));
        _undo.RemoveLast();
        (ActiveDifficulty, CursorSeconds) = (old.Difficulty, old.Cursor);
        Commit(next, old.Selection, Fmt($"撤销 · {old.Description}"));
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPeek(out var old)) return false;
        if (old.Video != null)
        {
            _undo.AddLast(Capture(old.Description) with { Video = Video });
            _redo.Pop();
            Video = old.Video;
            Revision++;
            return true;
        }
        var next = SimaiDocument.Parse(old.Text, Document.HasUtf8Bom);
        _undo.AddLast(Capture(old.Description));
        _redo.Pop();
        (ActiveDifficulty, CursorSeconds) = (old.Difficulty, old.Cursor);
        Commit(next, old.Selection, Fmt($"重做 · {old.Description}"));
        return true;
    }

    internal void MarkSaved(SimaiDocument written) => _saved = written.Text;

    private void Commit(SimaiDocument document, IEnumerable<string> selection, string description)
    {
        string before = Document.Text, after = document.Text;
        int start = 0, tail = 0, common = Math.Min(before.Length, after.Length);
        while (start < common && before[start] == after[start]) start++;
        while (tail < common - start && before[^(tail + 1)] == after[^(tail + 1)]) tail++;
        Document = document;
        SelectMany(selection);
        Revision++;
        Changed?.Invoke(new SimaiEditResult(description, Selection ?? "", new SourceSpan(start, after.Length - start - tail), Revision));
    }
}
