// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>A step is one geometric part. Shared timings belong to the last part of the group.</summary>
public sealed record SlideStep(int Branch, int Index, int Start, string Shape, int Turn, int End, int Offset, int Length, string Suffix);

public static class SlideEditing
{
    private static bool OrdinaryStar(string token) => char.IsAsciiDigit(token[0]) && token.IndexOfAny(['?', '!', '@', 'm', '~', 'd', 'K', 'P', 'Q', 'r']) < 0;

    // Only visual placement and moves may attach to a head. A literal slash in
    // imported or typed Simai always means two independent presses.
    public static (SimaiNote Head, Placement Replacement)? MatchHead(SimaiDifficulty chart, Placement slide)
    {
        if (!OrdinaryStar(slide.Token) || !Notation.PathParts().IsMatch(slide.Token)) return null;
        var head = chart.Notes.FirstOrDefault(n => Notation.IsSlide(n) && n.Token[0] == slide.Token[0] &&
            n.Stream == slide.Stream && n.Stagger == slide.Stagger && n.SlotBeat == slide.Beat && OrdinaryStar(n.Token));
        return head == null ? null : (head, head.At(AppendBranches(head.Token, slide.Token)));
    }

    internal static string AppendBranches(string head, string added)
    {
        // The shared button inherits Break/EX. Keep each path's own break suffix,
        // wait and segment timings verbatim, including any existing branches.
        var flags = Notation.Flags(added) & (NoteFlags.Break | NoteFlags.Ex);
        return Notation.SetFlags(head, flags) + "*" + added[Notation.PathParts().Match(added).Index..];
    }

    // Resolve all destinations before editing. A head moving out of a slot
    // cannot receive a branch from a note moving into the vacated slot.
    public static (SimaiNote[] Remove, Placement[] Insert)? MergeMovedHeads(
        SimaiDifficulty chart, SimaiNote[] notes, Placement[] moves)
    {
        if (notes.Length != moves.Length) throw new ArgumentException("Expected one destination per note.", nameof(moves));
        var arrivals = new Dictionary<(int Stream, Beat Beat, int Stagger, char Key), List<int>>();
        var departing = new HashSet<string>();
        for (int i = 0; i < notes.Length; i++)
        {
            var n = notes[i];
            var p = moves[i];
            if (!Notation.IsSlide(n) || n.SlotBeat == p.Beat && n.Stagger == p.Stagger && n.Token[0] == p.Token[0]) continue;
            departing.Add(n.Id);
            if (!OrdinaryStar(n.Token) || !OrdinaryStar(p.Token)) continue;
            var target = (p.Stream, p.Beat, p.Stagger, p.Token[0]);
            if (!arrivals.TryGetValue(target, out var indices)) arrivals[target] = indices = [];
            indices.Add(i);
        }
        if (arrivals.Count == 0) return null;

        var stationary = new Dictionary<(int, Beat, int, char), SimaiNote>();
        foreach (var n in chart.Notes)
        {
            if (!Notation.IsSlide(n) || departing.Contains(n.Id)) continue;
            var key = (n.Stream, n.SlotBeat, n.Stagger, n.Token[0]);
            if (arrivals.ContainsKey(key) && OrdinaryStar(n.Token)) stationary.TryAdd(key, n);
        }
        var remove = notes.ToList();
        var insert = moves.ToList();
        var absorbed = new HashSet<int>();
        var selected = notes.Select((n, i) => (n.Id, i)).ToDictionary(x => x.Id, x => x.i);
        foreach (var (target, indices) in arrivals)
        {
            int anchor = indices[0];
            if (stationary.TryGetValue(target, out var existing) && !selected.TryGetValue(existing.Id, out anchor))
            {
                anchor = insert.Count;
                remove.Add(existing);
                insert.Add(existing.Position());
            }
            // Explicit stacks moved as a group retain their separate presses.
            foreach (int i in indices.DistinctBy(i => (notes[i].SlotBeat, notes[i].Stagger, notes[i].Token[0])))
            {
                if (i == anchor) continue;
                insert[anchor] = insert[anchor] with { Token = AppendBranches(insert[anchor].Token, moves[i].Token) };
                absorbed.Add(i);
            }
        }
        return absorbed.Count == 0 ? null : (remove.ToArray(), insert.Where((_, i) => !absorbed.Contains(i)).ToArray());
    }

    public static IReadOnlyList<SlideStep> Steps(string token)
    {
        List<SlideStep> steps = [];
        int branch = 0, offset = 0;
        foreach (var text in token.Split('*'))
        {
            int start = token[0] - '0';
            var matches = Notation.PathParts().Matches(text);
            for (int i = 0; i < matches.Count; i++)
            {
                var m = matches[i];
                int next = i + 1 == matches.Count ? text.Length : matches[i + 1].Index;
                int end = m.Value[^1] - '0';
                steps.Add(new(branch, i, start, m.Groups[1].Value, m.Value[0] == 'V' ? m.Value[1] - '0' : 0, end,
                    offset + m.Index, next - m.Index, text[(m.Index + m.Length)..next]));
                start = end;
            }
            offset += text.Length + 1;
            branch++;
        }
        return steps;
    }

    // A single wait belongs to the head even when all following paths have their own lengths.
    public static string Compose(int key, NoteFlags flags, IReadOnlyList<(string Path, Beat Length)> steps,
        decimal? waitSeconds = null, Beat? total = null)
    {
        if (steps.Count == 0) throw new ArgumentException(Tr("请至少绘制一段。"));
        if (key is < 1 or > 8 || waitSeconds < 0) throw new ArgumentException(Tr("请检查起点和等待时间。"));
        var text = new StringBuilder().Append(key);
        for (int i = 0; i < steps.Count; i++)
        {
            string path = steps[i].Path;
            var match = Notation.PathParts().Match(path);
            if (!match.Success || match.Value != path || path.Contains('w') ||
                path.Length != match.Groups[1].Length + (path[0] == 'V' ? 2 : 1))
                throw new ArgumentException(Tr("请选择可续接的星星路径。"));
            text.Append(path);
            if (total != null && i < steps.Count - 1) continue;
            var length = total ?? steps[i].Length;
            if (length.CompareTo(default) <= 0) throw new ArgumentException(Tr("时长必须大于零。"));
            var suffix = Notation.Length(length);
            if (waitSeconds.HasValue && (total != null || i == 0))
                suffix = "[" + Notation.Decimal(waitSeconds.Value) + "##" + suffix[1..];
            text.Append(suffix);
        }
        return Validate(Notation.SetFlags(text.ToString(), flags));
    }

    public static string Validate(string token)
    {
        foreach (var branch in Steps(token).GroupBy(s => s.Branch))
        {
            if (branch.Count() > 1 && branch.Any(s => s.Shape == "w"))
                throw new ArgumentException(Tr("Wifi 不能续接，请改用同头分支。"));
            int times = branch.Count(s => s.Suffix.Contains('['));
            if (times != branch.Count() && times != 1)
                throw new ArgumentException(Tr("连续星星需要逐段填写时长，或只在末段指定总时长。"));
            foreach (var part in branch)
                _ = Notation.Path(part.Start, part.Shape, part.End, part.Turn);
        }
        return token;
    }

    public static string Edit(string token, SlideStep step, string shape, int end, int turn, string suffix)
    {
        string part = Notation.Path(step.Start, shape, end, turn);
        if (!Regex.IsMatch(suffix, @"^(?:b?\[[0-9.:#]+\]b?)?$"))
            throw new ArgumentException(Tr("请填写时长，如 [8:3]。共用时长的中间段留空。"));
        string next = token.Remove(step.Offset, step.Length).Insert(step.Offset, part + suffix);
        return Validate(next);
    }

    public static string Trim(string token)
    {
        var steps = Steps(token);
        var last = steps.Last();
        if (last.Index == 0)
        {
            if (last.Branch == 0) throw new ArgumentException(Tr("只剩一段，请使用删除。"));
            return token[..token.LastIndexOf('*')];
        }
        string suffix = steps[^2].Suffix == "" ? last.Suffix : "";
        return Validate(token[..last.Offset] + suffix);
    }

    public static string Extend(SimaiNote n, bool branch, string shape, int end, Beat length, int turn = 0)
    {
        var parts = Steps(n.Token);
        var last = parts[^1];
        string path = Notation.Path(branch ? Notation.Key(n) : last.End, shape, end, turn);
        if (branch) return Validate(n.Token + "*" + path + Notation.Length(length));
        if (last.Index > 0 && parts[^2].Suffix == "")
            throw new ArgumentException(Tr("当前连续星星共用时长，请先按段分配时值。"));
        return Validate(n.Token + path + Notation.Length(length));
    }

    public static string? ConnectionIssue(IReadOnlyList<SimaiNote> selected)
    {
        if (selected.Count < 2 || selected.Any(n => n.Branches.Count != 1))
            return Tr("请选择至少两条没有分支的星星。");
        int? end = null;
        foreach (var note in selected.OrderBy(n => n.TimeSeconds))
        {
            if (end != null && Notation.Key(note) != end) return Tr("相邻两条星星的终点和起点需要相同。");
            foreach (var segment in note.Branches[0].Segments)
            {
                if (segment.Path.Contains('w')) return Tr("Wifi 不能续接，请改用同头分支。");
                if (Notation.PathParts().Count(segment.Path) > 1) return Tr("请选择逐段计时的星星。");
                end = segment.Path[^1] - '0';
            }
        }
        return null;
    }

    // Convert separate, sequential paths into one connected FESTiVAL slide. The first wait is kept.
    public static Placement Connect(IReadOnlyList<SimaiNote> selected, TempoMap tempo)
    {
        if (ConnectionIssue(selected) is { } issue) throw new ArgumentException(issue);
        var notes = selected.OrderBy(n => n.TimeSeconds).ToArray();
        var first = notes[0];
        var head = first.Token[..Notation.PathParts().Match(first.Token).Index];
        var output = new StringBuilder(head);
        bool firstSegment = true;
        foreach (var n in notes)
        {
            foreach (var s in n.Branches[0].Segments)
            {
                output.Append(s.Path);
                if (firstSegment)
                {
                    output.Append('[').Append(Notation.Decimal(n.Branches[0].WaitSeconds)).Append("##")
                        .Append(Notation.Decimal(s.Duration.Seconds)).Append(']');
                    firstSegment = false;
                }
                else output.Append(Notation.Length(Notation.Beats(s.Duration.Seconds * tempo.BpmAt(first.Beat) / 60)));
            }
        }
        if (notes.Any(n => Notation.Flags(n.Token).HasFlag(NoteFlags.SlideBreak))) output.Append('b');
        return first.At(Validate(output.ToString()));
    }
}
