// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using MaiForge.Core;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>One editing session per song folder. Opening and inspecting never write to disk.</summary>
public sealed class MaiForgeProjectSession
{
    private sealed record Draft(int SchemaVersion, byte[] Original, byte[] Chart, byte[]? PreviousSidecar,
        MaiForgeProjectFile Project, Dictionary<string, string>? TextDrafts = null, string[]? RepairIds = null,
        byte[]? PreviousTimeline = null, byte[]? Timeline = null);

    // TextDrafts can change without an editor revision. Markers and unknown
    // project fields also have mutable containers, so compare their saved values.
    private sealed record RecoveryState(long Revision, MaiForgeProjectFile Project, double[] Markers,
        Dictionary<string, JsonElement>? Extra, Dictionary<string, string> Drafts, AlphaMediaSheet? Sheet,
        DateTime Written)
    {
        public bool Matches(SimaiDocumentEditor editor, MaiForgeProjectFile project, AlphaMediaSheet? sheet) =>
            Revision == editor.Revision && Project == project && Sheet == sheet &&
            Markers.AsSpan().SequenceEqual(project.Markers) &&
            (Extra == null || Extra.Count == project.Extra?.Count &&
                Extra.All(p => project.Extra.TryGetValue(p.Key, out var value) && value.Equals(p.Value))) &&
            Drafts.Count == editor.TextDrafts.Count && Drafts.All(p => editor.TextDrafts.GetValueOrDefault(p.Key) == p.Value);
    }

    private RecoveryState? _recoveryState;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly MaiForgeUserSettings _settings;
    private byte[] _original;
    private byte[]? _sidecar;
    private byte[]? _draft;
    private MaiForgeProjectFile _savedProject;
    private string ProjectPath => Path.Combine(RootDirectory, ".maiforge", "project.json");
    private string DraftPath => Path.Combine(RootDirectory, ".maiforge", "recovery.json");

    public string RootDirectory { get; }
    public string ChartPath => Path.Combine(RootDirectory, "maidata.txt");
    public MaiForgeProjectFile ProjectFile { get; private set; }
    public SimaiDocumentEditor Editor { get; private set; }
    public bool IsDirty => Editor.IsDirty || ProjectFile != _savedProject;
    public bool HasPendingRecovery { get; private set; }
    public Dictionary<string, string> TextDrafts => Editor.TextDrafts;

    public void SetMedia(string? audio, string? background, string? video = null)
    {
        foreach (var name in new[] { audio, background, video })
            if (name != null && (Path.GetFileName(name) != name || name is "" or "." or ".."))
                throw new ArgumentException(Tr("工程素材需在工程目录内。"));
        ProjectFile = ProjectFile with { AudioFile = audio, BackgroundFile = background, VideoFile = video };
    }

    public void SetVideoTrack(VideoTrack? track)
    {
        if (track != null)
        {
            static bool Invalid(string name) => name.IndexOfAny(['/', '\\', ':']) >= 0 || name is "" or "." or ".." ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
            foreach (var c in track.Validate().Clips)
                if (Invalid(c.Source) || c.Origin?.Source is { } origin && Invalid(origin))
                    throw new ArgumentException(Tr("工程素材需在工程目录内。"));
        }
        ProjectFile = ProjectFile with { VideoTrack = track };
    }

    public void SetMeter(TimeSignature meter)
    {
        if (!meter.IsValid()) throw new ArgumentOutOfRangeException(nameof(meter));
        ProjectFile = ProjectFile with { Meter = meter };
    }

    public void SetTimeline(IEnumerable<double> markers, double loopStart, double loopEnd)
    {
        var list = markers.Order().ToArray();
        if (list.SequenceEqual(ProjectFile.Markers) && loopStart == ProjectFile.LoopStart && loopEnd == ProjectFile.LoopEnd) return;
        ProjectFile = ProjectFile with { Markers = list, LoopStart = loopStart, LoopEnd = loopEnd };
    }

    private MaiForgeProjectSession(string root, byte[] bytes, MaiForgeUserSettings settings,
        MaiForgeProjectFile project, byte[]? sidecar, byte[]? draft, bool allowRepair)
    {
        RootDirectory = root;
        _original = bytes;
        _sidecar = sidecar;
        _draft = draft;
        _settings = settings;
        ProjectFile = _savedProject = project;
        var mode = SavedMode(project, sidecar);
        Editor = allowRepair ? SimaiDocumentEditor.OpenForEditing(bytes, settings.UndoLimit, mode)
            : new SimaiDocumentEditor(SimaiDocument.FromBytes(bytes, majdataAlpha: mode), settings.UndoLimit);
        HasPendingRecovery = draft is not null;
    }

    public static async Task<MaiForgeProjectSession> OpenAsync(string directory,
        MaiForgeUserSettings? settings = null, CancellationToken token = default, bool allowRepair = false)
    {
        settings ??= new MaiForgeUserSettings();
        settings.Validate();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var (chart, project, sidecar) = await ReadSavedAsync(root, token).ConfigureAwait(false);
        var draft = await VerifiedFile.ReadOptionalAsync(Path.Combine(root, ".maiforge", "recovery.json"), token).ConfigureAwait(false);
        return new MaiForgeProjectSession(root, chart, settings, project, sidecar, draft, allowRepair);
    }

    /// <summary>Read saved files only. A malformed difficulty must not block other outputs.</summary>
    public static async Task<(SimaiDocument Document, MaiForgeProjectFile Project)> ReadForExportAsync(
        string directory, Action<string, SimaiParseException> onError, CancellationToken token = default)
    {
        var (chart, project, sidecar) = await ReadSavedAsync(Path.GetFullPath(directory), token).ConfigureAwait(false);
        return (SimaiDocument.FromBytes(chart, onError, SavedMode(project, sidecar)), project);
    }

    private static bool? SavedMode(MaiForgeProjectFile project, byte[]? sidecar)
    {
        // Only an unbound import or an older project without a mode may infer it from the text.
        if (sidecar == null) return null;
        using var data = JsonDocument.Parse(sidecar);
        return data.RootElement.EnumerateObject().Any(p => p.Name.Equals("majdataAlpha", StringComparison.OrdinalIgnoreCase))
            ? project.MajdataAlpha : null;
    }

    private static async Task<(byte[] Chart, MaiForgeProjectFile Project, byte[]? Sidecar)> ReadSavedAsync(string root, CancellationToken token)
    {
        var chart = await File.ReadAllBytesAsync(Path.Combine(root, "maidata.txt"), token).ConfigureAwait(false);
        string state = Path.Combine(root, ".maiforge");
        var sidecar = await VerifiedFile.ReadOptionalAsync(Path.Combine(state, "project.json"), token).ConfigureAwait(false);
        var project = sidecar is null ? new MaiForgeProjectFile()
            : JsonSerializer.Deserialize<MaiForgeProjectFile>(sidecar, VerifiedFile.Json)
                ?? throw new FormatException(Tr("工程信息为空。"));
        if (project.SchemaVersion != 1)
            throw new NotSupportedException(Tr("工程版本不受支持，已停止写入。"));
        return (chart, project, sidecar);
    }

    public void SelectDifficulty(string? id)
    {
        if (id is not null && Editor.Document.Difficulties.All(d => d.Id != id))
            throw new ArgumentException(Fmt($"谱面中不存在难度 {id}。"), nameof(id));
        ProjectFile = ProjectFile with { SelectedDifficulty = id };
    }

    public void AttachSavedEditor(SimaiDocumentEditor editor)
    {
        if (!_original.AsSpan().SequenceEqual(editor.Document.GetEncodedBytes()) || HasPendingRecovery)
            throw new InvalidOperationException(Tr("另存时谱面已发生变化。"));
        if (editor.Document.MajdataAlpha && editor.Sheet != null)
        {
            var saved = AlphaMediaSheet.Load(RootDirectory);
            if (!saved.Encode().AsSpan().SequenceEqual(editor.Sheet.Encode()))
                throw new InvalidOperationException(Tr("另存时谱面已发生变化。"));
            editor.MarkSheetSaved(editor.Sheet, saved.Original);
        }
        _recoveryState = null;
        Editor = editor;
        Editor.MarkSaved(editor.Document);
    }

    /// <summary>Recovery is an explicit choice. Never overwrite a chart that changed after the draft.</summary>
    public void RestoreDraft()
    {
        if (!HasPendingRecovery || _draft is null || IsDirty)
            throw new InvalidOperationException(Tr("请在打开工程后、编辑之前恢复草稿。"));
        var draft = JsonSerializer.Deserialize<Draft>(_draft, VerifiedFile.Json);
        if (draft is not { SchemaVersion: 1, Project.SchemaVersion: 1, Chart: not null, Original: not null })
            throw new FormatException(Tr("恢复草稿损坏或版本不受支持。"));
        if (!_original.AsSpan().SequenceEqual(draft.Original) && !_original.AsSpan().SequenceEqual(draft.Chart))
            throw new IOException(Tr("原谱面已变化，无法直接恢复。草稿已保留。"));
        if (!_sidecar.AsSpan().SequenceEqual(draft.PreviousSidecar) &&
            !_sidecar.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(draft.Project, VerifiedFile.Json)))
            throw new IOException(Tr("工程信息已变化，无法直接恢复。草稿已保留。"));
        var recovered = new SimaiDocumentEditor(SimaiDocument.FromBytes(draft.Chart, majdataAlpha: draft.Project.MajdataAlpha), _settings.UndoLimit);
        recovered.RestoreText(Editor, draft.TextDrafts, draft.RepairIds);
        if (draft.Project.MajdataAlpha && draft.Timeline != null)
        {
            var saved = AlphaMediaSheet.Load(RootDirectory);
            if (!saved.Original.AsSpan().SequenceEqual(draft.PreviousTimeline) &&
                !saved.Original.AsSpan().SequenceEqual(draft.Timeline))
                throw new IOException(Tr("工程信息已变化，无法直接恢复。草稿已保留。"));
            recovered.RestoreSheet(saved, new AlphaMediaSheet(draft.Timeline));
        }
        Editor = recovered;
        ProjectFile = draft.Project;
        HasPendingRecovery = false;
    }

    public async Task DiscardDraftAsync(CancellationToken token = default)
    {
        await _writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await ClearDraftAsync(token).ConfigureAwait(false);
            HasPendingRecovery = false;
        }
        finally { _writes.Release(); }
    }

    public async Task RunAutoSaveAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_settings.AutoSaveSeconds));
        while (await timer.WaitForNextTickAsync(token))
            if (!HasPendingRecovery)
                await SaveDraftAsync(token);
    }

    public const int DefaultHistoryLimit = 15, MaxHistoryLimit = 100;
    public bool HistoryCleanupFailed { get; private set; }

    public Task AutoSaveAsync(int historyLimit = DefaultHistoryLimit, CancellationToken token = default)
    {
        if (historyLimit is < 1 or > MaxHistoryLimit) throw new ArgumentOutOfRangeException(nameof(historyLimit));
        return WriteAsync(false, token, historyLimit);
    }

    public Task SaveDraftAsync(CancellationToken token = default) => WriteAsync(true, token);
    public Task SaveAsync(CancellationToken token = default) => WriteAsync(false, token);

    private async Task WriteAsync(bool draftOnly, CancellationToken token, int? historyLimit = null)
    {
        await _writes.WaitAsync(token);
        try
        {
            if (HasPendingRecovery)
                throw new InvalidOperationException(Tr("请先恢复或放弃上次的草稿。"));
            if (historyLimit.HasValue) HistoryCleanupFailed = false;
            if (draftOnly && !IsDirty)
            {
                await ClearDraftAsync(token);
                return;
            }
            var document = Editor.Document;
            var revision = Editor.Revision;
            var project = ProjectFile with { MajdataAlpha = document.MajdataAlpha };
            var sheet = Editor.SheetDirty ? Editor.Sheet : null;
            var previousTimeline = Editor.SavedTimeline;
            var timelinePath = sheet == null ? null : AlphaAssets.LocalPath(RootDirectory, AlphaAssets.Timeline);
            if (!draftOnly && TextDrafts.Count > 0)
                throw new InvalidOperationException(Tr("请先修复未完成的文本草稿。"));

            if (_draft != null)
            {
                var file = new FileInfo(DraftPath);
                if (!file.Exists) _draft = null;
                else if (draftOnly && _recoveryState is { } state && state.Matches(Editor, project, sheet))
                {
                    if (file.Length != _draft.Length || file.LastWriteTimeUtc != state.Written)
                        await VerifiedFile.CheckAsync(DraftPath, _draft, token);
                    return;
                }
            }
            _recoveryState = null;
            var drafts = new Dictionary<string, string>(TextDrafts);
            var repairIds = drafts.Keys.Where(id => Editor.RepairBody(id) != null).ToArray();
            var frozen = project with { Markers = [.. project.Markers], Extra = project.Extra == null ? null : new(project.Extra) };
            bool recover = Editor.IsDirty || project != _savedProject;
            (byte[] Chart, byte[]? Timeline, byte[]? Draft) Encode()
            {
                var chart = document.GetEncodedBytes();
                var cues = sheet?.Encode();
                var data = recover ? JsonSerializer.SerializeToUtf8Bytes(new Draft(1, _original, chart, _sidecar,
                    frozen, drafts, repairIds, sheet == null ? null : previousTimeline, cues), VerifiedFile.Json) : null;
                return (chart, cues, data);
            }

            var (bytes, timeline, draft) = draftOnly || document.Text.Length >= 80000 || sheet != null
                ? await Task.Run(Encode, token) : Encode();
            if (draft != null)
            {
                if (!draft.AsSpan().SequenceEqual(_draft))
                {
                    await VerifiedFile.WriteAsync(DraftPath, draft, _draft, token);
                    _draft = draft;
                }
                else
                    await VerifiedFile.CheckAsync(DraftPath, _draft, token);
                if (draftOnly)
                    _recoveryState = new(revision, project, frozen.Markers, frozen.Extra, drafts, sheet, File.GetLastWriteTimeUtc(DraftPath));
            }
            else
                await ClearDraftAsync(token);
            if (draftOnly) return;
            bool changed = !_original.AsSpan().SequenceEqual(bytes);
            if (historyLimit.HasValue && !changed && sheet == null && project == _savedProject) return;

            await VerifiedFile.CheckAsync(ChartPath, _original, token);
            await VerifiedFile.CheckAsync(ProjectPath, _sidecar, token);
            if (timelinePath != null) await VerifiedFile.CheckAsync(timelinePath, previousTimeline, token);
            // Switching difficulty alone must not evict previous chart edits from history.
            bool contentChanged = changed || sheet != null || (project with { SelectedDifficulty = _savedProject.SelectedDifficulty }) != _savedProject;
            string? snapshot = historyLimit.HasValue && contentChanged
                ? await ProjectHistory.CaptureAsync(RootDirectory, _original, _sidecar, token,
                    document.MajdataAlpha ? previousTimeline : null) : null;
            if (_sidecar is null || project != _savedProject)
            {
                var metadata = JsonSerializer.SerializeToUtf8Bytes(frozen, VerifiedFile.Json);
                await VerifiedFile.WriteAsync(ProjectPath, metadata, _sidecar, token, backup: true);
                _sidecar = metadata;
                _savedProject = project;
                ProjectFile = ProjectFile with { MajdataAlpha = project.MajdataAlpha };
            }
            if (changed)
            {
                await VerifiedFile.WriteAsync(ChartPath, bytes, _original, token, chart: true, backup: true);
                _original = bytes;
            }
            if (sheet != null)
            {
                await VerifiedFile.WriteAsync(timelinePath!, timeline!, previousTimeline, token, backup:true);
                Editor.MarkSheetSaved(sheet, timeline);
            }
            Editor.MarkSaved(document);
            await ClearDraftAsync(CancellationToken.None);
            if (snapshot != null && historyLimit is int limit)
            {
                try { await Task.Run(() => ProjectHistory.Trim(RootDirectory, snapshot, limit)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    HistoryCleanupFailed = true;
                    System.Diagnostics.Trace.TraceWarning(ex.Message);
                }
            }
        }
        finally { _writes.Release(); }
    }

    private async Task ClearDraftAsync(CancellationToken token)
    {
        _recoveryState = null;
        if (_draft is null)
            return;
        if (File.Exists(DraftPath))
        {
            await VerifiedFile.CheckAsync(DraftPath, _draft, token);
            File.Delete(DraftPath);
        }
        _draft = null;
    }

    /// <summary>Only export the standard text file. Do not package private editor state or source media.</summary>
    public async Task ExportAsync(string targetDirectory, CancellationToken token = default)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException(Tr("导出目标已存在，请指定一个新目录。"));
        var bytes = Editor.Document.GetEncodedBytes();
        string staging = Path.Combine(Path.GetDirectoryName(target)!, $".export-{Guid.NewGuid():N}");
        try
        {
            await VerifiedFile.WriteAsync(Path.Combine(staging, "maidata.txt"), bytes, null, token, chart: true)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                File.Delete(Path.Combine(staging, "maidata.txt"));
                Directory.Delete(staging);
            }
        }
    }
}
