// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using Xunit;

namespace MaiForge.Tests;

public sealed class CarrierEditingTests
{
    private static SimaiNote Parse(string token) =>
        SimaiDocument.Parse("&inote_5=(120){4}" + token + ",E", majdataAlpha:true).Difficulties.Single().Notes.Single();

    [Theory]
    [InlineData(SimaiNoteKind.Tap, "3-7[8:1]", "3")]
    [InlineData(SimaiNoteKind.Hold, "2CK6[8:1]", "2")]
    [InlineData(SimaiNoteKind.Touch, "C-A5[8:1]", "C")]
    [InlineData(SimaiNoteKind.TouchHold, "1B3K5[8:1]", "A1")]
    public void DrawUsesTheSelectedCarrier(SimaiNoteKind kind,string path,string zone)
    {
        var token = CarrierEditing.Create(kind,path,new Beat(2,1),NoteFlags.Break|NoteFlags.Ex);
        var n = Parse(token);
        Assert.Equal(kind,n.Kind);
        Assert.Equal(zone,Notation.Zone(n));
        Assert.Equal(NoteFlags.Break|NoteFlags.Ex,Notation.Flags(token));
        Assert.True(n.Carrier && n.IsFake);
        Assert.Equal(n.TimeSeconds,n.Decoration!.Carrier!.Segments[0].StartSeconds);
        Assert.Equal(.25m,n.EndSeconds - n.TimeSeconds);
        Assert.Equal(CarrierEditing.IsHold(kind) ? 1m : (decimal?)null,n.HoldLength?.Seconds);
        Assert.EndsWith("~[" + path + "]",token);
    }

    [Fact]
    public void ConversionKeepsThePathSkinAndCompatibleModifiers()
    {
        var tap = Parse("3$$bx~[hfm.png]~[1Q8K5[8:1]]");
        var hold = Parse(CarrierEditing.ChangeType(tap,SimaiNoteKind.Hold,new Beat(2,1)));
        Assert.Equal(NoteFlags.Break|NoteFlags.Ex,Notation.Flags(hold.Token));
        var touchHold = Parse(CarrierEditing.ChangeType(hold,SimaiNoteKind.TouchHold,new Beat(1,1)));
        Assert.Equal(NoteFlags.Break|NoteFlags.Ex,Notation.Flags(touchHold.Token));
        Assert.Equal("A3",Notation.Zone(touchHold));
        Assert.Equal(1m,touchHold.HoldLength!.Value.Seconds);
        var touch = Parse(CarrierEditing.ChangeType(touchHold,SimaiNoteKind.Touch,default));
        Assert.Null(touch.HoldLength);
        Assert.Equal("hfm.png",touch.Decoration!.Skin);
        Assert.Equal(NoteFlags.Break|NoteFlags.Ex,Notation.Flags(touch.Token));
        Assert.Equal("1Q8K5",new SlideStructure(touch).Parts.Single().Data.Code);
        var key = Parse(CarrierEditing.ChangeType(Parse("D2~[3]f~[1-5[8:1]]"),SimaiNoteKind.Tap,default));
        Assert.Equal("2d~[1-5[8:1]]",key.Token);
    }

    [Fact]
    public void BodyTimingDoesNotRewriteAnIdenticalPathDuration()
    {
        var n = Parse("2~[1-5[4:1]]h[4:1]");
        Assert.Equal("2~[1-5[4:1]]h[16:3]",CarrierEditing.BodyDuration(n,"[16:3]"));
        var path = new SlideStructure(n);
        var moved = Parse(path.Retime(0,120,duration:.75m,seconds:true));
        Assert.Equal(.5m,moved.HoldLength!.Value.Seconds);
        Assert.Equal(.75m,moved.EndSeconds - moved.TimeSeconds);
        Assert.Throws<ArgumentException>(() => CarrierEditing.Create(SimaiNoteKind.Tap,"1w5[4:1]",default,0));
    }
}
