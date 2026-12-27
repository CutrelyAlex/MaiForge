// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public class VideoTrackTests
{
    private static readonly VideoClip First = new("a.mp4", 25000, 20000, 5000, 15000);
    private static readonly VideoClip Next = new("b.mp4", 2000, 35000, 0, 2000);

    [Fact]
    public void HalfOpenCutsUseProjectTimeAndRespectTail()
    {
        var track = new VideoTrack([First, Next]);
        Assert.Null(track.Sample(19.99).Clip);
        Assert.Equal(15, track.Sample(30).SourceTime);
        Assert.Equal(Next, track.Sample(35).Clip);
        Assert.Null(track.Sample(37).Clip);
        Assert.True(track.Replace(Next, Next with { Tail = VideoTail.Black }).Sample(37).Black);
        Assert.InRange(track.Replace(Next, Next with { Tail = VideoTail.Hold }).Sample(40).SourceTime, 1.999, 1.999999);
        Assert.Null((track with { Hidden = true }).Sample(30).Clip);
        Assert.Throws<FormatException>(() => track.Replace(Next, Next with { StartMs = 34999 }));
        Assert.Throws<FormatException>(() => track.Replace(Next, Next with { InMs = 1 }));
    }

    [Fact]
    public void SplitPreservesFramesAndBrightnessInsideRamps()
    {
        var clip = First with { FadeInMs = 9000, FadeOutMs = 10000, Brightness = 60 };
        var original = new VideoTrack([clip]);
        var (left, right) = clip.Split(27000);
        var split = original.Replace(clip, left, right);
        foreach (double t in new[] { 20, 24.33, 26.999, 27, 31, 34.999 })
        {
            Assert.Equal(original.Sample(t).Light, split.Sample(t).Light, 8);
            Assert.Equal(original.Sample(t).SourceTime, split.Sample(t).SourceTime, 8);
        }
        Assert.Equal(6000, clip.Trim(21000, 32000).InMs);
        var cropped = clip.Trim(23000, 32000);
        Assert.Equal(original.Sample(23).Light, new VideoTrack([cropped]).Sample(23).Light, 8);
        Assert.Equal(original.Sample(30).Light, new VideoTrack([cropped]).Sample(30).Light, 8);
    }

    [Fact]
    public void VirtualLeadSurvivesSplitsWithoutAdvancingSourceOrFades()
    {
        var clip = First with { BlackLeadMs = 2000, FadeInMs = 3000, FadeOutMs = 2000 };
        var track = new VideoTrack([clip]).Validate();
        Assert.True(track.Sample(21.999).Black);
        Assert.Equal(5, track.Sample(22).SourceTime);
        Assert.Equal(.5, track.Sample(23.5).Light);
        foreach (int at in new[] { 21000, 22000, 23000, 34000 })
        {
            var (a, b) = clip.Split(at);
            var split = track.Replace(clip, a, b);
            foreach (double t in new[] { 20.25, 21.5, 22, 22.5, 25, 34.5, 34.999 })
            {
                Assert.Equal(track.Sample(t).Black, split.Sample(t).Black);
                Assert.Equal(track.Sample(t).SourceTime, split.Sample(t).SourceTime, 8);
                Assert.Equal(track.Sample(t).Light, split.Sample(t).Light, 8);
            }
        }
        Assert.Throws<FormatException>(() => track.Replace(clip, clip with { BlackLeadMs = 15001 }));
        Assert.False(track.Replace(clip, clip with { StartMs = 0, InMs = 0, SourceMs = 15000,
            FadeInMs = 0, FadeOutMs = 0, Tail = VideoTail.Hold }).CanCopy);
    }

    [Fact]
    public void HistoryFollowsEditOrderAfterMovingTheProject()
    {
        var editor = new SimaiDocumentEditor(SimaiDocument.FromBytes(ChartFixture.Bytes));
        string old = editor.Document.Text;
        editor.ApplyVideo(new([First]), "video");
        editor.Apply(SimaiDocument.Parse(ChartEdit.Field(old, "title", "Edit")), [], "chart");
        editor.ApplyVideo(VideoTrack.Empty, "remove");
        editor.RemapVideos(_ => "pv.mp4");
        Assert.True(editor.Undo());
        Assert.Equal("pv.mp4", editor.Video.Clips.Single().Source);
        Assert.True(editor.Undo());
        Assert.Equal(old, editor.Document.Text);
        Assert.True(editor.Undo());
        Assert.Empty(editor.Video.Clips);
        Assert.True(editor.Redo());
        Assert.True(editor.Redo());
        Assert.Equal("Edit", editor.Document.Metadata.Title);
        Assert.True(editor.Redo());
        Assert.Empty(editor.Video.Clips);
    }
}
