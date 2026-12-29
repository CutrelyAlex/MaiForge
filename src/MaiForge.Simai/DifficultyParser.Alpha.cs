// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

internal sealed partial class DifficultyParser
{
    private readonly List<SimaiDifficulty> _layers = [];
    private readonly List<(Beat Beat, SourceSpan Span, string Name, string Value)> _events = [];
    private readonly List<(Beat Beat, decimal Bpm, SourceSpan Content)> _overlays = [];

    private bool AtAlphaBoundary() => AlphaSyntax.Command(_text, _position, span.End) ||
        _position + 1 < span.End && (_text[_position] == '|' && _text[_position + 1] == '*' ||
            _text[_position] == '@' && _text[_position + 1] is '{' or '*');

    private bool ReadAlpha(bool hasNote, bool ended)
    {
        int at = _position;
        if (_text[at] == '|' && at + 1 < span.End && _text[at + 1] == '*')
        {
            _position = AlphaSyntax.BlockEnd(_text, at, span.End);
            if (_position < 0) { _position = span.End; Report(at, Tr("块注释缺少 *|。")); }
            return true;
        }
        if (_text[at] == '@')
        {
            int tail = AlphaSyntax.LineEnd(_text, at, span.End);
            if (at + 1 < tail && _text[at + 1] is '{' or '*')
            {
                bool block = _text[at + 1] == '*';
                int start = at + (block ? 2 : 1);
                int end = AlphaSyntax.OverlayEnd(_text, start, span.End, block);
                if (end < 0)
                {
                    _position = span.End;
                    Report(at, Tr("叠加流未闭合，请检查指令和 *@。"));
                    return true;
                }
                _position = end + (block ? 2 : 0);
                if (stream != 0 || ended)
                {
                    Report(at, Tr("叠加流不能嵌套或放在结束符之后。"));
                    return true;
                }
                while (start < end)
                {
                    if (char.IsWhiteSpace(_text[start])) start++;
                    else if (_text.AsSpan(start, end - start).StartsWith("||")) start = AlphaSyntax.LineEnd(_text, start, end);
                    else break;
                }
                if (start == end || _text[start] != '{')
                {
                    Report(at, Tr("叠加流需要以 {分拍} 开头。"));
                    return true;
                }
                EnsureTempo();
                _overlays.Add((_beat, _changes[^1].Bpm, new(start, end - start)));
                _events.Add((_beat, new(at, _position - at), "@OVERLAY", ""));
                return true;
            }
            var value = _text[(at + 1)..tail].Split("||", 2)[0].Trim();
            if (!AlphaSyntax.Directive().IsMatch(value)) return false;
            _events.Add((_beat, new(at, tail - at), "@DIRECTIVE", value));
            _position = tail;
            return true;
        }
        if (!AlphaSyntax.Command(_text, at, span.End)) return false;
        int close = AlphaSyntax.Close(_text, at, span.End);
        if (close < 0)
        {
            _position = AlphaSyntax.LineEnd(_text, at, span.End);
            Report(at, Tr("Alpha 指令缺少结束的引号或 >。"));
            return true;
        }
        _position = close + 1;
        if (ended || hasNote)
        {
            Report(at, Tr("Alpha 指令应写在本拍音符之前。"));
            return true;
        }
        int star = _text.IndexOf('*', at, close - at);
        if (star < 0 || _text[(at + 1)..star].Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')) ||
            string.IsNullOrWhiteSpace(_text[(star + 1)..close]))
        {
            Report(at, Tr("Alpha 指令格式应为 <名称*参数>。"));
            return true;
        }
        string name = _text[(at + 1)..star].ToUpperInvariant();
        string body = _text[(star + 1)..close].Trim();
        if (!AlphaArguments.Balanced(body))
        {
            Report(at, Tr("Alpha 指令的括号或引号不匹配。"));
            return true;
        }
        var bpm = _changes.Count > 0 ? _changes[^1].Bpm : 120m;
        if (!AlphaCommandGrammar.TryValidate(name + "*" + body, (float)bpm, out var reason))
        {
            Report(at, reason, _position - at);
            return true;
        }
        _events.Add((_beat, new(at, _position - at), name, body));
        return true;
    }

    private AlphaEvent[] ResolveAlpha(TempoMap tempo, List<SimaiNote> notes)
    {
        var events = _events.Select(e => new AlphaEvent(e.Name, e.Value, e.Span,
            tempo.SecondsAt(e.Beat), tempo.BpmAt(e.Beat), stream)).ToList();
        var fake = events.Where(e => e.Name == "FAKE").ToArray();
        if (fake.Length != 0)
        {
            var states = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
            var chords = notes.ToLookup(n => n.Beat);
            bool Fake(string target, bool broken, bool each)
            {
                return (broken ? states.GetValueOrDefault("break") : null)
                    ?? (each ? states.GetValueOrDefault("each") : null)
                    ?? states.GetValueOrDefault(target) ?? states.GetValueOrDefault("") ?? false;
            }
            int f = 0;
            for (int i = 0; i < notes.Count; i++)
            {
                var note = notes[i];
                while (f < fake.Length && fake[f].Span.Start < note.Span.Start)
                {
                    foreach (var (target, raw) in AlphaArguments.Targets(fake[f].Value))
                    {
                        var value = AlphaCommandGrammar.Unwrap(raw);
                        if (value is "1" or "0") states[target] = value == "1";
                        else if (bool.TryParse(value, out bool enabled)) states[target] = enabled;
                        else if (value.Equals("NULL", StringComparison.OrdinalIgnoreCase)) states[target] = null;
                    }
                    f++;
                }
                var flags = Notation.Flags(note.Token);
                bool each = chords[note.Beat].Skip(1).Any();
                bool head = Fake(AlphaArguments.Target(note), flags.HasFlag(NoteFlags.Break), each);
                bool slide = note.Branches.Count > 0 && Fake("slide", flags.HasFlag(NoteFlags.SlideBreak), each);
                if (!note.Carrier && (head || slide)) notes[i] = note with { IsFakeHead = head, IsFakeSlide = slide };
            }
        }
        // The main stream keeps its editable comma slots. Overlays have independent
        // grids and local tempo changes, so merge on seconds, never on comma index.
        for (int i = 0; i < _overlays.Count; i++)
        {
            var item = _overlays[i];
            decimal start = tempo.SecondsAt(item.Beat);
            var layer = reuse?.TryLayer(i, item.Content, start, item.Bpm) ??
                new DifficultyParser(source, item.Content, id, start, item.Bpm, issues, true, i + 1).Parse(null, null);
            _layers.Add(layer);
            events.AddRange(layer.Events);
            foreach (var note in layer.Notes)
            {
                decimal position = tempo.BeatAtSeconds(note.TimeSeconds);
                var beat = position <= 10000 ? Notation.Beats(position) : Beat.FromInterval(position, 60);
                notes.Add(note with { Id = $"{id}:{notes.Count}", Beat = beat });
            }
        }
        if (_overlays.Count != 0) notes.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
        return events.OrderBy(e => e.Seconds).ThenBy(e => e.Span.Start).ToArray();
    }
}
