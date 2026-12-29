// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("MaiForge-");
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private string Root => Path.Combine(_temp.FullName, "谱面 测试");
    private string Chart => Path.Combine(Root, "maidata.txt");
    private string Sidecar => Path.Combine(Root, ".maiforge", "project.json");
    private string Recovery => Path.Combine(Root, ".maiforge", "recovery.json");

    public ProjectTests()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(Chart, ChartFixture.Bytes);
    }

    public void Dispose() => _temp.Delete(true);

    private Task<MaiForgeProjectSession> Open() => MaiForgeProjectSession.OpenAsync(Root, token: _token);

    [Fact]
    public async Task VideoTrackStoresOnlyRelativeNamesAndKeepsAnExplicitlyEmptyTrack()
    {
        var project = await Open();
        VideoClip clip = new("pv.mp4", 1700, 2300, 400, 800);
        Assert.Throws<ArgumentException>(() => project.SetVideoTrack(new([clip with { Source = "../a.mp4" }])));
        Assert.Throws<ArgumentException>(() => project.SetVideoTrack(new([clip with { Source = @"..\a.mp4" }])));
        Assert.Throws<ArgumentException>(() => project.SetVideoTrack(new([clip with { Origin = new(700, "../source.mp4") }])));
        clip = clip with { Origin = new(-250, "source.mp4") };
        project.SetVideoTrack(new([clip], true));
        await project.SaveAsync(_token);
        var saved = (await Open()).ProjectFile.VideoTrack!;
        Assert.True(saved.Hidden);
        Assert.Equal(clip, saved.Clips.Single());
        project.SetVideoTrack(VideoTrack.Empty);
        await project.SaveAsync(_token);
        Assert.Empty((await Open()).ProjectFile.VideoTrack!.Clips);
    }

    [Fact]
    public async Task AutoSavesPreserveOnlyPriorTextVersionsAndRespectRetention()
    {
        var project = await Open();
        var history = Path.Combine(Root, "auto-saves");
        await File.WriteAllBytesAsync(Path.Combine(Root, "track.wav"), [0, 1], _token);
        project.SetMedia("track.wav", "bg.jpg", "pv.mp4");
        await project.SaveAsync(_token);
        project.SelectDifficulty("5");
        await project.AutoSaveAsync(token: _token);
        Assert.False(Directory.Exists(history));
        byte[] firstState = await File.ReadAllBytesAsync(Sidecar, _token);
        project.Editor.MoveTap("5:0", 3);
        await project.AutoSaveAsync(token: _token);
        string first = Assert.Single(Directory.GetDirectories(history));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Path.Combine(first, "maidata.txt"), _token));
        Assert.Equal(firstState, await File.ReadAllBytesAsync(Path.Combine(first, ".maiforge", "project.json"), _token));
        Assert.Equal(2, Directory.GetFiles(first, "*", SearchOption.AllDirectories).Length);
        Assert.False(project.IsDirty);
        Assert.False(File.Exists(Recovery));
        await project.AutoSaveAsync(token: _token);
        Assert.Single(Directory.GetDirectories(history));
        string personal = Directory.CreateDirectory(Path.Combine(history, "personal")).FullName;
        await File.WriteAllTextAsync(Path.Combine(personal, "maidata.txt"), "personal", _token);
        for (int n = 1; n <= 16; n++)
        {
            project.SetTimeline([n], 0, 0);
            await project.AutoSaveAsync(token: _token);
        }
        Assert.Equal(15, Directory.GetDirectories(history, "MaiForge-*").Length);
        Assert.False(Directory.Exists(first));
        project.Editor.MoveTap("5:0", 2);
        await project.AutoSaveAsync(1, _token);
        string last = Assert.Single(Directory.GetDirectories(history, "MaiForge-*"));
        var previous = await MaiForgeProjectSession.OpenAsync(last, token: _token);
        Assert.Equal("3bx", previous.Editor.Document.FindNote("5:0").Token);
        Assert.Equal(16, Assert.Single(previous.ProjectFile.Markers));
        Assert.Equal("2bx", (await Open()).Editor.Document.FindNote("5:0").Token);
        Assert.Equal("personal", await File.ReadAllTextAsync(Path.Combine(personal, "maidata.txt"), _token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => project.AutoSaveAsync(0, _token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => project.AutoSaveAsync(101, _token));
    }

    [Fact]
    public async Task AutoSaveDoesNotOverwriteOnConflictOrFailedBackup()
    {
        var project = await Open();
        project.Editor.MoveTap("5:0", 3);
        string history = Path.Combine(Root, "auto-saves");
        await File.WriteAllTextAsync(history, "unrelated", _token);
        await Assert.ThrowsAnyAsync<IOException>(() => project.AutoSaveAsync(100, _token));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        Assert.True(project.IsDirty);
        Assert.True(File.Exists(Recovery));
        File.Delete(history);
        await File.WriteAllTextAsync(Chart, "updated externally", _token);
        await Assert.ThrowsAsync<IOException>(() => project.AutoSaveAsync(token: _token));
        Assert.Equal("updated externally", await File.ReadAllTextAsync(Chart, _token));
        Assert.False(Directory.Exists(history));
    }

    [Fact]
    public async Task AutoSaveLeavesLaterEditsDirtyAndPreservesTheOriginalWithoutSidecar()
    {
        var session = await Open();
        session.Editor.MoveTap("5:0", 3);
        var saving = session.AutoSaveAsync(100, _token);
        session.Editor.MoveTap("5:0", 8);
        await saving;
        Assert.Equal("3bx", (await Open()).Editor.Document.FindNote("5:0").Token);
        Assert.True(session.IsDirty);
        string saved = Assert.Single(Directory.GetDirectories(Path.Combine(Root, "auto-saves")));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Path.Combine(saved, "maidata.txt"), _token));
        Assert.Single(Directory.GetFiles(saved, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RepairKeepsOriginalBytesAndDoesNotReviveDeletedDraftsOnRecovery()
    {
        await File.WriteAllTextAsync(Chart, "&inote_5=(150)1,E\r\n&inote_6=A9,E\r\n&inote_7=(150)2h[,E\r\n", Encoding.UTF8, _token);
        byte[] before = await File.ReadAllBytesAsync(Chart, _token);
        await Assert.ThrowsAsync<SimaiParseException>(Open);
        Task<MaiForgeProjectSession> Repair() => MaiForgeProjectSession.OpenAsync(Root, token: _token, allowRepair: true);
        var session = await Repair();
        Assert.False(session.IsDirty);
        await session.SaveDraftAsync(_token);
        Assert.False(File.Exists(Recovery));
        var edit = session.Editor;
        var doc = edit.Document;
        var next = SimaiDocument.Parse(NoteActions.RemoveDifficulty(doc, doc.Difficulties.Last()), doc.HasUtf8Bom);
        edit.Apply(next, [], "删除", "7");
        session.TextDrafts["6"] = "(150)1h[";
        await session.SaveDraftAsync(_token);
        var reopened = await Repair();
        reopened.RestoreDraft();
        Assert.Equal("(150)1h[", Assert.Single(reopened.TextDrafts).Value);
        Assert.DoesNotContain("inote_7", reopened.Editor.Document.Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(_token));
        Assert.Equal(before, await File.ReadAllBytesAsync(Chart, _token));
        // Even an intentional fix to exactly the placeholder counts as a change.
        reopened.Editor.Apply(reopened.Editor.Document, [], "修正", "6");
        await reopened.SaveAsync(_token);
        Assert.Equal(before, await File.ReadAllBytesAsync(Chart + ".bak", _token));
        Assert.True((await Open()).Editor.Document.HasUtf8Bom);
        Assert.True(reopened.Editor.Undo());
        await reopened.SaveDraftAsync(_token);
        var afterUndo = await Repair();
        afterUndo.RestoreDraft();
        Assert.Equal("(150)1h[", afterUndo.Editor.RepairBody("6"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => afterUndo.AutoSaveAsync(token: _token));
    }

    [Fact]
    public async Task UnfinishedBodyCanBeRecoveredWithoutChangingTheSource()
    {
        var project = await Open();
        project.SetMedia("track.wav", "bg.png", "pv.mp4");
        project.TextDrafts["5"] = "(165){8}1h[";
        await project.SaveDraftAsync(_token);
        var reopened = await Open();
        reopened.RestoreDraft();
        Assert.Equal("(165){8}1h[", reopened.TextDrafts["5"]);
        Assert.Equal("pv.mp4", reopened.ProjectFile.VideoFile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(_token));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        reopened.TextDrafts.Clear();
        await reopened.SaveAsync(_token);
        Assert.False(File.Exists(Recovery));
        Assert.Equal("track.wav", (await Open()).ProjectFile.AudioFile);
        Assert.Throws<ArgumentException>(() => reopened.SetMedia("../one.wav", null));
    }

    [Fact]
    public async Task MeterSurvivesRecoveryAndSaveWithoutChangingSimai()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Sidecar)!);
        await File.WriteAllTextAsync(Sidecar, """{"schemaVersion":1}""", _token);
        var session = await Open();
        Assert.Equal(TimeSignature.CommonTime, session.ProjectFile.Meter);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SetMeter(new(3, 0)));
        Assert.False(session.IsDirty);
        session.SetMeter(new(7, 8));
        Assert.True(session.IsDirty);
        await session.SaveDraftAsync(_token);
        var recovered = await Open();
        recovered.RestoreDraft();
        Assert.Equal(new TimeSignature(7, 8), recovered.ProjectFile.Meter);
        await recovered.SaveAsync(_token);
        Assert.Equal(new TimeSignature(7, 8), (await Open()).ProjectFile.Meter);
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        Assert.False(File.Exists(Chart + ".bak"));
    }

    [Fact]
    public async Task OpeningAndUnmodifiedSaveAreLossless()
    {
        var project = await Open();
        Assert.False(Directory.Exists(Path.GetDirectoryName(Sidecar)));
        var stamp = File.GetLastWriteTimeUtc(Chart);
        await project.SaveAsync(_token);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Chart));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        Assert.False(File.Exists(Chart + ".bak"));
        Assert.True(File.Exists(Sidecar));
        Assert.False(project.IsDirty);
    }

    [Fact]
    public async Task SaveBacksUpPreviousVersionAndRetainsForeignProjectFields()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Sidecar)!);
        await File.WriteAllTextAsync(Sidecar, """{"schemaVersion":1,"future":{"v":3}}""", _token);
        var project = await Open();
        project.SelectDifficulty("6");
        Assert.True(project.IsDirty);
        project.Editor.MoveTap("6:0", 5);
        await project.SaveAsync(_token);
        Assert.False(project.IsDirty);
        Assert.False(File.Exists(Recovery));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart + ".bak", _token));
        var copy = await Open();
        Assert.Equal("6", copy.ProjectFile.SelectedDifficulty);
        Assert.Equal(3, copy.ProjectFile.Extra!["future"].GetProperty("v").GetInt32());
        Assert.Equal("5", copy.Editor.Document.FindNote("6:0").Token);
        Assert.True(project.Editor.Undo());
        Assert.True(project.IsDirty);
        Assert.True(project.Editor.Redo());
        Assert.False(project.IsDirty);
    }

    [Fact]
    public async Task ExportsOnlyTheSelectedSnapshotAndNeverOverwrites()
    {
        string target = Path.Combine(_temp.FullName, "导出");
        var project = await Open();
        project.Editor.MoveTap("5:0", 4);
        project.Editor.Undo();
        project.Editor.Redo();
        await project.ExportAsync(target, _token);
        var copy = await MaiForgeProjectSession.OpenAsync(target, token: _token);
        Assert.Equal(project.Editor.Document.GetEncodedBytes(), copy.Editor.Document.GetEncodedBytes());
        Assert.Equal("4bx", copy.Editor.Document.FindNote("5:0").Token);
        Assert.True(project.IsDirty);
        Assert.Single(Directory.GetFileSystemEntries(target));
        await Assert.ThrowsAsync<IOException>(() => project.ExportAsync(Root, _token));
        await Assert.ThrowsAsync<IOException>(() => project.ExportAsync(target, _token));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        Assert.False(File.Exists(Sidecar));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExternalChangesBlockSave(bool chartChanged)
    {
        var project = await Open();
        await project.SaveAsync(_token);
        project.Editor.MoveTap("5:1", 7);
        var path = chartChanged ? Chart : Sidecar;
        var updated = chartChanged ? ChartFixture.Text.Replace("Demo", "External") : """{"schemaVersion":1,"other":4}""";
        await File.WriteAllTextAsync(path, updated, _token);
        await Assert.ThrowsAsync<IOException>(() => project.SaveAsync(_token));
        Assert.Equal(updated, await File.ReadAllTextAsync(path, _token));
        Assert.True(project.IsDirty);
        Assert.True(File.Exists(Recovery));
        var reopened = await Open();
        Assert.Throws<IOException>(reopened.RestoreDraft);
        Assert.True(File.Exists(Recovery));
        if (!chartChanged)
            Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
    }

    [Fact]
    public async Task InterruptedEditCanBeRestoredExplicitlyOrDiscarded()
    {
        var project = await Open();
        project.SelectDifficulty("5");
        project.Editor.MoveTap("5:0", 7);
        await project.SaveDraftAsync(_token);
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        var reopened = await Open();
        Assert.True(reopened.HasPendingRecovery);
        Assert.Equal("1bx", reopened.Editor.Document.FindNote("5:0").Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(_token));
        reopened.RestoreDraft();
        Assert.Equal("7bx", reopened.Editor.Document.FindNote("5:0").Token);
        Assert.Equal("5", reopened.ProjectFile.SelectedDifficulty);
        Assert.True(reopened.IsDirty);
        await reopened.SaveAsync(_token);
        Assert.False(File.Exists(Recovery));
        reopened.Editor.MoveTap("5:0", 2);
        await reopened.SaveDraftAsync(_token);
        var third = await Open();
        await third.DiscardDraftAsync(_token);
        Assert.False(File.Exists(Recovery));
        Assert.Equal("7bx", third.Editor.Document.FindNote("5:0").Token);
    }

    [Fact]
    public async Task RecoveryCoversInterruptedCommitAfterMetadataReplace()
    {
        var project = await Open();
        project.Editor.MoveTap("5:0", 5);
        project.SelectDifficulty("6");
        await project.SaveDraftAsync(_token);
        var pending = await File.ReadAllBytesAsync(Recovery, _token);
        await project.SaveAsync(_token);

        // Reproduce an interruption between the two atomic replacements.
        await File.WriteAllBytesAsync(Chart, ChartFixture.Bytes, _token);
        await File.WriteAllBytesAsync(Recovery, pending, _token);
        var reopened = await Open();
        reopened.RestoreDraft();
        Assert.True(reopened.IsDirty);
        Assert.Equal("6", reopened.ProjectFile.SelectedDifficulty);
        await reopened.SaveAsync(_token);
        Assert.Equal("5bx", (await Open()).Editor.Document.FindNote("5:0").Token);
        Assert.False(File.Exists(Recovery));
    }

    [Fact]
    public async Task AnotherSessionsDraftCannotBeOverwritten()
    {
        var a = await Open();
        var b = await Open();
        a.Editor.MoveTap("5:1", 4);
        b.Editor.MoveTap("5:1", 6);
        await a.SaveDraftAsync(_token);
        var expected = await File.ReadAllBytesAsync(Recovery, _token);
        await Assert.ThrowsAsync<IOException>(() => b.SaveAsync(_token));
        Assert.Equal(expected, await File.ReadAllBytesAsync(Recovery, _token));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
    }

    [Fact]
    public async Task InvalidInputAndCancellationNeverReplaceOriginal()
    {
        var project = await Open();
        project.Editor.MoveTap("5:0", 2);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => project.SaveAsync(canceled.Token));
        Assert.Equal(ChartFixture.Bytes, await File.ReadAllBytesAsync(Chart, _token));
        var broken = Encoding.UTF8.GetBytes("&inote_1=(155){8}\n2h[4:,E");
        await File.WriteAllBytesAsync(Chart, broken, _token);
        var error = await Assert.ThrowsAsync<SimaiParseException>(Open);
        Assert.Equal(new SourceLocation(2, 3), error.Location);
        Assert.Equal(broken, await File.ReadAllBytesAsync(Chart, _token));
        Assert.False(File.Exists(Sidecar));
    }

    [Fact]
    public async Task UserSettingsAreSeparateFromSongAndUnknownVersionsFailClosed()
    {
        var path = Path.Combine(_temp.FullName, "user.json");
        var settings = await MaiForgeSettingsStore.LoadAsync(path, _token);
        settings = settings with { UndoLimit = 1, DeviceOffsetMilliseconds = 42 };
        await MaiForgeSettingsStore.SaveAsync(path, settings, _token);
        Assert.Equal(settings, await MaiForgeSettingsStore.LoadAsync(path, _token));
        var project = await MaiForgeProjectSession.OpenAsync(Root, settings, _token);
        Assert.Equal(-0.25m, project.Editor.Document.FindNote("5:0").TimeSeconds);
        await project.SaveAsync(_token);
        Assert.DoesNotContain("deviceOffset", await File.ReadAllTextAsync(Sidecar, _token));
        await File.WriteAllTextAsync(Sidecar, """{"schemaVersion":99}""", _token);
        await Assert.ThrowsAsync<NotSupportedException>(Open);
    }

    [Fact]
    public async Task UnchangedRecoverySkipsWritesButTracksDraftsMediaAndMissingFiles()
    {
        var session = await Open();
        session.SetTimeline([1], 0, 2);
        await session.SaveDraftAsync(_token);
        var original = await File.ReadAllBytesAsync(Recovery, _token);
        await session.SaveDraftAsync(_token);
        File.Delete(Recovery);
        await session.SaveDraftAsync(_token);
        Assert.Equal(original, await File.ReadAllBytesAsync(Recovery, _token));
        session.ProjectFile.Markers[0] = 1.25;
        await session.SaveDraftAsync(_token);
        session.SetMedia("track.wav", "image.png");
        await session.SaveDraftAsync(_token);
        session.TextDrafts["5"] = "(110)1h[";
        await session.SaveDraftAsync(_token);
        session.TextDrafts["5"] = "(150)1h[";
        await session.SaveDraftAsync(_token);
        var reopened = await Open();
        reopened.RestoreDraft();
        Assert.Equal(1.25, Assert.Single(reopened.ProjectFile.Markers));
        Assert.Equal("track.wav", reopened.ProjectFile.AudioFile);
        Assert.Equal("(150)1h[", reopened.TextDrafts["5"]);
        session.TextDrafts.Clear();
        await session.SaveAsync(_token);
        Assert.False(File.Exists(Recovery));
        session.SelectDifficulty("5");
        await session.SaveDraftAsync(_token);
        await session.DiscardDraftAsync(_token);
        await session.SaveDraftAsync(_token);
        Assert.True(File.Exists(Recovery));
    }

    [Fact]
    public async Task MissingRecoveryCanBeRecreatedDuringSave()
    {
        var session = await Open();
        session.Editor.MoveTap("5:0", 4);
        await session.SaveDraftAsync(_token);
        File.Delete(Recovery);
        await session.SaveAsync(_token);
        Assert.False(session.IsDirty);
        Assert.Equal(session.Editor.Document.Text, (await Open()).Editor.Document.Text);
        Assert.False(File.Exists(Recovery));
    }

    [Fact]
    public async Task RepeatedRecoveryNeverReplacesAnExternalChange()
    {
        var session = await Open();
        session.Editor.MoveTap("5:0", 4);
        await session.SaveDraftAsync(_token);
        await File.WriteAllTextAsync(Recovery, "external", _token);
        await Assert.ThrowsAsync<IOException>(() => session.SaveDraftAsync(_token));
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(_token));
        Assert.NotEqual(session.Editor.Document.Text, (await Open()).Editor.Document.Text);
        session.Editor.MoveTap("5:0", 5);
        await Assert.ThrowsAsync<IOException>(() => session.SaveDraftAsync(_token));
        Assert.Equal("external", await File.ReadAllTextAsync(Recovery, _token));
    }
}
