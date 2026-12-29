// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

internal sealed partial class DifficultyParser(SourceText source, SourceSpan span, string id, decimal offset, decimal? initialBpm,
    List<SimaiDiagnostic>? issues = null, bool alpha = false, int stream = 0, ParseReuse? reuse = null)
{
    private readonly List<TempoChange> _changes = [];
    private readonly List<(Beat Beat, SourceSpan Span, int Stagger)> _tokens = [];
    private readonly List<BeatSlot> _slots = [];
    private string _division = "{4}";
    private readonly string _text = source.Text;
    private Beat _beat;
    private Beat _step = new(1, 1);
    private int _position = span.Start;

    public SimaiDifficulty Parse(string? level, string? designer)
    {
        if (initialBpm is { } bpm)
            SetTempo(bpm);

        bool hasNote = false, needsNote = false, ended = false;
        int stagger = 0, lastEnd = span.Start;
        void Advance(int at)
        {
            EnsureTempo();
            _slots.Add(new BeatSlot(_beat, _step, at, _division));
            _beat += _step;
            stagger = 0;
            hasNote = needsNote = false;
        }
        while (_position < span.End)
        {
            char ch = _text[_position];
            if (char.IsWhiteSpace(ch))
            {
                _position++;
                continue;
            }
            if (IsComment())
            {
                while (_position < span.End && _text[_position] is not ('\r' or '\n'))
                    _position++;
                continue;
            }
            if (alpha && ReadAlpha(hasNote, ended)) continue;
            if (ended)
            {
                Report(_position, Tr("结束符 E 后仍有谱面内容。"));
                break;
            }

            if (ch is '/' or '`')
            {
                if (alpha && (!hasNote || needsNote) && (ch != '/' ||
                    _position + 1 < span.End && _text[_position + 1] == 'X' ||
                    !hasNote && _events.Count > 0 && _events[^1].Span.End == _position))
                {
                    // Alpha also accepts a separator after a command or before a noise zone.
                    if (ch == '`') stagger++;
                }
                else if (!hasNote || needsNote)
                    Report(_position, Tr("同押分隔符前缺少音符。"));
                else
                {
                    if (ch == '`') stagger++;
                    needsNote = true;
                }
                _position++;
            }
            else if (ch == ',' || alpha && ch == '，')
            {
                if (needsNote) Report(_position, Tr("同押分隔符后缺少音符。"), 0);
                Advance(_position++);
            }
            else if (ch is '(' or '{')
            {
                if (hasNote)
                {
                    Report(issues == null ? _position : lastEnd, Tr("请先用逗号结束当前拍。"), 0);
                    Advance(lastEnd);
                }
                try { ParseMarker(ch); }
                catch (SimaiParseException e) when (issues != null)
                {
                    Report(e.Offset, e.Reason);
                }
            }
            else
            {
                var start = _position;
                while (_position < span.End && _text[_position] is not (',' or '/' or '`') &&
                       !char.IsWhiteSpace(_text[_position]) && !IsComment() &&
                       (!alpha || _position == start || _text[_position] != '，' && !AtAlphaBoundary()))
                {
                    if (alpha && _text[_position] == '~' && _position + 1 < span.End && _text[_position + 1] == '[')
                    {
                        int close = _text.AsSpan(_position, span.End - _position).IndexOfAny(']', '\r', '\n');
                        if (close >= 0 && _text[_position + close] == ']') { _position += close + 1; continue; }
                    }
                    _position++;
                }
                var token = _text.AsSpan(start, _position - start);
                if (alpha && token.SequenceEqual("E") && !needsNote && _text.AsSpan(_position, span.End - _position).Trim().IsEmpty)
                {
                    _slots.Add(new BeatSlot(_beat, _step, start, _division));
                    ended = true;
                    continue;
                }
                if (hasNote && !needsNote)
                {
                    Report(issues == null ? start : lastEnd, Tr("两个音符之间缺少逗号或同押分隔符 /。"), 0);
                    Advance(lastEnd);
                }
                if (token.SequenceEqual("E") && !hasNote)
                {
                    _slots.Add(new BeatSlot(_beat, _step, start, _division));
                    ended = true;
                    continue;
                }
                lastEnd = _position;
                EnsureTempo();
                if (token.Length > 1 && token.IndexOfAnyExceptInRange('1', '8') < 0)
                {
                    for (int i = start; i < _position; i++)
                        _tokens.Add((_beat, new SourceSpan(i, 1), stagger));
                }
                else
                    _tokens.Add((_beat, new SourceSpan(start, token.Length), stagger));
                hasNote = true;
                needsNote = false;
            }
        }
        if (needsNote)
            Report(_position, Tr("同押分隔符后缺少音符。"), 0);

        if (!ended)
            _slots.Add(new BeatSlot(_beat, _step, span.End, _division));
        // Empty difficulties have no events to time. Only use a default for their empty ruler.
        if (_changes.Count == 0)
            SetTempo(120);
        var tempo = new TempoMap(offset, _changes);
        var notes = new List<SimaiNote>(_tokens.Count);
        foreach (var (slot, tokenSpan, delay) in _tokens)
        {
            var beat = slot + new Beat(delay, 32);
            try
            {
                decimal bpmAt = tempo.BpmAt(beat), seconds = tempo.SecondsAt(beat);
                var n = alpha ? AlphaNotes.Read(source, tokenSpan, id, notes.Count, beat, bpmAt, seconds) :
                    new SimaiTokenParser(source, tokenSpan, bpmAt, seconds).Parse(id, notes.Count, beat);
                if (n == null) _events.Add((beat, tokenSpan, "NOISE", _text[tokenSpan.Start..tokenSpan.End]));
                else notes.Add(n with { Stagger = delay, Stream = stream });
            }
            catch (SimaiParseException e) when (issues != null)
            {
                Report(e.Offset, e.Reason, e.Offset == tokenSpan.End ? 0 : 1);
            }
        }
        var events = alpha ? ResolveAlpha(tempo, notes) : [];
        return new SimaiDifficulty(id, level, designer, span, tempo, notes.AsReadOnly())
        {
            InheritedBpm = initialBpm, Layers = _layers.AsReadOnly(), Slots = _slots.AsReadOnly(), Events = events, MajdataAlpha = alpha
        };
    }

    private bool IsComment() => _position + 1 < span.End && _text[_position] == '|' && _text[_position + 1] == '|';

    private void Report(int at, string reason, int length = 1)
    {
        if (issues == null) throw source.Error(at, reason);
        issues.Add(new SimaiDiagnostic(new(at, Math.Min(length, span.End - at)), source.Locate(at), reason));
    }

    private void EnsureTempo()
    {
        if (_changes.Count > 0) return;
        Report(span.Start, Tr("请在第一拍前指定 (BPM) 或 &wholebpm。"), 0);
        SetTempo(120);
    }

    private void SetTempo(decimal bpm)
    {
        var change = new TempoChange(_beat, bpm);
        if (_changes.Count > 0 && _changes[^1].Beat == _beat)
            _changes[^1] = change;
        else
            _changes.Add(change);
    }

    private void ParseMarker(char open)
    {
        int start = _position++;
        char close = open == '(' ? ')' : '}';
        while (_position < span.End && _text[_position] != close && _text[_position] is not (',' or '\n' or '\r'))
            _position++;
        if (_position == span.End || _text[_position] != close)
            throw source.Error(start, Fmt($"标记缺少 {close}。"));
        var content = _text.AsSpan(start + 1, _position - start - 1).Trim();
        _position++;
        if (open == '{') _division = _text[start.._position];
        if (open == '(')
        {
            if (!decimal.TryParse(content, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var bpm) ||
                bpm is < 0.001m or > 1000000m)
                throw source.Error(start + 1, Tr("BPM 必须是有效的正数。"));
            SetTempo(bpm);
        }
        else if (content.StartsWith("#"))
        {
            EnsureTempo();
            if (!decimal.TryParse(content[1..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                || seconds is <= 0 or > 1000000)
                throw source.Error(start + 2, Tr("请在 # 后填写正数秒长。"));
            // The marker fixes a musical subdivision at the current tempo, even across later changes.
            _step = Beat.FromInterval(seconds, _changes[^1].Bpm);
        }
        else
        {
            if (!int.TryParse(content, NumberStyles.None, CultureInfo.InvariantCulture, out int division) || division <= 0)
                throw source.Error(start + 1, Tr("请在花括号内填写正整数细分值。"));
            _step = new Beat(4, division);
        }
    }
}
