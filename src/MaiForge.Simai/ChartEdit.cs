// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public sealed record Placement(Beat Beat, string Token, int Stagger = 0, int Stream = 0);

/// <summary>Rewrites only the comma slots touched by a gesture. Finer grids are scoped to a single slot.</summary>
public static partial class ChartEdit
{
    private sealed record Patch(int Start, int Length, string Text, bool Restore = false);

    public static Beat Snap(decimal beat, int division) => Snap(beat, new Beat(4, division));

    public static Beat Snap(decimal beat, Beat step)
    {
        if (step.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        long count = (long)Math.Round(Math.Max(0, beat) * (decimal)step.Denominator / (decimal)step.Numerator,
            MidpointRounding.AwayFromZero);
        return new Beat(count * step.Numerator, step.Denominator);
    }

    public static bool Change(this SimaiDocumentEditor editor, string difficulty, IEnumerable<SimaiNote> remove,
        IEnumerable<Placement> additions, string description)
    {
        var doc = editor.Document;
        var chart = doc.Difficulties.First(d => d.Id == difficulty);
        var removed = remove.ToHashSet();
        var add = additions.ToList();
        if (removed.Count > 0 && !removed.IsSubsetOf(chart.Notes))
            throw new InvalidOperationException(Tr("选区已变化，请重新选择。"));
        var patches = new List<Patch>();
        Dictionary<int, HashSet<int>> selected = [];
        var streams = removed.Select(n => n.Stream).Concat(add.Select(p => p.Stream)).Distinct();
        foreach (int stream in streams)
        {
            var layer = chart.Layer(stream);
            var spans = removed.Where(n => n.Stream == stream).Select(n => n.Span).ToHashSet();
            var old = stream == 0 ? removed.Where(n => n.Stream == 0).ToHashSet()
                : layer.Notes.Where(n => spans.Contains(n.Span)).ToHashSet();
            var placements = add.Where(p => p.Stream == stream).Select(p => stream == 0 ? p :
                p with { Beat = LocalBeat(chart, stream, p.Beat) }).ToList();
            selected[stream] = [];
            WriteSlots(doc, layer, stream, old, placements, patches, selected[stream]);
        }
        var result = new StringBuilder(doc.Text);
        foreach (var p in patches.OrderByDescending(p => p.Start).ThenBy(p => p.Restore))
            result.Remove(p.Start, p.Length).Insert(p.Start, p.Text);
        var next = doc.Reparse(result.ToString());
        var updated = next.Difficulties.First(d => d.Id == difficulty);
        if (updated.Notes.Count != chart.Notes.Count - removed.Count + add.Count ||
            updated.Layers.Count != chart.Layers.Count)
            throw new InvalidOperationException(Tr("音符数量发生意外变化，修改已取消。"));
        var inserted = updated.Notes.Where(n => selected.ContainsKey(n.Stream)).GroupBy(n => n.Stream)
            .SelectMany(group => group.Where((_, i) => selected[group.Key].Contains(i))).ToArray();
        if (inserted.Length != add.Count || !add.ToHashSet().SetEquals(inserted.Select(n => n.Position())))
            throw new InvalidOperationException(Tr("无法保留目标拍位，修改已取消。"));
        return editor.Apply(next, inserted.Select(n => n.Id), description);
    }

    public static Beat LocalBeat(SimaiDifficulty chart, int stream, Beat beat)
    {
        if (stream == 0) return beat;
        var local = chart.Layer(stream).Tempo.BeatAtSeconds(chart.Tempo.SecondsAt(beat));
        if (local < -0.00000051m) throw new ArgumentException(Tr("目标位置早于叠加流起点。"));
        return Notation.Beats(Math.Max(0, local));
    }

    private static bool AlphaToken(string text)
    {
        if (text.IndexOfAny(['\r','\n','&','|']) >= 0) return false;
        int depth = 0;
        foreach (char ch in text)
        {
            if (ch == '[') depth++;
            else if (ch == ']') depth--;
            else if (depth == 0 && (ch is '/' or ',' or '`' or '(' or '{' || char.IsWhiteSpace(ch))) return false;
            if (depth < 0) return false;
        }
        return depth == 0;
    }

    private static void WriteSlots(SimaiDocument doc, SimaiDifficulty chart, int stream,
        HashSet<SimaiNote> removed, List<Placement> add, List<Patch> patches, HashSet<int> selectedIndices)
    {
        var slots = chart.Slots;
        int Slot(Beat beat)
        {
            if (beat.CompareTo(default) < 0) throw new ArgumentException(Tr("音符不能移到第 0 拍前。"));
            int lo = 0, hi = slots.Count;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (slots[mid].Beat.CompareTo(beat) <= 0) lo = mid;
                else hi = mid;
            }
            return lo;
        }

        var additionsBySlot = add.ToLookup(p => Slot(p.Beat));
        var notesBySlot = chart.Notes.Where(n => n.Stream == stream).ToLookup(n => Slot(n.SlotBeat));
        HashSet<int> affected = removed.Select(n => Slot(n.SlotBeat)).Concat(additionsBySlot.Select(g => g.Key)).ToHashSet();


        var noises = chart.Events.Where(e => e.Name == "NOISE" && e.Stream == stream)
            .ToLookup(e => Slot(Notation.Beats(chart.Tempo.BeatAtSeconds(e.Seconds))));
        var inserted = new HashSet<Placement>(add, ReferenceEqualityComparer.Instance);
        int offset = 0;
        var originalsBefore = new int[slots.Count];
        foreach (var group in notesBySlot) originalsBefore[group.Key] = group.Count();
        for (int j = 0; j < originalsBefore.Length; ++j)
        {
            int count = originalsBefore[j];
            originalsBefore[j] = offset;
            offset += count;
        }
        offset = 0;
        foreach (int i in affected.Order())
        {
            var slot = slots[i];
            var originals = notesBySlot[i].ToList();
            bool terminal = i == slots.Count - 1;
            var replacements = new Queue<Placement>(additionsBySlot[i]);
            var mixed = new List<Placement>();
            foreach (var n in originals)
                if (!removed.Contains(n)) mixed.Add(new Placement(n.SlotBeat, n.Token, n.Stagger));
                else if (replacements.TryDequeue(out var p)) mixed.Add(p);
            var entries = mixed.Concat(replacements).OrderBy(p => p.Beat).ThenBy(p => p.Stagger).ToList();
            for (int j = 0; j < entries.Count; j++)
                if (inserted.Contains(entries[j])) selectedIndices.Add(originalsBefore[i] + offset + j);
            offset += entries.Count - originals.Count;
            foreach (var p in entries)
            {
                if (!(doc.MajdataAlpha && p.Token.Contains("~[") && AlphaToken(p.Token)) &&
                    !Regex.IsMatch(p.Token, @"^[1-8A-E][^\s,/&|`,(){}]*$"))
                    throw new ArgumentException(Tr("属性只能填写单个音符。"));
            }

            int start = originals.Count == 0 ? slot.End : originals[0].Span.Start;
            int end = originals.Count == 0 ? 0 : originals[^1].Span.End;
            foreach (var noise in noises[i])
            {
                start = Math.Min(start, noise.Span.Start);
                end = Math.Max(end, noise.Span.End);
                var delay = (int)Math.Round((chart.Tempo.BeatAtSeconds(noise.Seconds) - slot.Beat.ToDecimal()) * 32);
                entries.Add(new(slot.Beat, noise.Value, delay));
            }
            end = Math.Max(start, end);
            if (noises[i].Any()) entries = entries.OrderBy(p => p.Beat).ThenBy(p => p.Stagger).ToList();
            if (doc.MajdataAlpha && (doc.Text[start..end].Contains("|*") || chart.Events.Any(e =>
                e.Stream == stream && e.Name != "NOISE" && e.Span.Start < end && e.Span.End > start)))
                throw new InvalidOperationException(Tr("这一拍含有扩展内容，请在 Simai 中编辑。"));
            if (doc.Text[start..end].Contains("||"))
                throw new InvalidOperationException(Tr("同拍内部有行注释，请用文本编辑以保留注释。"));
            var output = new StringBuilder();
            if (stream == 0 && terminal && start == slot.End && (start == doc.Text.Length || doc.Text[start] != 'E'))
            {
                if (start > 0 && doc.Text[start - 1] is not ('\n' or '\r')) output.AppendLine();
            }
            if (stream == 0 && terminal && chart.Notes.Count == 0 && slots.Count == 1 &&
                !doc.Text[chart.BodySpan.Start..start].Contains('(') && !Regex.IsMatch(doc.Text, @"(?im)^\s*&wholebpm\s*="))
                output.Append("(120)");
            var step = slot.Step;
            BigInteger multiplier = 1;
            foreach (var p in entries)
            {
                Beat distance = p.Beat - slot.Beat;
                var denominator = distance.Denominator * step.Numerator;
                var divisor = denominator / BigInteger.GreatestCommonDivisor(distance.Numerator * step.Denominator, denominator);
                multiplier = multiplier * divisor / BigInteger.GreatestCommonDivisor(multiplier, divisor);
            }
            bool finer = multiplier > 1;
            if (finer)
            {
                var division = BigInteger.DivRem(4 * step.Denominator * multiplier, step.Numerator, out var remainder);
                if (remainder != 0 || division > 100000 || multiplier > 100000)
                    throw new ArgumentException(Tr("当前秒长细分无法安全拆分，请使用文本调整。"));
                output.Append('{').Append(division).Append('}');
                step = new Beat(4, division);
            }
            var position = slot.Beat;
            foreach (var group in entries.GroupBy(p => p.Beat))
            {
                Advance(group.Key);
                int last = -1;
                foreach (var p in group)
                {
                    if (p.Stagger > last + 1) throw new ArgumentException(Tr("伪双押不能单独移开，请整组选择。"));
                    if (last >= 0) output.Append(last == p.Stagger ? '/' : '`');
                    output.Append(p.Token);
                    last = p.Stagger;
                }
            }
            if (terminal)
            {
                if (entries.Count > 0) output.Append(',');
                if (stream == 0 && start == slot.End && (start == doc.Text.Length || doc.Text[start] != 'E')) output.AppendLine();
            }
            else if (position != slot.Beat)
            {
                Advance(slot.Beat + slot.Step, true);
                if (finer) patches.Add(new Patch(slot.End + 1, 0, slot.Division, true));
            }
            patches.Add(new Patch(start, end - start, output.ToString()));

            void Advance(Beat target, bool reserveComma = false)
            {
                var distance = target - position;
                if (distance == default) return;
                BigInteger times = BigInteger.DivRem(distance.Numerator * step.Denominator, distance.Denominator * step.Numerator, out var rem);
                if (rem != 0)
                {
                    // A subdivision change must precede the notes of its slot.
                    throw new InvalidOperationException(Tr("当前细分无法表示这个位置。"));
                }
                if (times > 250000) throw new ArgumentException(Tr("目标拍位过远，请检查 BPM 和细分。"));
                for (int j = 0; j < (int)times - (reserveComma ? 1 : 0); ++j)
                {
                    output.Append(',');
                    if (!chart.MajdataAlpha && j % 32 == 31) output.AppendLine();
                }
                position = target;
            }
        }
    }

    public static bool HasField(string text, string name) =>
        Regex.IsMatch(AlphaSyntax.HeaderView(text), @"(?im)^[ \t]*&" + Regex.Escape(name) + @"[ \t]*=");

    public static string Field(string text, string name, string value)
    {
        if (value.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException(Tr("元信息不能换行。"));
        var pattern = new Regex(@"(?im)^([ \t]*&" + Regex.Escape(name) + @"[ \t]*=[ \t]*)[^\r\n]*");
        var matches = pattern.Matches(AlphaSyntax.HeaderView(text));
        if (matches.Count > 0)
        {
            foreach (Match m in matches.Reverse())
            {
                int at = m.Index + m.Groups[1].Length;
                text = text[..at] + value + text[(m.Index + m.Length)..];
            }
            return text;
        }
        return $"&{name}={value}" + (text.Contains("\r\n") ? "\r\n" : "\n") + text;
    }

    public static (SimaiDocument Document, int Index) InsertAlpha(SimaiDocument doc, SimaiDifficulty chart, Beat beat, string command, int stream = 0)
    {
        if (!doc.MajdataAlpha) throw new InvalidOperationException(Tr("请先转换为 MajdataAlpha 模式。"));
        string text = doc.Text;
        bool noise = command.StartsWith('X') || command.StartsWith('x');
        var layer = chart.Layer(stream);
        var local = LocalBeat(chart, stream, beat);
        var slot = layer.Slots.FirstOrDefault(s => s.Beat == local);
        int at;
        if (slot.Division != null)
        {
            int first = layer.Notes.FirstOrDefault(n => n.Stream == stream && n.SlotBeat == local)?.Span.Start ?? slot.End;
            at = layer.Events.Where(e => e.Stream == stream && e.Name is "NOISE" or "EXTENDED" &&
                e.Seconds == chart.Tempo.SecondsAt(beat)).Select(e => e.Span.Start).Append(first).Min();
            if (noise && at != slot.End) command += "/";
            if (at == slot.End && slot.Equals(layer.Slots[^1]))
            {
                if (stream == 0 && slot.Beat == default && !doc.WholeBpm.HasValue &&
                    !Regex.IsMatch(AlphaSyntax.HeaderView(text[chart.BodySpan.Start..at], body: true), @"\(\s*[0-9.]+\s*\)"))
                {
                    text = text.Insert(at, "(120)");
                    at += 5;
                }
                command += ",";
            }
        }
        else
        {
            // Reuse the editor's subdivision and terminal-slot logic.
            var scratch = new SimaiDocumentEditor(doc);
            scratch.Change(chart.Id, [], [new(beat, "C", Stream: stream)], Tr("插入演出指令"));
            var marker = scratch.Document.FindNote(scratch.Selection!);
            at = marker.Span.Start;
            text = scratch.Document.Text.Remove(at, marker.Span.Length);
        }
        var next = doc.Reparse(text.Insert(at, command));
        var updated = next.Difficulties.Single(d => d.Id == chart.Id);
        if (!updated.Events.Any(e => e.Span.Start == at && e.Stream == stream && Math.Abs(e.Seconds - chart.Tempo.SecondsAt(beat)) < 0.000001m))
            throw new InvalidOperationException(Tr("这一拍含有扩展内容，请在 Simai 中编辑。"));
        return (next, at);
    }

    public static string TempoAt(SimaiDocument doc, SimaiDifficulty chart, Beat beat, decimal bpm)
    {
        if (bpm <= 0 || bpm > 1000000) throw new ArgumentException(Tr("BPM 应为有效正数。"));
        // Preserve the original grid, comments, compact chords and staggered notes at existing slots.
        string marker = $"({Notation.Decimal(bpm)})";
        int prior = chart.BodySpan.Start;
        foreach (var slot in chart.Slots)
        {
            if (slot.Beat == beat)
            {
                string section = doc.Text[prior..slot.End];
                if (doc.MajdataAlpha)
                {
                    var view = AlphaSyntax.HeaderView(section, body: true).ToCharArray();
                    foreach (var e in chart.Events.Where(e => e.Name == "@OVERLAY" && e.Span.Start >= prior && e.Span.End <= slot.End))
                        view.AsSpan(e.Span.Start - prior, e.Span.Length).Fill('_');
                    section = new string(view);
                }
                var match = Regex.Matches(section, @"\|\|[^\r\n]*|(?<tempo>\(\s*[0-9.]+\s*\))")
                    .LastOrDefault(m => m.Groups["tempo"].Success);
                if (match != null) return doc.Text.Remove(prior + match.Index, match.Length).Insert(prior + match.Index, marker);
                return doc.Text.Insert(prior, marker);
            }
            if (slot.Beat.CompareTo(beat) > 0) break;
            prior = slot.End + 1;
        }
        // Reuse the slot splitter in a scratch snapshot, including for a change past the last comma.
        var scratch = new SimaiDocumentEditor(doc);
        scratch.Change(chart.Id, [], [new(beat, "C")], Tr("定位变速点"));
        var placeholder = scratch.Document.FindNote(scratch.Selection!);
        return scratch.Document.Text.Remove(placeholder.Span.Start, placeholder.Span.Length).Insert(placeholder.Span.Start, marker);
    }

    public static string ReplaceBody(SimaiDocument doc, SimaiDifficulty chart, string body)
    {
        var span = chart.BodySpan;
        if (Regex.IsMatch(doc.MajdataAlpha ? AlphaSyntax.HeaderView(body, body: true) : body, @"(?m)^\s*&")) throw new FormatException(Tr("谱面正文中不能插入 & 字段，请在工程信息中修改。"));
        if (span.End < doc.Text.Length && !body.EndsWith('\n')) body += "\n";
        return doc.Text[..span.Start] + body + doc.Text[span.End..];
    }
}
