// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class SoundPlanTests
{
    private static SoundEvent[] Plan(string token, double delay = 0)
    {
        var difficulty = SimaiDocument.Parse($"&inote_5=(120){{4}}{token},E").Difficulties[0];
        return SoundPlan.Build(difficulty, 48000, delay);
    }

    [Fact]
    public void ChordsShareOneHitPerSoundAndDelayOnlyTheAnswer()
    {
        var events = Plan("1bx/5/A2", .025);
        Assert.Equal(6, events.Length);
        Assert.Contains(new SoundEvent(Cue.Answer, 1200), events);
        foreach (var sound in new[] { Cue.Tap, Cue.Break, Cue.BreakAccent, Cue.Ex, Cue.Touch })
            Assert.Contains(new SoundEvent(sound, 0), events);
    }

    [Fact]
    public void HeadlessBranchesHaveNoTapAndKeepSeparateSlideEffects()
    {
        var events = Plan("1?-5[4:1]*q7[4:2]b");
        Assert.Equal(3, events.Length);
        Assert.Contains(new SoundEvent(Cue.Slide, 24000), events);
        Assert.Contains(new SoundEvent(Cue.BreakSlideStart, 24000), events);
        Assert.Contains(new SoundEvent(Cue.BreakSlideEnd, 72000), events);
    }

    [Fact]
    public void TouchHoldStopsAtTheTailAndTriggersFirework()
    {
        var events = Plan("Chf[4:1]", -.01);
        Assert.Contains(new SoundEvent(Cue.TouchHold, 0, 24000), events);
        Assert.Contains(new SoundEvent(Cue.Touch, 24000), events);
        Assert.Contains(new SoundEvent(Cue.Answer, -480), events);
        Assert.Contains(new SoundEvent(Cue.Answer, 23520), events);
        Assert.Equal(new SoundEvent(Cue.Firework, 24000), Assert.Single(events, e => e.Cue == Cue.Firework));
    }

    [Fact]
    public void InstantTouchHoldsTriggerOneHitWithNoRiserOrSeparateTail()
    {
        var events = Plan("Chf/B2h[1:0]");
        Assert.Equal([new SoundEvent(Cue.Answer, 0), new SoundEvent(Cue.Touch, 0),
            new SoundEvent(Cue.Firework, 0)], events);
    }

    [Fact]
    public void OverlappingTouchHoldsShareOneRiserButKeepIndividualHitsAndFireworks()
    {
        var events = Plan("A1hf[4:2]/A2h[4:3],B1h[4:1],Chf[4:2],B2h[4:2]", .025);
        Assert.Equal(new SoundEvent(Cue.TouchHold, 0, 120000), Assert.Single(events, e => e.Cue == Cue.TouchHold));
        Assert.Equal([48000L, 96000L], events.Where(e => e.Cue == Cue.Firework).Select(e => e.Frame));
        Assert.Equal(Enumerable.Range(0, 6).Select(i => i * 24000L), events.Where(e => e.Cue == Cue.Touch).Select(e => e.Frame));
        Assert.Equal(Enumerable.Range(0, 6).Select(i => i * 24000L + 1200), events.Where(e => e.Cue == Cue.Answer).Select(e => e.Frame));
    }

    [Fact]
    public void AdjacentAndSeparatedTouchHoldsRestartTheRiser()
    {
        var events = Plan("Ch[4:1],A1h[4:1],,B1h[4:1]");
        Assert.Equal([new SoundEvent(Cue.TouchHold, 0, 24000), new SoundEvent(Cue.TouchHold, 24000, 48000),
            new SoundEvent(Cue.TouchHold, 72000, 96000)], events.Where(e => e.Cue == Cue.TouchHold));
    }

    [Fact]
    public void HoldTailAndNextTapShareTheSameSample()
    {
        var events = Plan("1h[4:1],2");
        Assert.Equal(4, events.Length);
        Assert.Contains(new SoundEvent(Cue.Tap, 24000), events);
        Assert.Contains(new SoundEvent(Cue.Answer, 24000), events);
    }
}
