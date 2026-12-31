// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public static partial class SimaiFormat
{
    // All edit coordinates refer to the immutable document, never to a token reserialization.
    private readonly record struct Patch(int At, int Length, string Value);
    [GeneratedRegex(@"^(?<tempo>(?:\s*\([\d. \t]+\))*)\s*(?:\{\s*\d+\s*\})?\s*(?<notes>[^{}()|\s@,""~，]*)\s*$", RegexOptions.NonBacktracking)]
    private static partial Regex PlainSlot();

    public static SimaiDocument Arrange(SimaiDocument doc, string id, TimeSignature meter, bool simplify,
        SourceSpan? selection = null, IReadOnlySet<int>? streams = null)
    {
        if (!meter.IsValid()) throw new ArgumentException(nameof(meter));
        var source = doc.Difficulties.Single(d => d.Id == id);
        var range = selection ?? source.BodySpan;
        string newline = doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var current = doc;
        if (simplify) Pass(true);
        Pass(false);
        return current;

        void Pass(bool compact)
        {
            var chart = current.Difficulties.Single(c => c.Id == id);
            var text = current.Text;
            var patches = new List<Patch>();
            for (int i = 0; i <= chart.Layers.Count; i++)
            {
                if (streams != null && !streams.Contains(i)) continue;
                var part = chart.Layer(i);
                bool inline = i > 0 && text[part.BodySpan.Start - 1] == '@';
                if (compact) Compact(text, part, meter, range, patches);
                else Layout(text, part, meter, inline, newline, range, patches);
            }
            if (patches.Count == 0) return;
            var result = new StringBuilder(text.Length);
            int cursor = 0;
            foreach (var p in patches.OrderBy(p => p.At))
            {
                if (p.At < cursor) throw new InvalidOperationException(Tr("无法保证整理前后等价，已保留原文。"));
                result.Append(text, cursor, p.At - cursor).Append(p.Value);
                cursor = p.At + p.Length;
            }
            result.Append(text, cursor, text.Length - cursor);
            var next = current.Reparse(result.ToString());
            var parsed = next.Difficulties.Single(c => c.Id == id);
            if (next.Difficulties.Count != current.Difficulties.Count || !Equivalent(source, parsed))
                throw new InvalidOperationException(Tr("无法保证整理前后等价，已保留原文。"));
            range = range with { Length = range.Length + next.Text.Length - text.Length };
            current = next;
        }
    }

    private static bool Equivalent(SimaiDifficulty a, SimaiDifficulty b)
    {
        if (a.Layers.Count != b.Layers.Count || a.Notes.Count != b.Notes.Count || a.Events.Count != b.Events.Count ||
            !a.Tempo.Changes.SequenceEqual(b.Tempo.Changes) || a.Tempo.SecondsAt(default) != b.Tempo.SecondsAt(default) ||
            a.Slots[^1].Beat != b.Slots[^1].Beat) return false;
        for (int i = 0; i < a.Notes.Count; i++)
        {
            var x = a.Notes[i];
            var y = b.Notes[i];
            if (x.Token != y.Token || x.Stream != y.Stream || x.Beat != y.Beat || x.Stagger != y.Stagger ||
                x.TimeSeconds != y.TimeSeconds || x.EndSeconds != y.EndSeconds || x.IsFakeHead != y.IsFakeHead ||
                x.IsFakeSlide != y.IsFakeSlide) return false;
        }
        for (int i = 0; i < a.Events.Count; i++)
            if (a.Events[i] with { Span = default } != b.Events[i] with { Span = default }) return false;
        for (int i = 0; i < a.Layers.Count; i++)
            if (!Equivalent(a.Layers[i], b.Layers[i])) return false;
        return true;
    }

    public static bool OnBoundary(Beat beat, TimeSignature meter, bool bar = false) =>
        (beat.Numerator * meter.Denominator) % (beat.Denominator * 4 * (bar ? meter.Numerator : 1)) == 0;

    private static void Layout(string text, SimaiDifficulty part, TimeSignature meter, bool inline,
        string newline, SourceSpan range, List<Patch> patches)
    {
        var slots = part.Slots;
        if (slots.Count < 2) return;
        int start = part.BodySpan.Start;
        // Separate an initial BPM / division header from the first note.
        if (!inline)
        {
            int at = start;
            while (at < slots[0].End && char.IsWhiteSpace(text[at])) at++;
            while (at < slots[0].End && text[at] is '(' or '{')
            {
                int end = text.IndexOf(text[at] == '(' ? ')' : '}', at, slots[0].End - at);
                if (end < 0) break;
                at = end + 1;
                int next = at;
                while (next < slots[0].End && char.IsWhiteSpace(text[next])) next++;
                if (next >= slots[0].End || text[next] is not ('(' or '{')) { Gap(at, newline); break; }
                at = next;
            }
        }
        for (int i = 1; i < slots.Count; i++)
        {
            int at = slots[i - 1].End + 1;
            var beat = slots[i].Beat;
            bool terminal = i == slots.Count - 1 && slots[i].End < part.BodySpan.End && text[slots[i].End] == 'E';
            string gap = "";
            if (!inline && (terminal || OnBoundary(beat, meter, true)))
                gap = !terminal && (beat.Numerator * meter.Denominator) % (beat.Denominator * 16 * meter.Numerator) == 0
                    ? newline + newline : newline;
            else if (OnBoundary(beat, meter) && slots[i - 1].Step.CompareTo(meter.AtPulse(1)) < 0) gap = " ";
            Gap(at, gap);
        }

        void Gap(int at, string gap)
        {
            if (at <= range.Start || at >= range.End) return;
            int to = at;
            while (to < part.BodySpan.End && char.IsWhiteSpace(text[to])) to++;
            // Do not join comment lines, move a directive or extend a line-bound overlay.
            if (to >= part.BodySpan.End || to >= range.End || text[to] is '|' or '@' or '&') return;
            if (!text.AsSpan(at, to - at).SequenceEqual(gap)) patches.Add(new(at, to - at, gap));
        }
    }

    private static void Compact(string text, SimaiDifficulty part, TimeSignature meter, SourceSpan range, List<Patch> patches)
    {
        var slots = part.Slots;
        string? restore = null;
        int restoreAt = -1;
        for (int first = 0; first < slots.Count - 1;)
        {
            int end = first + 1;
            while (end < slots.Count - 1 && !OnBoundary(slots[end].Beat, meter, true)) end++;
            int at = first == 0 ? part.BodySpan.Start : slots[first - 1].End + 1;
            int stop = slots[end - 1].End + 1;
            while (at < stop && char.IsWhiteSpace(text[at])) at++;
            bool full = OnBoundary(slots[first].Beat, meter, true) &&
                slots[end].Beat - slots[first].Beat == meter.AtPulse(meter.Numerator);
            if (full && at >= range.Start && stop <= range.End &&
                TryCompact(first, end, at, out string line, out string grid))
            {
                if (restore == grid && line.StartsWith(grid, StringComparison.Ordinal)) line = line[grid.Length..];
                patches.Add(new(at, stop - at, line));
                restore = grid;
                restoreAt = stop;
            }
            else
            {
                if (restore != null && text[at] != '{' && restore != slots[first - 1].Division)
                    patches.Add(new(restoreAt, 0, slots[first - 1].Division));
                restore = null;
            }
            first = end;
        }
        // Restore the active grid before a trailing note without a comma, or outside a selection.
        if (restore != null && restore != slots[^2].Division &&
            (!text.AsSpan(restoreAt, slots[^1].End - restoreAt).Trim().IsEmpty || restoreAt >= range.End && range.End < part.BodySpan.End))
            patches.Add(new(restoreAt, 0, slots[^2].Division));

        bool TryCompact(int first, int end, int at, out string line, out string grid)
        {
            line = grid = "";
            string tempo = "";
            List<(Beat Offset, string Token)> notes = [];
            BigInteger division = meter.Denominator;
            for (int i = first; i < end; i++)
            {
                if (slots[i].Division.Contains('#') || slots[i].End >= text.Length || text[slots[i].End] != ',') return false;
                int start = i == first ? at : slots[i - 1].End + 1;
                var match = PlainSlot().Match(text[start..slots[i].End]);
                if (!match.Success) return false;
                if (i == first) tempo = match.Groups["tempo"].Value;
                else if (match.Groups["tempo"].Length > 0) return false;
                string token = match.Groups["notes"].Value;
                if (token.Length == 0) continue;
                if (token.Contains('<') && token.Contains('*')) return false;
                var offset = slots[i].Beat - slots[first].Beat;
                var fraction = new Beat(offset.Numerator, offset.Denominator * 4);
                division = division / BigInteger.GreatestCommonDivisor(division, fraction.Denominator) * fraction.Denominator;
                if (division > int.MaxValue) return false;
                notes.Add((offset, token));
            }
            var count = division * meter.Numerator / meter.Denominator;
            if (count >= end - first) return false;
            grid = "{" + division + "}";
            var result = new StringBuilder(tempo).Append(grid);
            int cursor = 0;
            foreach (var (offset, token) in notes)
            {
                int index = (int)(offset.Numerator * division / (offset.Denominator * 4));
                result.Append(',', index - cursor).Append(token);
                cursor = index;
            }
            line = result.Append(',', (int)count - cursor).ToString();
            return true;
        }
    }
}
