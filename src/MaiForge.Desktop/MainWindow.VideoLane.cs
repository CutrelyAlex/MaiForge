// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using MaiForge.Core;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private VideoThumbnails? _thumbnails;
    private float AudioBottom => Ruler + AudioHeight;
    private float VideoHeight => _editor.Video.Clips.IsEmpty ? 0 : _videoCollapsed ? 20 : 46;
    private bool InVideo(Point p) => p.Y >= AudioBottom && p.Y < Top;
    private void ClearThumbnails() { _thumbnails?.Dispose(); _thumbnails = null; }

    private (VideoClip? Clip, Drag Mode) VideoHit(Point p)
    {
        if (p.X < Gutter || !InVideo(p)) return default;
        double ms = Time(p.X) * 1000;
        foreach (var clip in _editor.Video.Clips)
        {
            if (ms < clip.StartMs) break;
            if (ms >= clip.EndMs) continue;
            double edge = Math.Min(7, clip.DurationMs * _pps / 4000);
            return (clip, _videoLocked || _videoCollapsed ? Drag.Scrub :
                p.X - X(clip.StartMs / 1000d) <= edge ? Drag.VideoLeft :
                X(clip.EndMs / 1000d) - p.X <= edge ? Drag.VideoRight : Drag.VideoMove);
        }
        return default;
    }

    private string? _videoHint;
    private void HoverVideo(Point p)
    {
        string? hint = !InVideo(p) ? null : p.X switch
        {
            < 50 => Tr("视频轨   ·   折叠 / 展开"),
            < 74 => Tr("导入背景视频"),
            < 100 => Tr("显示或隐藏视频（影响导出）"),
            < Gutter => Tr("锁定 / 解锁视频轨"),
            _ => _videoLocked ? Tr("请先解锁视频轨。") : Tr("拖动片段移动，两端修剪   ·   Alt 暂停吸附")
        };
        if (hint != _videoHint && hint != null) Info(hint);
        _videoHint = hint;
    }

    private void PressVideo(Point p, PointerPressedEventArgs e, bool right)
    {
        if (p.X < Gutter)
        {
            if (p.X > 100) { _videoLocked = !_videoLocked; if (_videoSelection != null) RefreshInspector(); }
            else if (p.X > 74) ToggleVideoVisibility();
            else if (p.X > 50) { if (!_videoLocked) Run(BackgroundVideo); }
            else { _videoCollapsed = !_videoCollapsed; UpdateLaneScroll(); _hits.Clear(); _holdBodies.Clear(); }
            Redraw();
            return;
        }
        PauseAndUpdate(false);
        var (clip, mode) = VideoHit(p);
        SelectVideo(clip);
        if (right) { VideoMenu(clip); return; }
        if (clip == null || mode == Drag.Scrub)
        {
            Seek(Time(p.X), false);
            mode = Drag.Scrub;
        }
        else Info(Tr("拖动片段移动，两端修剪   ·   Alt 暂停吸附"));
        _gesture = new Gesture(mode, false, p, e.KeyModifiers, default, null, _origin, _editor.Revision, e.Pointer, false)
            { PixelsPerSecond = _pps, Video = clip };
        e.Pointer.Capture(Timeline);
    }

    private VideoClip DragVideo(Gesture g)
    {
        var c = g.Video!;
        if (Math.Abs(g.To.X - g.From.X) < 3 || _videoLocked) return c;
        long delta = (long)Math.Round(g.AudioShift * 1000);
        long min = 0, max = int.MaxValue;
        foreach (var neighbor in _editor.Video.Clips)
        {
            if (neighbor.EndMs <= c.StartMs) min = neighbor.EndMs;
            if (neighbor.StartMs >= c.EndMs) { max = neighbor.StartMs; break; }
        }
        if (!g.Mods.HasFlag(KeyModifiers.Alt))
        {
            double nearest = 7 * 1000 / g.PixelsPerSecond;
            long shift = 0;
            void Snap(long edge)
            {
                void Test(long target)
                {
                    long diff = target - edge;
                    if (Math.Abs(diff) <= nearest) { nearest = Math.Abs(diff); shift = diff; }
                }
                Test((long)Math.Round(At(SnapAt(edge / 1000d)) * 1000));
                foreach (var mark in _marks) Test((long)Math.Round(mark * 1000));
                Test(min);
                Test(max);
            }
            if (g.Mode != Drag.VideoRight) Snap(c.StartMs + delta);
            if (g.Mode != Drag.VideoLeft) Snap(c.EndMs + delta);
            delta += shift;
        }
        return g.Mode switch
        {
            Drag.VideoLeft => c.Trim(Math.Clamp(c.StartMs + delta, Math.Max(min, c.StartMs - c.InMs), c.EndMs - 1), c.EndMs),
            Drag.VideoRight => c.Trim(c.StartMs, Math.Clamp(c.EndMs + delta, c.StartMs + 1, Math.Min(max, c.StartMs + c.BlackLeadMs + c.SourceMs - c.InMs))),
            _ => c with { StartMs = Math.Clamp(c.StartMs + delta, min, max - c.DurationMs) }
        };
    }

    private void DrawVideoLane(Ink d, float width)
    {
        _thumbnails?.Begin();
        if (VideoHeight == 0) return;
        var track = _editor.Video;
        float y = AudioBottom, h = VideoHeight, mid = y + h / 2;
        d.Box(0, y, Gutter, h, Palette.Rgb(Palette.Panel));
        d.Line(new(0, y), new(width, y), Palette.Rgb(Palette.Line), 1);
        uint text = Palette.Rgb(Palette.Secondary), eye = track.Hidden ? 0xEF9765u : text, padlock = _videoLocked ? 0xFFBF79u : text;
        d.Line(new(10, mid - (_videoCollapsed ? 4 : 2)), new(14, mid + (_videoCollapsed ? 0 : 2)), text, 1.4f);
        d.Line(new(14, mid + (_videoCollapsed ? 0 : 2)), new(_videoCollapsed ? 10 : 18, mid + (_videoCollapsed ? 4 : -2)), text, 1.4f);
        d.Label("PV", new(34, mid), 12, Palette.Rgb(Palette.Info));
        d.Line(new(57, mid), new(67, mid), text, 1.3f);
        d.Line(new(62, mid - 5), new(62, mid + 5), text, 1.3f);
        d.C.DrawOval(88, mid, 6, 3.7f, d.Color(eye, 1.1f));
        d.Ring(new(88, mid), 1.7f, eye);
        if (track.Hidden) d.Line(new(83, mid - 5), new(93, mid + 5), eye, 1.5f);
        d.C.DrawRect(108, mid - 1, 8, 6, d.Color(padlock, _videoLocked ? 0 : 1));
        d.C.DrawArc(SKRect.Create(109, mid - 6, 6, 9), 180, _videoLocked ? 180 : 130, false, d.Color(padlock, 1.3f));
        bool drag = _gesture is { Mode: Drag.VideoMove or Drag.VideoLeft or Drag.VideoRight };
        bool decode = !_videoCollapsed && _pendingVideo == null && !drag && !_transport.Running && _components.Active != null;
        if (decode) _thumbnails ??= new VideoThumbnails(_components.Tool, Timeline.InvalidateVisual);
        d.C.Save();
        d.C.ClipRect(new SKRect(Gutter, y, width, Top));
        int requested = 0;
        foreach (var original in track.Clips)
        {
            bool selected = original == _videoSelection;
            var c = selected && drag ? DragVideo(_gesture!) : original;
            float left = X(c.StartMs / 1000d), right = X(c.EndMs / 1000d);
            if (right < Gutter || left > width) continue;
            float w = Math.Max(1, right - left);
            uint border = selected ? 0x8AF0D7u : 0x6286BEu;
            d.C.Save();
            d.C.ClipRect(SKRect.Create(left, y + 2, w, h - 4));
            d.Box(left, y + 2, w, h - 4, selected ? 0x24465Au : 0x283955u);
            if (!_videoCollapsed && _thumbnails != null)
            {
                const int step = 80;
                float content = left + (float)(c.BlackLeadMs * _pps / 1000);
                if (content > left) d.Box(left, y + 2, content - left, h - 4, 0x000000);
                float first = content + (float)Math.Max(0, Math.Floor((Gutter - content) / step)) * step;
                for (float x = first; x < Math.Min(right, width); x += step)
                {
                    long at = c.InMs + Math.Max(0, (long)Math.Round((x - content) * 1000 / _pps));
                    if (_thumbnails.Frame(c.Source, at, decode && requested++ < 60) is { } image)
                        d.C.DrawBitmap(image, SKRect.Create(x, y + 2, step, h - 4));
                }
            }
            if (track.Hidden) d.Box(left, y, w, h, 0xBD131720);
            if (w > 28)
            {
                float x = Math.Max(Gutter, left) + 8;
                string name = Path.GetFileName(c.Source);
                if (!_videoCollapsed) d.Box(x - 3, y + 4, d.TextWidth(name, 11) + 9, 16, 0xCE101A29, 3);
                d.Label(name, new(x + 1, _videoCollapsed ? mid : y + 12), 11, track.Hidden ? 0x9DA4AEu : 0xEFF6FFu, SKTextAlign.Left);
            }
            d.C.DrawRect(left + .5f, y + 2.5f, w - 1, h - 5, d.Color(border, selected ? 2 : 1));
            if (selected && !_videoLocked && !_videoCollapsed)
                foreach (float x in new[] { left + 3, right - 3 })
                {
                    d.Box(x - 3, y + 2, 6, h - 4, border);
                    d.Line(new(x, mid - 6), new(x, mid + 6), 0x24465A, 1);
                }
            d.C.Restore();
        }
        d.C.Restore();
        _thumbnails?.Decode();
    }
}
