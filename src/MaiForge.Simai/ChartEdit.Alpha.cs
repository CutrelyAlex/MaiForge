// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public static partial class ChartEdit
{
    public static (SimaiDocument Document, int Index) EditEvent(SimaiDocument doc, SimaiDifficulty chart,
        AlphaEvent item, string? value, Beat? destination = null, int? stream = null)
    {
        if (!doc.MajdataAlpha || !chart.Events.Contains(item) || item.Name.StartsWith('@'))
            throw new InvalidOperationException(Tr("选区已变化，请重新选择。"));
        int start = item.Span.Start, end = item.Span.End;
        string command = value == null ? "" : item.Name == "NOISE" ? value : $"<{item.Name}*{value}>";
        bool moving = destination != null || stream != null;
        if ((value == null || moving) && item.Name == "NOISE")
        {
            int right = end, left = start;
            while (right < doc.Text.Length && char.IsWhiteSpace(doc.Text[right])) right++;
            while (left > 0 && char.IsWhiteSpace(doc.Text[left - 1])) left--;
            if (right < doc.Text.Length && doc.Text[right] == '/') end = right + 1;
            else if (left > 0 && doc.Text[left - 1] is '/' or (char)96) start = left - 1;
        }
        string text = doc.Text.Remove(start, end - start);
        var next = doc.Reparse(moving ? text : text.Insert(start, command));
        var changed = next.Difficulties.Single(d => d.Id == chart.Id);
        if (changed.Notes.Count != chart.Notes.Count || changed.Layers.Count != chart.Layers.Count ||
            changed.Events.Count != chart.Events.Count - (moving || value == null ? 1 : 0))
            throw new ArgumentException(Tr("音符数量发生意外变化，修改已取消。"));
        if (value == null) return (next, -1);
        if (moving) return InsertAlpha(next, changed, destination ?? Notation.Beats(chart.Tempo.BeatAtSeconds(item.Seconds)),
            command, stream ?? item.Stream);
        if (!changed.Events.Any(e => e.Span.Start == start && e.Span.End == start + command.Length && e.Name == item.Name))
            throw new ArgumentException(Tr("选区已变化，请重新选择。"));
        return (next, start);
    }

    // A property edit never rewrites its neighbours, comments, or the surrounding grid.
    public static bool Retoken(this SimaiDocumentEditor editor, SimaiNote note, string token, string description)
    {
        var doc = editor.Document;
        if (!doc.MajdataAlpha || !AlphaToken(token) || !ReferenceEquals(doc.FindNote(note.Id), note))
            throw new ArgumentException(Tr("属性只能填写单个音符。"));
        var chart = doc.Difficulties.Single(d => d.Id == note.DifficultyId);
        var span = note.Span;
        string prefix = span.Start > 0 && char.IsAsciiDigit(doc.Text[span.Start - 1]) ? "/" : "";
        string suffix = span.End < doc.Text.Length && char.IsAsciiDigit(doc.Text[span.End]) ? "/" : "";
        var next = doc.Reparse(doc.Text.Remove(span.Start, span.Length).Insert(span.Start, prefix + token + suffix));
        var updated = next.Difficulties.Single(d => d.Id == note.DifficultyId);
        var changed = next.FindNote(note.Id);
        if (updated.Notes.Count != chart.Notes.Count || updated.Events.Count != chart.Events.Count ||
            changed.Token != token || changed.TimeSeconds != note.TimeSeconds || changed.Stream != note.Stream)
            throw new ArgumentException(Tr("属性只能填写单个音符。"));
        return editor.Apply(next, [changed.Id], description);
    }
}
