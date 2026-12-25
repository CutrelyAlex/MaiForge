// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;

namespace MaiForge.Simai;

/// <summary>A step is one geometric part. Shared timings belong to the last part of the group.</summary>
public sealed record SlideStep(int Branch, int Index, int Start, string Shape, int Turn, int End, int Offset, int Length, string Suffix);

public static class SlideEditing
{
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

    public static string Validate(string token)
    {
        foreach (var branch in Steps(token).GroupBy(s => s.Branch))
        {
            if (branch.Count() > 1 && branch.Any(s => s.Shape == "w"))
                throw new ArgumentException("Wifi 不能续接，请改用同头分支。");
            int times = branch.Count(s => s.Suffix.Contains('['));
            if (times != branch.Count() && times != 1)
                throw new ArgumentException("连续星星需要逐段填写时长，或只在末段指定总时长。");
            foreach (var part in branch)
                _ = Notation.Path(part.Start, part.Shape, part.End, part.Turn);
        }
        return token;
    }

    public static string Edit(string token, SlideStep step, string shape, int end, int turn, string suffix)
    {
        string part = Notation.Path(step.Start, shape, end, turn);
        if (!Regex.IsMatch(suffix, @"^(?:b?\[[0-9.:#]+\]b?)?$"))
            throw new ArgumentException("请填写时长，如 [8:3]。共用时长的中间段留空。");
        string next = token.Remove(step.Offset, step.Length).Insert(step.Offset, part + suffix);
        return Validate(next);
    }

    public static string Trim(string token)
    {
        var steps = Steps(token);
        var last = steps.Last();
        if (last.Index == 0)
        {
            if (last.Branch == 0) throw new ArgumentException("只剩一段，请使用删除。");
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
            throw new ArgumentException("当前连续星星共用时长，请先按段分配时值。");
        return Validate(n.Token + path + Notation.Length(length));
    }

    // Convert separate, sequential paths into one connected FESTiVAL slide. The first wait is kept.
    public static Placement Connect(IReadOnlyList<SimaiNote> selected, TempoMap tempo)
    {
        var notes = selected.OrderBy(n => n.TimeSeconds).ToArray();
        if (notes.Length < 2 || notes.Any(n => n.Branches.Count != 1))
            throw new ArgumentException("请选择至少两条首尾相接、没有分支的星星。");
        var first = notes[0];
        int key = Notation.Key(first);
        var head = first.Token[..Notation.PathParts().Match(first.Token).Index];
        var output = new StringBuilder(head);
        bool firstSegment = true;
        foreach (var n in notes)
        {
            if (Notation.Key(n) != key) throw new ArgumentException("相邻两条星星的终点和起点需要相同。");
            foreach (var s in n.Branches[0].Segments)
            {
                if (Notation.PathParts().Matches(s.Path).Count > 1)
                    throw new ArgumentException("请选择逐段计时的星星。");
                key = s.Path[^1] - '0';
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
