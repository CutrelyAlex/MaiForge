// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] AudioExtensions = [".wav", ".ogg", ".mp3", ".flac", ".m4a", ".aac", ".opus"];
    private static readonly string[] ImageExtensions = [".jpg", ".png", ".jpeg", ".webp"];
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".webm", ".avi"];

    private async Task<bool> CanLeave(bool closing = false)
    {
        await _autoWrite;
        if (_take.Count > 0) Pause();
        await AwaitEdits();
        var timing = closing ? PendingTiming : null;
        if (!Dirty && timing == null) return true;
        var message = closing ? Fmt($"关闭前要保存「{Doc.Metadata.Title ?? SourceLabel}」的修改吗？")
            : Tr("继续前是否保存当前工程？放弃会同时删除本次恢复草稿。");
        var details = new List<Control> { Label(message) };
        if (timing != null)
            details.Add(timing.Error is { } error ? Label(error, 13, Palette.Danger) : Label(Tr("保存时将一并应用节奏变化。")));
        if (closing && _session != null) details.Add(Label(Tr("放弃修改会同时删除本次恢复草稿。"), 12));
        int choice = await Dialog(Tr("有未保存的修改"), [.. details], Tr("保存"), Tr("放弃修改"), Tr("取消"));
        if (closing) Layout.IsEnabled = false;
        if (choice == 1)
        {
            if (timing?.Error != null) { Error(timing.Error); return false; }
            timing?.Apply();
            return await SaveProject(false);
        }
        if (choice != 2) return false;
        if (_session != null) await _session.DiscardDraftAsync();
        return true;
    }

    private void ClosingEditor(object? sender, WindowClosingEventArgs e)
    {
        if (_closeAllowed) return;
        DeferPreRender();
        if (_dismiss != null) { e.Cancel = true; _dismiss(); return; }
        if (_busy) { e.Cancel = true; return; }
        // The caption buttons do not take focus. Commit the active field before checking for changes.
        if (WorkspaceFocus() is Avalonia.Visual focused && InTextBox(focused))
            TopLevel.GetTopLevel(focused)?.FocusManager?.Focus(null);
        if (_take.Count > 0) Pause();
        if (_preparingCue == null && _autoWrite.IsCompleted && !Dirty && PendingTiming == null &&
            !_components.Busy && !_exports.Busy && _idleWork.IsCompleted) return;
        e.Cancel = true;
        Run(async () =>
        {
            await Task.Yield();
            if (_exports.Busy && await Dialog(Tr("导出任务"), [Label(Tr("仍有任务未完成，退出将取消这些任务。"))],
                Tr("取消任务并退出"), Tr("继续导出")) != 1) return;
            Layout.IsEnabled = false;
            if (!await CanLeave(closing: true)) return;
            await _idleWork;
            await _exports.Shutdown();
            await _components.Cancel();
            _closeAllowed = true;
            Close();
        });
    }
    private void ResetSong(SimaiDocumentEditor editor, MaiForgeProjectSession? session, string source, AudioTrack? track, string? background) =>
        LoadSong(editor, session, source, track, background, null);

    private sealed record OpenedChart(string File, Scene Scene, string Body, DraftAnalysis? Analysis, Artwork Backdrop);

    private void LoadSong(SimaiDocumentEditor editor, MaiForgeProjectSession? session, string source, AudioTrack? track, string? background,
        OpenedChart? opened)
    {
        using var update = new InspectorUpdate(this);
        _debounce.Stop();
        _editJob = null;
        _pendingText = false;
        DeferPreRender();
        _idleCompleted = null;
        CloseExport();
        if (_preview) SetPreview(false);
        Pause(); CancelGesture();
        _draftRedo = null;
        _openedSource = opened?.File;
        _editor = editor; _session = session; _source = source;
        ConfigureAutoSave();
        _streamDifficulty = null;
        _segmentOwner = null;
        _id = opened?.Scene.Chart.Id ?? session?.ProjectFile.SelectedDifficulty ?? Doc.Difficulties[0].Id;
        ForgetRhythm();
        ClearOnsets();
        OnsetMenu.IsVisible = false;
        _track = track; _background = background;
        _pendingAudio = _pendingVideo = null;
        _mediaDirty = false;
        _savedVideo = VideoTrack.Empty;
        _clipSelection = null;
        _cueClipboard = null;
        _videoSelection = _videoCopy = null;
        _videoCollapsed = _videoLocked = false;
        ClearThumbnails();
        if (opened != null) _art.ShareBackground(opened.Backdrop);
        else _art.LoadBackground(background);
        _art.SetVideo(null);
        ReleaseArchive();
        _hidden.Clear(); _locked.Clear(); _marks.Clear();
        _loopA = session?.ProjectFile.LoopStart ?? 0; _loopB = session?.ProjectFile.LoopEnd ?? 0;
        _marks.AddRange(session?.ProjectFile.Markers ?? []);
        _seconds = 0; _origin = -.15;
        LaneScroll.Value = 0;
        SetGridMeter(session?.ProjectFile.Meter ?? TimeSignature.CommonTime);
        _mediaInputs.Clear();
        ResetExportSong();
        BreakLock.IsChecked = ExLock.IsChecked = Repeat.IsChecked = Record.IsChecked = false;
        RefreshChart(false, true, null, opened);
        SetTool(Tool.Select);
        RefreshJacket();
        Redraw();
    }
    private async Task NewSong()
    {
        if (await ChooseChartMode() is not bool alpha || !await CanLeave()) return;
        ResetSong(new(SimaiDocument.Parse(Blank, majdataAlpha: alpha)), null, "新工程", null, null);
        SelectTab(2);
        Info(Tr("新工程   ·   导入音频后可调整 BPM 和首拍偏移"));
    }

    private async Task Import()
    {
        string? path = await ChooseFile(Tr("导入音频"), AudioExtensions);
        if (path == null) return;
        bool blank = _source == "内置练习" && !Dirty;
        if (!blank && Chart.Notes.Count > 0)
        {
            int choice = await Dialog(Tr("导入音频"), [Label(Path.GetFileName(path))], Tr("用于当前谱面"), Tr("新建空谱"), Tr("取消"));
            if (choice is not (1 or 2)) return;
            blank = choice == 2;
        }
        bool alpha = Doc.MajdataAlpha;
        if (blank)
        {
            if (await ChooseChartMode() is not bool mode || !await CanLeave()) return;
            alpha = mode;
        }
        Pause();
        await RequireMedia(MediaFeature.Audio);
        Info(Tr("解码音频并生成波形…"));
        var audio = await AudioTrack.Load(path, _components.Tool);
        if (blank || _session == null && !_editor.IsDirty && !VideoDirty && _source == "新工程")
        {
            var text = ChartEdit.Field(Blank, "title", Path.GetFileNameWithoutExtension(path));
            ResetSong(new(SimaiDocument.Parse(text, majdataAlpha: alpha)), null, "新工程", audio, null);
        }
        _previousAudio = null;
        ForgetRhythm();
        _track = audio; _pendingAudio = null; _mediaDirty = true;
        if (RhythmView) BuildMediaPanel();
        SelectTab(2);
        RefreshHeader(); Redraw();
        Info(Tr("音频已载入   ·   设置 BPM 和首拍后点击“应用节奏变化”"));
    }
    private async Task ChooseSkin()
    {
        var folder = await ChooseFolder(Tr("选择包含 tap.png 和 star.png 的皮肤目录"));
        if (folder == null) return;
        ApplySkin(folder);
    }
    private void ApplySkin(string? folder)
    {
        if (folder == null) throw new IOException(Tr("皮肤尚未安装。请选择其他皮肤目录。"));
        _art.LoadSkin(folder);
        BreakIcon.InvalidateVisual();
        ExIcon.InvalidateVisual();
        Redraw();
        LocalMedia.RememberSkin(folder);
        Info(Tr("皮肤  ·  ") + SkinLabel(folder) + "    " + _art.Skin.Count + Tr(" 张贴图"));
    }
    private async Task BackgroundImage()
    {
        var file = await ChooseFile(Tr("导入背景图"), ImageExtensions);
        if (file == null) return;
        await ReplaceBackground(file);
        _background = file; _mediaDirty = true;
        RefreshJacket();
        Redraw(); RefreshHeader();
    }
    private int PreviewWidth => HasExportFrame ? 540 * OutputFrameSize.Width / OutputFrameSize.Height : 960;
    private void UpdatePreviewAspect()
    {
        if (BatchVideo)
        {
            if (_batchPreview is { Video.Visible: true } preview && preview.Art.Video?.Width != PreviewWidth &&
                _components.Active is { } tool)
            {
                preview.Art.SetVideo(new BackgroundPreview(tool, Field.InvalidateVisual, Error, PreviewWidth));
                preview.Art.Video?.Seek(preview.Video, OutputVideoTime, _transport.Running, SquareBackground);
            }
            return;
        }
        if (_art.Video is { } video && video.Width != PreviewWidth && _components.Active is not null) RefreshVideo(true);
    }

    private async Task ReplaceBackground(string? path)
    {
        using var next = new Artwork();
        if (path != null) await Task.Run(() => next.LoadBackground(path));
        _art.ShareBackground(next);
    }

    private async Task ReloadBackground()
    {
        if (VideoPath != null) await RequireMedia(MediaFeature.Video);
        await ReplaceBackground(_background);
        RefreshJacket();
        await SetVideo(VideoPath);
        Redraw();
    }
    private static string? ResolveMedia(string root, string? name, string[] extensions, params string[] stems)
    {
        if (name != null)
        {
            if (Path.GetFileName(name) != name || !extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                throw new FormatException(Tr("工程的素材路径或类型无效。"));
            var file = Path.Combine(root, name);
            return File.Exists(file) ? file : null;
        }
        return stems.SelectMany(stem => extensions.Select(e => Path.Combine(root, stem + e))).FirstOrDefault(File.Exists);
    }
    private string? _openedSource;
    private string? _archiveRoot;
    private SharedAsset? _archive;
    private void ReleaseArchive()
    {
        _archiveRoot = null;
        _archive?.Dispose();
        _archive = null;
    }

    private static void CleanupArchive(string root)
    {
        try { Directory.Delete(root, true); }
        catch (IOException) { _ = RetryCleanup(root); }
        catch (UnauthorizedAccessException) { _ = RetryCleanup(root); }

        static async Task RetryCleanup(string root)
        {
            // A closing preview decoder may still hold the extracted video on Windows.
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(50 << i).ConfigureAwait(false);
                if (!Directory.Exists(root)) break;
                try { Directory.Delete(root, true); break; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    private async Task Open()
    {
        var file = await ChooseFile(Tr("打开谱面或压缩包"), [".txt", ".zip", ".adx"]);
        if (file == null || !await CanLeave()) return;
        await ImportProject(file);
    }
    private async Task OpenFolder()
    {
        var folder = await ChooseFolder(Tr("打开包含 maidata.txt 的工程文件夹"));
        if (folder == null) return;
        var file = Path.Combine(folder, "maidata.txt");
        if (!await Task.Run(() => File.Exists(file)))
            throw new IOException(Tr("所选目录中找不到 maidata.txt。"));
        if (await CanLeave()) await OpenFile(file);
    }
    private async Task ImportProject(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".adx" or ".zip")
        {
            var temp = Directory.CreateTempSubdirectory("MaiForge-Import-");
            bool enabled = Layout.IsEnabled;
            try
            {
                Layout.IsEnabled = false;
                Info(Tr("正在读取 ") + Path.GetFileName(path));
                var source = await Task.Run(() => ChartPackage.ExtractAsync(path, temp.FullName));
                var previous = _editor;
                await ReadSong(source, true);
                if (previous == _editor) return;
                _archiveRoot = temp.FullName;
                _archive = new SharedAsset(() => CleanupArchive(temp.FullName));
                _source = Path.GetFileName(path);
                _openedSource = path;
                RememberChart(path);
                RefreshHeader();
                if (Drafts.Count == 0 && _track != null) Info(Tr("压缩包已打开   ·   保存时选择工程目录，原压缩包保持不变"));
            }
            finally
            {
                Layout.IsEnabled = enabled;
                if (_archiveRoot != temp.FullName) await Task.Run(() => CleanupArchive(temp.FullName));
            }
        }
        else await OpenFile(path);
    }
    // A loose AUDIO effect in an Alpha folder must not become an extra copy of the main track.
    internal static IEnumerable<string> SongAudioCandidates(string root, SimaiDocument doc)
    {
        var effects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (doc.MajdataAlpha)
            foreach (var e in doc.Difficulties.SelectMany(c => c.Events).Where(e => e.Name == "AUDIO"))
            {
                var args = AlphaArguments.Split(e.Value);
                if (args.Length > 1 && bool.TryParse(args[0], out bool on) && on) effects.Add(args[1].Trim('"'));
            }
        return Directory.EnumerateFiles(root).Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
            && !effects.Contains(Path.GetFileName(f)));
    }

    private Task OpenFile(string file) => ReadSong(file, false);
    private async Task ReadSong(string file, bool detached)
    {
        Pause();
        bool enabled = Layout.IsEnabled;
        Layout.IsEnabled = false;
        if (!detached) Info(Tr("正在读取 ") + Path.GetFileName(file));
        try { await LoadProjectFile(file, detached); }
        finally { Layout.IsEnabled = enabled; }
    }

    private async Task LoadProjectFile(string file, bool detached)
    {
        var root = Path.GetDirectoryName(file)!;
        bool bound = !detached && Path.GetFileName(file).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase);
        var session = bound ? await Task.Run(() => MaiForgeProjectSession.OpenAsync(root, allowRepair: true)) : null;
        if (session?.HasPendingRecovery == true)
        {
            int action = await Dialog(Tr("发现恢复草稿"), [Label(file)], Tr("恢复"), Tr("丢弃草稿"), Tr("取消"));
            Layout.IsEnabled = false;
            if (action == 1) await Task.Run(session.RestoreDraft);
            else if (action == 2) await session.DiscardDraftAsync();
            else return;
        }
        var editor = session?.Editor ?? await Task.Run(async () => SimaiDocumentEditor.OpenForEditing(
            await File.ReadAllBytesAsync(file),
            majdataAlpha: detached && File.Exists(Path.Combine(root, AlphaAssets.Timeline)) ? true : null));
        string? broken = editor.Document.Difficulties.FirstOrDefault(d => editor.TextDrafts.ContainsKey(d.Id))?.Id;
        DraftAnalysis? analysis = null;
        if (broken != null)
        {
            analysis = await Task.Run(() => editor.Document.AnalyzeBody(broken, editor.TextDrafts[broken]));
            var issue = analysis.Errors.FirstOrDefault();
            string detail = issue == null ? Difficulty(broken) : Fmt($"{Difficulty(broken)} 正文第 {issue.Location.Line} 行第 {issue.Location.Column} 列　{issue.Message}");
            string message = bound ? Tr("问题难度保留原文，修复或删除后可直接保存到原工程。")
                : Tr("问题难度以原文草稿打开。预览会跳过错误音符并估算缺失的分隔，修复后请另存新工程。");
            if (await Dialog(Tr("部分难度需要修正"), [Label(detail), Label(message)],
                bound ? Tr("打开工程") : Tr("打开修复副本"), Tr("取消")) != 1) return;
        }
        Layout.IsEnabled = false;
        var (audio, choices, background, clips, video) = await Task.Run(() =>
        {
            var project = session?.ProjectFile;
            var audio = ResolveMedia(root, project?.AudioFile, AudioExtensions, "track", "music");
            var choices = audio == null && project?.AudioFile == null
                ? SongAudioCandidates(root, editor.Document).OrderBy(f => f).ToArray() : [];
            var background = ResolveMedia(root, project?.BackgroundFile, ImageExtensions, "bg", "background", "jacket");
            var clips = ReadVideoTrack(root, project);
            var video = clips == null ? ResolveMedia(root, project?.VideoFile, VideoExtensions, "pv", "bg", "bga")
                : clips.Clips.FirstOrDefault()?.Source;
            return (audio, choices, background, clips, video);
        });
        if (choices.Length == 1) audio = choices[0];
        else if (choices.Length > 1)
        {
            var box = Choice(choices.Select(f => Path.GetFileName(f)).ToArray());
            if (await Dialog(Tr("选择工程音频"), [box], Tr("导入"), Tr("取消")) != 1) return;
            audio = choices[box.SelectedIndex];
            Layout.IsEnabled = false;
        }
        AudioTrack? decoded = null;
        string? warning = null;
        var required = (audio != null ? MediaFeature.Audio : MediaFeature.None)
            | (video != null ? MediaFeature.Video : MediaFeature.None);
        bool loadMedia = await RequireMedia(required, chartOnly: true);
        Layout.IsEnabled = false;
        // Prepare preview indices while decoding the media.
        var doc = editor.Document;
        string? preferred = broken ?? _libraryOpenLevel ?? session?.ProjectFile.SelectedDifficulty;
        var source = doc.Difficulties.FirstOrDefault(c => c.Id == preferred) ?? doc.Difficulties[0];
        var body = editor.TextDrafts.GetValueOrDefault(source.Id) ?? doc.Text[source.BodySpan.Start..source.BodySpan.End];
        var display = _display;
        bool types = Types;
        var scene = Task.Run(() => PrepareScene(analysis is { Errors.Count: > 0 } ? analysis.Preview : source, display, types));

        // Decode into a separate lease. The displayed project and exports
        // keep their current images until this open is ready to commit.
        using var backdrop = new Artwork();
        var image = background == null ? Task.CompletedTask : Task.Run(() => backdrop.LoadBackground(background));
        if (!loadMedia) warning = Tr("仅打开了谱面。素材绑定已保留，可从文件菜单重新载入音视频。");
        else if (audio != null)
        {
            Info(Tr("正在载入音频…"));
            try
            {
                var tool = _components.Tool;
                decoded = await Task.Run(() => AudioTrack.Load(audio, tool));
            }
            catch (Exception ex) { warning = ex.Message; }
        }
        else if (session?.ProjectFile.AudioFile != null) warning = Tr("找不到工程音频，请重新导入。");
        try { await image; }
        catch (Exception ex) { warning = warning == null ? ex.Message : warning + "  ·  " + ex.Message; }
        var opened = new OpenedChart(file, await scene, body, analysis, backdrop);
        await WarmPreview(opened.Scene);
        LoadSong(editor, session, Path.GetFileName(file), decoded, background, opened);
        if (!detached) RememberChart(file);
        if (session != null && audio != null && session.ProjectFile.AudioFile == null &&
            !new[] { "track", "music" }.Contains(Path.GetFileNameWithoutExtension(audio), StringComparer.OrdinalIgnoreCase))
            session.SetMedia(Path.GetFileName(audio), session.ProjectFile.BackgroundFile, session.ProjectFile.VideoFile);
        if (decoded == null) _pendingAudio = audio;
        if (clips != null) _editor.BindVideo(_savedVideo = clips);
        _pendingVideo = video;
        if (loadMedia && video != null)
        {
            try { await SetVideo(video); }
            catch (IOException ex) { warning = ex.Message; }
        }
        else UpdateLaneScroll();
        _savedVideo = _editor.Video;
        RefreshHeader();
        if (broken != null)
        {
            Error(Tr("待修正难度 ") + string.Join("、", Drafts.Keys.Select(Difficulty)));
            return;
        }
        if (warning != null) Error(warning);
        else Info(Tr("已打开 ") + file);
    }

    private async Task WarmPreview(Scene scene)
    {
        if (scene.Alpha?.HasFilters != true) return;
        void Progress(int value)
        {
            WarmupProgress.Value = value;
            WarmupPercent.Text = value + "%";
        }
        WarmupTitle.Text = Tr("正在预热预览特效");
        Progress(0);
        PreviewWarmup.IsVisible = true;
        try { await _renderer.WarmAsync(scene, Progress, Field.InvalidateVisual); }
        finally { PreviewWarmup.IsVisible = false; }
    }

    private void ConfigureAutoSave()
    {
        _autosave.Stop();
        _autosave.Interval = TimeSpan.FromMinutes(_settings.AutoSaveMinutes);
        if (_settings.AutoSaveEnabled && _session != null) _autosave.Start();
    }

    private async Task AutoSaveProject()
    {
        if (!_settings.AutoSaveEnabled || _session is not { HasPendingRecovery: false } session) return;
        if (_busy || _editJob != null || _preparingCue != null || _pendingText || _applyingMedia || _gesture != null || _take.Count != 0 || _dismiss != null)
        {
            // Retry soon instead of missing an entire interval while the user finishes an edit.
            _autosave.Interval = TimeSpan.FromSeconds(5);
            return;
        }
        _autosave.Interval = TimeSpan.FromMinutes(_settings.AutoSaveMinutes);
        if (!Dirty) return;
        try
        {
            if (Drafts.Count != 0)
            {
                await session.SaveDraftAsync();
                return;
            }
            await SaveProjectFiles(null, _settings.AutoSaveHistory);
            if (_session != session) return;
            if (session.HistoryCleanupFailed) Error(Tr("已保存，但未能清理旧的历史版本。"));
            else if (!Dirty) Info(Tr("已自动保存   ·   ") + session.ChartPath);
        }
        catch (Exception ex)
        {
            if (_session == session) Error(Tr("自动保存失败   ·   ") + ex.Message);
        }
    }

    private async Task<bool> SaveProject(bool copy)
    {
        await _autoWrite;
        Pause();
        await AwaitEdits();
        CheckDrafts();
        string? target = null;
        if (_session == null || copy)
        {
            target = await ChooseDestinationFolder(Tr("选择新建或空的工程文件夹"));
            if (target == null) return false;
        }
        if (target != null && await Dialog(Tr("确认保存工程"), [Label(Tr("保存位置")),
            Label(Path.Combine(target, "maidata.txt"), 14, Palette.Accent),
            Label(Tr("新工程会包含谱面、音频和背景素材。"))], Tr("保存"), Tr("取消")) != 1) return false;
        Layout.IsEnabled = false;
        await WriteProject(target);
        Info(Tr("已保存   ·   ") + _session!.ChartPath);
        return true;
    }
    private string SafeName() => string.Concat((Doc.Metadata.Title ?? "MaiForge").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    private void CheckDrafts()
    {
        if (_preparingCue != null) throw new InvalidOperationException(Tr("正在解析…"));
        FlushText();
        if (Drafts.Count > 0) throw new InvalidOperationException(Tr("请先修正以下难度的草稿 ") + string.Join("、", Drafts.Keys.Select(Difficulty)));
    }
    private static async Task<string?> StageMedia(string? source, string directory, string stem)
    {
        if (source == null) return null;
        if (string.Equals(Path.GetDirectoryName(source), directory, StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(source);
        string name = stem + Path.GetExtension(source).ToLowerInvariant();
        if (File.Exists(Path.Combine(directory, name))) name = $"{stem}-{Guid.NewGuid():N}" + Path.GetExtension(source);
        string target = Path.Combine(directory, name);
        string temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output);
            File.Move(temporary, target);
        }
        finally { File.Delete(temporary); }
        return name;
    }
    private async Task WriteProject(string? target)
    {
        await SaveProjectFiles(target, null);
        ConfigureAutoSave();
    }

    private async Task SaveProjectFiles(string? target, int? history)
    {
        CheckDrafts();
        var session = _session;
        var names = new Dictionary<string, string>();
        var media = (AudioPath, _background, _editor.Video, _pendingVideo);
        if (target != null)
        {
            RequireEmpty(target);
            var staging = Path.Combine(Path.GetDirectoryName(target)!, ".studio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                await File.WriteAllBytesAsync(Path.Combine(staging, "maidata.txt"), Doc.GetEncodedBytes());
                var audio = await StageMedia(AudioPath, staging, "track");
                var bg = await StageMedia(_background, staging, "bg");
                var next = await MaiForgeProjectSession.OpenAsync(staging);
                next.AttachSavedEditor(new SimaiDocumentEditor(Doc));
                next.SelectDifficulty(_id);
                await StageVideos(next, audio, bg, names);
                if (Doc.MajdataAlpha)
                {
                    await CopyExtras(AlphaFiles(), staging, default);
                    if (CurrentSheet is { } sheet)
                        await File.WriteAllBytesAsync(Path.Combine(staging, AlphaAssets.Timeline), sheet.Encode());
                }
                next.SetMeter(_meter);
                next.SetTimeline(_marks, _loopA, _loopB);
                await next.SaveAsync();
                PublishDirectory(staging, target);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
            session = await MaiForgeProjectSession.OpenAsync(target);
            session.AttachSavedEditor(_editor);
        }
        else if (session != null)
        {
            session.SelectDifficulty(_id);
            session.SetMeter(_meter);
            session.SetTimeline(_marks, _loopA, _loopB);
            if (_mediaDirty || VideoDirty)
            {
                string? audio = AudioPath == null ? session.ProjectFile.AudioFile : await StageMedia(AudioPath, session.RootDirectory, "track");
                string? bg = _background == null ? session.ProjectFile.BackgroundFile : await StageMedia(_background, session.RootDirectory, "bg");
                await StageVideos(session, audio, bg, names);
            }
            if (history is int limit) await session.AutoSaveAsync(limit);
            else await session.SaveAsync();
        }
        else throw new InvalidOperationException(Tr("请选择工程目录。"));
        // An automatic write does not lock the editor. Do not mark newer media edits as saved.
        if (history.HasValue && (_session != session || media != (AudioPath, _background, _editor.Video, _pendingVideo)))
        {
            if (_session == session) { _mediaDirty = true; RefreshHeader(); }
            return;
        }
        _session = session;
        if (_track != null && session.ProjectFile.AudioFile is { } name)
            _track = _track with { Path = Path.Combine(session.RootDirectory, name) };
        if (_pendingAudio != null && session.ProjectFile.AudioFile is { } soundFile)
            _pendingAudio = Path.Combine(session.RootDirectory, soundFile);
        if (_background != null && session.ProjectFile.BackgroundFile is { } image)
            _background = Path.Combine(session.RootDirectory, image);
        RebindVideos(session, names);
        // Keep extracted files while video history, clipboard or audio restore can still use them.
        if (_archiveRoot != null && !_editor.CanUndo && !_editor.CanRedo && _videoCopy == null && _previousAudio == null) ReleaseArchive();
        _openedSource = _session.ChartPath;
        if (history == null) RememberChart(_openedSource);
        if (Doc.MajdataAlpha) { PrepareAlphaImages(); PrepareAlphaMedia(); ArrangeLanes(); }
        _source = "maidata.txt"; _mediaDirty = false;
        AnalyzeOn(CheckTiming.Save);
        RefreshHeader();
    }

    private static void RequireEmpty(string path)
    {
        if (File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            throw new IOException(Tr("目标目录非空，请选择空目录或新建目录。"));
    }
    private static void PublishDirectory(string staging, string target)
    {
        RequireEmpty(target);
        if (!Directory.Exists(target)) { Directory.Move(staging, target); return; }
        foreach (string file in Directory.GetFiles(staging)) File.Move(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (string dir in Directory.GetDirectories(staging)) Directory.Move(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
