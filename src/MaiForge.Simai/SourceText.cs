// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai;

/// <summary>UTF-16 offsets match .NET text controls. CRLF is one line break.</summary>
internal sealed class SourceText
{
    private readonly List<int> _lines = [0];
    public string Text { get; }

    public SourceText(string text)
    {
        Text = text;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
            if (text[i] is '\r' or '\n')
                _lines.Add(i + 1);
        }
    }

    public SourceLocation Locate(int offset)
    {
        int index = _lines.BinarySearch(offset);
        if (index < 0)
            index = ~index - 1;
        return new SourceLocation(index + 1, offset - _lines[index] + 1);
    }

    public SimaiParseException Error(int offset, string reason) => new(reason, Locate(offset), offset);

    public IEnumerable<(int Start, string Content)> Headers()
    {
        for (var i = 0; i < _lines.Count; ++i)
        {
            int end = i + 1 == _lines.Count ? Text.Length : _lines[i + 1];
            int first = _lines[i];
            while (first < end && char.IsWhiteSpace(Text[first])) first++;
            if (first < end && Text[first] == '&')
                yield return (_lines[i], Text[_lines[i]..end].TrimEnd('\r', '\n'));
        }
    }
}
