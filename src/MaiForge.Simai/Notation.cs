// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

[Flags]
public enum NoteFlags { None = 0, Break = 1, Ex = 2, Firework = 4, Star = 8, Headless = 16, SlideBreak = 32 }

public enum Transform { Clockwise, Counterclockwise, MirrorHorizontal, MirrorVertical, Reverse }

public static partial class Notation
{
    public static NoteFlags Modifiers(bool control, bool alt, NoteFlags locked) =>
        locked | (control ? NoteFlags.Break : 0) | (alt ? NoteFlags.Ex : 0);

    public static int Key(SimaiNote n) => n.Token[0] is >= '1' and <= '8' ? n.Token[0] - '0' : 0;
    public static string Zone(SimaiNote n) => n.Token[..HeadSize(n.Token)];
    public static bool IsSlide(SimaiNote n) => n.Branches.Count > 0;
    public static int HeadSize(string token) => token.Length > 1 &&
        (char.IsAsciiLetter(token[0]) && char.IsAsciiDigit(token[1]) || token[1] == 'd') ? 2 : 1;
    public static string Decimal(decimal value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
    public static string Length(Beat length) => $"[{length.Denominator * 4}:{length.Numerator}]";
    // A Simai ratio counts subdivisions of a whole note, while Beat counts quarters.
    public static string Ratio(Beat beats)
    {
        if (beats == default) return "4:0";
        var whole = new Beat(beats.Numerator, beats.Denominator * 4);
        return $"{whole.Denominator}:{whole.Numerator}";
    }

    public static bool TryRatio(string text, out Beat beats)
    {
        beats = default;
        int separator = text.IndexOf(':');
        if (separator <= 0 ||
            !int.TryParse(text.AsSpan(0, separator).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var division) ||
            !int.TryParse(text.AsSpan(separator + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
            division <= 0) return false;
        beats = new Beat(4L * count, division);
        return true;
    }
    public static Beat Beats(decimal value)
    {
        if (value is < 0 or > 10000) throw new ArgumentException(Tr("拍数应在 0 到 10000 之间。"));
        // Recover simple musical fractions after crossing the decimal seconds boundary.
        for (int i = 1; i <= 384; i++)
        {
            decimal rounded = Math.Round(value * i);
            if (Math.Abs(rounded / i - value) < 0.00000051m) return new Beat((long)rounded, i);
        }
        return new Beat((long)Math.Round(value * 100000), 100000);
    }
    public static int Wrap(int key) => ((key - 1) % 8 + 8) % 8 + 1;

    public static string[] Shapes { get; } = ["-", ">", "<", "^", "v", "p", "q", "pp", "qq", "s", "z", "w", "V"];

    public static string Path(int start, string shape, int end, int turn = 0)
    {
        int d = (end - start + 8) % 8;
        if (start is < 1 or > 8 || end is < 1 or > 8 || !Shapes.Contains(shape))
            throw new ArgumentException(Tr("请指定有效的起点、路径和终点。"));
        if (shape == "-" && d is < 2 or > 6)
            throw new ArgumentException(Tr("直线至少需要跨两个键位，请选择更远的终点。"));
        if (shape == "^" && d is 0 or 4 || shape == "v" && d == 4)
            throw new ArgumentException(Tr("该路径不能连接这两个键位。"));
        if (shape is "s" or "z" or "w" && d != 4)
            throw new ArgumentException(Fmt($"该路径需落到对侧 {Wrap(start + 4)} 号键。"));
        if (shape == "V")
        {
            if (turn == 0) turn = Wrap(start + (d <= 4 ? -2 : 2));
            if (!(turn == Wrap(start - 2) && d is >= 1 and <= 4 ||
                  turn == Wrap(start + 2) && d is >= 4 and <= 7))
                throw new ArgumentException(Tr("V 折点需相距两个键，终点在折点相反一侧。"));
            return $"V{turn}{end}";
        }
        return shape + end;
    }

    public static string WithoutAttachments(string token)
    {
        int depth = 0;
        var result = new StringBuilder(token.Length);
        for (int i = 0; i < token.Length; i++)
        {
            if (depth == 0 && token[i] == '~' && i + 1 < token.Length && token[i+1] == '[') { depth++; i++; }
            else if (depth == 0) result.Append(token[i]);
            else if (token[i] == ']') depth--;
            else if (token[i] == '[') depth++;
        }
        return result.ToString();
    }

    // Temporarily hide nested image names, radii and borrowed trajectories from modifier/path edits.
    public static string PreserveAttachments(string token, Func<string, string> transform)
    {
        if (!token.Contains("~[")) return transform(token);
        var pieces = new List<string>();
        var masked = new StringBuilder();
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] != '~' || i + 1 >= token.Length || token[i + 1] != '[') { masked.Append(token[i]); continue; }
            int start = i, depth = 1;
            i++;
            while (++i < token.Length)
            {
                if (token[i] == '[') depth++;
                if (token[i] == ']' && --depth == 0) break;
            }
            if (depth != 0) throw new FormatException(token);
            pieces.Add(token[start..(i + 1)]);
            masked.Append('\uE000');
        }
        int index = 0;
        var result = Regex.Replace(transform(masked.ToString()), "\uE000", _ => pieces[index++]);
        if (index != pieces.Count) throw new FormatException(token);
        return result;
    }

    public static NoteFlags Flags(string token)
    {
        if (token.Contains("~[")) token = WithoutAttachments(token);
        int index = HeadSize(token);
        while (index < token.Length && "hbfmx$!?@".Contains(token[index])) index++;
        var head = token[..index];
        return (head.Contains('b') ? NoteFlags.Break : 0)
             | (head.Contains('x') ? NoteFlags.Ex : 0)
             | (head.Contains('f') ? NoteFlags.Firework : 0)
             | (head.Contains('$') ? NoteFlags.Star : 0)
             | (head.IndexOfAny(['!', '?']) >= 0 ? NoteFlags.Headless : 0)
             | (token[index..].Contains('b') ? NoteFlags.SlideBreak : 0);
    }

    public static string SetFlags(string token, NoteFlags add, NoteFlags remove = NoteFlags.None)
    {
        if (token.Contains("~[")) return PreserveAttachments(token, t => SetFlags(t, add, remove));
        var size = HeadSize(token);
        int index = size;
        while (index < token.Length && "hbfmx$!?@\uE000".Contains(token[index])) index++;
        bool slide = index < token.Length && token[index] != '[';
        string head = token[size..index], rest = token[index..];
        bool touch = char.IsAsciiLetter(token[0]);
        foreach (var (flag, ch) in new[] { (NoteFlags.Break, 'b'), (NoteFlags.Ex, 'x'),
            (NoteFlags.Firework, 'f'), (NoteFlags.Star, '$'), (NoteFlags.Headless, '?') })
        {
            if (flag == NoteFlags.Firework && !touch || flag == NoteFlags.Headless && !slide ||
                flag == NoteFlags.Star && (touch || slide || head.Contains('h'))) continue;
            if (remove.HasFlag(flag))
            {
                head = head.Replace(ch.ToString(), "");
                if (flag == NoteFlags.Headless) head = head.Replace("!", "");
            }
            if (add.HasFlag(flag) && !head.Contains(ch))
            {
                if (flag == NoteFlags.Headless) head = head.Replace("!", "").Replace("@", "");
                head += ch;
            }
        }
        if (slide && ((add | remove) & NoteFlags.SlideBreak) != 0)
        {
            rest = rest.Replace("b", "");
            if (add.HasFlag(NoteFlags.SlideBreak)) rest = string.Join("*", rest.Split('*').Select(branch => branch + "b"));
        }
        return token[..size] + head + rest;
    }

    [GeneratedRegex(@"(pp|qq|[-<>^vVpqszw])([1-8]{1,2})")]
    public static partial Regex PathParts();

    public static string Map(SimaiNote note, Transform op, decimal bpm = 120)
    {
        if (note.Token.Contains("~["))
            return PreserveAttachments(note.Token, t => Map(note with { Token = t }, op, bpm));
        if (op == Transform.Reverse) return Reverse(note, bpm);
        bool mirror = op is Transform.MirrorHorizontal or Transform.MirrorVertical;
        int MapKey(int k, bool diagonal = false) => Wrap(op switch
        {
            Transform.Clockwise => k + 1, Transform.Counterclockwise => k - 1,
            Transform.MirrorHorizontal => (diagonal ? 10 : 9) - k,
            _ => (diagonal ? 6 : 5) - k
        });
        string token = note.Token;
        if (Key(note) == 0)
            return token[0] == 'C' ? token : $"{token[0]}{MapKey(token[1] - '0', token[0] is 'D' or 'E')}{token[2..]}";
        int origin = Key(note);
        string tail = string.Join("*", token[1..].Split('*').Select(branch =>
        {
            int k = origin;
            return PathParts().Replace(branch, m =>
            {
                var shape = m.Groups[1].Value;
                var digits = m.Groups[2].Value;
                if (shape is ">" or "<")
                {
                    bool invert = Top(k) != Top(MapKey(k)) ^ mirror;
                    if (invert) shape = SwitchDirection(shape);
                }
                else if (mirror) shape = SwitchDirection(shape);
                k = digits[^1] - '0';
                return shape + string.Concat(digits.Select(d => MapKey(d - '0')));
            });
        }));
        return MapKey(origin, note.IsDKey) + tail;
    }

    public static bool Top(int key) => key is 1 or 2 or 7 or 8;
    private static string SwitchDirection(string shape) => shape switch
    {
        "p" => "q", "q" => "p", "pp" => "qq", "qq" => "pp", "s" => "z", "z" => "s",
        "<" => ">", ">" => "<", _ => shape
    };

    private static string Reverse(SimaiNote note, decimal bpm)
    {
        if (!IsSlide(note)) return note.Token;
        if (note.Branches.Count > 1) throw new InvalidOperationException(Tr("请先拆分同头星，再反转单条路径。"));
        var steps = SlideEditing.Steps(note.Token);
        string flags = note.Token[1..steps[0].Offset];
        var output = new StringBuilder().Append(steps[^1].End).Append(flags);
        var branch = note.Branches[0];
        bool shared = branch.Segments.Count == 1;
        bool custom = !shared && steps[0].Suffix.Contains('#');
        for (int i = steps.Count - 1; i >= 0; --i)
        {
            var part = steps[i];
            string shape = part.Shape;
            if (shape is "p" or "q" or "pp" or "qq" || shape is ">" or "<" && Top(part.Start) == Top(part.End))
                shape = SwitchDirection(shape);
            output.Append(shape);
            if (part.Turn > 0) output.Append(part.Turn);
            output.Append(part.Start);
            if (shared) continue;
            if (steps.Count != branch.Segments.Count) throw new InvalidOperationException(Tr("分段时值不一致，不能反转。"));
            if (!custom) output.Append(part.Suffix.Replace("b", ""));
            else if (i == steps.Count - 1)
                output.Append('[').Append(Decimal(branch.WaitSeconds)).Append("##")
                    .Append(Decimal(branch.Segments[i].Duration.Seconds)).Append(']');
            else output.Append(Length(Beats(branch.Segments[i].Duration.Seconds * bpm / 60)));
        }
        if (shared) output.Append(steps[^1].Suffix);
        else if (Flags(note.Token).HasFlag(NoteFlags.SlideBreak)) output.Append('b');
        return output.ToString();
    }
}
