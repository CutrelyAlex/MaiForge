// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text.Json;
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public class ChartPackageTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MaiForge-package-");
    public void Dispose() => _root.Delete(true);
    private string Destination => Path.Combine(_root.FullName, "opened");

    private string Archive(string suffix, params string[] paths)
    {
        var filename = Path.Combine(_root.FullName, "test" + suffix);
        using var zip = ZipFile.Open(filename, ZipArchiveMode.Create);
        foreach (var path in paths)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write("example");
        }
        return filename;
    }

    [Theory]
    [InlineData(".adx")]
    [InlineData(".zip")]
    public async Task NestedPackageReadsOneChartWithItsOwnMediaOnly(string ext)
    {
        var path = Archive(ext, "a/MAIDATA.TXT", "a/song.FLAC", "a/bg.jpg", "a/pv.mp4", "a/notes.doc",
            "a/sub/track.mp3", "track.wav", "a/chart.json", "__MACOSX/a/maidata.txt", "a/.maiforge/project.json");
        var chart = await ChartPackage.ExtractAsync(path, Destination, TestContext.Current.CancellationToken);
        Assert.Equal(Path.Combine(Destination, "maidata.txt"), chart);
        Assert.Equal(["bg.jpg", "maidata.txt", "pv.mp4", "song.FLAC"],
            Directory.GetFiles(Destination).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("maidata.txt", "another/maidata.txt")]
    [InlineData("../maidata.txt", "track.wav")]
    [InlineData("/absolute/maidata.txt", "track.wav")]
    [InlineData("track.ogg", "chart.json")]
    [InlineData("maidata.txt", "drive:track.wav")]
    public async Task BadOrAmbiguousPackageDoesNotOpen(string first, string second)
    {
        var path = Archive(".zip", first, second);
        await Assert.ThrowsAsync<FormatException>(() => ChartPackage.ExtractAsync(path, Destination, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "maidata.txt")));
    }

    [Fact]
    public async Task DuplicateMediaNeverOverwrites()
    {
        var path = Archive(".adx", "maidata.txt", "track.wav", "TRACK.WAV");
        await Assert.ThrowsAsync<FormatException>(() => ChartPackage.ExtractAsync(path, Destination, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AdxEncodesAllNoteKindsAndKeepsSource()
    {
        const string body = "(150){4}1bx,3h[4:1],C,Chf[4:1],(120)1w5[4:2],2-6[4:1]*q7[4:1],E";
        var doc = SimaiDocument.Parse("&title=测试\n&artist=曲师\n&first=-0.12\n&lv_5=13+\n&inote_5=" + body + "\n&inote_6=(170){8}5,E");
        using var json = JsonDocument.Parse(ChartPackage.AdxMetadata(doc));
        var data = json.RootElement;
        Assert.Equal("曲师", data.GetProperty("composer").GetString());
        Assert.Equal(-.12m, data.GetProperty("offset").GetDecimal());
        var charts = data.GetProperty("notes");
        Assert.Equal(2, charts.GetArrayLength());
        var master = charts[0];
        Assert.Equal(4, master.GetProperty("difficulty").GetInt32());
        Assert.Equal(body, master.GetProperty("simaiText").GetString()!.Trim());
        Assert.Equal(120, master.GetProperty("bpmList").GetProperty("keyframes")[1].GetProperty("bpm").GetInt32());
        Assert.True(master.GetProperty("taps")[0].GetProperty("isEx").GetBoolean());
        Assert.True(master.GetProperty("taps")[0].GetProperty("isBreak").GetBoolean());
        Assert.Equal(1, master.GetProperty("holds")[0].GetProperty("holdTime").GetProperty("beat").GetInt32());
        Assert.Equal("C", master.GetProperty("touches")[0].GetProperty("button").GetString());
        Assert.True(master.GetProperty("toucheHolds")[0].GetProperty("isFirework").GetBoolean());
        var slides = master.GetProperty("slides");
        Assert.True(slides[0].GetProperty("parts")[0].GetProperty("isWifi").GetBoolean());
        Assert.Equal(2, slides[1].GetProperty("parts").GetArrayLength());
    }

    [Fact]
    public void ExistingTempoEditPreservesGridStaggerAndComments()
    {
        const string text = "&inote_5=|| (222),\n(120){8}14,,( 150 ){16}|| (155)\n7`5,E";
        var doc = SimaiDocument.Parse(text);
        var chart = doc.Difficulties[0];
        Assert.Equal(120, chart.Tempo.TempoAtSeconds(.4999m).Bpm);
        Assert.Equal(150, chart.Tempo.TempoAtSeconds(.5m).Bpm);
        var segment = chart.Tempo.SegmentStart(new Beat(9, 8));
        Assert.Equal(new Beat(1, 1), segment);
        var updated = ChartEdit.TempoAt(doc, chart, segment, 154.25m);
        Assert.Equal(text.Replace("( 150 )", "(154.25)"), updated);
        Assert.Equal(text.Replace("(120)", "(135)"), ChartEdit.TempoAt(doc, chart, default, 135));
    }
}
