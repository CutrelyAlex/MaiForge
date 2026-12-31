// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using System.Text.RegularExpressions;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public static class NoteActions
{
    public static Placement At(this SimaiNote n, string token) => new(n.SlotBeat, token, n.Stagger, n.Stream);
    public static Placement Position(this SimaiNote n) => n.At(n.Token);

    public static bool Supports(SimaiNote n, NoteFlags flag) => flag switch
    {
        NoteFlags.SlideBreak or NoteFlags.Headless => Notation.IsSlide(n),
        NoteFlags.Star => n.Kind == SimaiNoteKind.Tap,
        NoteFlags.Firework => Notation.Key(n) == 0,
        _ => true
    };

    public static bool FullyMarked(SimaiNote n, NoteFlags flag) =>
        flag == NoteFlags.SlideBreak && n.Decoration != null ? n.Branches.All(b => b.Broken) :
        flag == NoteFlags.SlideBreak && n.Branches.Count > 1
            ? n.Token[Notation.PathParts().Match(n.Token).Index..].Split('*').All(b => b.Contains('b'))
            : Notation.Flags(n.Token).HasFlag(flag);

    public static IEnumerable<Placement> Toggle(IReadOnlyList<SimaiNote> notes, NoteFlags flag, bool? enable = null)
    {
        var eligible = notes.Where(n => Supports(n, flag)).ToArray();
        if (eligible.Length == 0) throw new ArgumentException(Tr("选区中没有适用的音符。"));
        bool add = enable ?? eligible.Any(n => !FullyMarked(n, flag));
        return notes.Select(n => !Supports(n, flag) || (add ? FullyMarked(n, flag) : !Notation.Flags(n.Token).HasFlag(flag))
            ? n.Position() : n.At(add ? Notation.SetFlags(n.Token, flag) : Notation.SetFlags(n.Token, 0, flag)));
    }

    // Unlike the B/X shortcuts, invert each applicable note (and each slide branch) independently.
    public static Placement Invert(SimaiNote n, NoteFlags flag)
    {
        if (!Supports(n, flag)) return n.Position();
        if (flag == NoteFlags.SlideBreak && n.Token.Contains("~["))
            return n.At(Notation.PreserveAttachments(n.Token, t => Invert(n with { Token = t }, flag).Token));
        if (flag == NoteFlags.SlideBreak && n.Branches.Count > 1)
        {
            int start = Notation.PathParts().Match(n.Token).Index;
            var branches = n.Token[start..].Split('*').Select(b => b.Contains('b') ? b.Replace("b", "") : b + "b");
            return n.At(n.Token[..start] + string.Join("*", branches));
        }
        return n.At(Notation.Flags(n.Token).HasFlag(flag)
            ? Notation.SetFlags(n.Token, 0, flag) : Notation.SetFlags(n.Token, flag));
    }

    public static IEnumerable<Placement> Jacks(SimaiNote note, int division, TempoMap tempo) =>
        Jacks(note, new Beat(4, division), tempo);

    public static IEnumerable<Placement> Jacks(SimaiNote note, Beat step, TempoMap tempo)
    {
        if (step.Numerator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(step));
        if (note.HoldLength == null) { yield return note.Position(); yield break; }
        var token = note.Token.Split('[')[0].Replace("h", "");
        var at = note.Beat;
        for (int i = 0; i == 0 || tempo.SecondsAt(at) <= note.EndSeconds; i++, at += step)
        {
            if (i > 20000) throw new ArgumentException(Tr("连打数量过多，请调低细分。"));
            yield return new Placement(at, token, Stream: note.Stream);
        }
    }

    public static IEnumerable<Placement> PseudoEach(IEnumerable<SimaiNote> notes)
    {
        foreach (var group in notes.GroupBy(n => (n.Stream, n.SlotBeat)))
        {
            bool restore = group.Any(n => n.Stagger > 0);
            int i = 0;
            foreach (var n in group) yield return new Placement(n.SlotBeat, n.Token, restore ? 0 : i++, n.Stream);
        }
    }

    public static IEnumerable<Placement> Merge(IEnumerable<SimaiNote> notes)
    {
        foreach (var group in notes.GroupBy(n => (n.Stream, n.Beat, Key: Notation.Zone(n))))
        {
            if (!group.All(Notation.IsSlide)) throw new ArgumentException(Tr("请仅选择同拍、同起点的星星。"));
            var first = group.First();
            string tail = string.Concat(group.Skip(1).Select(n => "*" + n.Token[Notation.PathParts().Match(n.Token).Index..]));
            yield return first.At(first.Token + tail);
        }
    }

    public static IEnumerable<Placement> Split(SimaiNote note)
    {
        var parts = note.Token.Split('*');
        yield return note.At(parts[0]);
        foreach (var part in parts.Skip(1)) yield return note.At(note.Token[0] + "?" + part);
    }

    public static string WithDuration(SimaiNote note, decimal beats, decimal? waitSeconds = null)
    {
        if (beats < 0 || beats > 10000 || beats == 0 && Notation.IsSlide(note)) throw new ArgumentException(Tr("请填写有效的时长。"));
        if (note.Kind == SimaiNoteKind.TouchHold && note.Token.Contains("~["))
            return Notation.PreserveAttachments(note.Token, t => WithDuration(note with { Token = t }, beats, waitSeconds));
        string duration = note.Kind == SimaiNoteKind.TouchHold && beats == 0 ? "" : Notation.Length(Notation.Beats(beats));
        if (Notation.IsSlide(note) && waitSeconds.HasValue)
            duration = "[" + Notation.Decimal(waitSeconds.Value) + "##" + duration[1..];
        if (note.Branches.Count > 1 || note.Branches.Any(b => b.Segments.Count > 1))
            throw new ArgumentException(Tr("多段或分支时长请直接编辑 Simai 写法。"));
        int start = note.Token.IndexOf('[');
        return start < 0 ? note.Token + duration : note.Token[..start] + duration + note.Token[(note.Token.IndexOf(']') + 1)..];

    }

    public static string AddDifficulty(SimaiDocument doc, string id, string body)
    {
        if (!Regex.IsMatch(id, @"^[1-9][0-9]*$") || doc.Difficulties.Any(d => d.Id == id)) throw new ArgumentException(Tr("难度编号必须是未使用的正整数。"));
        string nl = doc.Text.Contains("\r\n") ? "\r\n" : "\n";
        return doc.Text + nl + $"&lv_{id}=" + nl + $"&inote_{id}=" + body + nl;
    }

    public static string RemoveDifficulty(SimaiDocument doc, SimaiDifficulty chart)
    {
        if (doc.Difficulties.Count == 1) throw new InvalidOperationException(Tr("请保留至少一个难度。"));
        string key = chart.Id;
        string rest = doc.Text.Remove(chart.BodySpan.Start, chart.BodySpan.Length).Insert(chart.BodySpan.Start, "\n");
        var fields = Regex.Matches(doc.MajdataAlpha ? AlphaSyntax.HeaderView(rest, headersOnly: true) : rest,
            @"(?im)^[ \t]*&(?:inote|lv|des)_" + key + @"[ \t]*=[^\r\n]*\r?\n?");
        foreach (var field in fields.Reverse()) rest = rest.Remove(field.Index, field.Length);
        return rest;
    }
}
