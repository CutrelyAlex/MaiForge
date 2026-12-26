// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using MaiForge.Core;
using MaiForge.Simai;
using System.IO.Compression;
using System.Text;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] AudioExtensions = [".wav", ".ogg", ".mp3", ".flac", ".m4a", ".aac", ".opus"];
    private static readonly string[] ImageExtensions = [".jpg", ".png", ".jpeg", ".webp"];
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".webm", ".avi"];
    private async Task<bool> CanLeave()
    {
        FlushText();
        if (_take.Count > 0) Pause();
        if (!Dirty) return true;
        int choice = await Dialog(Tr("有未保存的修改"), [Label(Tr("继续前是否保存当前工程？放弃会同时删除本次恢复草稿。"))], Tr("保存"), Tr("放弃修改"), Tr("取消"));
        if (choice == 1) return await SaveProject(false);
        if (choice != 2) return false;
        if (_session != null) await _session.DiscardDraftAsync();
        return true;
    }

    private void ClosingEditor(object? sender, WindowClosingEventArgs e)
    {
        if (_closeAllowed) return;
        if (_dismiss != null) { e.Cancel = true; _dismiss(); return; }
        if (_take.Count > 0) Pause();
        FlushText();
        if (!_busy && !Dirty && !_components.Busy) return;
        e.Cancel = true;
        if (_busy) return;
        Run(async () =>
        {
            await Task.Yield();
            if (!await CanLeave()) return;
            await _components.Cancel();
            _closeAllowed = true;
            Close();
        });
    }
    private void ResetSong(SimaiDocumentEditor editor, MaiForgeProjectSession? session, string source, AudioTrack? track, string? background)
    {
        Pause(); CancelGesture();
        _looseDrafts.Clear();
        _draftRedo = null;
        _editor = editor; _session = session; _source = source;
        _id = session?.ProjectFile.SelectedDifficulty ?? Doc.Difficulties[0].Id;
        _track = track; _background = background;
        _pendingAudio = _pendingVideo = null;
        _mediaDirty = false;
        _art.LoadBackground(null);
        _art.SetVideo(null);
        ReleaseArchive();
        _hidden.Clear(); _locked.Clear(); _marks.Clear();
        _loopA = session?.ProjectFile.LoopStart ?? 0; _loopB = session?.ProjectFile.LoopEnd ?? 0;
        _marks.AddRange(session?.ProjectFile.Markers ?? []);
        _seconds = 0; _origin = -.15;
        LaneScroll.Value = 0;
        SetGridMeter(session?.ProjectFile.Meter ?? TimeSignature.CommonTime);
        BreakLock.IsChecked = ExLock.IsChecked = Repeat.IsChecked = Record.IsChecked = false;
        Reload();
        SetTool(Tool.Select);
        if (_background != null) Guard(() => _art.LoadBackground(_background));
        Redraw();
    }
    private async Task NewSong()
    {
        if (!await CanLeave()) return;
        ResetSong(new(SimaiDocument.Parse(Blank)), null, "新工程", null, null);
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
        if (blank && !await CanLeave()) return;
        Pause();
        await RequireMedia(MediaFeature.Audio);
        Info(Tr("解码音频并生成波形…"));
        var audio = await AudioTrack.Load(path, _components.Tool);
        if (blank || _session == null && !_editor.IsDirty && _source == "新工程")
        {
            var text = ChartEdit.Field(Blank, "title", Path.GetFileNameWithoutExtension(path));
            ResetSong(new(SimaiDocument.Parse(text)), null, "新工程", audio, null);
        }
        _track = audio; _pendingAudio = null; _mediaDirty = true;
        SelectTab(2);
        RefreshHeader(); Redraw();
        Info(Tr("音频已载入   ·   设置 BPM 和首拍后点击“应用工程信息”"));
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
        _art.LoadBackground(file); _background = file; _mediaDirty = true;
        Redraw(); RefreshHeader();
    }
    private void SetVideo(string? file)
    {
        _art.SetVideo(file == null ? null : new BackgroundPreview(file, _components.Tool, Field.InvalidateVisual, Error));
        _pendingVideo = null;
        _art.Video?.Seek(_seconds);
    }
    private async Task ReloadBackground()
    {
        if (VideoPath != null) await RequireMedia(MediaFeature.Video);
        _art.LoadBackground(_background);
        SetVideo(VideoPath);
        Redraw();
    }
    private async Task BackgroundVideo()
    {
        var file = await ChooseFile(Tr("导入背景视频（仅画面）"), VideoExtensions);
        if (file == null) return;
        await RequireMedia(MediaFeature.Video);
        SetVideo(file); _mediaDirty = true;
        Redraw(); RefreshHeader();
        Info(Tr("已载入背景视频。关闭判定区可查看完整背景。"));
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
    private string? _archiveRoot;
    private void ReleaseArchive()
    {
        var root = _archiveRoot;
        _archiveRoot = null;
        if (root == null) return;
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
        if (!File.Exists(Path.Combine(folder, "maidata.txt")))
            throw new IOException(Tr("所选目录中找不到 maidata.txt。"));
        if (!await CanLeave()) return;
        await ImportProject(folder);
    }
    private async Task ImportProject(string path)
    {
        if (Directory.Exists(path)) path = Path.Combine(path, "maidata.txt");
        if (Path.GetExtension(path).ToLowerInvariant() is ".adx" or ".zip")
        {
            var temp = Directory.CreateTempSubdirectory("MaiForge-Import-");
            try
            {
                Layout.IsEnabled = false;
                Info(Tr("正在读取 ") + Path.GetFileName(path));
                var source = await ChartPackage.ExtractAsync(path, temp.FullName);
                var previous = _editor;
                await ReadSong(source, true);
                if (previous == _editor) return;
                _archiveRoot = temp.FullName;
                _source = Path.GetFileName(path);
                RefreshHeader();
                if (Drafts.Count == 0 && _track != null) Info(Tr("压缩包已打开   ·   保存时选择工程目录，原压缩包保持不变"));
            }
            finally
            {
                if (_archiveRoot != temp.FullName) temp.Delete(true);
                Layout.IsEnabled = true;
            }
        }
        else await OpenFile(path);
    }
    private Task OpenFile(string file) => ReadSong(file, false);
    private async Task ReadSong(string file, bool detached)
    {
        Pause();
        var root = Path.GetDirectoryName(file)!;
        MaiForgeProjectSession? session = null;
        SimaiDocumentEditor editor;
        Dictionary<string, string> drafts = [];
        try
        {
            if (!detached && Path.GetFileName(file).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase))
            {
                session = await MaiForgeProjectSession.OpenAsync(root);
                if (session.HasPendingRecovery)
                {
                    int action = await Dialog(Tr("发现恢复草稿"), [Label(file)], Tr("恢复"), Tr("丢弃草稿"), Tr("取消"));
                    if (action == 1) session.RestoreDraft();
                    else if (action == 2) await session.DiscardDraftAsync();
                    else return;
                }
                editor = session.Editor;
            }
            else editor = new SimaiDocumentEditor(SimaiDocument.FromBytes(await File.ReadAllBytesAsync(file)));
        }
        catch (SimaiParseException error)
        {
            var (snapshot, broken) = SimaiDocument.OpenForRepair(await File.ReadAllBytesAsync(file));
            if (broken.Count == 0) throw;
            var first = broken.OrderBy(pair => snapshot.Difficulties.ToList().FindIndex(d => d.Id == pair.Key)).First();
            var issue = snapshot.AnalyzeBody(first.Key, first.Value).Errors.FirstOrDefault();
            string detail = issue == null ? error.Message : Fmt($"{Difficulty(first.Key)} 正文第 {issue.Location.Line} 行第 {issue.Location.Column} 列　{issue.Message}");
            if (await Dialog(Tr("部分难度需要修正"), [Label(detail), Label(Tr("问题难度以原文草稿打开。预览会跳过错误音符并估算缺失的分隔，修复后请另存新工程。"))],
                Tr("打开修复副本"), Tr("取消")) != 1) return;
            session = null;
            editor = new SimaiDocumentEditor(snapshot);
            drafts = broken;
        }
        var audio = ResolveMedia(root, session?.ProjectFile.AudioFile, AudioExtensions, "track", "music");
        if (audio == null && session?.ProjectFile.AudioFile == null)
        {
            var choices = Directory.EnumerateFiles(root).Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f).ToArray();
            if (choices.Length == 1) audio = choices[0];
            else if (choices.Length > 1)
            {
                var box = Choice(choices.Select(f => Path.GetFileName(f)).ToArray());
                if (await Dialog(Tr("选择工程音频"), [box], Tr("导入"), Tr("取消")) != 1) return;
                audio = choices[box.SelectedIndex];
            }
        }
        var background = ResolveMedia(root, session?.ProjectFile.BackgroundFile, ImageExtensions, "bg", "background", "jacket");
        var video = ResolveMedia(root, session?.ProjectFile.VideoFile, VideoExtensions, "pv", "bg", "bga");
        Layout.IsEnabled = false;
        AudioTrack? decoded = null;
        string? warning = null;
        var required = (audio != null ? MediaFeature.Audio : MediaFeature.None)
            | (video != null ? MediaFeature.Video : MediaFeature.None);
        bool loadMedia = await RequireMedia(required, chartOnly: true);
        if (!loadMedia) warning = Tr("仅打开了谱面。素材绑定已保留，可从文件菜单重新载入音视频。");
        else if (audio != null)
        {
            Info(Tr("正在载入音频…"));
            try { decoded = await AudioTrack.Load(audio, _components.Tool); }
            catch (Exception ex) { warning = ex.Message; }
        }
        else if (session?.ProjectFile.AudioFile != null) warning = Tr("找不到工程音频，请重新导入。");
        ResetSong(editor, session, Path.GetFileName(file), decoded, background);
        if (session != null && audio != null && session.ProjectFile.AudioFile == null &&
            !new[] { "track", "music" }.Contains(Path.GetFileNameWithoutExtension(audio), StringComparer.OrdinalIgnoreCase))
            session.SetMedia(Path.GetFileName(audio), session.ProjectFile.BackgroundFile, session.ProjectFile.VideoFile);
        if (decoded == null) _pendingAudio = audio;
        if (loadMedia) SetVideo(video);
        else _pendingVideo = video;
        RefreshHeader();
        if (drafts.Count > 0)
        {
            foreach (var pair in drafts) Drafts.Add(pair.Key, pair.Value);
            _id = Doc.Difficulties.First(d => drafts.ContainsKey(d.Id)).Id; Reload();
            Error(Tr("修复副本    ·    待修正难度 ") + string.Join("、", drafts.Keys.Select(Difficulty)));
            return;
        }
        if (warning != null) Error(warning);
        else Info(Tr("已打开 ") + file);
    }

    private async Task<bool> SaveProject(bool copy)
    {
        CheckDrafts();
        Pause();
        string? target = null;
        if (_session == null || copy)
        {
            target = await ChooseDestinationFolder(Tr("选择新建或空的工程文件夹"));
            if (target == null) return false;
        }
        string destination = target ?? _session!.RootDirectory;
        if (await Dialog(Tr("确认保存工程"), [Label(Tr("保存位置")), Label(Path.Combine(destination, "maidata.txt"), 14, "#71E2C7"),
            Label(target == null ? Tr("保存全部难度和工程信息，替换前备份旧谱面。") : Tr("新工程会包含谱面、音频和背景素材。"))], Tr("保存"), Tr("取消")) != 1) return false;
        Layout.IsEnabled = false;
        await WriteProject(target);
        Info(Tr("已保存   ·   ") + _session!.ChartPath);
        return true;
    }
    private string SafeName() => string.Concat((Doc.Metadata.Title ?? "MaiForge").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    private void CheckDrafts()
    {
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
        CheckDrafts();
        var session = _session;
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
                var video = await StageMedia(VideoPath, staging, "pv");
                var next = await MaiForgeProjectSession.OpenAsync(staging);
                next.SelectDifficulty(_id); next.SetMedia(audio, bg, video);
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
            if (_mediaDirty)
            {
                string? audio = AudioPath == null ? session.ProjectFile.AudioFile : await StageMedia(AudioPath, session.RootDirectory, "track");
                string? bg = _background == null ? session.ProjectFile.BackgroundFile : await StageMedia(_background, session.RootDirectory, "bg");
                string? video = VideoPath == null ? session.ProjectFile.VideoFile : await StageMedia(VideoPath, session.RootDirectory, "pv");
                session.SetMedia(audio, bg, video);
            }
            await session.SaveAsync();
        }
        else throw new InvalidOperationException(Tr("请选择工程目录。"));
        _session = session;
        if (_track != null && session.ProjectFile.AudioFile is { } name)
            _track = _track with { Path = Path.Combine(session.RootDirectory, name) };
        if (_pendingAudio != null && session.ProjectFile.AudioFile is { } soundFile)
            _pendingAudio = Path.Combine(session.RootDirectory, soundFile);
        if (_pendingVideo != null && session.ProjectFile.VideoFile is { } videoFile)
            _pendingVideo = Path.Combine(session.RootDirectory, videoFile);
        if (_background != null && session.ProjectFile.BackgroundFile is { } image)
            _background = Path.Combine(session.RootDirectory, image);
        if (_art.Video is { } previous && session.ProjectFile.VideoFile is { } clip)
        {
            var savedVideo = Path.Combine(session.RootDirectory, clip);
            if (!string.Equals(previous.Path, savedVideo, StringComparison.OrdinalIgnoreCase))
            {
                // A save must still succeed if the preview executable disappeared or changed.
                if (_components.Ready(MediaFeature.Video)) SetVideo(savedVideo);
                else
                {
                    _art.SetVideo(null);
                    _pendingVideo = savedVideo;
                }
                if (_archiveRoot != null) await previous.Completion;
            }
        }
        ReleaseArchive();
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
    private async Task ExportFolder(string target)
    {
        RequireEmpty(target);
        var staging = Path.Combine(Path.GetDirectoryName(target)!, ".studio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(staging, "maidata.txt"), Doc.GetEncodedBytes());
            await StageMedia(AudioPath, staging, "track");
            await StageMedia(_background, staging, "bg");
            await StageMedia(VideoPath, staging, "pv");
            PublishDirectory(staging, target);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private async Task AddAudio(ZipArchive zip, string trackPath, bool adx)
    {
        string ext = Path.GetExtension(trackPath).ToLowerInvariant();
        if (!adx || ext is ".mp3" or ".ogg")
        {
            await zip.CreateEntryFromFileAsync(trackPath, "track" + ext, CompressionLevel.NoCompression);
            return;
        }
        // The ADX package reader looks for track.mp3, then track.ogg.
        using var encoder = _components.Tool.Start(["-v", "error", "-nostdin", "-i", trackPath, "-map", "0:a:0",
            "-ac", "2", "-ar", "48000", "-c:a", "libvorbis", "-q:a", "8", "-f", "ogg", "pipe:1"]);
        var log = encoder.StandardError.ReadToEndAsync();
        try
        {
            await using var output = zip.CreateEntry("track.ogg", CompressionLevel.NoCompression).Open();
            await encoder.StandardOutput.BaseStream.CopyToAsync(output);
            await encoder.WaitForExitAsync();
            if (encoder.ExitCode != 0) throw new IOException(Tr("ADX 音频转换失败  ") + await log);
        }
        finally { Ffmpeg.Stop(encoder); }
    }

    private async Task WriteChart(string path, bool bundle)
    {
        bool adx = bundle && Path.GetExtension(path).Equals(".adx", StringComparison.OrdinalIgnoreCase);
        if (adx && AudioPath is { } audio && Path.GetExtension(audio).ToLowerInvariant() is not (".mp3" or ".ogg"))
            await RequireMedia(MediaFeature.Vorbis);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (bundle)
            {
                await using var zip = ZipFile.Open(temp, ZipArchiveMode.Create, Encoding.UTF8);
                await using (var entry = zip.CreateEntry("maidata.txt").Open()) await entry.WriteAsync(Doc.GetEncodedBytes());
                if (adx)
                {
                    await using var metadata = zip.CreateEntry("chart.json").Open();
                    await metadata.WriteAsync(ChartPackage.AdxMetadata(Doc));
                }
                if (AudioPath != null) await AddAudio(zip, AudioPath, adx);
                if (_background != null) await zip.CreateEntryFromFileAsync(_background, "bg" + Path.GetExtension(_background), CompressionLevel.NoCompression);
                if (VideoPath != null) await zip.CreateEntryFromFileAsync(VideoPath, "pv" + Path.GetExtension(VideoPath), CompressionLevel.NoCompression);
            }
            else await File.WriteAllBytesAsync(temp, Doc.GetEncodedBytes());
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
