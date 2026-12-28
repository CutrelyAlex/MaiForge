// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

public sealed record SimaiDifficulty(
    string Id,
    string? Level,
    string? Designer,
    SourceSpan BodySpan,
    TempoMap Tempo,
    IReadOnlyList<SimaiNote> Notes)
{
    public bool MajdataAlpha { get; init; }
    public IReadOnlyList<AlphaEvent> Events { get; init; } = [];
    public IReadOnlyList<BeatSlot> Slots { get; init; } = [];
}

/// <summary>Original Alpha source, anchored to the timing of its own note stream.</summary>
public sealed record AlphaEvent(string Name, string Value, SourceSpan Span, decimal Seconds, decimal Bpm, int Stream);

/// <summary>End points at the comma, E or EOF. The terminal slot can be extended.</summary>
public readonly record struct BeatSlot(Beat Beat, Beat Step, int End, string Division);
