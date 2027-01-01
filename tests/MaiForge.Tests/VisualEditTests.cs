// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public class VisualEditTests
{
    private static SimaiDocumentEditor Open(string body = "E") => new(SimaiDocument.Parse("&first=0.12\n&inote_5=(120){4}" + body + "\n&inote_6=(200){16}8,E\n"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstantTouchHoldsRetainKindHitTimeAndModifiers(bool alpha)
    {
        SimaiDifficulty Parse(string body) =>
            SimaiDocument.Parse($"&inote_5=(120){{4}}{body},E", majdataAlpha: alpha).Difficulties.Single();
        var chart = Parse("Ch,Ch[1:0],B2hf[4:0],A1h[1280:1]");
        Assert.All(chart.Notes.Take(3), note =>
        {
            Assert.Equal(SimaiNoteKind.TouchHold, note.Kind);
            Assert.Equal(0m, note.HoldLength?.Seconds);
            Assert.Equal(note.TimeSeconds, note.EndSeconds);
        });
        Assert.Equal("Ch[1:0]", chart.Notes[1].Token);
        Assert.Equal(.0015625m, chart.Notes[3].HoldLength?.Seconds);
        string extended = NoteActions.WithDuration(chart.Notes[2], 1);
        Assert.Equal("B2hf[4:1]", extended);
        var positive = Parse(extended).Notes.Single();
        Assert.Equal("B2hf", NoteActions.WithDuration(positive, 0));
        Assert.Throws<ArgumentException>(() => NoteActions.WithDuration(positive, -1));
        Assert.Throws<SimaiParseException>(() => Parse("Ch[0:1]"));
        Assert.Throws<SimaiParseException>(() => Parse("1-5[1:0]"));
    }

    [Fact]
    public void RepairedSnapshotKeepsUnknownFieldsAndOtherDifficulties()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("&title=A\r\n&inote_5= (150){4}3h[\r\n&extra=!\r\n&inote_6=(120)7,E");
        var (doc, drafts) = SimaiDocument.OpenForRepair(bytes);
        Assert.Equal("(150){4}3h[\r\n", drafts["5"]);
        Assert.Equal("7", doc.FindNote("6:0").Token);
        Assert.Contains("&extra=!\r\n", doc.Text);
        Assert.Equal(bytes, System.Text.Encoding.UTF8.GetBytes(ChartEdit.ReplaceBody(doc, doc.Difficulties[0], drafts["5"])));
    }

    [Fact]
    public void TempoMarkerAtANewGridPositionPreservesOtherNotes()
    {
        var e = Open("1/3,,4,(90)7,E");
        foreach (var (beat, bpm) in new (Beat, decimal)[] { (default, 140), (new(1, 3), 200), (new(2, 1), 120), (new(6, 1), 111) })
        {
            string next = ChartEdit.TempoAt(e.Document, e.Document.Difficulties[0], beat, bpm);
            e.Apply(SimaiDocument.Parse(next), [], "BPM");
            var chart = e.Document.Difficulties[0];
            Assert.Equal(bpm, chart.Tempo.BpmAt(beat));
            Assert.Equal(["1", "3", "4", "7"], chart.Notes.Select(n => n.Token));
            Assert.Equal(new Beat(3, 1), chart.Notes[^1].Beat);
        }
    }

    [Fact]
    public void DuplicatePlacementSelectsOnlyTheNewInstance()
    {
        var e = Open("1/2,4,E");
        e.Change("5", [], [new(default, "1")], "放置");
        Assert.Equal("5:2", Assert.Single(e.Selected));
        e.Change("5", [e.Document.FindNote("5:2")], [], "删除");
        Assert.Contains("1/2,4,E", e.Document.Text);
    }

    [Fact]
    public void AddingASecondPathChangesOneHeadAndUndoesInOneStep()
    {
        var editor = Open("2/5-8[4:1]/A1,E");
        var before = editor.Document.Text;
        var chart = editor.Document.Difficulties[0];
        var (head, replacement) = SlideEditing.MatchHead(chart, new(default, "5>8[4:1]"))!.Value;
        editor.Change("5", [head], [replacement], "放置星星");
        Assert.Contains("2/5-8[4:1]*>8[4:1]/A1,E", editor.Document.Text);
        Assert.Equal(2, editor.Document.FindNote(Assert.Single(editor.Selected)).Branches.Count);
        Assert.True(editor.Undo());
        Assert.Equal(before, editor.Document.Text);
        Assert.True(editor.Redo());
        Assert.Equal("5-8[4:1]*>8[4:1]", editor.Document.FindNote("5:1").Token);
    }

    [Theory]
    [InlineData("5b-8[4:1]b", "5x>8[0.25##8:1]", "5bx-8[4:1]b*>8[0.25##8:1]")]
    [InlineData("5-8[4:1]*>8[4:1]", "5bw1[8:1]b", "5b-8[4:1]*>8[4:1]*w1[8:1]b")]
    [InlineData("5w1[4:1]", "5-8[0.25##8:1]-3[4:1]", "5w1[4:1]*-8[0.25##8:1]-3[4:1]")]
    public void AutoMergePreservesModifiersWaitAndBranchTiming(string old, string added, string expected)
    {
        var chart = Open(old + ",E").Document.Difficulties[0];
        var match = SlideEditing.MatchHead(chart, new(default, added));
        Assert.Equal(expected, match?.Replacement.Token);
        var merged = Open(expected + ",E").Document.FindNote("5:0");
        var branch = Open(added + ",E").Document.FindNote("5:0").Branches[0];
        Assert.Equal(branch.Segments.ToArray(), merged.Branches[^1].Segments.ToArray());
    }

    [Theory]
    [InlineData("5-8[4:1]/5bx>8[4:1]", "5bx-8[4:1]*>8[4:1]")]
    [InlineData("5bx>8[4:1]/5-8[4:1]", "5bx>8[4:1]*-8[4:1]")]
    [InlineData("5-8[4:1]b/5b>8[0.25##8:1]/5xw1[8:1]b", "5bx-8[4:1]b*>8[0.25##8:1]*w1[8:1]b")]
    [InlineData("5-8[4:1]/5>8[4:1]b", "5-8[4:1]*>8[4:1]b")]
    public void ManualMergeCombinesHeadFlagsAndPreservesBranches(string source, string expected)
    {
        var editor = Open(source + ",E");
        var before = editor.Document.Text;
        var notes = editor.Document.Difficulties[0].Notes;
        Assert.True(editor.Change("5", notes, NoteActions.Merge(notes), "合并同头星"));
        Assert.Equal(expected, Assert.Single(editor.Document.Difficulties[0].Notes).Token);
        Assert.True(editor.Undo());
        Assert.Equal(before, editor.Document.Text);
    }

    [Fact]
    public void NewBranchDoesNotCollapseExplicitStackedHeads()
    {
        var editor = Open("5-8[4:1]/5>8[4:1],E");
        var chart = editor.Document.Difficulties[0];
        var (head, replacement) = SlideEditing.MatchHead(chart, new(default, "5-3[8:1]"))!.Value;
        editor.Change("5", [head], [replacement], "放置星星");
        Assert.Contains("5-8[4:1]*-3[8:1]/5>8[4:1],E", editor.Document.Text);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("5h[4:1]")]
    [InlineData("5$")]
    [InlineData("5?-8[4:1]")]
    [InlineData("5!-8[4:1]")]
    [InlineData("5@-8[4:1]")]
    [InlineData("5m-8[4:1]")]
    [InlineData("4-8[4:1]")]
    [InlineData("1,5-8[4:1]")]
    [InlineData("1`5-8[4:1]")]
    public void AutoMergeIgnoresUnrelatedHeads(string source)
    {
        var chart = Open(source + ",E").Document.Difficulties[0];
        Assert.Null(SlideEditing.MatchHead(chart, new(default, "5>8[4:1]")));
    }

    [Fact]
    public void MovingWifiAndBranchesOntoOneHeadKeepsTimingSelectionAndUndo()
    {
        var editor = Open("2/1bw5[4:1]/A1,1x-5[0.25##8:1]b*-6[4:1],1-4[4:1],E");
        var before = editor.Document.Text;
        var chart = editor.Document.Difficulties[0];
        var moving = chart.Notes.Skip(3).ToArray();
        var (remove, insert) = SlideEditing.MergeMovedHeads(chart, moving,
            moving.Select(n => n.Position() with { Beat = default }).ToArray())!.Value;
        editor.Change("5", remove, insert, "移动选区");
        const string expected = "1bxw5[4:1]*-5[0.25##8:1]b*-6[4:1]*-4[4:1]";
        Assert.Contains("2/" + expected + "/A1,,,E", editor.Document.Text);
        Assert.Equal(expected, editor.Document.FindNote(Assert.Single(editor.Selected)).Token);
        Assert.True(editor.Undo());
        Assert.Equal(before, editor.Document.Text);
        Assert.True(editor.Redo());
        Assert.Equal(4, editor.Document.FindNote(Assert.Single(editor.Selected)).Branches.Count);
    }

    [Fact]
    public void MovingAGroupIgnoresVacatedHeadsAndKeepsExplicitStacksSeparate()
    {
        var chart = Open("1-5[4:1]/1>5[4:1],1w5[4:1],E").Document.Difficulties[0];
        var notes = chart.Notes.ToArray();
        var forward = notes.Select(n => n.Position() with { Beat = n.SlotBeat + new Beat(1, 1) }).ToArray();
        Assert.Null(SlideEditing.MergeMovedHeads(chart, notes, forward));
        var align = notes.Select(n => n.Position() with { Beat = default }).ToArray();
        var merged = SlideEditing.MergeMovedHeads(chart, notes, align)!.Value;
        Assert.Equal(["1-5[4:1]*w5[4:1]", "1>5[4:1]"], merged.Insert.Select(p => p.Token));
    }

    [Fact]
    public void AlignedMovedHeadsCanMergeWithoutAStationaryTarget()
    {
        var chart = Open("1-5[4:1],1w5[4:1],1?-6[4:1],A1,E").Document.Difficulties[0];
        var notes = chart.Notes.ToArray();
        var align = notes.Select(n => n.Position() with { Beat = new Beat(5, 1) }).ToArray();
        var merged = SlideEditing.MergeMovedHeads(chart, notes, align)!.Value;
        Assert.Equal(["1-5[4:1]*w5[4:1]", "1?-6[4:1]", "A1"], merged.Insert.Select(p => p.Token));
    }

    [Fact]
    public void UndoReturnsToPreviousDifficultyAndCursor()
    {
        var e = Open("1,E");
        e.ActiveDifficulty = "5"; e.CursorSeconds = 1.375;
        e.Change("5", [], [new(new Beat(1, 3), "7")], "放置");
        e.ActiveDifficulty = "6"; e.CursorSeconds = 2;
        e.Undo();
        Assert.Equal("5", e.ActiveDifficulty);
        Assert.Equal(1.375, e.CursorSeconds);
        e.Redo();
        Assert.Equal("6", e.ActiveDifficulty);
        Assert.Equal(2, e.CursorSeconds);
    }

    [Fact]
    public void SegmentEditChecksNextStartAndSharedTiming()
    {
        const string token = "1-3-5[4:1]*q8[8:1]";
        var parts = SlideEditing.Steps(token);
        Assert.Equal(3, parts.Count);
        Assert.Equal(3, parts[1].Start);
        Assert.Throws<ArgumentException>(() => SlideEditing.Edit(token, parts[0], "-", 4, 0, ""));
        Assert.Equal("1-3-5[4:1]*p7[4:1]", SlideEditing.Edit(token, parts[2], "p", 7, 0, "[4:1]"));
        Assert.Equal("1-3[4:1]", SlideEditing.Trim(SlideEditing.Trim(token)));
        Assert.Throws<ArgumentException>(() => SlideEditing.Validate("1w5[4:1]-3[8:1]"));
    }

    [Fact]
    public void ComposeChainSupportsSharedAndIndividualTimesWithOneWait()
    {
        (string Path, Beat Length)[] steps = [("-4", new(1, 2)), ("q7", new(1, 1)), ("V15", new(3, 2))];
        var token = SlideEditing.Compose(1, NoteFlags.Ex | NoteFlags.Break, steps, .25m);
        Assert.Equal("1bx-4[0.25##8:1]q7[4:1]V15[8:3]", token);
        var branch = Assert.Single(Open(token + ",E").Document.FindNote("5:0").Branches);
        Assert.Equal(.25m, branch.WaitSeconds);
        Assert.Equal(3, branch.Segments.Count);
        string shared = SlideEditing.Compose(1, NoteFlags.None, steps, .125m, new Beat(2, 1));
        Assert.Equal("1-4q7V15[0.125##4:2]", shared);
        Assert.Single(Open(shared + ",E").Document.FindNote("5:0").Branches[0].Segments);
        Assert.Throws<ArgumentException>(() => SlideEditing.Compose(1, 0, [("w5", new Beat(1, 1))]));
        Assert.Throws<ArgumentException>(() => SlideEditing.Compose(1, 0, [("-3", default)]));
        Assert.Throws<ArgumentException>(() => SlideEditing.Compose(1, 0, [("-3", new Beat(1, 1)), ("-4", new Beat(1, 1))]));
    }

    [Fact]
    public void ConnectedSlidesKeepFirstWaitAndSecondsAcrossTempoChanges()
    {
        var e = Open("1b-3[0.125##0.75],(240)3-5[4:1]b,E");
        var chart = e.Document.Difficulties[0];
        e.Change("5", chart.Notes, [SlideEditing.Connect(chart.Notes, chart.Tempo)], "连接");
        var n = Assert.Single(e.Document.Difficulties[0].Notes);
        Assert.Equal(1.245m, n.EndSeconds);
        Assert.Equal(2, n.Branches[0].Segments.Count);
        Assert.Equal(NoteFlags.Break | NoteFlags.SlideBreak, Notation.Flags(n.Token));
        Assert.True(e.Undo());
        Assert.Equal(2, e.Document.Difficulties[0].Notes.Count);
    }

    [Theory]
    [InlineData("1h[4:1]", NoteFlags.Ex | NoteFlags.Break)]
    [InlineData("A2", NoteFlags.Firework)]
    [InlineData("Ch[4:1]", NoteFlags.Firework)]
    [InlineData("1-5[8:3]*p3[4:1]", NoteFlags.Headless | NoteFlags.SlideBreak)]
    [InlineData("1w5[8:1]", NoteFlags.Break | NoteFlags.Ex | NoteFlags.SlideBreak)]
    [InlineData("2", NoteFlags.Star)]
    public void MarkerRoundtrip(string token, NoteFlags flags)
    {
        string added = Notation.SetFlags(token, flags);
        var n = Open(added + ",E").Document.FindNote("5:0");
        Assert.Equal(flags, Notation.Flags(n.Token));
        Assert.Equal(token, Notation.SetFlags(n.Token, 0, flags));
    }

    [Theory]
    [InlineData(false, false, NoteFlags.None, "1")]
    [InlineData(true, false, NoteFlags.None, "1b")]
    [InlineData(false, true, NoteFlags.None, "1x")]
    [InlineData(true, true, NoteFlags.None, "1bx")]
    [InlineData(true, false, NoteFlags.Ex, "1bx")]
    [InlineData(false, true, NoteFlags.Break, "1bx")]
    public void ChordsAndLocks(bool control, bool alt, NoteFlags locked, string result)
    {
        var e = Open();
        e.Change("5", [], [new(default, Notation.SetFlags("1", Notation.Modifiers(control, alt, locked)))], "放置");
        Assert.Equal(result, e.Document.FindNote("5:0").Token);
    }

    [Theory]
    [InlineData("E")]
    [InlineData("")]
    [InlineData(",,E")]
    [InlineData(",,(160)4,E")]
    [InlineData(",, ||保留注释\n4")]
    public void AdjacentSlotsAndTerminal(string body)
    {
        var e = Open(body);
        var before = e.Document.Text;
        e.Change("5", [], [new(new Beat(1, 3), "2"), new(new Beat(1, 1), "7"), new(new Beat(7, 2), "A2")], "粘贴");
        Assert.Equal(3, e.Selected.Count);
        if (body.Contains("4")) Assert.Equal(new Beat(2, 1), e.Document.Difficulties[0].Notes.Single(n => n.Token == "4").Beat);
        Assert.Contains("&inote_6=(200){16}8,E", e.Document.Text);
        Assert.True(e.Undo());
        Assert.Equal(before, e.Document.Text);
        Assert.True(e.Redo());
        Assert.Equal(3, e.Selected.Count);
    }

    [Fact]
    public void BatchPreservesOrderAndOneUndo()
    {
        var e = new SimaiDocumentEditor(SimaiDocument.FromBytes(ChartFixture.Bytes));
        var notes = e.Document.Difficulties[0].Notes;
        SimaiNote[] selection = [notes[0], notes[2]];
        e.SelectMany(selection.Select(n => n.Id));
        e.Change("5", selection, NoteActions.Toggle(selection, NoteFlags.Break), "绝赞");
        Assert.Contains("1bx/8,2hb[8:3], ||", e.Document.Text);
        Assert.Equal(2, e.Selected.Count);
        e.Undo();
        Assert.False(e.CanUndo);
        Assert.Equal(ChartFixture.Bytes, e.Document.GetEncodedBytes());
        Assert.Equal(2, e.Selected.Count);
    }

    [Theory]
    [InlineData("1>3[4:1]")]
    [InlineData("1-3[4:1]-5[8:1]")]
    [InlineData("1-3-5[8:1]")]
    [InlineData("1pp5[4:1]*q6[4:1]")]
    [InlineData("1V74[4:1]")]
    [InlineData("D2")]
    [InlineData("E8f")]
    [InlineData("C1h[4:1]")]
    public void MapsRoundTrip(string token)
    {
        SimaiNote Read(string t) => Open(t + ",E").Document.FindNote("5:0");
        foreach (var op in new[] { Transform.MirrorHorizontal, Transform.MirrorVertical, Transform.Reverse })
        {
            if (op == Transform.Reverse && token.Contains('*')) continue;
            Assert.Equal(token, Notation.Map(Read(Notation.Map(Read(token), op)), op));
        }
        Assert.Equal(token, Notation.Map(Read(Notation.Map(Read(token), Transform.Clockwise)), Transform.Counterclockwise));
    }

    [Fact]
    public void InvertOnlyApplicableMarkersAndPreserveBranchesAndSelection()
    {
        var e = Open("1b/2,3-5[4:1]b*q6[4:1],A2f/Ch[8:1],E");
        var notes = e.Document.Difficulties[0].Notes;
        Assert.Equal(new[] { "1", "2b", "3b-5[4:1]b*q6[4:1]", "A2fb", "Chb[8:1]" },
            notes.Select(n => NoteActions.Invert(n, NoteFlags.Break).Token));
        Assert.Equal(new[] { "1b", "2", "3-5[4:1]b*q6[4:1]", "A2", "Chf[8:1]" },
            notes.Select(n => NoteActions.Invert(n, NoteFlags.Firework).Token));
        Assert.False(NoteActions.FullyMarked(notes[2], NoteFlags.SlideBreak));
        Assert.Equal("3-5[4:1]b*q6[4:1]b", NoteActions.Toggle(notes, NoteFlags.SlideBreak, true).ElementAt(2).Token);
        e.SelectMany(notes.Select(n => n.Id));
        string before = e.Document.Text;
        e.Change("5", notes, notes.Select(n => NoteActions.Invert(n, NoteFlags.SlideBreak)), "反向");
        Assert.Equal("3-5[4:1]*q6[4:1]b", e.Document.FindNote("5:2").Token);
        Assert.Equal(5, e.Selected.Count);
        Assert.True(e.Undo());
        Assert.Equal(before, e.Document.Text);
        Assert.False(e.CanUndo);
    }

    [Theory]
    [InlineData("1-3[4:1],E", false)]
    [InlineData("1-3[4:1],3-6[4:1],E", true)]
    [InlineData("1-3[4:1],4-6[4:1],E", false)]
    [InlineData("1w5[4:1],5-8[4:1],E", false)]
    [InlineData("1-3-5[4:1],5-8[4:1],E", false)]
    [InlineData("1-3[4:1]*q5[8:1],3-6[4:1],E", false)]
    public void ConnectionAvailabilityMatchesCommand(string body, bool available)
    {
        var chart = Open(body).Document.Difficulties[0];
        Assert.Equal(available, SlideEditing.ConnectionIssue(chart.Notes) == null);
        if (available) SlideEditing.Connect(chart.Notes, chart.Tempo);
        else Assert.Throws<ArgumentException>(() => SlideEditing.Connect(chart.Notes, chart.Tempo));
    }

    [Fact]
    public void StaggerAndJacks()
    {
        var e = Open("1/2/3,4h[4:1],E");
        var notes = e.Document.Difficulties[0].Notes.Take(3).ToArray();
        e.Change("5", notes, NoteActions.PseudoEach(notes), "伪双押");
        Assert.Equal(new Beat(1, 16), e.Document.FindNote("5:2").Beat);
        var hold = e.Document.FindNote("5:3");
        e.Change("5", [hold], NoteActions.Jacks(hold, 16, e.Document.Difficulties[0].Tempo), "连打");
        Assert.Equal(5, e.Selected.Count);
        Assert.Equal(1.12m, e.Document.FindNote("5:7").TimeSeconds);
    }

    [Fact]
    public void RemovingDifficultyKeepsFollowingBody()
    {
        var e = Open();
        var doc = SimaiDocument.Parse(NoteActions.RemoveDifficulty(e.Document, e.Document.Difficulties[0]));
        Assert.Equal("6", Assert.Single(doc.Difficulties).Id);
        Assert.Equal("8", doc.FindNote("6:0").Token);
    }
}
