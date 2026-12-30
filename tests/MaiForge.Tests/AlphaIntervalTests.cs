// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using Xunit;

namespace MaiForge.Tests;

public sealed class AlphaIntervalTests
{
    private static SimaiDifficulty Open(string body) =>
        SimaiDocument.Parse("&inote_5=(120){4}" + body + ",E", majdataAlpha:true).Difficulties.Single();

    [Fact]
    public void TransitionIncludesReleaseAndOnlyOwnsItsReset()
    {
        var chart=Open("<ZOOM*(True,1.5,8:1)>1,2,<ZOOM*(False,8:1)>3");
        var timeline=new AlphaTimeline(chart);
        var interval=timeline.Interval(chart.Events[0]);
        Assert.Equal(AlphaEnding.Restore,interval.Ending);
        Assert.Equal(.25,interval.Attack,6);
        Assert.Equal(.25,interval.Release,6);
        Assert.Equal(1.25,interval.End,6);
        Assert.Same(chart.Events[1],interval.Tail);
        Assert.Same(chart.Events[0],timeline.Owner(chart.Events[1]));
    }

    [Fact]
    public void ReplacingAValueDoesNotOwnItsSuccessor()
    {
        var chart=Open("<COLOR*tap=FF96BE>1,2,<COLOR*tap=7BDAC6>3,4,<COLOR*tap=NULL>5");
        var timeline=new AlphaTimeline(chart);
        var first=timeline.Interval(chart.Events[0]);
        Assert.Equal(AlphaEnding.Replaced,first.Ending);
        Assert.Equal(1,first.End,6);
        Assert.Null(first.Tail);
        Assert.Same(chart.Events[1],first.NextValue);
        Assert.Null(timeline.Interval(chart.Events[1]).NextValue);
        Assert.Same(chart.Events[1],timeline.Owner(chart.Events[1]));
        Assert.Same(chart.Events[2],timeline.Interval(chart.Events[1]).Tail);
    }

    [Theory]
    [InlineData("<COLOR*tap=FF96BE>1", "<COLOR*tap=NULL>")]
    [InlineData("<COLOR*tap=FF96BE>1,<COLOR*tap=112233>2", "<COLOR*tap=FF96BE>")]
    [InlineData("<ZOOM*(True,2)>1", "<ZOOM*(False)>")]
    public void OpenRangesOfferOnlyValidRestores(string body,string reset)
    {
        var chart=Open(body);
        var timeline=new AlphaTimeline(chart);
        var last=chart.Events[^1];
        Assert.Equal(AlphaEnding.Open,timeline.Interval(last).Ending);
        Assert.Equal(reset,timeline.RestoreCommand(last));
        Assert.True(AlphaCommandGrammar.TryValidate(reset[1..^1],120,out _));
    }

    [Theory]
    [InlineData("<COLOR*tap=FF96BE,hold=FFFFFF>1,<COLOR*tap=NULL>3", "COLOR")]
    [InlineData("<COLOR*tap=FF96BE><COLOR*tap=NULL>1", "COLOR")]
    [InlineData("<ZOOM*(True,1.5)>1,@*{4}<ZOOM*(False)>2,*@3", "ZOOM")]
    [InlineData("<FLASH*(True,0.3)>1,<FADE*(False)>3", "FLASH")]
    public void AmbiguousCommandsStaySeparate(string body,string key)
    {
        var chart=Open(body);
        var timeline=new AlphaTimeline(chart);
        Assert.Equal(AlphaEnding.Trigger,timeline.Interval(chart.Events.First(e=>e.Name==key)).Ending);
        Assert.All(chart.Events,e=>Assert.Same(e,timeline.Owner(e)));
    }

    [Fact]
    public void NativeDurationAndEnvelopeAreNotPaired()
    {
        var chart=Open("<TEXT*(\"Test\",2)>1,<FLASH*(Instant,0.9,4:1)>3");
        var timeline=new AlphaTimeline(chart);
        Assert.All(chart.Events,e=>Assert.Equal(AlphaEnding.Timed,timeline.Interval(e).Ending));
        Assert.Equal(2,timeline.Interval(chart.Events[0]).End,6);
        Assert.Equal(1,timeline.Interval(chart.Events[1]).End,6);
    }

    [Fact]
    public void StyleSourcesFollowStreamChordHeadAndResetPriority()
    {
        var chart=Open("<COLOR*FFFFFF><COLOR*tap=FF96BE><COLOR*each=7799EE><COLOR*break=AA3311>1/2b,3,4-7[4:1],<COLOR*tap=NULL>5,@*{4}6,*@7");
        var timeline=new AlphaTimeline(chart);
        AlphaEvent[] Sources(string token)=>timeline.Sources(chart.Notes.Single(n=>n.Token==token),8,8,.45);
        Assert.Equal("each=7799EE",Assert.Single(Sources("1")).Value);
        Assert.Equal("break=AA3311",Assert.Single(Sources("2b")).Value);
        Assert.Equal("tap=FF96BE",Assert.Single(Sources("3")).Value);
        Assert.Contains(Sources("4-7[4:1]"),e=>e.Value=="tap=FF96BE");
        Assert.Contains(Sources("4-7[4:1]"),e=>e.Value=="FFFFFF");
        Assert.Equal("FFFFFF",Assert.Single(Sources("5")).Value);
        Assert.Empty(Sources("6"));
    }

    [Fact]
    public void LiveColorCanAffectAnExistingHoldButNotALaterTap()
    {
        var chart=Open("<HS*1.2>1h[1:1],<COLORV*FF96BE>2,<COLORV*NULL>3,,,,4");
        var timeline=new AlphaTimeline(chart);
        var hold=timeline.Sources(chart.Notes[0],8,8,.45);
        Assert.Contains(hold,e=>e.Name=="COLORV");
        Assert.Contains(hold,e=>e.Name=="HS");
        Assert.DoesNotContain(timeline.Sources(chart.Notes[^1],8,8,.45),e=>e.Name=="COLORV");
    }

    [Fact]
    public void TypedFalseMustNotDisappearWithThePrecedingValue()
    {
        var chart=Open("<FAKE*True><FAKE*tap=True>1,<FAKE*tap=False>2");
        var timeline=new AlphaTimeline(chart);
        Assert.Equal(AlphaEnding.Replaced,timeline.Interval(chart.Events[1]).Ending);
        Assert.Same(chart.Events[2],timeline.Owner(chart.Events[2]));
    }

    [Fact]
    public void FakeUsesSourceOrderAndTypedFalseOverridesGlobalTrue()
    {
        var chart=Open("<FAKE*True>1,<FAKE*tap=False>2,3h[4:1]");
        var timeline=new AlphaTimeline(chart);
        Assert.True(chart.Notes[0].IsFake);
        Assert.False(chart.Notes[1].IsFake);
        Assert.True(chart.Notes[2].IsFake);
        Assert.Same(chart.Events[1],Assert.Single(timeline.Sources(chart.Notes[1],8,8,.45)));
        Assert.Same(chart.Events[0],Assert.Single(timeline.Sources(chart.Notes[2],8,8,.45)));
    }
}
