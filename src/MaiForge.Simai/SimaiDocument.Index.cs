// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public sealed record LibraryDifficulty(string Id, string? Level, string? Designer, decimal? Bpm);
public sealed record LibraryMetadata(string? Title, string? Artist, bool Alpha, LibraryDifficulty[] Difficulties);

public sealed partial class SimaiDocument
{
    /// <summary>Read the same headers as the editor, without constructing notes, scenes or media.</summary>
    public static LibraryMetadata Index(ReadOnlySpan<byte> bytes, bool? alpha = null)
    {
        string text = Utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        bool mode = alpha ?? AlphaSyntax.Detect(text);
        var (headers, fields) = ReadHeaders(new SourceText(text), mode);
        string? Value(string key) => fields.TryGetValue(key, out var h) && h.Value.Length > 0 ? h.Value : null;
        static decimal? Positive(ReadOnlySpan<char> value) =>
            decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var bpm) &&
            bpm is > 0 and <= 1000000 ? bpm : null;
        decimal? whole = Positive(Value("wholebpm"));
        var levels = new List<LibraryDifficulty>();
        for (int i = 0; i < headers.Count; i++)
        {
            var h = headers[i];
            if (!h.Name.StartsWith("inote_", StringComparison.OrdinalIgnoreCase)) continue;
            var id = h.Name[6..];
            if (id.Length == 0 || id[0] == '0' || !id.All(char.IsAsciiDigit)) continue;
            var end = i + 1 < headers.Count ? headers[i + 1].Start : text.Length;
            decimal? bpm = whole;
            foreach (var line in text.AsSpan(h.ValueStart, end - h.ValueStart).EnumerateLines())
            {
                int comment = line.IndexOf("||");
                var part = comment < 0 ? line : line[..comment];
                var match = InitialTempo().EnumerateMatches(part);
                if (!match.MoveNext()) continue;
                var m = match.Current;
                bpm = Positive(part.Slice(m.Index + 1, m.Length - 2).Trim()) ?? whole;
                break;
            }
            levels.Add(new(id, Value("lv_" + id), Value("des_" + id) ?? Value("des"), bpm));
        }
        if (levels.Count == 0) throw new FormatException(Tr("未找到 &inote_ 难度字段，请选择完整的 maidata.txt。"));
        return new(Value("title"), Value("artist"), mode, levels.ToArray());
    }

    [GeneratedRegex(@"\([ \t]*[0-9]+(?:\.[0-9]+)?[ \t]*\)")]
    private static partial Regex InitialTempo();
}
