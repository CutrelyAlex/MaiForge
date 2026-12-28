// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text;
using MaiForge.Simai.Alpha;
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class AlphaTests
{
    private static SimaiDocument Open(string body) =>
        SimaiDocument.FromBytes(Encoding.UTF8.GetBytes("&inote_5=(120){4}" + body + ",E"));

    [Fact]
    public async Task LocalPickerUsesPortableNamesWithoutReplacingProjectFiles()
    {
        var dir = Directory.CreateTempSubdirectory("MaiForge-AssetImport-");
        try
        {
            var root = dir.CreateSubdirectory("project").FullName;
            var source = Path.Combine(dir.FullName, "视频, 轨.mp4");
            File.WriteAllText(source, "first");
            Task<string> Pick(string path) => AlphaAssets.ImportAsync(root, path, TestContext.Current.CancellationToken);
            var stored = await Pick(source);
            Assert.Equal("media/视频__轨.mp4", stored);
            Assert.Equal(stored, await Pick(source));
            Assert.Equal(stored, await Pick(AlphaAssets.LocalPath(root, stored)));
            File.WriteAllText(source, "other");
            var copy = await Pick(source);
            Assert.NotEqual(stored, copy);
            Assert.Equal("first", File.ReadAllText(AlphaAssets.LocalPath(root, stored)));
            Assert.Equal("other", File.ReadAllText(AlphaAssets.LocalPath(root, copy)));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "media")).Length);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task EditingMediaKeepsExtensionKeysDraftsAndHistoryAndChecksForExternalWrites()
    {
        var dir = Directory.CreateTempSubdirectory("MaiForge-TestSheet-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            const string text = "&inote_5=(120){4}1m,2,E";
            const string json = """{"Version":2,"Future":123,"Clips":[{"Id":"stay","Name":"test","Track":1,"SourcePath":"loop.wav","duration":3.5,"FutureKey":42}]}""";
            var file = Path.Combine(dir.FullName, AlphaAssets.Timeline);
            File.WriteAllText(Path.Combine(dir.FullName, "maidata.txt"), text);
            File.WriteAllText(file, json);
            Task<MaiForgeProjectSession> Open() => MaiForgeProjectSession.OpenAsync(dir.FullName, token:token);
            var session = await Open();
            var editor = session.Editor;
            var clip = Assert.Single(editor.LoadSheet(dir.FullName).Clips);
            Assert.True(editor.EditClip(clip, clip with { TimelineStart = 2, Volume = .5, Duration = 2.75 }, "move"));
            Assert.True(session.IsDirty);
            Assert.Throws<InvalidOperationException>(() => editor.ConvertMode(false));
            Assert.True(editor.Undo());
            Assert.False(session.IsDirty);
            Assert.True(editor.Redo());
            Assert.True(editor.MoveTap(editor.Document.Difficulties.Single().Notes[1].Id, 3));
            Assert.True(editor.Undo());
            Assert.Equal(text, editor.Document.Text);
            await session.SaveDraftAsync(token);
            Assert.Equal(json, File.ReadAllText(file));
            var recovered = await Open();
            recovered.RestoreDraft();
            var current = Assert.Single(recovered.Editor.LoadSheet(dir.FullName).Clips);
            Assert.Equal(.5, current.Volume);
            Assert.Equal(2, current.TimelineStart);
            Assert.Equal(2.75, current.Duration);
            await recovered.AutoSaveAsync(2, token);
            Assert.False(recovered.IsDirty);
            var history = Assert.Single(Directory.GetDirectories(Path.Combine(dir.FullName, "auto-saves")));
            Assert.Equal(json, File.ReadAllText(Path.Combine(history, AlphaAssets.Timeline)));
            var result = File.ReadAllText(file);
            Assert.Contains("FutureKey", result);
            Assert.Contains("stay", result);
            Assert.Contains("123", result);
            Assert.Equal(text, File.ReadAllText(Path.Combine(dir.FullName,"maidata.txt")));
            var reopened = await Open();
            var saved = Assert.Single(reopened.Editor.LoadSheet(dir.FullName).Clips);
            Assert.Equal(2.75, saved.Duration);
            Assert.True(reopened.Editor.EditClip(saved, null, "delete"));
            File.WriteAllText(file, json);
            await Assert.ThrowsAsync<IOException>(() => reopened.SaveAsync(token));
            Assert.Equal(json, File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ExplicitStandardModeDoesNotAutoEnableAlphaWhenTextChangesOnDisk()
    {
        var dir = Directory.CreateTempSubdirectory("MaiForge-TestStandard-");
        try
        {
            string chart = Path.Combine(dir.FullName, "maidata.txt");
            File.WriteAllText(chart, "&inote_5=(120)1,E");
            var token = TestContext.Current.CancellationToken;
            var session = await MaiForgeProjectSession.OpenAsync(dir.FullName, token:token);
            await session.SaveAsync(token);
            File.WriteAllText(chart, "&inote_5=(120)<COLOR*00FFFF>1,E");
            File.WriteAllText(Path.Combine(dir.FullName, AlphaAssets.Timeline), "broken");
            var reopened = await MaiForgeProjectSession.OpenAsync(dir.FullName, token:token, allowRepair:true);
            Assert.False(reopened.Editor.Document.MajdataAlpha);
            Assert.Single(reopened.TextDrafts);
            Assert.Same(AlphaMediaSheet.Empty, reopened.Editor.LoadSheet(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MediaClipsAreIndependentOfOverlayCuesAndStandardSimaiIgnoresThem()
    {
        var temp = Directory.CreateTempSubdirectory("MaiForge-MediaPlan-");
        try
        {
            string file = Path.Combine(temp.FullName, AlphaAssets.Timeline);
            File.WriteAllText(file, "broken");
            Assert.Same(AlphaMediaPlan.Empty, AlphaMediaPlan.Read(Open("1").Difficulties.Single(), temp.FullName));
            File.WriteAllText(file, """
                {"Clips":[{"Track":1,"SourcePath":"track.mp3","Duration":5,"Volume":1.2},
                    {"Track":0,"TrackIndex":1,"SourcePath":"intro.mp4","Duration":2,"FadeIn":0.5,"FadeOut":1,"SourceOffset":1.25}]}
                """);
            var chart = SimaiDocument.Parse("&inote_5=(120){4}<AUDIO*(True,fx.wav)><PVOVERLAY*(True,a.png)>1," +
                "<PVOVERLAY*(True,b.png,8:1)>2,<AUDIO*(False)><PVOVERLAY*(False,0.2)>3,<AUDIO*(True,fx.wav)>4,E",
                majdataAlpha: true).Difficulties.Single();
            var plan = AlphaMediaPlan.Read(chart, temp.FullName);
            Assert.True(plan.HasAudio && plan.HasVideo);
            Assert.Equal(5, plan.End);
            var pv = Assert.Single(plan.Clips, c => c.TrackIndex == 1);
            Assert.Equal(1.25, pv.SourceOffset);
            Assert.Equal(.5, pv.Gain(.25));
            Assert.Equal(.5, pv.Gain(1.5));
            Assert.Equal(0, pv.Gain(2));
            var effects = plan.Clips.Where(c => c.Overlay && c.Track == 1).OrderBy(c => c.TimelineStart).ToArray();
            Assert.Equal(2, effects.Length);
            Assert.Equal(1, effects[0].End);
            Assert.Equal(1.5, effects[1].TimelineStart);
            Assert.True(double.IsPositiveInfinity(effects[1].End));
            var images = plan.Clips.Where(c => c.IsStillImage).OrderBy(c => c.TimelineStart).ToArray();
            Assert.Equal(0, images[0].FadeIn);
            Assert.Equal(.75, images[0].End);
            Assert.Equal(.5, images[1].Gain(.625));
            Assert.Equal(1.2, images[1].End, 6);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void ModeChangesAreUndoableAndStrictAcrossDifficulties()
    {
        const string text = "&title=Test\r\n&inote_1=(120)1<5[4:1],E\r\n&inote_5=(120)1,E";
        var editor = new SimaiDocumentEditor(SimaiDocument.Parse(text, true)) { ActiveDifficulty = "1" };
        var original = editor.Document.GetEncodedBytes();
        Assert.True(editor.ConvertMode(true));
        Assert.True(editor.IsDirty);
        Assert.Equal(original, editor.Document.GetEncodedBytes());
        Assert.True(editor.Undo());
        Assert.False(editor.Document.MajdataAlpha);
        Assert.False(editor.IsDirty);
        Assert.True(editor.Redo());
        var extended = editor.Document.Reparse(text.Replace("(120)1,E", "(120)<COLOR*00BBFF>1,E"));
        editor.Apply(extended, [], "color");
        Assert.Throws<SimaiParseException>(() => editor.ConvertMode(false));
        Assert.Throws<SimaiParseException>(() => ChartPackage.AdxMetadata(extended));
        Assert.Same(extended, editor.Document);
        Assert.True(editor.Undo());
        editor.TextDrafts["5"] = "bad";
        Assert.Throws<InvalidOperationException>(() => editor.ConvertMode(false));
        editor.TextDrafts.Clear();
        Assert.True(editor.ConvertMode(false));
        Assert.Equal(original, editor.Document.GetEncodedBytes());
    }

    [Fact]
    public void QuotesHeadersAndSlideArcsSurviveSourceEdits()
    {
        const string caption = "<TEXT*(\"1, / > \\\" ||\r\n&title=fake\n&inote_2=E\n&lv_6=0\",2,origin=Center)>";
        string text = "&title=real\r\n&inote_5=(120){4}" + caption +
            "1<5[4:1],|* comment,\n&inote_3=bad *|2,E\r\n&lv_6=14\n&inote_6=E";
        var doc = SimaiDocument.FromBytes(Encoding.UTF8.GetBytes(text));
        Assert.True(doc.MajdataAlpha);
        Assert.Equal("real", doc.Metadata.Title);
        Assert.Equal(2, doc.Difficulties.Count);
        var chart = doc.Difficulties[0];
        var entry = Assert.Single(chart.Events);
        Assert.Equal(caption, text[entry.Span.Start..entry.Span.End]);
        Assert.Equal("1<5[4:1]", chart.Notes[0].Token);
        Assert.Equal(.5m, chart.Notes[1].TimeSeconds);
        Assert.Contains(caption, ChartEdit.Field(text, "title", "updated"));
        Assert.Contains(caption, NoteActions.RemoveDifficulty(doc, doc.Difficulties[1]));
        Assert.Equal(text, ChartEdit.ReplaceBody(doc, chart, text[chart.BodySpan.Start..chart.BodySpan.End]));
        var editor = new SimaiDocumentEditor(doc);
        editor.Change("5", [chart.Notes[0]], [new(default, "3")], "tap");
        Assert.Equal(text.Replace("1<5[4:1]", "3"), editor.Document.Text);
        Assert.False(Open("1<5[4:1], || <TEXT*(\"hi\")>\n2").MajdataAlpha);
    }

    [Fact]
    public void IndependentStreamsKeepLocalTimeStateAndSource()
    {
        const string layer = "@{8}4,(60)5,6,\n@*{4}<TEXT*(\"*@\",2)>7,8,*@";
        var doc = Open("<FAKE*True>1,\n" + layer + "\n2,(240)<FAKE*False>3");
        var chart = Assert.Single(doc.Difficulties);
        Assert.Equal(new[] { "1", "4", "5", "6", "7", "8", "2", "3" }, chart.Notes.Select(n => n.Token));
        Assert.Equal(new decimal[] { 0, .5m, .75m, 1.25m, .5m, 1, .5m, 1 }, chart.Notes.Select(n => n.TimeSeconds));
        Assert.Equal(new[] { "1", "2" }, chart.Notes.Where(n => n.IsFake).Select(n => n.Token));
        Assert.DoesNotContain(SoundPlan.Build(chart, 48000), e => e.Frame == 0);
        Assert.Equal(new Beat(3, 1), chart.Notes[3].Beat);
        Assert.Equal(2, chart.Tempo.Changes.Count);
        var editor = new SimaiDocumentEditor(doc);
        Assert.True(editor.Change("5", [chart.Notes[1]], [], "remove"));
        Assert.Equal(doc.Text.Replace("@{8}4,", "@{8},"), editor.Document.Text);
        Assert.True(editor.Undo());
        Assert.Equal(doc.Text, editor.Document.Text);
        chart = editor.Document.Difficulties.Single();
        editor.Change("5", [chart.Notes[6]], [new(new(1, 1), "8")], "replace");
        Assert.Contains(layer, editor.Document.Text);
        Assert.Equal("8", editor.Document.FindNote(editor.Selection!).Token);
        Assert.Equal(0, editor.Document.FindNote(editor.Selection!).Stream);
    }

    [Fact]
    public void OverlayChangesUseLocalGridAndRemainOneUndo()
    {
        var doc = Open("1,@*{8}2,(60)<ALPHAV*0.4>3,4,*@5,@{4}6,7,\r\n8");
        var ed = new SimaiDocumentEditor(doc);
        var chart = doc.Difficulties.Single();
        var old = chart.Notes.Single(n => n.Token == "3");
        Assert.True(ed.Change("5", [old], [old.At("3b") with { Beat = new(5, 2) }], "move"));
        Assert.Equal(doc.Text.Replace("0.4>3,4", "0.4>,4/3b"), ed.Document.Text);
        Assert.Equal(1, ed.Document.FindNote(ed.Selection!).Stream);
        Assert.True(ed.Undo());
        Assert.Equal(doc.Text, ed.Document.Text);
        Assert.True(ed.Redo());
        var (updated, _) = ChartEdit.InsertAlpha(ed.Document, ed.Document.Difficulties[0], new(5, 2), "<COLOR*FF7700>", 1);
        Assert.Contains("0.4>,<COLOR*FF7700>4/3b", updated.Text);
    }

    [Theory]
    [InlineData("1d")]
    [InlineData("3dh[8:1]")]
    [InlineData("E7?VCE4m[10##32:1]")]
    [InlineData("8m~[8<7[2:1]]")]
    [InlineData("8x-B5-2-8[2:3]")]
    [InlineData("8bQ9K3m[0.173913##11.077]")]
    [InlineData("5?-7dK8b[8:1]")]
    [InlineData("1A234K5[4:1]*A234K5[4:1]")]
    [InlineData("<FAKE*True>D5h[4:1]m")]
    [InlineData("<COLORV*break=000000>/2")]
    [InlineData("XD1[8:1]")]
    [InlineData("XD1")]
    [InlineData("1~[skins/head.png]")]
    [InlineData("A1A3KB4[4:1]")]
    [InlineData("1<B3[4:1]")]
    [InlineData("1A3B5K7[8:1]")]
    [InlineData("1h[8:1]~[hold.png]")]
    [InlineData("B1-B4[4:1]")]
    [InlineData("<COLORV*(FF0000,00BBFF,4:1,linear)>1")]
    [InlineData("<MOVE*(True,0.1,0,4:1)>3")]
    public void ExtendedFormsRoundTripWithoutLooseningDefault(string token)
    {
        var doc = Open(token);
        Assert.True(doc.MajdataAlpha);
        Assert.Throws<SimaiParseException>(() => SimaiDocument.Parse(doc.Text));
        Assert.Equal("&inote_5=(120){4}" + token + ",E", doc.Text);
        Assert.True(doc.Difficulties[0].Notes.Count + doc.Difficulties[0].Events.Count > 0);
    }

    [Theory]
    [InlineData("E", 0)]
    [InlineData("(120){4}1,2,E", 0)]
    [InlineData("(120){4}1,2,E", 1)]
    [InlineData("(120){4}<COLOR*123456>1,E", 0)]
    [InlineData("(120){4}@*{8}2,3,*@1,E", 0)]
    [InlineData("(120){4}1,E", 6)]
    public void InsertAlphaPreservesMusicAndAnchors(string body, int halfBeats)
    {
        var doc = SimaiDocument.Parse("&inote_1=" + body, majdataAlpha: true);
        var chart = doc.Difficulties[0];
        const string command = "<TEXT*(\"a,b\",2,origin=Center)>";
        var (result, index) = ChartEdit.InsertAlpha(doc, chart, new Beat(halfBeats, 2), command);
        var updated = result.Difficulties[0];
        Assert.Equal(command, result.Text.Substring(index, command.Length));
        Assert.Equal(halfBeats / 4m, updated.Events.Single(e => e.Name == "TEXT").Seconds);
        Assert.Equal(chart.Notes.Select(n => (n.Token, n.TimeSeconds, n.Stream)),
            updated.Notes.Select(n => (n.Token, n.TimeSeconds, n.Stream)));
        Assert.Equal(chart.Events.Select(e => (e.Name, e.Value, e.Seconds)),
            updated.Events.Where(e => e.Name != "TEXT").Select(e => (e.Name, e.Value, e.Seconds)));
    }

    [Fact]
    public void SeparateFakeHeadAndPath()
    {
        var chart = Open("<FAKE*star=True>1-5[4:1],<FAKE*star=False,slide=True>2-6[4:1]").Difficulties[0];
        Assert.True(chart.Notes[0].IsFakeHead);
        Assert.True(chart.Notes[1].IsFakeSlide);
        var cues = SoundPlan.Build(chart, 48000);
        Assert.Single(cues, e => e.Cue == Cue.Slide && e.Frame == 24000);
        Assert.Single(cues, e => e.Cue == Cue.Answer && e.Frame == 24000);
        Assert.All(cues, e => Assert.Equal(24000, e.Frame));
    }

    [Fact]
    public void BrokenCommandsKeepRepairDraftAndReportOriginalColumn()
    {
        const string body = "(120){4}1,\r\n<TEXT*(\"broken\",2)2,E\r\n";
        var editor = SimaiDocumentEditor.OpenForEditing(Encoding.UTF8.GetBytes("&inote_1=" + body + "&inote_2=E"));
        Assert.Equal(body, editor.TextDrafts["1"]);
        Assert.Equal(new SourceLocation(2, 1), editor.Document.AnalyzeBody("1", body).Errors[0].Location);
        Assert.Throws<SimaiParseException>(() => Open("<TEXT*(\"broken\")>1,9"));
        Assert.Throws<SimaiParseException>(() => Open("@*{4}1,"));
        Assert.Throws<SimaiParseException>(() => Open("1K9[4:1]"));
        Assert.Throws<SimaiParseException>(() => Open("1A3B5K7[bad]"));
        Assert.Throws<SimaiParseException>(() => Open("1<COLOR*123456>2"));
        Assert.Throws<SimaiParseException>(() => Open("<UNKNOWN*1>3"));
        Assert.Throws<SimaiParseException>(() => Open("<COLOR*ZZZZZZ>3"));
        Assert.Throws<SimaiParseException>(() => Open("<SIZE*slider=1>3"));
    }

    [Fact]
    public async Task EmptyModePersistsThroughRecoverySaveAndReopen()
    {
        var root = Directory.CreateTempSubdirectory("MaiForge-alpha-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            string path = Path.Combine(root.FullName, "maidata.txt");
            const string text = "&inote_5=(120){4}E\n";
            await File.WriteAllTextAsync(path, text, token);
            Task<MaiForgeProjectSession> Load() => MaiForgeProjectSession.OpenAsync(root.FullName, token: token);
            var session = await Load();
            session.Editor.ConvertMode(true);
            await session.SaveDraftAsync(token);
            Assert.True(session.Editor.Undo());
            Assert.False(session.IsDirty);
            var restored = await Load();
            restored.RestoreDraft();
            Assert.True(restored.Editor.Document.MajdataAlpha);
            await restored.AutoSaveAsync(token: token);
            var reopened = await Load();
            Assert.True(reopened.Editor.Document.MajdataAlpha);
            Assert.False(reopened.IsDirty);
            Assert.Equal(text, await File.ReadAllTextAsync(path, token));
            reopened.Editor.ConvertMode(false);
            await reopened.SaveAsync(token);
            Assert.False((await Load()).Editor.Document.MajdataAlpha);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ModernZoomUsesAnAbsoluteRatioAndCameraFlagsAreIndependent()
    {
        var timeline = new AlphaTimeline(Open("<ZOOM*(True,1.5,1)><MOVE*(True,0.2,0.3,1,True)>" +
            "<FLIP*(True,0,True)>,<ZOOM*(Instant,0.2,0.1)><FLIP*(True,30,False)>,<ZOOM*(False,1)>1").Difficulties[0]);
        Assert.Empty(timeline.Unrendered);
        Assert.Equal(1.25f, timeline.Frame(.5 - .0001).Scale, 3);
        Assert.Equal(.2f, timeline.Frame(.55).Scale, 4);
        Assert.Equal(.1f, timeline.Frame(.5).PvX, 4);
        Assert.Equal(.15f, timeline.Frame(.5).PvY, 4);
        Assert.Equal(30f, timeline.Frame(.8).FullFlip);
        Assert.Null(timeline.Frame(.8).Flip);
        Assert.Equal(0f, timeline.Frame(.2).Flip);
        Assert.Equal(1.25f, timeline.Frame(1.5).Scale, 4);
    }

    [Fact]
    public void LongDisplayTransitionsDoNotExtendTheSong()
    {
        var t = new AlphaTimeline(Open("<COMBODISPLAY*(None,200000)><SHOWCOMBOINFO*(False,200000)>" +
            "<JUDGELINE*(0,1)><TEXT*(\"test\",2)>1").Difficulties[0]);
        Assert.Equal(2, t.VisualEnd);
        Assert.Equal(.5f, t.Frame(.5).Display.LineOpacity, 4);
        Assert.Equal(0, t.Frame(1.5).Display.LineOpacity);
    }

    [Fact]
    public void DominantFlashAndBrightnessRecoverOnBackwardSeek()
    {
        var t = new AlphaTimeline(Open("<FLASH*(True,0.3)><INNERBRIGHTNESS*(0.9,1)>," +
            "<FADE*(Instant,0.8,0.2)><OUTERBRIGHTNESS*(0.2)>,<INNERBRIGHTNESS*(Default,1)>1").Difficulties[0]);
        Assert.Empty(t.Unrendered);
        Assert.Equal(.3f, t.Filter("FLASH", .95).Value);
        Assert.Equal(-.8f, t.Filter("FLASH", .6).Value);
        Assert.Equal(.2f, t.Frame(.5, .3f).Display.Inner!.Value, 4);
        Assert.Equal(.2f, t.Frame(1.5, .3f).Display.Inner!.Value, 4);
        Assert.Null(t.Frame(.2).Display.Outer);
        Assert.Equal(.8f, t.Frame(2).Display.Outer);
        Assert.Null(t.Frame(2).Display.Inner);
    }

    [Fact]
    public void BrightnessCommandsSpecifyBlackCoverOpacity()
    {
        var t = new AlphaTimeline(Open("<INNERBRIGHTNESS*(0)><OUTERBRIGHTNESS*(1)>," +
            "<INNERBRIGHTNESS*(1)><OUTERBRIGHTNESS*(0)>1").Difficulties[0]);
        Assert.Equal(0f, t.Frame(.5).Display.Inner);
        Assert.Equal(1f, t.Frame(.5).Display.Outer);
        Assert.Equal(1f, t.Frame(0).Display.Inner);
        Assert.Equal(0f, t.Frame(0).Display.Outer);
    }

    [Fact]
    public void JudgeStyleOverlayHasIndependentFadeAndRestoresUserSetting()
    {
        var t = new AlphaTimeline(Open("<JUDGELINE*(1)>,<JUDGELINE*(2,0.5)>," +
            "<JUDGELINE*(0,0.5)>,<JUDGELINE*(Default,0.5)>1").Difficulties[0]);
        Assert.Equal(1, t.Frame(2).Display.Zones(true));
        Assert.Equal(0, t.Frame(2).Display.Zones(false));
        Assert.Equal(0, t.Frame(1.5).Display.Zones(true));
        Assert.Equal(.5f, t.Frame(1.25).Display.Zones(false));
        Assert.Equal(1, t.Frame(1).Display.Zones(false));
        Assert.Equal(.5f, t.Frame(.75).Display.Zones(true));
        Assert.Equal(1, t.Frame(.75).Display.LineOpacity);
        Assert.Equal(0, t.Frame(0).Display.Zones(true));
        Assert.Equal(1, t.Frame(-1).Display.Zones(true));
    }

    [Fact]
    public void InsertionMenuUsesValidPlayerGrammar()
    {
        var chart = Open("""
            <TEXT*("字幕",2,origin=Center)><COLOR*00BBFF><COLORV*(FF7737,00BBFF,4:1,linear)>
            <SIZE*1.25><ALPHA*0.5><ANGLE*45><SV*1.5><HS*1.5><FAKE*True>
            <ROTATE*(True,45,4:1)><MOVE*(True,0.1,0,4:1)><ZOOM*(True,0.2,4:1)>1,
            <COLOR*NULL><COLORV*NULL><SIZE*NULL><ALPHA*NULL><ANGLE*NULL><FAKE*False>
            <ROTATE*(False,4:1)><MOVE*(False,4:1)><ZOOM*(False,4:1)>@*{8}1,2,*@3
            """).Difficulties.Single();
        Assert.Empty(new AlphaTimeline(chart).Unrendered);
        Assert.True(chart.Notes[0].IsFake);
        Assert.False(chart.Notes[^1].IsFake);
    }

    [Fact]
    public void BirthStateLiveOverridesAndResetsAreSeekable()
    {
        var chart = Open("<COLOR*00BBFF><SIZE*(2,1.5)><ALPHA*tap=0.4>1," +
            "<COLORV*FF0000><ALPHAV*tapline=0.2>2,<COLORV*NULL><COLOR*NULL><SIZE*NULL>3").Difficulties[0];
        var timeline = new AlphaTimeline(chart);
        var note = chart.Notes[1];
        AlphaStyle At(double now) => timeline.Style(note, "tap", false, now, 0);
        Assert.Equal(0x00BBFFu, At(.4).Rgb);
        Assert.Equal(0xFF0000u, At(.5).Rgb);
        Assert.Equal(0x00BBFFu, At(1).Rgb);
        Assert.Equal(2, At(.3).X);
        Assert.Equal(1.5f, At(.3).Y);
        Assert.Equal(.4f, At(.5).Opacity);
        Assert.Equal(.4f, timeline.TapLineOpacity(note, false, .4, 0));
        Assert.Equal(.2f, timeline.TapLineOpacity(note, false, .5, 0));
        var reset = timeline.Style(chart.Notes[^1], "tap", false, .4, 0);
        Assert.Null(reset.Rgb);
        Assert.Equal(1, reset.X);
    }

    [Fact]
    public void BounceUsesSignedScrollAndRingTintContinuesFromItsCurrentColor()
    {
        var chart = Open("<JLINE*(0000FF,1)><BOUNCE*4:1>,<JLINE*(NULL,0.5)>,1").Difficulties[0];
        var t = new AlphaTimeline(chart);
        var n = chart.Notes[0];
        Assert.Empty(t.Unrendered);
        Assert.Equal(0, t.Motion(n, .4, 7.5f, 7.5f).Scale);
        Assert.Equal(480, t.Motion(n, .5, 7.5f, 7.5f).Radius, 3);
        Assert.Equal(122.5f, t.Motion(n, .75, 7.5f, 7.5f).Radius, 3);
        Assert.Equal(480, t.Motion(n, 1, 7.5f, 7.5f).Radius, 3);
        Assert.Equal(0xFFFFFFu, t.Frame(1).LineColor);
        Assert.Equal(0x8080FFu, t.Frame(.5).LineColor);
        Assert.Equal(0xC0C0FFu, t.Frame(.75).LineColor);
        var rewind = Open("<SV*-1><BOUNCE*4:1>,,1").Difficulties[0];
        Assert.Equal(837.5f, new AlphaTimeline(rewind).Motion(rewind.Notes[0], .75, 7.5f, 7.5f).Radius, 3);
    }

    [Fact]
    public void SlideClockIgnoresGlobalSpeedIncludingAfterTypedReset()
    {
        var chart = Open("<SV*4><SV*slide=0>1-5[4:3],<SV*slide=NULL>,<SV*0>,<SV*2>").Difficulties[0];
        var timeline = new AlphaTimeline(chart);
        Assert.Equal(0, timeline.SlideProgress(chart.Notes[0], 0, 2, .5));
        Assert.Equal(1f / 3, timeline.SlideProgress(chart.Notes[0], 0, 2, 1), 5);
        Assert.Equal(1, timeline.SlideProgress(chart.Notes[0], 0, 2, 2));
        var slide = Open("<HS*2><HS*slide=0.5>,,1-5[4:2]").Difficulties[0];
        var fade = new AlphaTimeline(slide).SlideFade(slide.Notes[0], .75, .25);
        Assert.Equal(.5, fade.Appearance);
        Assert.Equal(.5f, fade.Opacity);
    }

    [Fact]
    public void ScrollStopsRewindsAndAnimatedBirthSpeedAreIndependentOfSeekOrder()
    {
        var chart = Open("<SV*0>,<SV*-0.1>,<SV*0.1>,<HS*2>1").Difficulties[0];
        var timeline = new AlphaTimeline(chart);
        float Radius(double time) => timeline.Motion(chart.Notes[0], time, 7.5f, 7.5f).Radius;
        Assert.Equal(Radius(.25), Radius(.5), 3);
        Assert.True(Radius(.75) < Radius(.5));
        Assert.Equal(480, Radius(1.5), 3);
        Assert.Equal(480 - 10 * AlphaVisualTiming.ToViewNoteSpeed(7.5f), Radius(1), 3);
        var animated = Open("<HS*(0.5,1.5,4:1,linear)><DESTROY*4>,,1").Difficulties[0];
        timeline = new AlphaTimeline(animated);
        var head = animated.Notes[0];
        var first = timeline.Motion(head, .9, 7.5f, 7.5f);
        Assert.InRange(first.Appearance, 0, .65);
        Assert.Throws<SimaiParseException>(() => Open("<DESTROY*(4.8,4,4:1,linear)>1"));
        Assert.InRange(first.Radius, 122, 479);
        Assert.Equal(400, timeline.Motion(head, 1, 7.5f, 7.5f).Radius);
        Assert.True(timeline.Motion(head, .9, 10, 7.5f).Appearance > first.Appearance);
        Assert.Equal(first, timeline.Motion(head, .9, 7.5f, 7.5f));
        Assert.Empty(timeline.Unrendered);
    }

    [Fact]
    public void CameraAndCaptionReplacementUseAbsolutePlaybackTime()
    {
        var chart = Open("""
            <ROTATE*(True,45,4:1)><TEXT*("Á舞",2,index=1,style=Typewriter,transition=0.5)>,
            <ROTATE*(False,4:1)><TEXT*("new",0.1,index=1)><TEXT*("layer",index=0)>,1
            """).Difficulties[0];
        var timeline = new AlphaTimeline(chart);
        Assert.Equal(45, timeline.Frame(.5).Rotation);
        Assert.Equal(22.5f, timeline.Frame(.75).Rotation);
        Assert.Equal(0, timeline.Frame(1).Rotation);
        Assert.Equal(22.5f, timeline.Frame(.25).Rotation);
        Assert.Equal(new[] { "layer", "new" }, timeline.Captions(.55).Select(x => x.Text));
        Assert.Equal("layer", Assert.Single(timeline.Captions(.8)).Text);
        Assert.Equal("A\u0301", Assert.Single(timeline.Captions(.2)).Text);
        Assert.Empty(timeline.Captions(-.01));
    }

    [Fact]
    public async Task PackageKeepsNestedReferencesAndRejectsTraversal()
    {
        var temp = Directory.CreateTempSubdirectory("MaiForge-AlphaZip-");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string Make(string path, string name)
            {
                string file = Path.Combine(temp.FullName, path);
                using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
                using (var chart = new StreamWriter(zip.CreateEntry("song/maidata.txt").Open()))
                    chart.Write("&inote_1=(120){4}1~[skins/art.png],E");
                using (var asset = zip.CreateEntry("song/" + name).Open()) asset.WriteByte(1);
                return file;
            }
            var folder = Path.Combine(temp.FullName, "extracted");
            var source = await ChartPackage.ExtractAsync(Make("ok.zip", "skins/art.png"), folder, ct);
            var doc = SimaiDocument.FromBytes(await File.ReadAllBytesAsync(source, ct));
            var files = AlphaAssets.Collect(doc, folder);
            Assert.Equal(Path.Combine(folder, "skins", "art.png"), files["skins/art.png"]);
            File.Delete(files["skins/art.png"]);
            Assert.Throws<FileNotFoundException>(() => AlphaAssets.Collect(doc, folder));
            await Assert.ThrowsAsync<FormatException>(() => ChartPackage.ExtractAsync(
                Make("bad.zip", "../outside.png"), Path.Combine(temp.FullName, "bad"), ct));
            Assert.False(File.Exists(Path.Combine(temp.FullName, "outside.png")));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void AlphaObjectsHavePathsAndIndependentModifiers()
    {
        var doc = SimaiDocument.Parse("&inote_5=(120){4}1d,1m-5[8:1],1-5m[8:1],1Q8K5[8:1],1Q85[8:1],E1~[4.8],1~[5-7[8:1]],E", majdataAlpha:true);
        var notes = doc.Difficulties.Single().Notes;
        Assert.True(notes[0].IsDKey);
        Assert.True(notes[1].Mine);
        Assert.False(notes[1].Branches[0].Mine);
        Assert.False(notes[2].Mine);
        Assert.True(notes[2].Branches[0].Mine);
        Assert.Equal("SC", notes[3].Branches[0].Segments[0].Steps[0].Shape);
        Assert.Equal("Q", notes[4].Branches[0].Segments[0].Steps[0].Shape);
        Assert.Equal(4.8f, notes[5].Decoration!.Radius);
        Assert.True(notes[6].Carrier && notes[6].IsFake);
        Assert.Equal(notes[6].TimeSeconds, notes[6].Decoration!.Carrier!.Segments[0].StartSeconds);
        Assert.Throws<SimaiParseException>(() => doc.ConvertMode(false));
    }

    [Fact]
    public void SkinNamesAreNotModifiers()
    {
        const string token = "1~[img/bm-x5.png]-5~[body.png][4:1]";
        var n = SimaiDocument.Parse("&inote_5=(120)" + token + ",E", majdataAlpha:true).Difficulties[0].Notes.Single();
        Assert.Equal(NoteFlags.None, Notation.Flags(token));
        Assert.False(n.Mine);
        Assert.Equal("body.png", n.Branches[0].Segments[0].Steps[0].Skin);
        Assert.Equal(token, Notation.SetFlags(Notation.SetFlags(token, NoteFlags.SlideBreak), 0, NoteFlags.SlideBreak));
    }

    [Fact]
    public void MixedNoiseAndOverlayCommandsCanMoveWithoutChangingOtherStreams()
    {
        var editor = new SimaiDocumentEditor(Open("XA1[8:1]/1,@*{8}<ALPHAV*0.5>2,3,*@4,5"));
        SimaiDifficulty Chart() => editor.Document.Difficulties.Single();
        var old = editor.Document.Text;
        var first = Chart().Notes[0];
        editor.Retoken(first, "1m", "mine");
        Assert.Equal(old.Replace("/1,", "/1m,"), editor.Document.Text);
        editor.Change("5", [], [new(default, "3")], "add");
        Assert.Equal(2, Chart().Notes.Count(n => n.TimeSeconds == 0));
        var item = Chart().Events.Single(e => e.Name == "ALPHAV");
        var (changed, at) = ChartEdit.EditEvent(editor.Document, Chart(), item, "0.25", new Beat(3, 2));
        Assert.StartsWith("<ALPHAV*0.25>3", changed.Text[at..]);
        editor.Apply(changed, [], "move");
        var noise = Chart().Events.Single(e => e.Name == "NOISE");
        var (removed, _) = ChartEdit.EditEvent(editor.Document, Chart(), noise, null);
        Assert.DoesNotContain("XA1", removed.Text);
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.Equal(old, editor.Document.Text);
    }
    [Theory]
    [InlineData("8d?-3d[384:1]b", 0, "8d?-3d[2:1]b")]
    [InlineData("1?>C<5[1:1]b", 1, "1?>C<5[2:1]b")]
    [InlineData("3-7[8:1]b", 0, "3-7[2:1]b")]
    [InlineData("3-7b[8:1]", 0, "3-7b[2:1]")]
    [InlineData("1-5[8:1]*-6[4:1]", 1, "1-5[8:1]*-6[2:1]")]
    [InlineData("1Q8K5[8:1]", 0, "1Q8K5[2:1]")]
    [InlineData("1~[5-7[8:1]]", 0, "1~[5-7[2:1]]")]
    [InlineData("1~[img/bm-x5.png]-5~[body.png][4:1]", 0, "1~[img/bm-x5.png]-5~[body.png][2:1]")]
    [InlineData("1-4-7[4:1]", 1, "1-4-7[2:1]")]
    [InlineData("1-4[8:1]-7[4:1]", 1, "1-4[8:1]-7[2:1]")]
    public void EditOneAlphaSegment(string token, int index, string expected)
    {
        var n = Open(token).ConvertMode(true).Difficulties[0].Notes.Single();
        var step = AlphaNotation.Steps(n).ElementAt(index);
        Assert.Equal(token, step.Rewrite(token, end:step.Data.End));
        string changed = step.Rewrite(token, time:"[2:1]");
        Assert.Equal(expected, changed);
        Assert.Equal(expected, Open(changed).Difficulties[0].Notes.Single().Token);
    }
    [Theory]
    [InlineData("ROTATE", "(True,45,4:1,True)", "Instant", "(Instant,45,4:1,True)")]
    [InlineData("ROTATE", "(True,45,4:1)", "False", "(False,4:1)")]
    [InlineData("MOVE", "(True,0.2,0.4,False)", "Instant", "(Instant,0.2,0.4,8:1,False)")]
    [InlineData("SHAKE", "(True,0.7,17,45,0.3)", "Instant", "(Instant,0.7,17,45,0.3)")]
    [InlineData("FLIP", "(True,12,False)", "False", "(False,False)")]
    [InlineData("SHOWJUDGEINFO", "(Default,0.3)", "True", "(True,0.3)")]
    public void ModeControlsRetainCompatibleParameters(string name, string value, string mode, string expected)
    {
        Assert.True(AlphaCommandGrammar.TryFind(name, out var descriptor));
        var modes = AlphaParameterEditor.Modes(descriptor!, AlphaArguments.Split(value), 120);
        Assert.Equal(expected, modes[mode]);
        Assert.All(modes.Values, item => Assert.True(AlphaCommandGrammar.TryValidate($"{name}*{item}", 120, out _)));
    }

    [Fact]
    public void NoiseUses33AreasAndZeroLengthOnlyWarns()
    {
        var chart = Open("XE1[4:1]/XC[4:1]/XD1[#0.09]/1,XE1[4:1],XA1,3").Difficulties[0];
        var timeline = new AlphaTimeline(chart);
        Assert.Equal(2, chart.Notes.Count);
        Assert.Equal(33, timeline.Blocks(.1,8).Length);
        Assert.True(timeline.Blocks(.06,8)[17].Active);
        Assert.False(timeline.Blocks(.1,8)[17].Active);
        Assert.True(timeline.Noise.TryGetActiveSpan(25,.5,out var start,out var end));
        Assert.Equal(0,start);
        Assert.Equal(1,end);
        Assert.False(timeline.Noise.TryGetOverlap(25, -1, 0, out _, out _));
        Assert.True(timeline.Noise.TryGetOverlap(25, -.5, .1, out var from, out var to));
        Assert.Equal(0, from);
        Assert.Equal(1, to);
        Assert.False(timeline.Noise.IsBlocked(25, 1));
        Assert.False(timeline.Noise.IsBlocked(-1, 0));
        Assert.True(timeline.Blocks(.95,8)[0].Warning > 0);
        Assert.False(timeline.Blocks(1,8)[0].Active);
        Assert.True(timeline.Blocks(0,8)[16].Active);
    }
}
