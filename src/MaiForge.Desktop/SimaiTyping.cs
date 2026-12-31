// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using AvaloniaEdit.Document;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;

namespace MaiForge.Desktop;

// Cache the lexical state entering each line, independent of whether the chart parses yet.
internal sealed class SimaiTyping
{
    internal readonly record struct State(bool Block = false, bool Line = false, bool Quote = false,
        bool Command = false, bool Path = false, char Previous = '\0', bool Escape = false,
        bool Media = false, char ClosingQuote = '"', bool Image = false)
    {
        internal bool Literal => Block || Line || Quote || Path || Image;
    }

    private readonly List<State> _lines = [default];
    private bool _alpha;

    internal SimaiTyping(TextDocument document)
    {
        document.Changing += (_, e) =>
        {
            int line = document.GetLineByOffset(e.Offset).LineNumber;
            if (_lines.Count > line) _lines.RemoveRange(line, _lines.Count - line);
        };
    }

    internal State Before(TextDocument doc, int offset, bool alpha)
    {
        if (_alpha != alpha) { _lines.RemoveRange(1, _lines.Count - 1); _alpha = alpha; }
        var line = doc.GetLineByOffset(offset);
        if (alpha)
        {
            while (_lines.Count < line.LineNumber)
            {
                var previous = doc.GetLineByNumber(_lines.Count);
                _lines.Add(Scan(doc.GetText(previous.Offset, previous.TotalLength), _lines[^1], true, false).After);
            }
        }
        return Scan(doc.GetText(line.Offset, offset - line.Offset), alpha ? _lines[line.LineNumber - 1] : default, alpha, false).After;
    }

    internal static (string Text, State After) Scan(string input, State state, bool alpha, bool convert)
    {
        char[]? changed = null;
        var (block, comment, quote, command, path, prev, escape, media, closing, image) = state;
        int open = -1;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (ch is '\r' or '\n')
            {
                comment = escape = image = false;
                if (!quote) command = path = media = false;
                prev = '\0';
                continue;
            }
            if (comment) continue;
            if (image)
            {
                if (ch is '[' or '【' or '［' or ']' or '】' or '］') image = false;
                else { prev = ch; continue; }
            }
            if (block)
            {
                if (prev == '*' && ch == '|') { block = false; prev = '\0'; }
                else prev = ch;
                continue;
            }
            if (quote)
            {
                if (convert && !escape && ch != '"' && (ch == closing || input.Length == 1 && ch is '”' or '＂'))
                    (changed ??= input.ToCharArray())[i] = ch = '"';
                if (!escape && ch == '"') quote = false;
                escape = !escape && ch == '\\';
                prev = ch;
                continue;
            }
            if (convert && (!path || ch is '）' or '＞' or '＂' or '“'))
            {
                char ascii = ch switch
                {
                    >= '！' and <= '～' => (char)(ch - 0xfee0),
                    '“' when command => '"',
                    '【' => '[', '】' => ']', '、' => ',', '。' => '.', '　' => ' ', _ => ch
                };
                if (ascii != ch) (changed ??= input.ToCharArray())[i] = ch = ascii;
            }
            if (command)
            {
                if (ch == '>') command = path = media = false;
                else if (ch == '"')
                {
                    quote = true;
                    closing = input[i] == '“' ? '”' : input[i];
                }
                else if (path && ch is ',' or ')') path = false;
                else if (media && ch == ',') { path = true; media = false; }
                else if (ch == '*' && open >= 0)
                {
                    ReadOnlySpan<char> name = changed == null ? input.AsSpan(open + 1, i - open - 1) :
                        changed.AsSpan(open + 1, i - open - 1);
                    media = name.Equals("AUDIO", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("PVOVERLAY", StringComparison.OrdinalIgnoreCase);
                }
                // A '<' followed by a key is an arc, not an Alpha command.
                else if (prev == '<' && !char.IsAsciiLetter(ch)) command = false;
            }
            else if (prev == '|' && ch == '|') comment = true;
            else if (alpha && prev == '~' && ch == '[') image = true;
            else if (alpha && prev == '|' && ch == '*') { block = true; ch = '\0'; }
            else if (alpha && ch == '<' && (prev is '\0' or ',' or '，' or '}' or ')' or '>' or '*' || char.IsWhiteSpace(prev)))
            {
                command = true;
                open = i;
            }
            prev = ch;
        }
        return (changed == null ? input : new string(changed), new(block, comment, quote, command, path, prev, escape, media, closing, image));
    }

    internal record Suggestion(string Text, string Detail, string Insert, int Select = 0);
    internal record Suggestions(int Start, int Length, List<Suggestion> Items);
    private static readonly string[] Durations = ["4:1", "8:1", "16:1", "8:3", "16:3", "2:1", "1:1", "384:1"];
    private static readonly string[] Divisions = ["4", "8", "16", "12", "24", "32", "48", "64", "96", "192", "384"];

    internal static Suggestions? Suggest(string before, int offset, char next, State state, bool alpha,
        decimal bpm, string grid, Func<string, string> caption)
    {
        if (state.Literal || before.Length == 0) return null;
        List<Suggestion> items = [];
        int start = before.LastIndexOfAny(['[', '{', '(', '<', ']', '}', ')', '>', ',', '/', '\n', '\r']);
        if (alpha && state.Command)
        {
            start = before.LastIndexOf('<');
            if (start < 0) return null;
            string typed = before[(start + 1)..];
            if (char.IsAsciiLetter(next) || next == '_') return null;
            if (typed.Contains('*'))
            {
                var name = typed.Split('*')[0].ToUpperInvariant();
                if (!AlphaCommandGrammar.TryFind(name, out _)) return null;
                foreach (var sample in AlphaCommandExamples.Examples(name).Split(" / "))
                    if (sample.StartsWith("<" + typed, StringComparison.OrdinalIgnoreCase))
                        items.Add(new(sample, caption(name), sample));
            }
            else
            {
                foreach (var c in AlphaCommandGrammar.Commands.Where(c => c.name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                             .OrderBy(c => c.name.Length).ThenBy(c => c.name).Take(10))
                {
                    string sample = AlphaCommandExamples.Examples(c.name).Split(" / ")[0];
                    if (!sample.StartsWith('<')) continue;
                    bool existing = next == '*';
                    items.Add(new(c.name, caption(c.name), existing ? "<" + c.name : sample,
                        existing ? 0 : Math.Max(0, sample.Length - c.name.Length - 3)));
                }
            }
            return Finish(start, '>');
        }
        // Complete only after a recognizable head or endpoint. A bare key remains a Tap.
        if (next is not ('[' or ']' or '*' or ':' or '#' or 'b' or 'x') && (next < '0' || next > '9'))
        {
            int split = before.LastIndexOfAny([',', '/', '\n', '\r', ' ', '}', ')', (char)96]);
            string token = before[(split + 1)..];
            if (token.Length >= 2 && (token[0] is >= '1' and <= '8' or >= 'A' and <= 'E'))
            {
                bool slide = token[^1] is >= '1' and <= '8' && "-<>^vpqszw".Contains(token[^2]) ||
                    token.Length >= 4 && token[^3] == 'V' && char.IsAsciiDigit(token[^2]) && char.IsAsciiDigit(token[^1]);
                if (slide || token.EndsWith('h'))
                {
                    var options = Suggest(before + "[", offset + 1, '\0', default, false, bpm, grid, caption);
                    if (options != null)
                        return new(offset, 0, options.Items.Select(v => new Suggestion("[" + v.Text + "]", v.Detail, "[" + v.Insert)).ToList());
                }
                if (token.EndsWith("]*", StringComparison.Ordinal) && token[0] is >= '1' and <= '8')
                {
                    int head = token[0] - '0';
                    int bracket = token.LastIndexOf('[');
                    string duration = bracket > 0 ? token[bracket..^1] : "[4:1]";
                    foreach (var (shape, delta) in new[] { ("-", 4), (">", 3), ("<", -3), ("p", 4), ("q", 4), ("w", 4) })
                    {
                        string branch = Notation.Path(head, shape, Notation.Wrap(head + delta)) + duration;
                        items.Add(new(branch, "Slide", branch));
                    }
                    return new(offset, 0, items);
                }
            }
        }
        if (start < 0 || before[start] is not ('(' or '{' or '[')) return null;
        char open = before[start], close = open switch { '(' => ')', '{' => '}', _ => ']' };
        if (next != close && next is ':' or '#' or '.') return null;
        string prefix = before[(start + 1)..];
        if (prefix.Length > 24 || prefix.Any(c => !char.IsAsciiDigit(c) && c is not (':' or '.' or '#'))) return null;
        if (open == '[' && start > 0 && before[start - 1] == '~') return null;
        var values = new List<string>();
        if (open == '(') values.Add(bpm.ToString("0.######", CultureInfo.InvariantCulture));
        else if (open == '{') { values.Add(grid.Trim('{', '}')); values.AddRange(Divisions); }
        else
        {
            int bracket = start;
            for (int i = 0; i < 5 && bracket > 0; i++)
            {
                int end = before.LastIndexOf(']', bracket - 1);
                if (end < 1 || (bracket = before.LastIndexOf('[', end - 1)) < 0) break;
                string prior = before[(bracket + 1)..end];
                if (Ratio(prior, out _)) values.Add(prior);
            }
            values.AddRange(Durations);
            if (int.TryParse(prefix.TrimEnd(':'), out int division) && division > 0)
                foreach (int n in new[] { 1, 2, 3, 4 }) values.Add($"{division}:{n}");
        }
        string timing = "";
        int separator = prefix.LastIndexOf('#');
        if (open == '[' && separator > 0)
        {
            timing = prefix[..(separator + 1)];
            prefix = prefix[(separator + 1)..];
        }
        foreach (var value in values.Distinct())
        {
            if (value.Length == 0 || !value.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string detail = "";
            if (open == '[' && timing.Length == 0 && Ratio(value, out decimal beats))
                detail = $"{beats:0.###} ♩   ·   {beats * 60000 / bpm:0.##} ms";
            else if (open == '(') detail = "BPM";
            items.Add(new(timing + value, detail, timing + value + close));
        }
        return Finish(start + 1, close);

        Suggestions? Finish(int index, char closing) => items.Count == 0 ? null :
            new(offset - before.Length + index, before.Length - index + (next == closing ? 1 : 0), items);
        static bool Ratio(string text, out decimal result)
        {
            result = 0;
            int at = text.IndexOf(':');
            if (at <= 0 || !int.TryParse(text.AsSpan(0, at), out int d) || d <= 0 ||
                !int.TryParse(text.AsSpan(at + 1), out int count) || count <= 0) return false;
            result = 4m * count / d;
            return true;
        }
    }
}
