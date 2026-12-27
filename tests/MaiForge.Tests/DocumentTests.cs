// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class DocumentTests
{
    [Theory]
    [InlineData("1", 1)]
    [InlineData("256", 256)]
    [InlineData("257", 0)]
    [InlineData("-1", 0)]
    [InlineData("4.5", 0)]
    [InlineData("", 0)]
    public void ClockCountIgnoresInvalidValuesWithoutRewritingSource(string value, int expected)
    {
        var source = Encoding.UTF8.GetBytes($"&clock_count={value}\r\n&inote_5=(120)1,E");
        var chart = SimaiDocument.FromBytes(source);
        Assert.Equal(expected, chart.ClockCount);
        Assert.Equal(source, chart.GetEncodedBytes());
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void DraftDiagnosticsUseBodyLinesAndResumeAfterInvalidTokens(string newline)
    {
        var doc = SimaiDocument.Parse("&title=Example\n&wholebpm=120\n&inote_5=E\n");
        var before = doc.GetEncodedBytes();
        var body = string.Join(newline, "", "1,2 || 草稿", "{8}9,1h[4:1],", "A9,3,E");
        var draft = doc.AnalyzeBody("5", body);
        Assert.Equal(new[] { new SourceLocation(2, 4), new(3, 4), new(4, 2) }, draft.Errors.Select(e => e.Location));
        Assert.Equal(body.IndexOf(" ||", StringComparison.Ordinal), draft.Errors[0].Span.Start);
        Assert.Equal(0, draft.Errors[0].Span.Length);
        Assert.Equal(new[] { "1", "2", "1h[4:1]", "3" }, draft.Preview.Notes.Select(n => n.Token));
        Assert.Equal(before, doc.GetEncodedBytes());
        Assert.Throws<SimaiParseException>(() => SimaiDocument.Parse(ChartEdit.ReplaceBody(doc, doc.Difficulties[0], body)));
    }

    [Fact]
    public void RecoverAfterBadTimingMarkersAndMissingTempo()
    {
        var doc = SimaiDocument.Parse("&inote_5=E");
        var draft = doc.AnalyzeBody("5", "(bad){0}1,/2,3h[,4,E");
        Assert.Equal(5, draft.Errors.Count);
        Assert.Equal(new[] { "1", "2", "4" }, draft.Preview.Notes.Select(n => n.Token));
        Assert.Empty(doc.AnalyzeBody("5", "(120){4}1,2,3h[4:1],4,E").Errors);
    }

    [Fact]
    public void PreservesSourceAndMapsEachHeadBackToItsOwnRange()
    {
        var document = SimaiDocument.FromBytes(ChartFixture.Bytes);
        Assert.Equal(ChartFixture.Bytes, document.GetEncodedBytes());
        Assert.True(document.HasUtf8Bom);
        Assert.Equal(new ChartMetadata("测试 = Demo", "MaiForge", -0.25m), document.Metadata);
        var first = document.Difficulties[0];
        var second = document.Difficulties[1];
        Assert.Equal("12+", first.Level);
        Assert.Equal("共同谱师", first.Designer);
        Assert.Equal("谱师二", second.Designer);
        Assert.Equal(["1bx", "8", "2h[8:3]", "A3", "E4", "Chf[#0.375]", "3-6[4:1]-1[8:1]*q4[0.25##1.5]", "1w5[4:1]"],
            first.Notes.Select(n => n.Token));
        Assert.Equal(["1", "2", "3", "4", "5-8-3[2:1]"], second.Notes.Select(n => n.Token));
        Assert.Equal(second.Notes[0].Beat, second.Notes[1].Beat);
        Assert.Equal(new Beat(1, 3), second.Notes[2].Beat);
        Assert.Equal(new SourceLocation(16, 10), second.Notes[0].Location);
        Assert.DoesNotContain("&other", document.Text[first.BodySpan.Start..first.BodySpan.End]);
        foreach (var note in document.Difficulties.SelectMany(d => d.Notes))
            Assert.Equal(note.Token, document.Text[note.Span.Start..note.Span.End]);
    }

    [Fact]
    public void ResolvesOffsetsDurationsAndBranches()
    {
        var chart = SimaiDocument.Parse(ChartFixture.Text);
        var notes = chart.Difficulties[0].Notes;
        Assert.Equal([-0.25m, -0.25m, 0.25m, 0.75m, 0.75m, 1.25m, 1.75m, 2.25m],
            notes.Select(n => n.TimeSeconds));
        Assert.Equal(new NoteLength(new Beat(3, 2), 0.75m), notes[2].HoldLength);
        Assert.Equal(SimaiNoteKind.Touch, notes[4].Kind);
        Assert.Equal(SimaiNoteKind.TouchHold, notes[5].Kind);
        Assert.Equal(new NoteLength(null, 0.375m), notes[5].HoldLength);
        Assert.Equal(1.625m, notes[5].EndSeconds);
        var star = notes[6];
        Assert.Equal(SimaiNoteKind.Slide, star.Kind);
        Assert.Equal(2, star.Branches.Count);
        Assert.Equal(1m, star.Branches[0].WaitSeconds);
        Assert.Equal([2.75m, 3.75m], star.Branches[0].Segments.Select(s => s.StartSeconds));
        Assert.Equal(0.25m, star.Branches[1].WaitSeconds);
        Assert.Equal(3.5m, star.Branches[1].Segments[0].EndSeconds);
        Assert.Equal(4.25m, star.EndSeconds);
        Assert.Equal(SimaiNoteKind.Wifi, notes[7].Kind);
        Assert.Equal("-8-3", chart.FindNote("6:4").Branches[0].Segments.Single().Path);
        Assert.Equal(-0.25m, chart.FindNote("6:0").TimeSeconds);
    }

    [Fact]
    public void HandlesCommentsAndNonStandardLineEndingsWithoutAdvancingTime()
    {
        const string input = "&wholebpm=120\r&inote_1={4}1,|| ,,,(50)\r2h[1:0],\rE";
        var chart = SimaiDocument.Parse(input);
        Assert.Equal(Encoding.UTF8.GetBytes(input), chart.GetEncodedBytes());
        Assert.Equal(0.5m, chart.FindNote("1:1").EndSeconds);
        Assert.Equal(new SourceLocation(3, 1), chart.FindNote("1:1").Location);
    }

    [Fact]
    public void CustomBpmLengthIsIndependentOfExplicitWait()
    {
        var chart = SimaiDocument.Parse("&inote_5=(100){4}2-6[0.125##150#8:3],E");
        var slide = chart.FindNote("5:0");
        Assert.Equal(0.125m, slide.Branches[0].WaitSeconds);
        Assert.Equal(0.725m, slide.EndSeconds);
    }

    [Fact]
    public void AbsoluteIntervalSetsSubdivisionAtCurrentBpm()
    {
        var chart = SimaiDocument.Parse("&inote_2=(150){#0.1}3,(75)8,6,E");
        Assert.Equal(new Beat(1, 4), chart.FindNote("2:1").Beat);
        Assert.Equal(0.1m, chart.FindNote("2:1").TimeSeconds);
        Assert.Equal(0.3m, chart.FindNote("2:2").TimeSeconds);
    }

    [Theory]
    [InlineData("1h[120#2]")]
    [InlineData("1h[#4:1]")]
    [InlineData("2-6[#1.5]")]
    [InlineData("2-6[1##75#0.5]")]
    [InlineData("2-6[1##0#4:1]")]
    public void RejectsMismatchedDurationForms(string token) =>
        Assert.Throws<SimaiParseException>(() => SimaiDocument.Parse($"&inote_1=(120){token},E"));

    [Fact]
    public void HandlesExplicitBpmAndSeconds()
    {
        var chart = SimaiDocument.Parse("&inote_1=(120){4}1-5[60#4:1],2h[#0.8],3w7[0##0.25],E");
        Assert.Equal(2m, chart.FindNote("1:0").EndSeconds);
        Assert.Equal(1.3m, chart.FindNote("1:1").EndSeconds);
        Assert.Equal(1.25m, chart.FindNote("1:2").EndSeconds);
    }

    [Theory]
    [InlineData("1h[4:", 3)]
    [InlineData("1h[4:]", 4)]
    [InlineData("1h[0:1]", 4)]
    [InlineData("1-5", 4)]
    [InlineData("(120", 1)]
    [InlineData("{8", 1)]
    [InlineData("{0}", 2)]
    [InlineData("(0)", 2)]
    [InlineData("9", 1)]
    [InlineData("A9", 2)]
    [InlineData("1/", 3)]
    [InlineData("1/2x?", 5)]
    [InlineData("1-5[0##]", 5)]
    [InlineData("1w5[4:0]", 5)]
    [InlineData("1h[-1]", 4)]
    public void RejectsInvalidNotesWithLineAndColumn(string token, int column)
    {
        var ex = Assert.Throws<SimaiParseException>(() =>
            SimaiDocument.Parse($"&title=测试\r\n&inote_5=(120){{4}}\r\n{token},E"));
        Assert.Equal(new SourceLocation(3, column), ex.Location);
    }

    [Fact]
    public void InspectKeepsUnaffectedDifficultiesWhileStrictOpenFails()
    {
        var bytes = Encoding.UTF8.GetBytes("&inote_5=(120)1,\n&inote_6=(160)2\n{8}6,\n&inote_7=(150)8,E");
        Assert.Throws<SimaiParseException>(() => SimaiDocument.FromBytes(bytes));
        var issues = new List<string>();
        var chart = SimaiDocument.FromBytes(bytes, (id, error) => issues.Add($"{id} / {error.Location.Line}"));
        Assert.Equal(["6 / 3"], issues);
        Assert.Equal(["5", "7"], chart.Difficulties.Select(d => d.Id));
        Assert.Equal(bytes, chart.GetEncodedBytes());
    }

    [Fact]
    public void RejectsInvalidEncodingAndDuplicateDifficulties()
    {
        Assert.Throws<DecoderFallbackException>(() => SimaiDocument.FromBytes([0xff]));
        Assert.Throws<SimaiParseException>(() => SimaiDocument.Parse("&inote_5=E\n&inote_5=E"));
        Assert.Throws<SimaiParseException>(() => SimaiDocument.Parse("&inote_5=1,E"));
    }
}
