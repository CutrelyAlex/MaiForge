// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

public enum SimaiNoteKind { Tap, Hold, Slide, Wifi, Touch, TouchHold }

/// <summary>Lengths are evaluated at the note's BPM unless the token specifies another time base.</summary>
public readonly record struct NoteLength(Beat? Beats, decimal Seconds);

/// <summary>A chain without individual durations retains its complete path as a single timed unit.</summary>
public sealed record SlideSegment(string Path, decimal StartSeconds, NoteLength Duration)
{
    public IReadOnlyList<AlphaPathStep> Steps { get; init; } = [];
    public decimal EndSeconds => StartSeconds + Duration.Seconds;
}

public sealed record AlphaPathStep(string Start, string Shape, string Via, string End, string Code, string Skin,
    string MiddleSkin = "", string Duration = "", string Modifiers = "");
public sealed record SlideBranch(decimal WaitSeconds, IReadOnlyList<SlideSegment> Segments)
{
    public bool Mine { get; init; }
    public bool Broken { get; init; }
}
public sealed record AlphaDecoration(string Skin, float Radius, bool Mine, bool TouchPath, SlideBranch? Carrier);

/// <summary>One editable head. A star can have multiple simultaneous branches.</summary>
public sealed record SimaiNote(
    string Id,
    string DifficultyId,
    string Token,
    SourceSpan Span,
    SourceLocation Location,
    SimaiNoteKind Kind,
    Beat Beat,
    decimal TimeSeconds,
    NoteLength? HoldLength,
    IReadOnlyList<SlideBranch> Branches)
{
    public AlphaDecoration? Decoration { get; init; }
    public bool Mine => Decoration?.Mine == true;
    public bool Carrier => Decoration?.Carrier != null;
    public int Stream { get; init; }
    public bool IsFakeHead { get; init; }
    public bool IsFakeSlide { get; init; }
    public bool IsFake => IsFakeHead && (Branches.Count == 0 || IsFakeSlide);
    public bool IsDKey => Token.Length > 1 && Token[1] == 'd';
    public int Stagger { get; init; }
    public Beat SlotBeat => Beat - new Beat(Stagger, 32);
    public decimal EndSeconds => Decoration?.Carrier?.Segments[^1].EndSeconds ?? (Branches.Count == 0
        ? TimeSeconds + (HoldLength?.Seconds ?? 0m)
        : Branches.Max(branch => branch.Segments[^1].EndSeconds));
}
