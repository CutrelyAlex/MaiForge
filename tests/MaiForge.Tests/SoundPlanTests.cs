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
    public void HoldTailAndNextTapShareTheSameSample()
    {
        var events = Plan("1h[4:1],2");
        Assert.Equal(4, events.Length);
        Assert.Contains(new SoundEvent(Cue.Tap, 24000), events);
        Assert.Contains(new SoundEvent(Cue.Answer, 24000), events);
    }
}
