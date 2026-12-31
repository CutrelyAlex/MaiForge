// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class SimaiMetadataReaderTests
{
    [Fact]
    public void LibraryKeepsMetadataForUnfinishedCharts()
    {
        var result = SimaiDocument.Index(System.Text.Encoding.UTF8.GetBytes(
            "\uFEFF&title=Song\r\n&artist=Artist\r\n&des=Global\r\n&wholebpm=120\r\n" +
            "&inote_3=E\r\n&des_5=Guest\r\n&lv_5=14+\r\n&inote_5=|| (999)\r\n(155.50){4}1m,broken"));
        Assert.True(result.Alpha);
        Assert.Equal("Song", result.Title);
        Assert.Equal("Artist", result.Artist);
        Assert.Collection(result.Difficulties,
            d => Assert.Equal(new LibraryDifficulty("3", null, "Global", 120m), d),
            d => Assert.Equal(new LibraryDifficulty("5", "14+", "Guest", 155.5m), d));
    }

    [Fact]
    public void LibraryUsesExplicitModeAndRequiresDifficultyHeaders()
    {
        var chart = "&inote_5=(90)1m,E"u8.ToArray();
        Assert.False(SimaiDocument.Index(chart, false).Alpha);
        Assert.True(SimaiDocument.Index(chart, true).Alpha);
        Assert.Throws<FormatException>(() => SimaiDocument.Index("&title=Not a chart"u8));
    }

    [Fact]
    public async Task ReadsSharedHeadersWithoutParsingTheNoteBody()
    {
        using var input = new StringReader("""
            &title=测试 = Sample
            &artist=MaiForge
            &first=-0.125
            &custom=ignored
            &inote_1=
            E
            """);

        var metadata = await SimaiMetadataReader.ReadAsync(input, TestContext.Current.CancellationToken);

        Assert.Equal(new ChartMetadata("测试 = Sample", "MaiForge", -0.125m), metadata);
    }

    [Fact]
    public async Task MissingOffsetIsDistinctFromZero()
    {
        using var input = new StringReader("&title = Sample\r\n&artist=\r\n");
        var metadata = await SimaiMetadataReader.ReadAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(new ChartMetadata("Sample", null, null), metadata);
    }

    [Theory]
    [InlineData("1,25")]
    [InlineData("NaN")]
    [InlineData("abc")]
    public async Task InvalidOffsetIdentifiesTheSourceLine(string value)
    {
        using var input = new StringReader($"&title=Sample\n&first={value}");
        var error = await Assert.ThrowsAsync<FormatException>(
            () => SimaiMetadataReader.ReadAsync(input, TestContext.Current.CancellationToken));
        Assert.Contains("第 2 行", error.Message);
    }

    [Fact]
    public async Task UnrelatedTextDoesNotMasqueradeAsMetadata()
    {
        using var input = new StringReader("note: &title=ignored");
        await Assert.ThrowsAsync<FormatException>(
            () => SimaiMetadataReader.ReadAsync(input, TestContext.Current.CancellationToken));
    }
}
