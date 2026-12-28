// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using Xunit;

namespace MaiForge.Tests;

public sealed class AlphaCueTests
{
    private static SimaiDocument Open(string body) =>
        SimaiDocument.Parse("&inote_5=(120){4}" + body + ",E", majdataAlpha:true);

    [Theory]
    [InlineData(0, "<BRIGHTNESS*(True,2)>", "BRIGHTNESS")]
    [InlineData(1, "<BRIGHTNESS*(True,2)>", "BRIGHTNESS")]
    [InlineData(1, "<FLASH*(Instant,0.9,4:1)>", "FLASH")]
    [InlineData(0, "<BLOOM*(True,2,4:1)>", "BLOOM")]
    public void FilterDraftAgreesWithCommittedFrameAcrossStreams(int stream, string command, string key)
    {
        var doc = Open("<FLASH*(True,0.3)>@*{4}(180)<BRIGHTNESS*(True,1)>3,*@<BRIGHTNESS*(True,0.5)>1,2");
        var chart = doc.Difficulties.Single();
        var draft = ChartEdit.PreviewFilters(chart, default, command, stream)!;
        var committed = new AlphaTimeline(ChartEdit.InsertAlpha(doc, chart, default, command, stream).Document.Difficulties.Single());
        foreach (double at in new[] {-0.05, 0, .25, .4, 1})
        {
            Assert.Equal(committed.Filter(key, at), draft.Filter(key, at));
            Assert.Equal(committed.Filter("FLASH", at), draft.Filter("FLASH", at));
            Assert.Equal(committed.Filter("BRIGHTNESS", at), draft.Filter("BRIGHTNESS", at));
        }
        Assert.Equal(0.5f, new AlphaTimeline(chart).Filter("BRIGHTNESS", 0).Value);
    }

    [Fact]
    public void FilterMenuDefaultsFollowTheirActualTransitionWhileScrubbing()
    {
        var doc = Open("<FLASH*(True,0.1)>1,2");
        var chart = doc.Difficulties.Single();
        foreach (var entry in AlphaCommandGrammar.Commands.Where(x => x.kind == AlphaCommandKind.Effect))
        {
            Assert.True(AlphaCommandGrammar.TryFind(" " + entry.name.ToLowerInvariant() + " ", out var match));
            Assert.Same(entry, match);
            if (entry.name is "MOVE" or "ROTATE" or "ZOOM" or "FLIP") continue;
            string command = AlphaCommandExamples.Examples(entry.name).Split(" / ")[0];
            var draft = ChartEdit.PreviewFilters(chart, default, command);
            Assert.NotNull(draft);
            var committed = new AlphaTimeline(ChartEdit.InsertAlpha(doc, chart, default, command).Document.Difficulties.Single());
            string key = entry.Canonical.ToUpperInvariant();
            foreach (double at in new[] { 0, .125, .25, 1 })
                Assert.Equal(committed.Filter(key, at), draft.Filter(key, at));
        }
    }

    [Fact]
    public void FilterDraftSkipsInvalidAndNonFilterCommands()
    {
        var chart = Open("1,2").Difficulties.Single();
        Assert.Null(ChartEdit.PreviewFilters(chart, default, "<BRIGHTNESS*(True,oops)>"));
        Assert.Null(ChartEdit.PreviewFilters(chart, default, "<ROTATE*(True,45)>"));
        Assert.Null(ChartEdit.PreviewFilters(chart, default, "<COLOR*FF0000>"));
        Assert.Null(ChartEdit.PreviewFilters(chart, default, "<FLASH*(True,1)><FLASH*(False)>"));
        var split = ChartEdit.PreviewFilters(chart, new(1,2), "<BRIGHTNESS*(True,2)>")!;
        Assert.Equal(0, split.Filter("BRIGHTNESS", .24).Value);
        Assert.Equal(2, split.Filter("BRIGHTNESS", .25).Value);
    }

    [Fact]
    public void MultiZoneWritesPreserveTapsNeighboursAndOtherStreams()
    {
        var doc = Open("@*{4}XC[4:1]/2,*@XE1[4:1]/XC[4:1]/XD1[#0.09]/1");
        var editor = new SimaiDocumentEditor(doc);
        SimaiDifficulty Chart() => editor.Document.Difficulties.Single();
        var (next, _) = ChartEdit.PlaceCues(doc,Chart(),[new(default,"XB2[4:1]"),new(default,"XA1[4:1]")]);
        editor.Apply(next, [], "paint");
        Assert.Equal(6,Chart().Events.Count(e => e.Name == "NOISE"));
        Assert.True(editor.Undo());
        Assert.Equal(doc.Text,editor.Document.Text);
        Assert.True(editor.Redo());
        var center = Chart().Events.Single(e => e.Name == "NOISE" && e.Stream == 0 && e.Value.StartsWith("XC"));
        editor.Apply(ChartEdit.RewriteCues(editor.Document,Chart(),[center],_ => "XC[2:1]").Document,[], "edit");
        var trim = Chart().Events.Where(e => e.Stream == 0 && (e.Value.StartsWith("XE1") || e.Value.StartsWith("XA1"))).ToArray();
        var result = ChartEdit.RewriteCues(editor.Document,Chart(),trim).Document;
        Assert.Contains("@*{4}XC[4:1]/2,*@XB2[4:1]/XC[2:1]/XD1[#0.09]/1",result.Text);
        Assert.Throws<ArgumentException>(() => ChartEdit.RewriteCues(result,result.Difficulties.Single(),[center]));
    }

    [Theory]
    [InlineData("1/XA1[4:1]/XC[4:1]","1")]
    [InlineData("XA1[4:1]/XC[4:1]/2","2")]
    [InlineData("XA1[4:1]/XC[4:1]","")]
    public void ErasingContiguousZonesLeavesNoDanglingSeparator(string input, string expected)
    {
        var doc = Open(input);
        var chart = doc.Difficulties.Single();
        var result = ChartEdit.RewriteCues(doc,chart,chart.Events).Document;
        Assert.Equal(Open(expected).Text,result.Text);
    }

    [Fact]
    public void MixedPastePreservesExistingChordsAndSplitsMissingSlots()
    {
        var doc = Open("12,3,4");
        var (next, _) = ChartEdit.PlaceCues(doc,doc.Difficulties.Single(),
            [new(default,"<COLOR*FF7700>"),new(default,"XC[4:1]"),new(new(1,2),"<ALPHAV*0.5>"),
             new(new(1,1),"XA1[4:1]"),new(new(3,1),"<COLOR*AAAAAA>")]);
        var chart = next.Difficulties.Single();
        Assert.Contains("<COLOR*FF7700>XC[4:1]/1",next.Text);
        Assert.Equal(["1","2"],chart.Notes.Where(n => n.TimeSeconds == 0).Select(n => n.Token).ToArray());
        Assert.Equal(5,chart.Events.Count);
        Assert.Equal([0m,0m,.25m,.5m,1.5m],chart.Events.Select(e => e.Seconds).Order().ToArray());
        Assert.Equal(4,chart.Notes.Count);
    }

    [Fact]
    public void MediaAndSourceCanBeUndoneTogether()
    {
        var dir = Directory.CreateTempSubdirectory("MaiForge-Cue-");
        try
        {
            var doc = Open("1,2");
            var editor = new SimaiDocumentEditor(doc);
            var sheet = editor.LoadSheet(dir.FullName);
            var changed = sheet.Edit(null,new(){ SourcePath="still.png",Duration=1,IsStillImage=true });
            var withEvent = Open("<ALPHAV*0.6>1,2");
            Assert.True(editor.ApplyCues(withEvent,changed,"paste"));
            Assert.True(editor.Undo());
            Assert.Equal(doc.Text,editor.Document.Text);
            Assert.Empty(editor.Sheet!.Clips);
            Assert.True(editor.Redo());
            Assert.Equal(withEvent.Text,editor.Document.Text);
            Assert.Single(editor.Sheet!.Clips);
        }
        finally { dir.Delete(); }
    }
}
