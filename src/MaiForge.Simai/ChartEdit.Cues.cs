// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public static partial class ChartEdit
{
    // All source positions belong to one immutable difficulty. Never remove a
    // neighbouring note or reparse once per selected marker.
    public static (SimaiDocument Document, int Index) RewriteCues(SimaiDocument doc, SimaiDifficulty chart,
        IReadOnlyCollection<AlphaEvent> items, Func<AlphaEvent, string>? replace = null)
    {
        if (items.Count == 0) return (doc, -1);
        var known = new HashSet<AlphaEvent>(chart.Events, ReferenceEqualityComparer.Instance);
        if (!doc.MajdataAlpha || !doc.Difficulties.Contains(chart) ||
            items.Any(e => e.Name.StartsWith('@') || !known.Remove(e)))
            throw new ArgumentException(Tr("选区已变化，请重新选择。"));
        var sorted = items.OrderBy(e => e.Span.Start).ToArray();
        var text = doc.Text;
        var result = new StringBuilder(text.Length);
        int source = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            var item = sorted[i];
            int start = item.Span.Start, end = item.Span.End;
            if (replace == null && item.Name == "NOISE")
            {
                // Treat adjacent deleted sensors as one run, including at the
                // end of a chord. Consume exactly one external separator.
                int right = end;
                while (true)
                {
                    while (right < text.Length && char.IsWhiteSpace(text[right])) right++;
                    if (right >= text.Length || text[right] != '/') break;
                    int after = right + 1;
                    while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
                    if (i + 1 >= sorted.Length || sorted[i + 1].Name != "NOISE" || sorted[i + 1].Span.Start != after) break;
                    right = end = sorted[++i].Span.End;
                }
                if (right < text.Length && text[right] == '/') end = right + 1;
                else
                {
                    int left = start;
                    while (left > source && char.IsWhiteSpace(text[left - 1])) left--;
                    if (left > source && text[left - 1] is '/' or (char)96) start = left - 1;
                }
            }
            result.Append(text, source, start - source);
            if (replace != null) result.Append(replace(item));
            source = end;
        }
        result.Append(text, source, text.Length - source);
        var next = doc.Reparse(result.ToString());
        VerifyCues(chart, next, replace == null ? -items.Count : 0);
        return (next, replace == null ? -1 : sorted[0].Span.Start);
    }

    private static void VerifyCues(SimaiDifficulty chart, SimaiDocument next, int delta)
    {
        var updated = next.Difficulties.Single(d => d.Id == chart.Id);
        if (updated.Notes.Count != chart.Notes.Count || updated.Layers.Count != chart.Layers.Count ||
            updated.Events.Count != chart.Events.Count + delta)
            throw new ArgumentException(Tr("音符数量发生意外变化，修改已取消。"));
    }

    public static (SimaiDocument Document, int Index) PlaceCues(SimaiDocument doc, SimaiDifficulty chart,
        IReadOnlyCollection<Placement> entries)
    {
        if (entries.Count == 0) return (doc, -1);
        if (!doc.MajdataAlpha || entries.Any(p => p.Token.Length == 0 || p.Token[0] is not ('<' or 'x' or 'X')))
            throw new ArgumentException(Tr("选区已变化，请重新选择。"));
        var groups = entries.GroupBy(p => (p.Beat, p.Stream)).ToArray();
        // For a single position use the usual path, including subdivision and
        // the first slot of an empty chart.
        if (groups.Length == 1 && (entries.All(p => p.Token[0] != '<') || entries.All(p => p.Token[0] == '<')))
        {
            var head = entries.First();
            var command = string.Join(head.Token[0] == '<' ? "" : "/", entries.Select(p => p.Token));
            var one = InsertAlpha(doc, chart, head.Beat, command, head.Stream);
            VerifyCues(chart, one.Document, entries.Count);
            return one;
        }
        // Use source spans for existing slots, including compact chords. Split
        // all missing slots in a scratch snapshot only once.
        var missing = new List<Placement>();
        foreach (var layer in groups.GroupBy(g => g.Key.Stream))
        {
            var grid = chart.Layer(layer.Key).Slots.SkipLast(1).Select(s => s.Beat).ToHashSet();
            foreach (var g in layer)
                if (!grid.Contains(LocalBeat(chart, layer.Key, g.Key.Beat)))
                    missing.Add(new(g.Key.Beat, "C", Stream:layer.Key));
        }
        var scratch = new SimaiDocumentEditor(doc);
        if (missing.Count > 0) scratch.Change(chart.Id, [], missing, Tr("插入演出指令"));
        var target = scratch.Document.Difficulties.Single(d => d.Id == chart.Id);
        var selected = scratch.Selected.ToHashSet();
        var markers = target.Notes.Where(n => selected.Contains(n.Id)).ToDictionary(n => (n.SlotBeat, n.Stream));
        var first = target.Notes.Select(n => (n.Stream,n.SlotBeat,n.Span.Start))
            .Concat(target.Events.Where(e => e.Name is "NOISE" or "EXTENDED")
                .Select(e => (e.Stream,SlotBeat:Notation.Beats(target.Tempo.BeatAtSeconds(e.Seconds)),e.Span.Start)))
            .GroupBy(n => (n.SlotBeat,n.Stream)).ToDictionary(g => g.Key,g => g.Min(n => n.Start));
        var edits = new List<Patch>();
        var raw = scratch.Document.Text;
        foreach (var layer in groups.GroupBy(g => g.Key.Stream))
        {
            var grid = target.Layer(layer.Key).Slots.ToDictionary(s => s.Beat, s => s.End);
            foreach (var group in layer)
            {
                string cues = string.Concat(group.Where(p => p.Token[0] == '<').Select(p => p.Token));
                string noise = string.Join("/", group.Where(p => p.Token[0] != '<').Select(p => p.Token));
                if (markers.TryGetValue(group.Key, out var marker))
                    edits.Add(new(marker.Span.Start,marker.Span.Length,cues + noise));
                else
                {
                    bool occupied = first.TryGetValue(group.Key, out int at);
                    if (!occupied) at = grid[LocalBeat(target,layer.Key,group.Key.Beat)];
                    edits.Add(new(at,0,cues + noise + (occupied && noise.Length != 0 ? "/" : "")));
                }
            }
        }
        var result = new StringBuilder(raw);
        foreach (var patch in edits.OrderByDescending(p => p.Start).ThenByDescending(p => p.Length))
            result.Remove(patch.Start,patch.Length).Insert(patch.Start,patch.Text);
        var next = doc.Reparse(result.ToString());
        VerifyCues(chart, next, entries.Count);
        return (next, edits.Min(p => p.Start));
    }
}
