// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using Xunit;

namespace MaiForge.Tests;

public sealed class SlideStructureTests
{
    private static SimaiNote Parse(string token, bool alpha = false) =>
        SimaiDocument.Parse("&inote_5=(150){4}" + token + ",E", majdataAlpha:alpha).Difficulties.Single().Notes.Single();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrimAndExtendEachBranchIndependently(bool alpha)
    {
        const string input = "6>6[4:1]-2[4:1]*-1[4:1]-3[4:1]";
        var path = new SlideStructure(Parse(input,alpha));
        Assert.Equal(4,path.Count);
        Assert.Equal("6-1[4:1]-3[4:1]",path.Remove(0));
        Assert.Equal("6>6[4:1]*-1[4:1]-3[4:1]",path.Remove(1));
        Assert.Equal("6>6[4:1]-2[4:1]",path.Remove(2));
        Assert.Equal(3,Parse(path.Insert(3,true),alpha).Branches.Count);
        Assert.Equal(3,Parse(path.Insert(1,false),alpha).Branches.Single(b => b.Segments.Count == 3).Segments.Count);
        Assert.Equal(3,Parse(path.Attach(1,-1),alpha).Branches.Count);
        Assert.Throws<ArgumentException>(() => path.Attach(0,1));
        Assert.Equal(2, Parse(path.Modify(1,"V","4"),alpha).Branches.Count);
    }

    [Fact]
    public void SharedTimeAndExplicitBpmSurvive()
    {
        var path = new SlideStructure(Parse("1-5-2[0.2##150#4:1]"));
        Assert.True(path.Shared(0));
        Assert.Equal("1-5[0.2##150#4:1]",path.Remove(1));
        Assert.Equal("1-5-2[0.1##150#4:1]",path.Retime(0,150,wait:.1m));
        Assert.Equal("1-5-2[0.2##150#4:2]",path.Retime(0,150,duration:.8m));
        Assert.Equal(.5m,Parse(path.Retime(1,150,duration:.5m,seconds:true)).Branches.Single().Segments.Single().Duration.Seconds);
        Assert.Single(Parse(path.Insert(1,false)).Branches.Single().Segments);
    }

    [Fact]
    public void RatioRetainsFineSubdivisionsAndLocalTempo()
    {
        Assert.Equal("16:3",Notation.Ratio(new Beat(3,4)));
        Assert.Equal("8:1",Notation.Ratio(new Beat(1,2)));
        Assert.True(Notation.TryRatio("997:37", out var beats));
        Assert.Equal(new Beat(148,997), beats);
        foreach (var invalid in new[] { "0:1", "-1:2", "4:-2", "8:1:2", "4:", "4:0.5" })
            Assert.False(Notation.TryRatio(invalid, out _));
        var path = new SlideStructure(Parse("1-5-2[0.2##180#4:1]"));
        var token = path.Retime(0,150,duration:beats.ToDecimal()/3,exactBeats:beats);
        Assert.Equal("1-5-2[0.2##180#997:37]",token);
        Assert.Equal(beats, Parse(token).Branches.Single().Segments.Single().Duration.Beats);
    }

    [Fact]
    public void NodesAndCarrierRemainSeparate()
    {
        var path = new SlideStructure(Parse("1Q8K5[8:1]",true));
        Assert.Equal("1Q0K5[8:1]",path.Modify(0,nodes:"Q0"));
        var carrier = new SlideStructure(Parse("1~[5-7[8:1]]",true));
        Assert.Equal("1~[5-7[4:1]]",carrier.Retime(0,150,duration:.4m));
        Assert.Equal("1~[4-7[8:1]]",carrier.SetOrigin(0,"4"));
        Assert.True(Parse(carrier.Modify(0,"SC"),true).Carrier);
    }

    [Fact]
    public void ExplicitHazardTintOverridesGreyButGeneralColorDoesNot()
    {
        var chart = SimaiDocument.Parse("&inote_5=(150){4}<COLOR*FF2233>1m-5[4:1],1-5m[4:1],<COLOR*mine=FF8800>1m,E",majdataAlpha:true).Difficulties.Single();
        var timeline = new AlphaTimeline(chart);
        Assert.Equal(0x898989u,timeline.Style(chart.Notes[0],"slide",false,0,0,false).Rgb);
        Assert.Equal(0xFF2233u,timeline.Style(chart.Notes[1],"star",false,.4,0).Rgb);
        Assert.Equal(0x898989u,timeline.Style(chart.Notes[1],"slide",false,.4,0,true).Rgb);
        Assert.Equal(0xFF8800u,timeline.Style(chart.Notes[2],"tap",false,.8,0).Rgb);
    }
}
