// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using MaiForge.Core;

namespace MaiForge.Simai;

/// <summary>All positions are indices into the original UTF-16 text, including inside overlays.</summary>
internal static partial class AlphaSyntax
{
    internal static int LineEnd(string text, int start, int end)
    {
        int length = text.AsSpan(start, end - start).IndexOfAny('\r', '\n');
        return length < 0 ? end : start + length;
    }

    internal static bool Command(string text, int i, int end)
    {
        if (i + 1 >= end || text[i] != '<' || !char.IsAsciiLetter(text[i + 1])) return false;
        // A TouchSlide may use an arc followed by a named end point, e.g. 1<B3.
        return text[i + 1] is not (>= 'A' and <= 'E') ||
            i + 2 < end && (char.IsAsciiLetter(text[i + 2]) || text[i + 2] == '*');
    }

    internal static int Close(string text, int start, int end)
    {
        int close = Alpha.AlphaCommandBoundary.FindClose(text, start);
        return close < end ? close : -1;
    }

    internal static int BlockEnd(string text, int open, int end)
    {
        int close = text.IndexOf("*|", open + 2, end - open - 2, StringComparison.Ordinal);
        return close < 0 ? -1 : close + 2;
    }

    internal static int OverlayEnd(string text, int start, int end, bool block)
    {
        for (int i = start; i < end; i++)
        {
            if (!block && text[i] is '\r' or '\n') return i;
            if (i + 1 < end && text[i] == '|' && text[i + 1] == '|')
            {
                int next = LineEnd(text, i, end);
                if (!block) return next;
                i = next - 1;
            }
            else if (i + 1 < end && text[i] == '|' && text[i + 1] == '*')
            {
                int next = BlockEnd(text, i, end);
                if (next < 0) return -1;
                i = next - 1;
            }
            else if (Command(text, i, end))
            {
                int close = Close(text, i, end);
                if (close < 0) return -1;
                i = close;
            }
            else if (block && i + 1 < end && text[i] == '*' && text[i + 1] == '@') return i;
        }
        return block ? -1 : end;
    }

    // Mask only syntax that can span physical lines. This prevents a subtitle
    // that looks like a header from becoming a new difficulty or metadata field.
    internal static string HeaderView(string text, bool body = false)
    {
        if (!text.Contains('<') && !text.Contains("|*")) return text;
        char[]? masked = null;
        bool inBody = body;
        for (int i = 0; i < text.Length; ++i)
        {
            if (!body && (i == 0 || text[i - 1] is '\r' or '\n'))
            {
                while (i < text.Length && text[i] is ' ' or '\t') i++;
                if (i == text.Length) break;
                if (text[i] == '&')
                    inBody = text.AsSpan(i + 1).TrimStart().StartsWith("inote_", StringComparison.OrdinalIgnoreCase);
                if (!inBody) { i = LineEnd(text, i, text.Length); continue; }
            }
            if (i + 1 >= text.Length) break;
            if (text[i] == '|' && text[i + 1] == '|') { i = LineEnd(text, i, text.Length) - 1; continue; }
            int stop;
            if (Command(text, i, text.Length)) stop = Close(text, i, text.Length) + 1;
            else if (text[i] == '|' && text[i + 1] == '*') stop = BlockEnd(text, i, text.Length);
            else continue;
            if (stop <= i) continue;
            masked ??= text.ToCharArray();
            for (int k = i; k < stop; k++)
                if (text[k] is not ('\r' or '\n')) masked[k] = '_';
            i = stop - 1;
        }
        return masked == null ? text : new string(masked);
    }

    [GeneratedRegex(@"(?im)^[ \t]*&inote_[0-9]+\s*=")]
    private static partial Regex BodyStart();

    [GeneratedRegex(@"<([a-zA-Z][a-zA-Z0-9_]*)\*|\|\*|@(?:\{|\*|[0-9]+/|[a-fA-F0-9]{6}\b|NULL\b|start\b|end\b)|(?<!\w)(?:X(?:[ABDE][1-8]|C)(?!\w)|[1-8]d|(?:[1-8]|[ABDE][1-8]|C)[^,\s/]*?(?:[ABCPQ][0-9]+K|K[1-8ABCDE]|[PQ][0-9]|rp|rq|~\[|<<|>>|[-<>][ABDE]))|(?:[ABDE][1-8]|C)[!?]?[-<>pqV]|[1-8][!?bxm]*[-<>]?[1-8]d")]
    private static partial Regex Extension();

    internal static bool Detect(string text)
    {
        bool active = false;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var part = line.TrimStart();
            if (part.StartsWith("&"))
            {
                active = BodyStart().IsMatch(part);
                if (!active) continue;
                part = part[(part.IndexOf('=') + 1)..];
            }
            if (!active) continue;
            int comment = part.IndexOf("||");
            if (Extension().IsMatch(comment < 0 ? part : part[..comment])) return true;
        }
        return false;
    }

    private const string Pad = @"(?:[1-8]d?|[ABDE][1-8]|C[12]?)";
    private const string Length = @"\[(?:[0-9.]*#{1,2})?(?:\d+:\d+|#?\d+(?:\.\d+)?)\]";
    // Preserve an extended branch as one source unit. Authoritative path
    // evaluation (including a mixed SlideCode chain) belongs to the player.
    private const string Segment = @"(?:(?:rp|rq|<<|>>|pp|qq|[-<>pqvszw^]|V[1-8C])" + Pad +
        @"|(?:[AB][1-8]+|C|[PQ][0-9]+)*K" + Pad + @")";
    private const string Branch = @"(?:" + Segment + @"+[mb]*" + Length + @"[mb]*)+";
    [GeneratedRegex("^" + Pad + @"[bhfxm!?@$]*" + Branch + @"(?:\*" + Branch + @")*$", RegexOptions.NonBacktracking)]
    private static partial Regex ExtendedNote();
    [GeneratedRegex(@"^X(?:[ABDE][1-8]|C)(?:" + Length + ")?$")]
    private static partial Regex Noise();
    [GeneratedRegex("^" + Pad + @"[bhfxm!?@$]*(?:" + Length + @")?~\[(?:[^\[\]\r\n]+|" + Length + @")+\][bxfm]*$", RegexOptions.NonBacktracking)]
    private static partial Regex Inherited();
    [GeneratedRegex("^" + Pad + @"[bxfm]*h[bxfm]*" + Length + @"[bxfm]+$")]
    private static partial Regex PostfixHold();

    internal static string? ExtraKind(string token)
    {
        if (Noise().IsMatch(token)) return "NOISE";
        if (Inherited().IsMatch(token) || PostfixHold().IsMatch(token)) return "EXTENDED";
        if (char.IsAsciiLetter(token[0]) || token.Any(c => c is 'd' or 'm' or 'r' or >= 'A' and <= 'E' or 'K' or 'P' or 'Q')
            || token.Contains("<<") || token.Contains(">>"))
            return ExtendedNote().IsMatch(token) ? "EXTENDED" : null;
        return null;
    }

    [GeneratedRegex(@"^(?:[1-9]\d*\s*/\s*[1-9]\d*|[a-f0-9]{6}|NULL|start|end)$", RegexOptions.IgnoreCase)]
    internal static partial Regex Directive();
}
