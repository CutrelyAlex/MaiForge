// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using Avalonia.Input;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private bool SimaiKey(KeyEventArgs e, Shortcut command, bool input)
    {
        bool code = Code.IsKeyboardFocusWithin, panel = SimaiSearch.IsKeyboardFocusWithin;
        if (SimaiSearch.IsVisible && (panel || code))
        {
            if (e.Key == Key.Escape) { CloseSearch(); return true; }
            if (panel && e.Key == Key.Enter)
            {
                Guard(() =>
                {
                    if (_jumpMode) JumpToCode();
                    else if (_replacement.IsKeyboardFocusWithin) ReplaceMatches(false);
                    else FindMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                });
                return true;
            }
        }
        if (!ShortcutMap.IsSimai(command)) return false;
        if (!code && !panel && (input || command is not (Shortcut.Replace or Shortcut.GoTo or Shortcut.FindNext or Shortcut.FindPrevious)))
            return false;
        if (input && !TextShortcut(e, command) && !(OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Meta)) &&
            !(e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
            !e.KeyModifiers.HasFlag(KeyModifiers.Control) && (e.Key is Key.Up or Key.Down || e.KeyModifiers.HasFlag(KeyModifiers.Shift))))
            return false;
        Guard(() => SimaiCommand(command));
        return true;
    }

    private void SimaiCommand(Shortcut command)
    {
        if (!CodePane.IsVisible) { _showCode = true; SetPreview(false); }
        switch (command)
        {
            case Shortcut.GoTo: OpenSearch(jump: true); return;
            case Shortcut.Replace: OpenSearch(replace: true); return;
            case Shortcut.FindPrevious:
            case Shortcut.FindNext:
                if (!SimaiSearch.IsVisible || _jumpMode) OpenSearch();
                FindMatch(command == Shortcut.FindNext ? 1 : -1);
                return;
            case Shortcut.ArrangeBars: Run(() => FormatBody(false)); return;
        }
        Code.TextArea.Focus();
        EditLines(command);
    }

    private void EditLines(Shortcut command)
    {
        FlushText();
        var doc = Code.Document;
        int start = Code.SelectionStart;
        bool selected = Code.SelectionLength > 0;
        var first = doc.GetLineByOffset(start);
        var last = doc.GetLineByOffset(start + Math.Max(0, Code.SelectionLength - 1));
        int from = first.Offset, end = last.EndOffset;
        int column = start - from;
        string block = doc.GetText(from, end - from);
        if (!Writable(from, end - from)) throw new InvalidOperationException(Tr("选区包含只读内容。"));
        string BreakAfter(AvaloniaEdit.Document.DocumentLine line) =>
            line.DelimiterLength > 0 ? doc.GetText(line.EndOffset, line.DelimiterLength) :
            line.PreviousLine is { } previous ? doc.GetText(previous.EndOffset, previous.DelimiterLength) :
            Doc.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        switch (command)
        {
            case Shortcut.DeleteLine:
                if (last.NextLine != null) end += last.DelimiterLength;
                else if (first.PreviousLine != null) from = first.PreviousLine.EndOffset;
                ReplaceCode(from, end - from, "", from);
                return;
            case Shortcut.CommentLine:
            {
                var lines = Enumerable.Range(first.LineNumber, last.LineNumber - first.LineNumber + 1)
                    .Select(n => doc.GetLineByNumber(n)).ToArray();
                bool remove = lines.All(l => doc.GetText(l).TrimStart().StartsWith("||", StringComparison.Ordinal));
                var result = new StringBuilder();
                foreach (var line in lines)
                {
                    string text = doc.GetText(line);
                    int indent = text.Length - text.TrimStart().Length;
                    int length = remove && text.AsSpan(indent).StartsWith("|| ") ? 3 : 2;
                    result.Append(remove ? text.Remove(indent, length) : text.Insert(indent, "|| "));
                    if (line == first && column >= indent) column = remove ? Math.Max(indent, column - length) : column + 3;
                    if (line != last) result.Append(BreakAfter(line));
                }
                block = result.ToString();
                ReplaceCode(from, end - from, block, selected ? from : from + column, selected ? block.Length : 0);
                return;
            }
            case Shortcut.CopyLineUp:
            case Shortcut.CopyLineDown:
            {
                string newline = BreakAfter(last);
                bool up = command == Shortcut.CopyLineUp;
                int insert = up ? from : end;
                int at = up ? from : end + newline.Length;
                ReplaceCode(insert, 0, up ? block + newline : newline + block, selected ? at : at + column,
                    selected ? block.Length : 0);
                return;
            }
            case Shortcut.MoveLineUp:
            case Shortcut.MoveLineDown:
            {
                bool up = command == Shortcut.MoveLineUp;
                var adjacent = up ? first.PreviousLine : last.NextLine;
                if (adjacent == null) return;
                string other = doc.GetText(adjacent);
                string newline = BreakAfter(up ? adjacent : last);
                int at = up ? adjacent.Offset : from + other.Length + newline.Length;
                if (up) from = adjacent.Offset;
                else end = adjacent.EndOffset;
                ReplaceCode(from, end - from, up ? block + newline + other : other + newline + block,
                    selected ? at : at + column, selected ? block.Length : 0);
                return;
            }
        }
    }
}
