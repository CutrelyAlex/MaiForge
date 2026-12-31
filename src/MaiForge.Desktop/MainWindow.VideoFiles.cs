// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private VideoTrack _savedVideo = VideoTrack.Empty;
    private bool VideoDirty => _editor.Video.Hidden != _savedVideo.Hidden ||
        !_editor.Video.Clips.Equals(_savedVideo.Clips) && !_editor.Video.Clips.SequenceEqual(_savedVideo.Clips);
    private string? VideoPath => _editor.Video.Clips.FirstOrDefault()?.Source ?? _pendingVideo;

    private static VideoTrack? ReadVideoTrack(string root, MaiForgeProjectFile? project)
    {
        if (project?.VideoTrack is not { } stored) return null;
        if (stored.Clips.IsEmpty) return stored.Validate();
        string Resolve(string name)
        {
            if (name.IndexOfAny(['/', '\\', ':']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new FormatException(Tr("工程的素材路径或类型无效。"));
            return ResolveMedia(root, name, VideoExtensions) ?? Path.Combine(root, name);
        }
        return stored.Validate().MapSources(Resolve, Resolve);
    }

    private async Task SetVideo(string? file)
    {
        if (file != null && _editor.Video.Clips.IsEmpty)
        {
            var editor = _editor;
            var ms = await BackgroundReader.DurationMs(file, _components.Tool);
            if (editor != _editor) throw new OperationCanceledException();
            editor.BindVideo(new([new(file, ms, 0, 0, ms, VideoTail.Hold)]));
        }
        _pendingVideo = null;
        RefreshVideo(true);
    }

    private void RefreshVideo(bool restart = false)
    {
        if (restart) { _art.SetVideo(null); ClearThumbnails(); }
        if (!_editor.Video.Visible || _pendingVideo != null)
            _art.SetVideo(null);
        else if (_art.Video == null && _components.Ready(MediaFeature.Video))
            _art.SetVideo(new BackgroundPreview(_components.Tool, Field.InvalidateVisual, Error, PreviewWidth));
        _art.Video?.Seek(_editor.Video, OutputView ? OutputVideoTime : _seconds, _transport.Running, OutputView && SquareBackground);
        UpdateLaneScroll();
        _hits.Clear();
        _holdBodies.Clear();
        Redraw();
    }

    private async Task BackgroundVideo()
    {
        if (_videoLocked) { Error(Tr("请先解锁视频轨。")); return; }
        var file = await ChooseFile(Tr("导入背景视频（仅画面）"), VideoExtensions);
        if (file == null) return;
        await RequireMedia(MediaFeature.Video);
        if (_pendingVideo != null) await SetVideo(_pendingVideo);
        var ms = await BackgroundReader.DurationMs(file, _components.Tool);
        var track = _editor.Video;
        var start = track.Clips.IsEmpty ? 0 : FreeVideoStart((long)Math.Round(_seconds * 1000), ms);
        var clip = new VideoClip(file, ms, start, 0, ms);
        CommitVideo(track.Replace(null, clip), clip);
        if (start > 0) Seek(start / 1000d);
        Info(Tr("已载入背景视频。关闭判定区可查看完整背景。"));
    }

    private async Task StageVideos(MaiForgeProjectSession session, string? audio, string? bg, Dictionary<string, string> names)
    {
        var track = _editor.Video;
        var video = VideoPath;
        var root = session.RootDirectory;
        foreach (var file in track.Clips.Select(c => c.Source).Distinct())
            names[file] = (await StageMedia(file, root, names.Count == 0 ? "pv" : $"pv-{names.Count + 1}"))!;
        if (track.Clips.IsEmpty && video is { } pending)
            names[pending] = (await StageMedia(pending, root, "pv"))!;
        string? first = video == null ? null : names[video];
        session.SetMedia(audio, bg, first);
        // Keep the timing even when the original is outside the project. Never copy or publish it implicitly.
        string? LocalOriginal(string file) => string.Equals(Path.GetDirectoryName(file), root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? Path.GetFileName(file) : null;
        // An explicit empty list suppresses legacy pv.* discovery after deleting the last clip.
        session.SetVideoTrack(track.Clips.IsEmpty && video != null ? null : track.MapSources(path => names[path], LocalOriginal));
    }

    private void RebindVideos(MaiForgeProjectSession session, Dictionary<string, string> names)
    {
        if (names.Count > 0)
        {
            string Saved(string path) => names.TryGetValue(path, out var name) ? Path.Combine(session.RootDirectory, name) : path;
            int index = _videoSelection == null ? -1 : _editor.Video.Clips.IndexOf(_videoSelection);
            _editor.RemapVideos(Saved);
            if (index >= 0) _videoSelection = _editor.Video.Clips[index];
            if (_videoCopy is { } copy) _videoCopy = copy with { Source = Saved(copy.Source) };
            if (_pendingVideo != null) _pendingVideo = Saved(_pendingVideo);
            if (!_components.Ready(MediaFeature.Video)) _pendingVideo = VideoPath;
            RefreshVideo(true);
            if (index >= 0) RefreshInspector();
        }
        _savedVideo = _editor.Video;
    }
}
