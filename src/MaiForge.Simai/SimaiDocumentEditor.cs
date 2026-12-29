// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public sealed record SimaiEditResult(string Description, string NoteId, SourceSpan ChangedSpan, long Revision);

/// <summary>Both text and visual gestures commit immutable chart source and selection together.</summary>
public sealed class SimaiDocumentEditor
{
    private sealed record ResolvedDraft(string Id, string Body, string? Original);
    private sealed record Snapshot(string Text, bool MajdataAlpha, string[] Selection, string Description, string? Difficulty,
        double? Cursor, VideoTrack? Video = null, ResolvedDraft? Draft = null, AlphaMediaSheet? Sheet = null, bool Joint = false);
    private readonly LinkedList<Snapshot> _undo = [];
    private readonly Stack<Snapshot> _redo = [];
    private readonly int _undoLimit;
    // Keep only the neighbouring document strongly referenced. Deeper history
    // still stores text, with no reference chain into parsed charts or scenes.
    private SimaiDocument? _neighbour;
    private string _saved;
    private bool _savedAlpha;
    private Dictionary<string, string> _savedDrafts = [];
    private readonly Dictionary<string, string> _repairBodies = [];
    public Dictionary<string, string> TextDrafts { get; } = [];

    // A broken source body has no previous valid text. Never expose its temporary E placeholder on undo.
    public string? RepairBody(string id) => _repairBodies.GetValueOrDefault(id);
    public bool CanRedoDraft => _redo.TryPeek(out var item) && item.Draft is { } draft &&
        TextDrafts.GetValueOrDefault(draft.Id) == draft.Body;

    public static SimaiDocumentEditor OpenForEditing(byte[] bytes, int undoLimit = 100, bool? majdataAlpha = null)
    {
        var (snapshot, broken) = SimaiDocument.OpenForRepair(bytes, majdataAlpha);
        var editor = new SimaiDocumentEditor(snapshot, undoLimit);
        foreach (var (id, body) in broken)
            editor.TextDrafts[id] = editor._repairBodies[id] = body;
        editor._savedDrafts = broken;
        return editor;
    }

    internal void RestoreText(SimaiDocumentEditor source, Dictionary<string, string>? drafts, string[]? repairIds)
    {
        _saved = source._saved;
        _savedAlpha = source._savedAlpha;
        _savedDrafts = source._savedDrafts;
        foreach (var (id, body) in drafts ?? [])
        {
            TextDrafts[id] = body;
            if (source.RepairBody(id) is { } original) _repairBodies[id] = original;
            else if (repairIds?.Contains(id) == true) _repairBodies[id] = body;
        }
    }

    public SimaiDocumentEditor(SimaiDocument document, int undoLimit = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(undoLimit);
        _undoLimit = undoLimit;
        Document = document;
        _saved = document.Text;
        _savedAlpha = document.MajdataAlpha;
    }

    public SimaiDocument Document { get; private set; }
    public IReadOnlyList<string> Selected { get; private set; } = [];
    public string? Selection => Selected.FirstOrDefault();
    public string? ActiveDifficulty { get; set; }
    public double? CursorSeconds { get; set; }
    public long Revision { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => SheetDirty || Document.MajdataAlpha != _savedAlpha || Document.Text != _saved || TextDrafts.Count != _savedDrafts.Count ||
        TextDrafts.Any(pair => _savedDrafts.GetValueOrDefault(pair.Key) != pair.Value);
    public event Action<SimaiEditResult>? Changed;

    public AlphaMediaSheet? Sheet { get; private set; }
    private AlphaMediaSheet? _savedSheet;
    internal byte[]? SavedTimeline { get; private set; }
    public bool SheetDirty => Document.MajdataAlpha && Sheet != _savedSheet;

    public AlphaMediaSheet LoadSheet(string? root)
    {
        if (!Document.MajdataAlpha) return AlphaMediaSheet.Empty;
        if (Sheet != null) return Sheet;
        if (root == null) return AlphaMediaSheet.Empty;
        var saved = AlphaMediaSheet.Load(root);
        MarkSheetSaved(saved, saved.Original);
        return Sheet = saved;
    }

    internal void MarkSheetSaved(AlphaMediaSheet sheet, byte[]? baseline)
    {
        _savedSheet = sheet;
        SavedTimeline = baseline;
    }

    internal void RestoreSheet(AlphaMediaSheet saved, AlphaMediaSheet? current = null)
    {
        MarkSheetSaved(saved, saved.Original);
        Sheet = current ?? saved;
    }

    public bool EditClip(AlphaMediaClip? before, AlphaMediaClip? after, string description)
    {
        if (!Document.MajdataAlpha || Sheet == null) throw new InvalidOperationException(Tr("请选择工程目录。"));
        var next = Sheet.Edit(before, after);
        if (next == Sheet) return false;
        _undo.AddLast(Capture(description) with { Sheet = Sheet });
        if (_undo.Count > _undoLimit) _undo.RemoveFirst();
        _redo.Clear();
        Sheet = next;
        Revision++;
        return true;
    }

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

    public bool ConvertMode(bool majdataAlpha)
    {
        if (TextDrafts.Count != 0) throw new InvalidOperationException(Tr("请先修正所有难度的文本草稿。"));
        if (!majdataAlpha && SheetDirty) throw new InvalidOperationException(Tr("请先保存工程。"));
        return Apply(Document.ConvertMode(majdataAlpha), Selected, Tr("工程转换"));
    }

    public bool Apply(SimaiDocument next, IEnumerable<string> selection, string description, string? resolveDraft = null)
    {
        ResolvedDraft? draft = null;
        if (resolveDraft != null && TextDrafts.Remove(resolveDraft, out var body))
        {
            _repairBodies.Remove(resolveDraft, out var original);
            draft = new(resolveDraft, body, original);
        }
        if (next.Text == Document.Text && next.MajdataAlpha == Document.MajdataAlpha && draft == null) return false;
        _undo.AddLast(Capture(description) with { Draft = draft });
        if (_undo.Count > _undoLimit) _undo.RemoveFirst();
        _redo.Clear();
        Commit(next, selection, description);
        return true;
    }

    public bool ApplyCues(SimaiDocument document, AlphaMediaSheet? sheet, string description)
    {
        if (sheet == null || sheet == Sheet) return Apply(document, [], description);
        if (!document.MajdataAlpha || !Document.MajdataAlpha || Sheet == null)
            throw new InvalidOperationException(Tr("请选择工程目录。"));
        bool joint = document.Text != Document.Text;
        _undo.AddLast(Capture(description) with { Sheet = Sheet, Joint = joint });
        if (_undo.Count > _undoLimit) _undo.RemoveFirst();
        _redo.Clear();
        Sheet = sheet;
        if (joint) Commit(document, [], description);
        else Revision++;
        return true;
    }

    private Snapshot Capture(string action) => new(Document.Text, Document.MajdataAlpha, Selected.ToArray(), action, ActiveDifficulty, CursorSeconds);

    private static bool Matches(SimaiDocument? doc, Snapshot entry, bool bom) =>
        doc != null && ReferenceEquals(doc.Text, entry.Text) && doc.HasUtf8Bom == bom && doc.MajdataAlpha == entry.MajdataAlpha;

    private static SimaiDocument Restore(Snapshot entry, SimaiDocument current, SimaiDocument? cached)
    {
        if (Matches(cached, entry, current.HasUtf8Bom)) return cached!;
        return current.MajdataAlpha == entry.MajdataAlpha
            ? current.Reparse(entry.Text)
            : SimaiDocument.Parse(entry.Text, current.HasUtf8Bom, entry.MajdataAlpha);
    }

    // Capturing does not move either history stack. A worker may parse the
    // target while the UI retains the current document, including its drafts.
    public (string? Difficulty, Func<SimaiDocument> Load)? HistorySource(bool redo)
    {
        var entry = redo ? (_redo.TryPeek(out var item) ? item : null) : _undo.Last?.Value;
        if (entry == null || entry.Video != null || entry.Sheet != null && !entry.Joint || entry.Draft != null) return null;
        var current = Document;
        var cached = _neighbour;
        return (entry.Difficulty, () => Restore(entry, current, cached));
    }

    public bool Undo(SimaiDocument? prepared = null)
    {
        if (_undo.Last is not { Value: var old }) return false;
        if (old.Video != null || old.Sheet != null && !old.Joint)
        {
            _redo.Push(Capture(old.Description) with { Video = old.Video == null ? null : Video, Sheet = old.Sheet == null ? null : Sheet });
            _undo.RemoveLast();
            if (old.Video != null) Video = old.Video;
            if (old.Sheet != null) Sheet = old.Sheet;
            Revision++;
            return true;
        }
        var next = Restore(old, Document, prepared ?? _neighbour);
        _redo.Push(Capture(old.Description) with { Draft = old.Draft, Sheet = old.Joint ? Sheet : null, Joint = old.Joint });
        _undo.RemoveLast();
        if (old.Draft is { } draft)
        {
            TextDrafts[draft.Id] = draft.Body;
            if (draft.Original != null) _repairBodies[draft.Id] = draft.Original;
        }
        if (old.Joint) Sheet = old.Sheet;
        (ActiveDifficulty, CursorSeconds) = (old.Difficulty, old.Cursor);
        Commit(next, old.Selection, Fmt($"撤销 · {old.Description}"));
        return true;
    }

    public bool Redo(SimaiDocument? prepared = null)
    {
        if (!_redo.TryPeek(out var old)) return false;
        if (old.Video != null || old.Sheet != null && !old.Joint)
        {
            _undo.AddLast(Capture(old.Description) with { Video = old.Video == null ? null : Video, Sheet = old.Sheet == null ? null : Sheet });
            _redo.Pop();
            if (old.Video != null) Video = old.Video;
            if (old.Sheet != null) Sheet = old.Sheet;
            Revision++;
            return true;
        }
        var next = Restore(old, Document, prepared ?? _neighbour);
        if (old.Draft != null && !CanRedoDraft) return false;
        _undo.AddLast(Capture(old.Description) with { Draft = old.Draft, Sheet = old.Joint ? Sheet : null, Joint = old.Joint });
        _redo.Pop();
        if (old.Draft is { } draft)
        {
            TextDrafts.Remove(draft.Id);
            _repairBodies.Remove(draft.Id);
        }
        if (old.Joint) Sheet = old.Sheet;
        (ActiveDifficulty, CursorSeconds) = (old.Difficulty, old.Cursor);
        Commit(next, old.Selection, Fmt($"重做 · {old.Description}"));
        return true;
    }

    internal void MarkSaved(SimaiDocument written)
    {
        _saved = written.Text;
        _savedAlpha = written.MajdataAlpha;
        _savedDrafts = [];
    }

    private void Commit(SimaiDocument document, IEnumerable<string> selection, string description)
    {
        string before = Document.Text, after = document.Text;
        _neighbour = Document;
        Document = document;
        SelectMany(selection);
        Revision++;
        if (Changed is not { } notify) return;
        int start = 0, tail = 0, common = Math.Min(before.Length, after.Length);
        while (start < common && before[start] == after[start]) start++;
        while (tail < common - start && before[^(tail + 1)] == after[^(tail + 1)]) tail++;
        notify(new SimaiEditResult(description, Selection ?? "", new SourceSpan(start, after.Length - start - tail), Revision));
    }
}
