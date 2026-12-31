// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class SimaiFormatTests
{
    private static SimaiDocument Arrange(SimaiDocument input, bool simplify = true, TimeSignature? meter = null,
        IReadOnlySet<int>? streams = null)
    {
        var result = SimaiFormat.Arrange(input, "5", meter ?? TimeSignature.CommonTime, simplify, streams: streams);
        Assert.Equal(result.Text, SimaiFormat.Arrange(result, "5", meter ?? TimeSignature.CommonTime, simplify, streams: streams).Text);
        Assert.Equal(input.Difficulties.SelectMany(c => c.Notes).Select(n => (n.Token, n.TimeSeconds, n.EndSeconds)),
            result.Difficulties.SelectMany(c => c.Notes).Select(n => (n.Token, n.TimeSeconds, n.EndSeconds)));
        return result;
    }

    [Fact]
    public void LayoutPreservesCrLfCommentsHeadersAndAdjacentCharts()
    {
        const string other = "&inote_6=(100){4}1,2,3,4,E\r\n";
        var input = SimaiDocument.Parse("&title=测试\r\n&inote_5=(120){8}1,,2,,3,,4,,5, || 备注，{}\r\n,7,,8,,,E\r\n" + other);
        var result = Arrange(input, false);
        Assert.Contains("(120){8}\r\n1,, 2,, 3,, 4,,\r\n5, || 备注，{}\r\n", result.Text);
        Assert.EndsWith(other, result.Text);
    }

    [Theory]
    [InlineData("1,,,,2,,,,3,,,,4,,,,E", "{4}\n1,2,3,4,\nE")]
    [InlineData("1,,,,2,,,,3,,,,4,,,,5,,,,6,,,,7,,,,8,,,,E", "{4}\n1,2,3,4,\n5,6,7,8,")]
    [InlineData("1,,,,2,,,,3,,,,4,,,,5,6,E", "{16}5,6,")]
    [InlineData("1h[1:2],,,,2,,,,3/4,,,,5-8[4:1]*>8[4:1],,,,E", "{4}\n1h[1:2],2,3/4,5-8[4:1]*>8[4:1],")]
    [InlineData("1,,,,2,,,,(140)3,,,,4,,,,E", "(140)3")]
    [InlineData("1,,,,2,,,,3,,,,4,,,,5", "{16}5")]
    public void SimplificationRespectsTimingAndRestoresFollowingGrid(string body, string expected)
    {
        var result = Arrange(SimaiDocument.Parse("&inote_5=(120){16}" + body));
        Assert.Contains(expected, result.Text);
    }

    [Fact]
    public void MeterUsesExactPulsesAndTriplets()
    {
        var result = Arrange(SimaiDocument.Parse("&inote_5=(150){24}1,,,2,,,3,,,4,,,5,,,6,,,E"), meter: new(6, 8));
        Assert.Contains("{8}\n1,2,3,4,5,6,", result.Text);
        Assert.True(SimaiFormat.OnBoundary(new Beat(3, 1), new(6, 8), true));
        Assert.False(SimaiFormat.OnBoundary(new Beat(1, 3), new(6, 8)));
        Assert.Contains("{12}", Arrange(SimaiDocument.Parse("&inote_5=(150){24}1,,2,,3,,,,,,,,,,,,,,,,,,,,E")).Text);
    }

    [Fact]
    public void FilteredOverlayLeavesMainStreamAndMediaUntouched()
    {
        const string head = "&inote_5=(120){4}1,@*";
        const string tail = "*@<TEXT*(\"测试，1,2\",2)>2,3,4,E";
        var doc = SimaiDocument.Parse(head + "{8}1,,2,,3,,4,," + tail, majdataAlpha: true);
        var result = Arrange(doc, streams: new HashSet<int> { 1 });
        Assert.Equal(head + "{4}\n1,2,3,4," + tail, result.Text);
        Assert.Contains("@*{8}1,,2,,3,,4,,*@", Arrange(doc, streams: new HashSet<int> { 0 }).Text);
    }

    [Fact]
    public void LineOverlayDoesNotConsumeTheMainStream()
    {
        var doc = SimaiDocument.Parse("&inote_5=(120){4}1,\n@{8}1,,2,,3,,4,,\n2,3,4,E", majdataAlpha: true);
        Assert.Contains("@{4}1,2,3,4,\n2", Arrange(doc).Text);
    }
}
