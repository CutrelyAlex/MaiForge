// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;

namespace MaiForge.Simai;

// NoteExpression, SimaiProcess.CreateSimaiNote. Never flatten a carrier into a playable star.
public static class AlphaNotes
{
    public static NoteLength Length(string token, decimal bpm)
    {
        if (token.Length == 0) return new(default(Beat), 0);
        if (!SlideSyntaxValidator.TryParseDuration(token, out var value, true) ||
            value.seconds is > 1000000 || value.bpm is <= 0.000001 or > 1000000)
            throw new FormatException(token);
        if (value.seconds is double seconds) return new(null, (decimal)seconds);
        var beat = new Beat(4L * value.count!.Value, value.division!.Value);
        return new(beat, beat.ToDecimal() * 60m / (value.bpm is double b ? (decimal)b : bpm));
    }

    private static string Position(SlidePositionData p) => p.IsKey
        ? p.position + (p.isDZone ? "d" : "") : p.area == 'C' ? "C" : $"{p.area}{p.position}";

    private static SlideBranch Branch(SlidePathData path, decimal bpm, decimal at, bool carrier, ParsedNoteModifiers flags)
    {
        List<SlideSegment> segments = [];
        List<AlphaPathStep> steps = [];
        decimal wait = 0;
        foreach (var part in path.segments)
        {
            string via = !part.hasMiddle ? "" : part.shape is "P" or "Q" ? part.middle.source : Position(part.middle);
            steps.Add(new(Position(part.start), part.shape, via, Position(part.end), part.slideCode, part.end.skin,
                part.middle.skin, part.duration, part.modifiers));
            if (string.IsNullOrEmpty(part.duration)) continue;
            if (!carrier && segments.Count == 0)
            {
                SlideSyntaxValidator.TryParseDuration(part.duration, out var duration);
                wait = duration.hasDelay ? (decimal)duration.delay : 60m / (duration.bpm is double b ? (decimal)b : bpm);
                at += wait;
            }
            var length = Length(part.duration, bpm);
            string symbol = string.Concat(steps.Select(p => string.IsNullOrEmpty(p.Code)
                ? p.Shape + p.Via + p.End : p.Code[p.Start.Length..]));
            segments.Add(new SlideSegment(symbol, at, length) { Steps = steps });
            at += length.Seconds;
            steps = [];
        }
        if (segments.Count == 0 || steps.Count != 0) throw new FormatException(path.source);
        return new(wait, segments) { Mine = flags.HasSlide(NoteModifierFlags.Mine), Broken = flags.HasSlide(NoteModifierFlags.Break) };
    }

    internal static SimaiNote? Read(SourceText text, SourceSpan span, string id, int index, Beat beat, decimal bpm, decimal at)
    {
        string token = text.Text.Substring(span.Start, span.Length);
        if (!NoteSlotParser.TrySplit(token, out var entries, out var error) || entries.Count == 0)
            throw text.Error(span.Start, error);
        NoteExpressionData? head = null;
        List<SlideBranch> branches = [];
        try
        {
            foreach (var item in entries)
            {
                if (!NoteExpressionParser.TryParse(item.text, out var expr, out error) ||
                    entries.Count > 1 && expr.kind != NoteExpressionKind.Slide)
                    throw text.Error(span.Start, error.Length == 0 ? token : error);
                head ??= expr;
                if (expr.kind == NoteExpressionKind.Slide)
                    branches.Add(Branch(expr.path, bpm, at, false, expr.modifiers));
            }
            if (head!.kind == NoteExpressionKind.NoiseZone) return null;
            var carrier = head.trajectory == null ? null : Branch(head.trajectory, bpm, at, true, head.modifiers);
            var kind = head.kind switch
            {
                NoteExpressionKind.Hold => SimaiNoteKind.Hold,
                NoteExpressionKind.Touch => SimaiNoteKind.Touch,
                NoteExpressionKind.TouchHold => SimaiNoteKind.TouchHold,
                NoteExpressionKind.Slide => head.path.segments[0].shape == "w" ? SimaiNoteKind.Wifi : SimaiNoteKind.Slide,
                _ => SimaiNoteKind.Tap
            };
            return new($"{id}:{index}", id, token, span, text.Locate(span.Start), kind, beat, at,
                head.IsHold ? Length(head.duration, bpm) : null, branches)
            {
                Decoration = new(head.position.skin, head.position.radius, head.modifiers.HasHead(NoteModifierFlags.Mine),
                    head.isTouchPath, carrier),
                IsFakeHead = carrier != null, IsFakeSlide = carrier != null
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or DivideByZeroException or ArgumentException)
        {
            throw text.Error(span.Start, token + " · " + ex.Message);
        }
    }
}
