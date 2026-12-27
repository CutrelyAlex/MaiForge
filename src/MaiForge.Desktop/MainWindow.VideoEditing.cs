// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private VideoClip? _videoSelection, _videoCopy;
    private bool _videoLocked, _videoCollapsed;
    private Action? _updateVideoPanel;
    private long VideoCursor => Math.Max(0, (long)Math.Round(_seconds * 1000));

    private void SelectVideo(VideoClip? clip)
    {
        _editor.SelectMany([]);
        SyncSelection();
        _videoSelection = clip;
        SelectTab(0);
        RefreshHeader();
        Redraw();
    }

    private void CommitVideo(VideoTrack track, VideoClip? clip, bool property = false)
    {
        BeforeEdit();
        if (track.Clips.IsEmpty) _pendingVideo = null;
        _editor.ApplyVideo(track, Tr("编辑视频轨"));
        _draftRedo = null;
        RefreshVideo();
        if (property)
        {
            _videoSelection = clip;
            _updateVideoPanel?.Invoke();
            RefreshHeader();
        }
        else SelectVideo(clip);
    }

    private void ToggleVideoVisibility()
    {
        var track = _editor.Video;
        CommitVideo(track with { Hidden = !track.Hidden }, _videoSelection);
    }

    private long FreeVideoStart(long position, long duration)
    {
        long start = Math.Max(0, position);
        foreach (var c in _editor.Video.Clips)
        {
            if (start + duration <= c.StartMs) break;
            if (start < c.EndMs) start = c.EndMs;
        }
        return start;
    }

    private void DeleteVideo()
    {
        if (_videoLocked || _videoSelection == null) return;
        CommitVideo(_editor.Video.Replace(_videoSelection), null);
    }

    private void PasteVideo()
    {
        if (_videoLocked || _videoCopy == null) return;
        var clip = _videoCopy with { StartMs = FreeVideoStart(VideoCursor, _videoCopy.DurationMs) };
        CommitVideo(_editor.Video.Replace(null, clip), clip);
        Seek(clip.StartMs / 1000d);
    }

    private bool CanSplitVideo => !_videoLocked && _videoSelection is { } clip && VideoCursor > clip.StartMs && VideoCursor < clip.EndMs;
    private void SplitVideo()
    {
        if (!CanSplitVideo) return;
        var (left, right) = _videoSelection!.Split(VideoCursor);
        CommitVideo(_editor.Video.Replace(_videoSelection, left, right), right);
    }

    private async Task ReplaceVideoSource()
    {
        if (_videoLocked || _videoSelection is not { } current) return;
        var path = await ChooseFile(Tr("替换视频素材"), VideoExtensions);
        if (path == null) return;
        await RequireMedia(MediaFeature.Video);
        var length = await BackgroundReader.DurationMs(path, _components.Tool);
        if (_videoSelection != current) return;
        var replacement = current with { Source = path, SourceMs = length, Origin = null };
        CommitVideo(_editor.Video.Replace(current, replacement), replacement);
    }

    private void VideoPanel(VideoClip initial)
    {
        var title = Label(Path.GetFileName(initial.Source), 14, Palette.Violet);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, initial.Source);
        var clock = Label("", 12, Palette.Muted);
        var split = Btn(Tr("在播放头分割"), SplitVideo);
        var copy = Btn(Tr("复制"), () => Copy(false));
        var remove = Btn(Tr("删除"), DeleteVideo);
        remove.IsEnabled = !_videoLocked;
        Add(title, clock, Pair(split, Pair(copy, remove), "1.1*,*"));
        var current = initial;
        var fields = new List<(TextBox Box, Func<VideoClip, long> Value)>();
        void Apply(VideoClip next)
        {
            if (current != _videoSelection || _videoLocked || current == next) return;
            var track = _editor.Video.Replace(current, next);
            current = next;
            CommitVideo(track, next, property: true);
        }

        Control Number(string name, Func<VideoClip, long> value, Func<VideoClip, long, VideoClip> change)
        {
            var box = new TextBox { Text = value(initial).ToString(), IsReadOnly = _videoLocked };
            Avalonia.Automation.AutomationProperties.SetName(box, name);
            fields.Add((box, value));
            void Commit()
            {
                if (current != _videoSelection || box.Text == value(current).ToString()) return;
                try
                {
                    if (!int.TryParse(box.Text, out int ms) || ms < 0) throw new ArgumentException(Tr("请输入非负整数。"));
                    Apply(change(current, ms));
                }
                finally { box.Text = value(current).ToString(); }
            }
            box.LostFocus += (_, _) => Guard(Commit);
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Guard(Commit); e.Handled = true; }
                if (e.Key == Key.Escape) { box.Text = value(current).ToString(); e.Handled = true; }
            };
            return RowOf(name, box);
        }
        TitleRow(Tr("片段时间") + "   ·   ms");
        Add(Number(Tr("开始"), c => c.StartMs, (c, t) => c with { StartMs = t }),
            Number(Tr("素材入点"), c => c.InMs, (c, t) => c with { InMs = t, DurationMs = Math.Min(c.DurationMs, c.BlackLeadMs + c.SourceMs - t) }),
            Number(Tr("时长"), c => c.DurationMs, (c, t) => c.Trim(c.StartMs, c.StartMs + t)));
        TitleRow(Tr("视频画面"));
        var sizing = Choice([Tr("填充"), Tr("适应")], (int)initial.Sizing);
        var tail = Choice([Tr("回到背景图"), Tr("保持末帧"), Tr("黑屏")], (int)initial.Tail);
        sizing.IsEnabled = tail.IsEnabled = !_videoLocked;
        sizing.SelectionChanged += (_, _) => { if (sizing.SelectedIndex >= 0) Guard(() => Apply(current with { Sizing = (VideoSizing)sizing.SelectedIndex })); };
        tail.SelectionChanged += (_, _) => { if (tail.SelectedIndex >= 0) Guard(() => Apply(current with { Tail = (VideoTail)tail.SelectedIndex })); };
        var replace = Btn(Tr("替换视频素材"), () => Run(ReplaceVideoSource));
        replace.IsEnabled = !_videoLocked;
        Add(RowOf(Tr("缩放"), sizing), RowOf(Tr("片尾"), tail),
            Number(Tr("亮度") + " %", c => c.Brightness, (c, t) => c with { Brightness = (int)t }),
            Number(Tr("淡入") + " ms", c => c.FadeInMs, (c, t) => c with { FadeInMs = Math.Min(t, c.ContentMs), FadeInElapsedMs = 0 }),
            Number(Tr("淡出") + " ms", c => c.FadeOutMs, (c, t) => c with { FadeOutMs = Math.Min(t, c.ContentMs), FadeOutRemainingMs = 0 }),
            replace, Btn(Tr("音画对齐"), () => { _mediaMode = 3; OpenMediaTools(); }));
        var shown = (VideoClip?)null;
        _updateVideoPanel = () =>
        {
            split.IsEnabled = CanSplitVideo;
            if (shown == current) return;
            shown = current;
            clock.Text = Clock(current.StartMs / 1000d) + "   —   " + Clock(current.EndMs / 1000d);
            foreach (var (box, value) in fields)
                if (!box.IsFocused) box.Text = value(current).ToString();
        };
        _updateVideoPanel();
    }

    private void VideoMenu(VideoClip? clip)
    {
        var menu = new ContextMenu();
        void Item(string label, Action action, bool enabled)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => Guard(action);
            menu.Items.Add(item);
        }
        Item(Tr("导入背景视频"), () => Run(BackgroundVideo), !_videoLocked);
        if (clip != null)
        {
            Item(Tr("在播放头分割"), SplitVideo, CanSplitVideo);
            Item(Tr("替换视频素材"), () => Run(ReplaceVideoSource), !_videoLocked);
            Item(Tr("复制"), () => Copy(false), true);
        }
        Item(Tr("粘贴"), PasteVideo, !_videoLocked && _videoCopy != null);
        if (clip != null) Item(Tr("删除"), DeleteVideo, !_videoLocked);
        menu.Open(Timeline);
    }
}
