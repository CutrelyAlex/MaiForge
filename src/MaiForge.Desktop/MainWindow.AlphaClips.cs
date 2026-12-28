// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MaiForge.Simai.Alpha;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private const int FirstClipLane = MediaLane + 1, LastClipLane = FirstClipLane + 3;
    private AlphaMediaClip? _clipSelection, _clipCopy;
    private AlphaMediaSheet? CurrentSheet => Doc.MajdataAlpha && _editor.Sheet is { } sheet &&
        (sheet != AlphaMediaSheet.Empty || _editor.SheetDirty) ? sheet : null;
    private static int ClipLane(AlphaMediaClip clip) => FirstClipLane + 2 * clip.Track + clip.TrackIndex;
    private static string ClipName(int lane) => lane < FirstClipLane + 2
        ? LocalizedAlpha("视频 ", "Video ", "映像 ") + (lane - FirstClipLane + 1)
        : LocalizedAlpha("音频 ", "Audio ", "音声 ") + (lane - FirstClipLane - 1);

    private AlphaMediaClip DragClip(AlphaMediaClip clip, Gesture g)
    {
        var next = clip.TimelineStart + (g.To.X - g.From.X) / g.PixelsPerSecond;
        var at = g.Mods.HasFlag(KeyModifiers.Alt) ? next : At(SnapAt(next));
        int row = Row(g.To.Y);
        int lane = row >= 1 && row <= Rows ? _rows[row - 1] : -1;
        int index = lane - FirstClipLane - clip.Track * 2;
        return clip with { TimelineStart = Math.Max(0, at), TrackIndex = index is 0 or 1 ? index : clip.TrackIndex };
    }

    private void DrawClips(Ink d, float width, float height)
    {
        if (_editor.Sheet is not { } sheet) return;
        foreach (var source in sheet.Clips)
        {
            bool selected = ReferenceEquals(_clipSelection, source);
            var clip = selected && _gesture is { Mode: Drag.Clip } g && Math.Abs(g.To.X - g.From.X) + Math.Abs(g.To.Y - g.From.Y) > 4 ? DragClip(source, g) : source;
            int lane = ClipLane(clip);
            if (_hidden.Contains(lane)) continue;
            float y = Y(_rows.IndexOf(lane) + 1);
            if (y + RowHeight / 2 < Top || y - RowHeight / 2 > height) continue;
            float left = X(clip.TimelineStart), right = Math.Max(left + 4, X(clip.End));
            if (left > width || right < Gutter) continue;
            float x = Math.Max(Gutter, left), w = Math.Min(width, right) - x, h = Math.Min(23, RowHeight - 3);
            uint color = selected ? 0xFFE3A9u : clip.Track == 0 ? 0x8ABFF0u : 0x8ACEA5u;
            d.Box(x, y - h / 2, w, h, selected ? color : 0x58000000u | color, 3);
            d.C.Save();
            d.C.ClipRect(new(x, y - h / 2, x + w, y + h / 2));
            d.Box(left, y - h / 2, 3, h, color);
            if (clip.FadeIn > 0) d.Line(new(left, y + h / 2), new(X(clip.TimelineStart + clip.FadeIn), y - h / 2), color, 1);
            if (clip.FadeOut > 0) d.Line(new(X(clip.End - clip.FadeOut), y - h / 2), new(right, y + h / 2), color, 1);
            if (w > 22) d.Label(Path.GetFileName(clip.SourcePath), new(x + 6, y), Math.Min(11, h - 1),
                selected ? 0x202327 : Palette.Rgb(Palette.Text), SKTextAlign.Left);
            d.C.Restore();
        }
    }

    private bool PressClipLane(int lane, Point p, PointerPressedEventArgs e, bool right)
    {
        if (_locked.Contains(lane) || _hidden.Contains(lane)) return true;
        BeforeEdit();
        var clips = _editor.Sheet?.Clips;
        var hit = p.X < Gutter ? null : clips?.LastOrDefault(c => ClipLane(c) == lane &&
            p.X >= X(c.TimelineStart) - 1 && p.X <= Math.Max(X(c.TimelineStart) + 4, X(c.End)));
        if (hit == null)
        {
            if (!right) Run(() => AddClip(lane, p.X < Gutter ? _seconds : At(SnapAt(Time(p.X)))));
            return true;
        }
        if (right || _tool == Tool.Erase) { CommitClip(hit, null); return true; }
        SelectClip(hit);
        _gesture = new(Drag.Clip, false, p, e.KeyModifiers, 0, null, _origin, _editor.Revision, e.Pointer, false)
            { PixelsPerSecond = _pps };
        e.Pointer.Capture(Timeline);
        return true;
    }

    private void SelectClip(AlphaMediaClip? clip)
    {
        _editor.SelectMany([]);
        SyncSelection();
        _alphaStart = _alphaTool = null;
        _clipSelection = clip;
        if (_showCode) Highlight();
        SelectTab(0);
        if (clip != null)
        {
            double y = Y(_rows.IndexOf(ClipLane(clip)) + 1);
            var max = Timeline.Bounds.Height - RowHeight / 2;
            var min = Top + RowHeight / 2;
            if (max >= min) LaneScroll.Value += y - Math.Clamp(y, min, max);
            Seek(clip.TimelineStart, false);
        }
        RefreshHeader();
        Redraw();
    }

    private void CommitClip(AlphaMediaClip? previous, AlphaMediaClip? next)
    {
        BeforeEdit();
        if (!Doc.MajdataAlpha || _editor.Sheet == null) return;
        if (previous != null && _locked.Contains(ClipLane(previous)) || next != null && _locked.Contains(ClipLane(next)))
            throw new InvalidOperationException(Tr("目标轨道已锁定。"));
        if (next != null && AlphaRoot != null) MaiForge.Simai.AlphaAssets.LocalPath(AlphaRoot, next.SourcePath);
        if (!_editor.EditClip(previous, next, Tr("修改属性"))) return;
        _draftRedo = null;
        PrepareAlphaMedia();
        ArrangeLanes();
        var list = _editor.Sheet.Clips;
        SelectClip(next == null ? null : previous == null ? list[^1] : list.Single(c => c.Index == previous.Index));
    }

    private async Task AddClip(int lane, double time)
    {
        BeforeEdit();
        var owner = _editor;
        var root = AlphaRoot ?? throw new InvalidOperationException(LocalizedAlpha("请先保存工程。", "Save the project first.", "先に保存してください。"));
        bool audio = lane >= FirstClipLane + 2;
        var path = await ChooseFile(Tr("选择文件…"),
            audio ? AudioExtensions : [..VideoExtensions, ".png", ".jpg", ".jpeg", ".webp", ".bmp"]);
        if (path == null || _editor != owner) return;
        bool image = Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";
        double duration = 3;
        if (!image)
        {
            await RequireMedia(audio ? MediaFeature.Audio : MediaFeature.Video);
            duration = await BackgroundReader.DurationMs(path, _components.Tool, audio:audio) / 1000d;
        }
        if (_editor != owner || !Doc.MajdataAlpha || root != AlphaRoot) return;
        var relative = await MaiForge.Simai.AlphaAssets.ImportAsync(root, path);
        if (_editor != owner || !Doc.MajdataAlpha || root != AlphaRoot) return;
        _editor.LoadSheet(root);
        CommitClip(null, new() { SourcePath = relative, Track = audio ? 1 : 0, TrackIndex = (lane - FirstClipLane) % 2,
            TimelineStart = Math.Max(0, time), Duration = duration, SourceDuration = duration, IsStillImage = image });
    }

    private void ClipPanel(AlphaMediaClip clip)
    {
        void Edit(AlphaMediaClip next)
        {
            if (ReferenceEquals(clip, _clipSelection)) CommitClip(clip, next);
        }
        void Scalar(string label, double value, Func<double, AlphaMediaClip> update) =>
            AlphaInput(label, Num((decimal)value), text => Edit(update((double)Number(text))), true);
        var lanes = new[] { ClipName(FirstClipLane + 2 * clip.Track), ClipName(FirstClipLane + 2 * clip.Track + 1) };
        var file = Label(Path.GetFileName(clip.SourcePath), 14, Palette.Text);
        ToolTip.SetTip(file, clip.SourcePath);
        Add(file, Pair(Btn(lanes[0], () => Edit(clip with { TrackIndex = 0 }), clip.TrackIndex == 0),
            Btn(lanes[1], () => Edit(clip with { TrackIndex = 1 }), clip.TrackIndex == 1)));
        Scalar(LocalizedAlpha("起点 (s)", "Start (s)", "開始 (s)"), clip.TimelineStart, t => clip with { TimelineStart = t });
        if (!clip.IsStillImage)
            Scalar(LocalizedAlpha("入点 (s)", "In (s)", "イン点 (s)"), clip.SourceOffset, t =>
            {
                double length = Math.Min(clip.Duration, clip.SourceDuration - t);
                return clip with { SourceOffset = t, Duration = length, FadeIn = Math.Min(length, clip.FadeIn), FadeOut = Math.Min(length, clip.FadeOut) };
            });
        Scalar(Tr("时长") + " (s)", clip.Duration, t => clip with { Duration = t,
            FadeIn = Math.Min(t, clip.FadeIn), FadeOut = Math.Min(t, clip.FadeOut) });
        Scalar(LocalizedAlpha("淡入 (s)", "Fade in (s)", "フェードイン (s)"), clip.FadeIn, t => clip with { FadeIn = t });
        Scalar(LocalizedAlpha("淡出 (s)", "Fade out (s)", "フェードアウト (s)"), clip.FadeOut, t => clip with { FadeOut = t });
        if (clip.Track == 1)
            Scalar(LocalizedAlpha("音量 (%)", "Volume (%)", "音量 (%)"), clip.Volume * 100, v => clip with { Volume = v / 100 });
        else
        {
            Scalar(LocalizedAlpha("亮度 (%)", "Light (%)", "明るさ (%)"), clip.Brightness * 100, v => clip with { Brightness = v / 100 });
            Scalar(LocalizedAlpha("不透明度 (%)", "Opacity (%)", "不透明度 (%)"), clip.Opacity * 100, v => clip with { Opacity = v / 100 });
        }
        Add(Pair(Btn(Tr("复制"), () => Copy(false)), Btn(Tr("删除选区"), () => CommitClip(clip, null))));
    }
}
