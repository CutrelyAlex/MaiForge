// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class IncrementalParsingTests
{
    private const string Source = "&title=A\r\n&wholebpm=150\r\n&first=-1\r\n&des=Maker\r\n&lv_5=14\r\n" +
        "&inote_4={4}1,2,E\r\n&inote_5={4}1,@*{4}2,<BRIGHTNESS*(True,2)>3,*@,4,@*{8}5,6,*@,E\r\n";

    private static void Compare(SimaiDocument next)
    {
        var clean = SimaiDocument.Parse(next.Text, next.HasUtf8Bom, next.MajdataAlpha);
        Assert.Equal(clean.Metadata, next.Metadata);
        Assert.Equal(clean.Difficulties.Count, next.Difficulties.Count);
        void Equal(SimaiDifficulty expected, SimaiDifficulty actual)
        {
            Assert.Equal(expected.Id, actual.Id);
            Assert.Equal(expected.Designer, actual.Designer);
            Assert.Equal(expected.Level, actual.Level);
            Assert.Equal(expected.BodySpan, actual.BodySpan);
            Assert.Equal(expected.Slots.ToArray(), actual.Slots.ToArray());
            Assert.Equal(expected.Events.ToArray(), actual.Events.ToArray());
            Assert.Equal(expected.Tempo.Changes.ToArray(), actual.Tempo.Changes.ToArray());
            Assert.Equal(expected.Tempo.SecondsAt(default), actual.Tempo.SecondsAt(default));
            Assert.Equal(expected.Notes.Count, actual.Notes.Count);
            for (int i = 0; i < expected.Notes.Count; i++)
            {
                var n = expected.Notes[i];
                var m = actual.Notes[i];
                Assert.Equal((n.Id, n.Span, n.Location, n.Stream, n.Token, n.Beat, n.TimeSeconds),
                    (m.Id, m.Span, m.Location, m.Stream, m.Token, m.Beat, m.TimeSeconds));
            }
            Assert.Equal(expected.Layers.Count, actual.Layers.Count);
            for (int i = 0; i < actual.Layers.Count; i++) Equal(expected.Layers[i], actual.Layers[i]);
        }
        for (int i = 0; i < next.Difficulties.Count; ++i) Equal(clean.Difficulties[i], next.Difficulties[i]);
    }

    [Theory]
    [InlineData("title=A","title=新标题")]
    [InlineData("title=A","title=甲")]
    [InlineData("&title=A","&title=X\n&des_4=Q")]
    [InlineData("lv_5=14","lv_5=14.0")]
    [InlineData("1,2,E","1,2,3,E")]
    [InlineData("1,2,E","1,2,\nE")]
    [InlineData("{4}1,@","{4}1,(100)@")]
    [InlineData("{4}1,@","{4}1,2,@")]
    [InlineData("2,<BRIGHTNESS","4,<BRIGHTNESS")]
    [InlineData("150","160")]
    [InlineData("first=-1","first=2")]
    [InlineData("@*{4}","@*{8}4,*@,@*{4}")]
    public void ReparseMatchesStrictParse(string before, string after)
    {
        var doc = SimaiDocument.Parse(Source, true, true);
        var next = doc.Reparse(Source.Replace(before, after));
        Compare(next);
        Compare(next.Reparse(Source));
    }

    [Fact]
    public void OnlyEditedStreamReparsesAndInvalidChangesAreRejected()
    {
        var doc = SimaiDocument.Parse(Source, majdataAlpha:true);
        var next = doc.Reparse(Source.Replace("2,<BRIGHTNESS","4,<BRIGHTNESS"));
        Assert.Same(doc.Difficulties[0], next.Difficulties[0]);
        Assert.NotSame(doc.Difficulties[1].Layers[0], next.Difficulties[1].Layers[0]);
        Assert.Same(doc.Difficulties[1].Layers[1], next.Difficulties[1].Layers[1]);
        Assert.Throws<SimaiParseException>(() => doc.Reparse(Source.Replace("5,6,", "5,6h[,")));
        var retimed = doc.Reparse(Source.Replace("first=-1","first=-2"));
        Assert.NotSame(doc.Difficulties[0].Tempo,retimed.Difficulties[0].Tempo);
    }

    [Fact]
    public void EqualLengthLineShiftAndColumnChangeMoveLocations()
    {
        const string body = "&inote_1=(120){4}1,2,E\r\n&inote_2=(100){4}3,4,E";
        var doc = SimaiDocument.Parse("&title=abc\n"+body);
        Compare(doc.Reparse("&title=ab\n\n"+body));
        Compare(doc.Reparse("&title=ab\n"+body.Replace("inote_1=","inote_1= ")));
    }

    [Fact]
    public void HistoryReusesAdjacentDocumentsAndRejectsStalePreparation()
    {
        var first = SimaiDocument.Parse(Source, true, true);
        var editor = new SimaiDocumentEditor(first) { ActiveDifficulty = "5" };
        var second = first.Reparse(Source.Replace("title=A", "title=ABC"));
        editor.Apply(second, [], "Title");
        var stale = editor.HistorySource(false)!.Value;
        Assert.Same(first, stale.Load());
        var third = second.Reparse(second.Text.Replace("lv_5=14", "lv_5=13"));
        editor.Apply(third, [], "Level");
        Assert.True(editor.Undo(stale.Load()));
        Assert.Equal(second.Text, editor.Document.Text);
        Assert.True(editor.Redo());
        Assert.Same(third, editor.Document);
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.Equal(Source, editor.Document.Text);
        Assert.True(editor.Document.HasUtf8Bom && editor.Document.MajdataAlpha);
        Compare(editor.Document);
    }
}
