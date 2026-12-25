// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;

namespace MaiForge.Simai;

internal sealed class DifficultyParser(SourceText source, SourceSpan span, string id, decimal offset, decimal? initialBpm)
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
        int stagger = 0;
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
            if (ended)
                throw source.Error(_position, "结束符 E 后仍有谱面内容。");

            if (ch is '/' or '`')
            {
                if (ch == '`') stagger++;
                if (!hasNote || needsNote)
                    throw source.Error(_position, "同押分隔符 / 前缺少音符。");
                needsNote = true;
                _position++;
            }
            else if (ch == ',')
            {
                if (needsNote)
                    throw source.Error(_position, "同押分隔符 / 后缺少音符。");
                EnsureTempo();
                _slots.Add(new BeatSlot(_beat, _step, _position, _division));
                _beat += _step;
                stagger = 0;
                hasNote = false;
                _position++;
            }
            else if (ch is '(' or '{')
            {
                if (hasNote)
                    throw source.Error(_position, "请先用逗号结束当前拍。");
                ParseMarker(ch);
            }
            else
            {
                var start = _position;
                while (_position < span.End && _text[_position] is not (',' or '/' or '`') &&
                       !char.IsWhiteSpace(_text[_position]) && !IsComment())
                    _position++;
                var token = _text.AsSpan(start, _position - start);
                if (token.SequenceEqual("E") && !hasNote)
                {
                    _slots.Add(new BeatSlot(_beat, _step, start, _division));
                    ended = true;
                    continue;
                }
                if (hasNote && !needsNote)
                    throw source.Error(start, "两个音符之间缺少逗号或同押分隔符 /。");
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
            throw source.Error(_position, "同押分隔符 / 后缺少音符。");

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
            var parser = new SimaiTokenParser(source, tokenSpan, tempo.BpmAt(beat), tempo.SecondsAt(beat));
            notes.Add(parser.Parse(id, notes.Count, beat) with { Stagger = delay });
        }
        return new SimaiDifficulty(id, level, designer, span, tempo, notes.AsReadOnly()) { Slots = _slots.AsReadOnly() };
    }

    private bool IsComment() => _position + 1 < span.End && _text[_position] == '|' && _text[_position + 1] == '|';

    private void EnsureTempo()
    {
        if (_changes.Count == 0)
            throw source.Error(span.Start, "请在第一拍前指定 (BPM) 或 &wholebpm。");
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
            throw source.Error(start, $"标记缺少 {close}。");
        var content = _text.AsSpan(start + 1, _position - start - 1).Trim();
        _position++;
        if (open == '{') _division = _text[start.._position];
        if (open == '(')
        {
            if (!decimal.TryParse(content, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var bpm) ||
                bpm is < 0.001m or > 1000000m)
                throw source.Error(start + 1, "BPM 必须是有效的正数。");
            SetTempo(bpm);
        }
        else if (content.StartsWith("#"))
        {
            EnsureTempo();
            if (!decimal.TryParse(content[1..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                || seconds is <= 0 or > 1000000)
                throw source.Error(start + 2, "请在 # 后填写正数秒长。");
            // The marker fixes a musical subdivision at the current tempo, even across later changes.
            _step = Beat.FromInterval(seconds, _changes[^1].Bpm);
        }
        else
        {
            if (!int.TryParse(content, NumberStyles.None, CultureInfo.InvariantCulture, out int division) || division <= 0)
                throw source.Error(start + 1, "请在花括号内填写正整数细分值。");
            _step = new Beat(4, division);
        }
    }
}
