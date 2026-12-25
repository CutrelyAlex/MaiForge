// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class SimaiMetadataReaderTests
{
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
