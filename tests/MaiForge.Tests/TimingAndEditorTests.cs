// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class TimingAndEditorTests
{
    [Theory]
    [InlineData(3, 4, 12)]
    [InlineData(6, 8, 12)]
    [InlineData(7, 8, 14)]
    [InlineData(5, 4, 20)]
    [InlineData(4, 4, 16)]
    public void MeterUsesQuarterNotesForSimai(int count, int unit, int sixteenths)
    {
        var meter = new TimeSignature(count, unit);
        Assert.True(meter.FitsBar(16));
        Assert.Equal(new Beat(sixteenths, 4), meter.AtPulse(count));
        Assert.Equal((2L, 1m), meter.Locate(meter.AtPulse(count).ToDecimal()));
        Assert.Equal((1L, (decimal)count), meter.Locate(meter.AtPulse(count - 1).ToDecimal()));
        Assert.Equal(meter.AtPulse(count), ChartEdit.Snap(meter.AtPulse(count).ToDecimal() + .1m, meter.AtPulse(count)));
        Assert.Equal(meter.AtPulse(1), ChartEdit.Snap(3m / unit, meter.AtPulse(1)));
    }

    [Fact]
    public void NearestGridUsesElapsedSecondsAcrossChangesAndOffset()
    {
        var map = new TempoMap(.6m, [new(default, 60), new(new Beat(1, 2), 240)]);
        var step = new Beat(1, 1);
        // One cell spans 0.600 to 1.225 seconds, with a tempo change at 1.100.
        Assert.Equal(default, map.NearestGridBeat(.912m, step));
        Assert.Equal(step, map.NearestGridBeat(.913m, step));
        Assert.Equal(default, map.NearestGridBeat(0m, step, true));
        Assert.Equal(new Beat(-1, 2), map.NearestGridBeat(.11m, new Beat(1, 2), true));
        Assert.Equal(default, map.NearestGridBeat(.11m, new Beat(1, 2)));
    }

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
