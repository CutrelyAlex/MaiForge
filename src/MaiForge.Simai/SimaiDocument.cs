// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Offsets and line numbers are relative to the editable difficulty body.</summary>
public sealed record SimaiDiagnostic(SourceSpan Span, SourceLocation Location, string Message);

public sealed record DraftAnalysis(SimaiDifficulty Preview, IReadOnlyList<SimaiDiagnostic> Errors);

/// <summary>An immutable source snapshot. Only the selected key's original character is rewritten.</summary>
public sealed partial class SimaiDocument
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal SourceText Source { get; }
    public string Text => Source.Text;
    public bool HasUtf8Bom { get; }
    public ChartMetadata Metadata { get; }
    public IReadOnlyList<SimaiDifficulty> Difficulties { get; }

    public bool MajdataAlpha { get; private init; }
    public decimal? WholeBpm { get; }
    public int ClockCount { get; private init; }
    private sealed record Header(string Name, int Start, int ValueStart, string Value);

    private SimaiDocument(SourceText source, bool hasBom, ChartMetadata metadata, List<SimaiDifficulty> difficulties, decimal? wholeBpm)
    {
        WholeBpm = wholeBpm;
        Source = source;
        HasUtf8Bom = hasBom;
        Metadata = metadata;
        Difficulties = difficulties.AsReadOnly();
    }

    public static SimaiDocument FromBytes(ReadOnlySpan<byte> bytes, Action<string, SimaiParseException>? onError = null, bool? majdataAlpha = null)
    {
        bool bom = bytes.StartsWith(Encoding.UTF8.Preamble);
        var text = Utf8.GetString(bom ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        return Read(text, bom, onError, majdataAlpha ?? AlphaSyntax.Detect(text));
    }

    public byte[] GetEncodedBytes()
    {
        var payload = Utf8.GetBytes(Text);
        return HasUtf8Bom ? [.. Encoding.UTF8.Preamble, .. payload] : payload;
    }

    public static SimaiDocument Parse(string text, bool hasUtf8Bom = false, bool majdataAlpha = false) =>
        Read(text, hasUtf8Bom, null, majdataAlpha);

    public SimaiDocument Reparse(string text) => text == Text ? this :
        Read(text, HasUtf8Bom, null, MajdataAlpha, this);

    public SimaiDocument ConvertMode(bool majdataAlpha)
    {
        if (MajdataAlpha == majdataAlpha) return this;
        // Never remove or flatten an extension to make a conversion succeed.
        // The original parser must accept every difficulty in the original text.
        return Parse(Text, HasUtf8Bom, majdataAlpha);
    }

    /// <summary>Keep broken bodies as verbatim drafts until explicitly repaired or removed.</summary>
    public static (SimaiDocument Snapshot, Dictionary<string, string> Drafts) OpenForRepair(byte[] bytes, bool? majdataAlpha = null)
    {
        var invalid = new HashSet<string>();
        var partial = FromBytes(bytes, (id, _) => invalid.Add(id), majdataAlpha);
        var drafts = new Dictionary<string, string>();
        if (invalid.Count == 0) return (partial, drafts);
        var fields = System.Text.RegularExpressions.Regex.Matches(partial.MajdataAlpha ? AlphaSyntax.HeaderView(partial.Text, headersOnly: true) : partial.Text, @"(?im)^[ \t]*&([^=\r\n]+)=[ \t]*");
        var builder = new StringBuilder(partial.Text);
        for (int i = fields.Count - 1; i >= 0; --i)
        {
            var name = fields[i].Groups[1].Value.Trim();
            if (!name.StartsWith("inote_", StringComparison.OrdinalIgnoreCase) || !invalid.Contains(name[6..])) continue;
            int start = fields[i].Index + fields[i].Length;
            int end = i + 1 < fields.Count ? fields[i + 1].Index : partial.Text.Length;
            drafts.Add(name[6..], partial.Text[start..end]);
            builder.Remove(start, end - start).Insert(start, "E\n");
        }
        if (drafts.Count != invalid.Count) throw new FormatException(Tr("不能安全拆分难度，请保留原件并修正字段。"));
        return (partial.Reparse(builder.ToString()), drafts);
    }

    private static (List<Header>, Dictionary<string, Header>) ReadHeaders(SourceText source, bool majdataAlpha)
    {
        var text = source.Text;
        var headers = new List<Header>();
        var fields = new Dictionary<string, Header>(StringComparer.OrdinalIgnoreCase);
        string headersOnly = majdataAlpha ? AlphaSyntax.HeaderView(text, headersOnly: true) : text;
        foreach (var (start, line) in source.Headers())
        {
            if (!line.TrimStart().StartsWith('&') || headersOnly[start + line.Length - line.TrimStart().Length] != '&')
                continue;
            int equals = line.IndexOf('=');
            if (equals < 0)
                throw source.Error(start + line.Length, Tr("字段缺少等号。"));

            var name = line[..equals].Trim()[1..].Trim();
            var value = line[(equals + 1)..].TrimStart();
            int offset = start + line.Length - value.Length;
            var header = new Header(name, start, offset, value.TrimEnd());
            headers.Add(header);
            fields[name] = header;
        }

        return (headers, fields);
    }

    private static SimaiDocument Read(string text, bool hasUtf8Bom, Action<string, SimaiParseException>? onError, bool majdataAlpha, SimaiDocument? previous = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var source = new SourceText(text);
        var (headers, fields) = ReadHeaders(source, majdataAlpha);
        string? Read(string key) => fields.TryGetValue(key, out var field) && field.Value.Length > 0 ? field.Value : null;

        decimal? Number(string key)
        {
            if (Read(key) is not { } value)
                return null;
            const NumberStyles styles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
            if (!decimal.TryParse(value, styles, CultureInfo.InvariantCulture, out var number) ||
                Math.Abs(number) > 1000000 || key == "wholebpm" && number < 0.001m)
                throw source.Error(fields[key].ValueStart, Fmt($"&{key} 的数值无效，请检查小数点和取值范围。"));
            return number;
        }

        var metadata = new ChartMetadata(Read("title"), Read("artist"), Number("first"));
        var bpm = Number("wholebpm");
        if (previous != null && (previous.WholeBpm != bpm ||
            previous.Metadata.FirstBeatSeconds != metadata.FirstBeatSeconds)) previous = null;
        var difficulties = new List<SimaiDifficulty>();
        var seen = new HashSet<string>();
        for (int i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            if (!header.Name.StartsWith("inote_", StringComparison.OrdinalIgnoreCase))
                continue;
            string id = header.Name[6..];
            if (id.Length == 0 || id[0] == '0' || !id.All(char.IsAsciiDigit))
                throw source.Error(header.Start, Tr("请使用正整数作为 &inote_ 的难度编号。"));
            if (!seen.Add(id))
                throw source.Error(header.Start, Fmt($"难度 {id} 已有谱面，请检查重复的 &inote_{id}。"));

            int end = i + 1 == headers.Count ? text.Length : headers[i + 1].Start;
            var span = new SourceSpan(header.ValueStart, end - header.ValueStart);
            string? level = Read($"lv_{id}"), designer = Read($"des_{id}") ?? Read("des");
            var prior = previous?.Difficulties.FirstOrDefault(d => d.Id == id);
            var reuse = prior == null ? null : new ParseReuse(previous!.Source, prior, source);
            if (reuse?.TryReuse(prior!, span) is { } chart)
            {
                difficulties.Add(chart.Level == level && chart.Designer == designer
                    ? chart : chart with { Level = level, Designer = designer });
                continue;
            }
            var parser = new DifficultyParser(source, span, id, metadata.FirstBeatSeconds ?? 0m, bpm,
                alpha: majdataAlpha, reuse: reuse);
            try
            {
                difficulties.Add(parser.Parse(level, designer));
            }
            catch (SimaiParseException error) when (onError is not null)
            {
                onError(id, error);
            }
        }
        if (seen.Count == 0)
            throw source.Error(0, Tr("未找到 &inote_ 难度字段，请选择完整的 maidata.txt。"));

        return new SimaiDocument(source, hasUtf8Bom, metadata, difficulties, bpm)
        {
            MajdataAlpha = majdataAlpha,
            ClockCount = int.TryParse(Read("clock_count"), out int ticks) && ticks is > 0 and <= 256 ? ticks : 0
        };
    }

    public static SourceLocation LocateInBody(string body, int offset) =>
        new SourceText(body).Locate(Math.Clamp(offset, 0, body.Length));

    /// <summary>Best-effort preview for the editor only. Saving and exporting still require a strict parse.</summary>
    public DraftAnalysis AnalyzeBody(string id, string body)
    {
        var source = new SourceText(body);
        var original = Difficulties.First(d => d.Id == id);
        var issues = new List<SimaiDiagnostic>();
        var parser = new DifficultyParser(source, new(0, body.Length), id, Metadata.FirstBeatSeconds ?? 0, WholeBpm, issues, MajdataAlpha);
        var preview = parser.Parse(original.Level, original.Designer);
        return new(preview, issues.OrderBy(e => e.Span.Start).ToArray());
    }

    public SimaiNote FindNote(string noteId) =>
        Difficulties.SelectMany(d => d.Notes).FirstOrDefault(n => n.Id == noteId)
            ?? throw new KeyNotFoundException(Fmt($"找不到音符 {noteId}。"));

    internal SimaiDocument WithTapKey(SimaiNote note, int key)
    {
        if (note.Kind != SimaiNoteKind.Tap)
            throw new InvalidOperationException(Tr("当前命令只能移动 Tap。"));
        ArgumentOutOfRangeException.ThrowIfLessThan(key, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(key, 8);
        if (note.Token[0] == '0' + key)
            return this;

        int index = note.Span.Start;
        var updated = string.Concat(Text.AsSpan(0, index), key.ToString(CultureInfo.InvariantCulture), Text.AsSpan(index + 1));
        return Reparse(updated);
    }
}
