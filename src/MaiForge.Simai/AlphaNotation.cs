// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;

namespace MaiForge.Simai;

public static class AlphaNotation
{
    public sealed record Step(int Offset, int Length, AlphaPathStep Data, int Branch)
    {
        // Keep the preview and committed path in sync, including default pivots and new SlideCode nodes.
        public string PathSymbol(string shape, string? via = null, string? end = null, string? nodes = null)
        {
            var p = Data;
            string symbol = shape == "SC" ? (nodes ?? (p.Shape == "SC" ? NodeText(p) : "C")) + "K" : shape;
            if (shape is "V" or "P" or "Q") symbol += via ?? (p.Via == "" ? (shape == "V" ? "3" : "0") : p.Via);
            if (shape == "V" && p.MiddleSkin.Length != 0) symbol += "~[" + p.MiddleSkin + "]";
            return symbol + (end ?? p.End);
        }

        public string Rewrite(string token, string? shape = null, string? via = null, string? end = null,
            string? time = null, string? modifiers = null, string? nodes = null, string? skin = null)
        {
            var p = Data;
            // Both [4:1]b and b[4:1] are legal. Retain the source split, including in shared-head paths.
            int flags = Offset + Length - p.Modifiers.Length - p.Duration.Length;
            var tail = token.AsSpan(flags, Offset + Length - flags);
            int split = p.Duration.Length == 0 ? p.Modifiers.Length : tail.IndexOf(p.Duration, StringComparison.Ordinal);
            if (split < 0 || split > p.Modifiers.Length) throw new FormatException(token);
            if (shape == null && via == null && end == null && nodes == null && skin == null && modifiers == null)
                return time == null ? token : token.Remove(flags + split, p.Duration.Length).Insert(flags + split, time);
            string symbol = PathSymbol(shape ?? p.Shape, via, end, nodes);
            skin ??= p.Skin;
            if (skin.Length != 0) symbol += "~[" + skin + "]";
            if (modifiers == null || modifiers == p.Modifiers)
                symbol += p.Modifiers[..split] + (time ?? p.Duration) + p.Modifiers[split..];
            else
                symbol += modifiers + (time ?? p.Duration);
            return token.Remove(Offset, Length).Insert(Offset, symbol);
        }
    }
    public static string NodeText(AlphaPathStep step)
    {
        if (step.Shape != "SC" || !SlideCodeParser.TryParse(step.Code, out var code, out _)) return "";
        return step.Code[code.instructions[0].length..code.instructions[^1].offset];
    }
    public static IEnumerable<Step> Steps(SimaiNote n)
    {
        string text = n.Token;
        int offset = 0, branch = 0;
        IEnumerable<SlideBranch> branches = n.Branches;
        if (n.Decoration?.Carrier is { } carrier && SlidePathParser.TryTakeTrajectoryBorrow(text, out var borrowed, out _))
        {
            offset = text.IndexOf("~[" + borrowed + "]", StringComparison.Ordinal) + 2;
            branches = [carrier];
        }
        if (!SlidePathParser.TryReadPosition(text, offset, out _, out offset)) yield break;
        foreach (var path in branches)
        {
            if (branch != 0) offset++;
            while (offset < text.Length && "bfmx!?@$".Contains(text[offset])) offset++;
            foreach (var step in path.Segments.SelectMany(x => x.Steps))
            {
                int length = step.Shape == "SC" ? NodeText(step).Length + 1 : step.Shape.Length + step.Via.Length;
                if (step.MiddleSkin.Length != 0 && step.Shape == "V") length += step.MiddleSkin.Length + 3;
                if (!SlidePathParser.TryReadPosition(text, offset + length, out _, out var after)) throw new FormatException(text);
                after += step.Modifiers.Length + step.Duration.Length;
                if (after > text.Length) throw new FormatException(text);
                yield return new(offset, after - offset, step, branch);
                offset = after;
            }
            branch++;
        }
    }

    public static string Attachment(string token, string previous, string value)
    {
        if (previous.Length > 0)
        {
            string prior = "~[" + previous + "]";
            int offset = token.IndexOf(prior, StringComparison.Ordinal);
            if (offset < 0) throw new ArgumentException(previous);
            return token.Remove(offset, prior.Length).Insert(offset, value == "" ? "" : "~[" + value + "]");
        }
        return value == "" ? token : token.Insert(Notation.HeadSize(token), "~[" + value + "]");
    }

    public static string ToggleHead(string token, char flag)
    {
        return Notation.PreserveAttachments(token, t =>
        {
            int start = Notation.HeadSize(t), end = start;
            while (end < t.Length && "hbfmx$!?@\uE000".Contains(t[end])) end++;
            string head = t[start..end];
            return t[..start] + (head.Contains(flag) ? head.Replace(flag.ToString(), "") : head + flag) + t[end..];
        });
    }
}
