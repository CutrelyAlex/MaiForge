// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Source-preserving path operations. A branch is a chain, never an
/// arbitrary tree. Every action returns a single replacement for the editor.</summary>
public sealed class SlideStructure
{
    public SimaiNote Note { get; }
    public AlphaNotation.Step[] Parts { get; }
    public bool Extended { get; }
    public string Token => Note.Token;
    public int Count => Parts.Length;
    public int Branch(int i) => Parts[i].Branch;
    public int First(int i) => Array.FindIndex(Parts, p => p.Branch == Branch(i));
    public int Last(int i) => Array.FindLastIndex(Parts, p => p.Branch == Branch(i));
    public int Owner(int i) => Array.FindIndex(Parts, i, p => p.Data.Duration.Length > 0);
    public SlideBranch Path(int i) => Note.Decoration?.Carrier ?? Note.Branches[Branch(i)];
    public SlideSegment Timing(int i) => Path(i).Segments[Parts[First(i)..i].Count(p => p.Data.Duration.Length > 0)];
    public bool Shared(int i) => First(i) != Last(i) && Path(i).Segments.Count == 1;
    private int End(int i) => Parts[i].Offset + Parts[i].Length;

    public SlideStructure(SimaiNote note)
    {
        Note = note;
        Extended = note.Decoration != null;
        Parts = Extended ? AlphaNotation.Steps(note).ToArray() : SlideEditing.Steps(Token).Select(p =>
        {
            int open = p.Suffix.IndexOf('['), close = p.Suffix.IndexOf(']');
            string duration = open < 0 ? "" : p.Suffix[open..(close + 1)];
            var data = new AlphaPathStep(p.Start.ToString(), p.Shape, p.Turn == 0 ? "" : p.Turn.ToString(),
                p.End.ToString(), "", "", Duration: duration, Modifiers: open < 0 ? p.Suffix : p.Suffix.Replace(duration, ""));
            return new AlphaNotation.Step(p.Offset, p.Length, data, p.Branch);
        }).ToArray();
        if (Count == 0 || Parts.Any(p => p.Offset < 0 || p.Offset + p.Length > Token.Length) ||
            Enumerable.Range(0, Count).Any(i => Owner(i) < 0 || Branch(Owner(i)) != Branch(i)))
            throw new FormatException(Tr("请在 Simai 中编辑。"));
    }

    private string Check(string value)
    {
        if (!Extended) return SlideEditing.Validate(value);
        if (!NoteSlotParser.TrySplit(value, out var entries, out var error) || entries.Count == 0)
            throw new ArgumentException(error);
        foreach (var entry in entries)
        {
            if (!NoteExpressionParser.TryParse(entry.text, out var note, out error))
                throw new ArgumentException(error);
            if (Note.Carrier ? note.trajectory == null : note.kind != NoteExpressionKind.Slide)
                throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        }
        return value;
    }

    public string Modify(int i, string? shape = null, string? via = null, string? end = null, string? nodes = null)
    {
        var part = Parts[i];
        var p = part.Data;
        if (!Extended)
        {
            var path = Notation.Path(int.Parse(p.Start), shape ?? p.Shape, int.Parse(end ?? p.End),
                int.TryParse(via ?? p.Via, out var turn) ? turn : 0);
            if (path[0] == 'V') via = path[1].ToString();
        }
        if (shape == "SC" && p.Shape != "SC") nodes = "C";
        return Check(part.Rewrite(Token, shape:shape, via:via, end:end, nodes:nodes));
    }

    public string SetOrigin(int i, string position)
    {
        if (i != First(i)) return Modify(i - 1, end:position);
        int start = Note.Carrier && SlidePathParser.TryTakeTrajectoryBorrow(Token, out string borrowed, out _)
            ? Token.IndexOf("~[" + borrowed + "]", StringComparison.Ordinal) + 2 : 0;
        return Check(Token.Remove(start, Parts[0].Data.Start.Length).Insert(start, position));
    }

    public string Retime(int i, decimal bpm, decimal? wait = null, decimal? duration = null, bool seconds = false,
        Beat? exactBeats = null)
    {
        i = Owner(wait.HasValue ? First(i) : i);
        var part = Parts[i];
        var text = part.Data.Duration[1..^1];
        int sep = text.IndexOf("##", StringComparison.Ordinal);
        string length = sep < 0 ? text : text[(sep + 2)..];
        bool first = i == Owner(First(i)) && !Note.Carrier;
        if (wait is { } w)
        {
            if (!first || w < 0) throw new ArgumentException(Tr("请检查等待和时长，星星时长必须大于 0。"));
            if (!length.Contains(':')) length = Notation.Decimal(Timing(i).Duration.Seconds);
            text = Notation.Decimal(w) + "##" + length;
        }
        else if (duration is { } d && d > 0)
        {
            if (seconds)
                text = (first ? Notation.Decimal(Path(i).WaitSeconds) + "##" : Extended ? "#" : "0##") + Notation.Decimal(d);
            else
            {
                // Preserve explicit waits and local BPM when editing a beat length.
                int hash = length.IndexOf('#');
                string prefix = hash <= 0 ? "" : length[..(hash + 1)];
                decimal local = prefix == "" ? bpm : decimal.Parse(prefix[..^1], System.Globalization.CultureInfo.InvariantCulture);
                string ratio = exactBeats is { } beats ? Notation.Ratio(beats) : Notation.Length(Notation.Beats(d * local / 60))[1..^1];
                text = (sep < 0 ? "" : text[..(sep + 2)]) + prefix + ratio;
            }
        }
        else throw new ArgumentException(Tr("请检查等待和时长，星星时长必须大于 0。"));
        return part.Rewrite(Token, time:"[" + text + "]");
    }

    // Keep the original shared duration (and trailing modifiers) on the final surviving part.
    public string? Remove(int i)
    {
        int last = Last(i), begin = Parts[i].Offset, end = End(last);
        if (i == First(i))
        {
            if (i == 0 && last + 1 == Count) return null;
            if (i == 0) end = Token.IndexOf('*', end) + 1;
            else begin = End(i - 1);
            return Check(Token.Remove(begin, end - begin));
        }
        if (Shared(i)) end -= Parts[last].Data.Duration.Length + Parts[last].Data.Modifiers.Length;
        return Check(Token.Remove(begin, end - begin));
    }

    public string Insert(int after, bool newBranch)
    {
        if (newBranch && Note.Carrier) throw new ArgumentException(Tr("请在 Simai 中编辑。"));
        var start = newBranch ? Parts[0].Data.Start : Parts[after].Data.End;
        string dest = start.Length == 1 && char.IsAsciiDigit(start[0]) ? Notation.Wrap(start[0] - '0' + 4).ToString() :
            start == "C" ? "A1" : "C";
        if (newBranch) return Check(Token.Insert(End(Count - 1), "*-" + dest + "[4:1]"));
        if (after < Last(after))
        {
            // Pick a legal intermediate key without changing the following endpoint.
            for (int step = 0; step < 8; ++step)
            {
                var key = Notation.Wrap((int.TryParse(dest, out var n) ? n : 1) + step);
                try
                {
                    if (Extended && Parts[after + 1].Data.End == key.ToString()) continue;
                    return Check(Token.Insert(End(after), "-" + key + (Shared(after) ? "" : "[4:1]")));
                }
                catch (ArgumentException) { }
            }
            throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        }
        int index = End(after);
        if (Shared(after)) index -= Parts[after].Data.Duration.Length + Parts[after].Data.Modifiers.Length;
        return Check(Token.Insert(index, "-" + dest + (Shared(after) ? "" : "[4:1]")));
    }

    // Move a complete suffix. Joining is only possible at a free tip or the shared head.
    public string Attach(int i, int parent)
    {
        if (Note.Carrier || parent < -1 || parent >= Count ||
            parent >= 0 && (Branch(parent) == Branch(i) || parent != Last(parent) || Shared(parent)) ||
            Shared(i) && (i != First(i) || parent >= 0))
            throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        if (parent < 0 && i == First(i)) return Token;
        int begin = Parts[i].Offset, end = End(Last(i));
        string suffix = Token[begin..end];
        if (i == First(i))
        {
            if (i > 0) begin = End(i - 1);
            else end = Token.IndexOf('*', end) + 1;
        }
        int target = End(parent < 0 ? Count - 1 : parent);
        if (target >= end) target -= end - begin;
        return Check(Token.Remove(begin, end - begin).Insert(target, (parent < 0 ? "*" : "") + suffix));
    }
}
