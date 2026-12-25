// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class TimingAndEditorTests
{
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void SampleRoundTripAcrossChangesAndLongTuplets(int rate)
    {
        var map = new TempoMap(-0.123456m, [
            new(default, 137.5m), new(new Beat(2, 1), 75m), new(new Beat(23, 7), 222.22m)]);
        Beat beat = default;
        for (int i = 0; i < 12000; i++)
        {
            long sample = map.SampleAt(beat, rate);
            var actual = map.BeatAtSeconds((decimal)sample / rate);
            Assert.InRange(Math.Abs(actual - beat.ToDecimal()) * 60m / map.BpmAt(beat) * rate, 0m, 1m);
            beat += new Beat(1, 7);
        }
        Assert.Equal(new Beat(12000, 7), beat);
        Assert.Equal(75m, map.BpmAt(new Beat(2, 1)));
        Assert.Equal(222.22m, map.BpmAt(new Beat(23, 7)));
    }

    [Fact]
    public void MovingOneTapPreservesAllOtherBytesAndRestoresSelection()
    {
        var editor = new SimaiDocumentEditor(SimaiDocument.FromBytes(ChartFixture.Bytes));
        var events = new List<SimaiEditResult>();
        editor.Changed += events.Add;
        editor.Select("5:1");
        var original = editor.Document.Text;
        var tap = editor.Document.FindNote("5:0");
        Assert.True(editor.MoveTap(tap.Id, 7, 0));
        Assert.Equal(original.Replace("1bx", "7bx"), editor.Document.Text);
        Assert.Equal("5:0", editor.Selection);
        Assert.Equal("7bx", editor.Document.FindNote(tap.Id).Token);
        Assert.Equal(new SourceSpan(tap.Span.Start, 1), Assert.Single(events).ChangedSpan);
        Assert.True(editor.IsDirty);
        Assert.True(editor.Undo());
        Assert.Equal("5:1", editor.Selection);
        Assert.Equal(ChartFixture.Bytes, editor.Document.GetEncodedBytes());
        Assert.False(editor.IsDirty);
        Assert.True(editor.Redo());
        Assert.Equal("5:0", editor.Selection);
        Assert.Equal([1L, 2L, 3L], events.Select(e => e.Revision));
    }

    [Fact]
    public void NoOpsAndRejectedEditsDoNotUseHistoryOrChangeState()
    {
        var editor = new SimaiDocumentEditor(SimaiDocument.Parse(ChartFixture.Text), 1);
        Assert.False(editor.MoveTap("5:0", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.MoveTap("5:0", 9));
        Assert.Throws<InvalidOperationException>(() => editor.MoveTap("5:2", 7));
        Assert.Throws<InvalidOperationException>(() => editor.MoveTap("5:0", 7, 1));
        Assert.False(editor.CanUndo);
        Assert.False(editor.IsDirty);
        Assert.Equal(0, editor.Revision);
        editor.MoveTap("6:1", 7);
        Assert.Equal("1", editor.Document.FindNote("6:0").Token);
        editor.MoveTap("6:1", 5);
        Assert.True(editor.Undo());
        Assert.Equal("7", editor.Document.FindNote("6:1").Token);
        Assert.False(editor.Undo());
        editor.MoveTap("6:1", 3);
        Assert.False(editor.Redo());
    }
}
