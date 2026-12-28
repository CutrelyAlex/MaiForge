// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Parse one head, preserving the original path symbols and all duration boundaries.</summary>
internal sealed class SimaiTokenParser(SourceText source, SourceSpan span, decimal bpm, decimal start, bool alpha = false)
{
    private readonly string _token = source.Text.Substring(span.Start, span.Length);
    private int _cursor;
    private char Current => _cursor < _token.Length ? _token[_cursor] : '\0';
    private bool IsPath => "-<>^vVpqszw".Contains(Current);
    private SimaiParseException Error(string message) => source.Error(span.Start + _cursor, message);

    public SimaiNote Parse(string difficulty, int index, Beat beat)
    {
        var branches = new List<SlideBranch>();
        bool touch = Current is >= 'A' and <= 'E';
        if (Current == 'C')
        {
            _cursor++;
            if (Current is '1' or '2')
                _cursor++;
        }
        else
        {
            if (touch)
                _cursor++;
            ReadKey();
        }

        bool dKey = alpha && !touch && Take('d');
        int flags = _cursor;
        while ((touch ? "hfbxm" : "hbxm$!?@").Contains(Current))
            _cursor++;
        var modifiers = _token[flags.._cursor];
        var discrete = modifiers.Replace("$$", "$", StringComparison.Ordinal);
        if (discrete.Distinct().Count() != discrete.Length || modifiers.Count(c => "!?@".Contains(c)) > 1)
            throw source.Error(span.Start + flags, Tr("音符修饰符重复。"));

        NoteLength? length = null;
        SimaiNoteKind kind;
        if (modifiers.Contains('h'))
        {
            if (modifiers.IndexOfAny(['$', '!', '?', '@']) >= 0)
                throw Error(Tr("长按不能使用星头标记。"));
            kind = touch ? SimaiNoteKind.TouchHold : SimaiNoteKind.Hold;
            length = Current == '[' ? ReadDuration(false).Length : new NoteLength(default(Beat), 0);
        }
        else if (IsPath && !touch && !dKey)
        {
            kind = Current == 'w' ? SimaiNoteKind.Wifi : SimaiNoteKind.Slide;
            do
            {
                branches.Add(ReadBranch());
            } while (Take('*'));
        }
        else
        {
            if (modifiers.IndexOfAny(['!', '?', '@']) >= 0)
                throw source.Error(span.Start + flags + modifiers.IndexOfAny(['!', '?', '@']), Tr("无头或替换星头标记后缺少星星。"));
            kind = touch ? SimaiNoteKind.Touch : SimaiNoteKind.Tap;
        }

        if (_cursor != _token.Length)
            throw Error(Fmt($"不支持的音符写法，检查字符「{Current}」。"));
        return new SimaiNote($"{difficulty}:{index}", difficulty, _token, span, source.Locate(span.Start),
            kind, beat, start, length, branches.AsReadOnly());
    }

    private bool Take(char ch)
    {
        if (Current != ch)
            return false;
        _cursor++;
        return true;
    }

    private void ReadKey()
    {
        if (Current is < '1' or > '8')
            throw Error(Tr("请填写 1 到 8 的键位或有效触区。"));
        _cursor++;
    }

    private SlideBranch ReadBranch()
    {
        var segments = new List<SlideSegment>();
        decimal wait = 0;
        decimal time = start;
        do
        {
            if (!IsPath)
                throw Error(Tr("星星缺少路径。"));
            int pathStart = _cursor;
            while (IsPath)
            {
                char shape = _token[_cursor++];
                if (shape is 'p' or 'q')
                    Take(shape);
                if (shape == 'V')
                    ReadKey();
                ReadKey();
            }
            string path = _token[pathStart.._cursor];
            bool isBreak = Take('b');
            var duration = ReadDuration(true);
            if (!isBreak)
                Take('b');
            if (segments.Count == 0)
            {
                wait = duration.Wait ?? 60m / bpm;
                time += wait;
            }
            else if (duration.Wait is not null)
                throw Error(Tr("同一条连续星星只能在首段设置等待时间。"));

            var segment = new SlideSegment(path, time, duration.Length);
            segments.Add(segment);
            time = segment.EndSeconds;
        } while (IsPath);

        return new SlideBranch(wait, segments.AsReadOnly());
    }

    private (decimal? Wait, NoteLength Length) ReadDuration(bool slide)
    {
        int open = _cursor;
        if (!Take('['))
            throw Error(Tr("星星缺少 [时长]。"));
        int close = _token.IndexOf(']', _cursor);
        if (close < 0)
            throw source.Error(span.Start + open, Tr("时值缺少右方括号 ]。"));
        var value = _token[_cursor..close];

        decimal? wait = null;
        decimal referenceBpm = bpm;
        int separator = value.IndexOf("##", StringComparison.Ordinal);
        if (separator >= 0)
        {
            if (!slide)
                throw Error(Tr("长按不支持星星等待时间。"));
            wait = Number(value[..separator]);
            value = value[(separator + 2)..];
            int custom = value.IndexOf('#');
            if (custom >= 0)
            {
                referenceBpm = Number(value[..custom]);
                value = value[(custom + 1)..];
                if (referenceBpm < 0.001m || !value.Contains(':'))
                    throw Error(Tr("等待秒数后可指定 BPM 和拍长，例如 [0.25##150#8:3]。"));
            }
        }
        else if ((separator = value.IndexOf('#')) >= 0)
        {
            if (separator == 0 && (slide || value.Contains(':')))
                throw Error(Tr("长按秒长写作 [#0.5]，星星秒长需指定等待时间或 BPM。"));
            if (!slide && separator > 0 && !value.Contains(':'))
                throw Error(Tr("指定长按 BPM 时需填写拍长，例如 [150#4:1]。"));
            if (separator > 0)
            {
                referenceBpm = Number(value[..separator]);
                if (referenceBpm < 0.001m)
                    throw Error(Tr("时值中的 BPM 必须为正数。"));
                if (slide)
                    wait = 60m / referenceBpm;
            }
            value = value[(separator + 1)..];
        }

        NoteLength length;
        int colon = value.IndexOf(':');
        if (colon >= 0)
        {
            if (!int.TryParse(value.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var division)
                || !int.TryParse(value.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || division <= 0 || count == 0 && slide)
                throw Error(Tr("时值应为「细分:数量」，例如 [8:3]。只有长按允许零拍。"));
            var beats = new Beat(4L * count, division);
            length = new NoteLength(beats, beats.ToDecimal() * 60m / referenceBpm);
        }
        else
        {
            if (separator < 0)
                throw Error(Tr("请填写拍长 [4:1] 或秒长 [#0.5]。"));
            decimal seconds = Number(value);
            if (seconds <= 0)
                throw Error(Tr("时长必须大于零。"));
            length = new NoteLength(null, seconds);
        }
        _cursor = close + 1;
        return (wait, length);
    }

    private decimal Number(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var result)
            || result > 1000000)
            throw Error(Tr("时值中的数字无效，请检查 # 两侧的数值。"));
        return result;
    }
}
