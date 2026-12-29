// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai;

// Reuse is local to one strict reparse. A stream is self-contained only when
// its ordinal, source, inherited BPM and absolute start time still agree.
internal sealed class ParseReuse(SourceText old, SimaiDifficulty previous, SourceText source)
{
    public SimaiDifficulty? TryLayer(int index, SourceSpan span, decimal start, decimal bpm)
    {
        if (index >= previous.Layers.Count) return null;
        var layer = previous.Layers[index];
        return layer.InheritedBpm == bpm && layer.Tempo.SecondsAt(default) == start ? TryReuse(layer, span) : null;
    }

    public SimaiDifficulty? TryReuse(SimaiDifficulty chart, SourceSpan span)
    {
        var before = chart.BodySpan;
        if (before.Length != span.Length || !old.Text.AsSpan(before.Start, before.Length)
                .SequenceEqual(source.Text.AsSpan(span.Start, span.Length))) return null;
        int delta = span.Start - before.Start;
        if (delta == 0 && old.Locate(before.Start) == source.Locate(span.Start)) return chart;
        return Rebase(chart, delta);
    }

    private SimaiDifficulty Rebase(SimaiDifficulty chart, int delta)
    {
        SourceSpan Shift(SourceSpan span) => new(span.Start + delta, span.Length);
        SimaiNote ShiftNote(SimaiNote note)
        {
            var span = Shift(note.Span);
            var location = source.Locate(span.Start);
            return delta == 0 && location == note.Location ? note : note with { Span = span, Location = location };
        }
        return chart with
        {
            BodySpan = Shift(chart.BodySpan),
            Notes = chart.Notes.Count == 0 ? chart.Notes : Array.AsReadOnly(chart.Notes.Select(ShiftNote).ToArray()),
            Events = delta == 0 || chart.Events.Count == 0 ? chart.Events :
                chart.Events.Select(e => e with { Span = Shift(e.Span) }).ToArray(),
            Slots = delta == 0 ? chart.Slots :
                Array.AsReadOnly(chart.Slots.Select(slot => slot with { End = slot.End + delta }).ToArray()),
            Layers = chart.Layers.Count == 0 ? chart.Layers :
                Array.AsReadOnly(chart.Layers.Select(child => Rebase(child, delta)).ToArray())
        };
    }
}
