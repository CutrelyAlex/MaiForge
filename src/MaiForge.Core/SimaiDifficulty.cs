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
    // Local grids are indexed by stream - 1. Their spans refer to the complete document.
    public IReadOnlyList<SimaiDifficulty> Layers { get; init; } = [];
    public SimaiDifficulty Layer(int stream) => stream == 0 ? this : Layers[stream - 1];
    // An initial (BPM) may override this before the first note. Overlay reuse
    // must still check the BPM inherited at the source boundary.
    public decimal? InheritedBpm { get; init; }
    public bool MajdataAlpha { get; init; }
    public IReadOnlyList<AlphaEvent> Events { get; init; } = [];
    public IReadOnlyList<BeatSlot> Slots { get; init; } = [];
}

/// <summary>Original Alpha source, anchored to the timing of its own note stream.</summary>
public sealed record AlphaEvent(string Name, string Value, SourceSpan Span, decimal Seconds, decimal Bpm, int Stream);

/// <summary>End points at the comma, E or EOF. The terminal slot can be extended.</summary>
public readonly record struct BeatSlot(Beat Beat, Beat Step, int End, string Division);
