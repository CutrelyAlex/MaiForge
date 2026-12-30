// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;
using MaiForge.Core;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    // No chart or scene is retained by the cache. Switching layout or changing
    // media rows reuses the note layout for this exact chart instance.
    private static readonly ConditionalWeakTable<SimaiDifficulty, TimelineIndex> Indices = new();
    private static TimelineIndex IndexFor(SimaiDifficulty chart) => Indices.GetValue(chart, static c => new(c));
    private sealed record LaneLayout(List<int> Rows, Dictionary<string, int> Assigned,
        Dictionary<string, (int Order, int Count)> Stack, Dictionary<string, SimaiNote[]> TouchGroups);

    private sealed class TimelineIndex
    {
        private readonly Lazy<LaneLayout> _keys, _types;
        public LaneLayout Layout(bool types) => (types ? _types : _keys).Value;
        public decimal[] Starts { get; }
        public int[] Streams { get; }
        public Dictionary<int, AlphaEvent[]> Events { get; }
        public string[] Paths { get; }
        public (decimal Time, decimal Bpm, string Name, string Value)[] Media { get; }

        public TimelineIndex(SimaiDifficulty chart)
        {
            _keys = new(() => BuildLayout(chart, false));
            _types = new(() => BuildLayout(chart, true));
            Starts = [chart.Tempo.SecondsAt(default), .. chart.Layers.Select(l => l.Tempo.SecondsAt(default))];
            Streams = Enumerable.Range(1, Starts.Length - 1).OrderBy(i => Starts[i]).ToArray();
            // ResolveAlpha already orders by time and then source position.
            Events = chart.Events.GroupBy(e => AlphaLane(e.Name)).ToDictionary(g => g.Key, g => g.ToArray());
            Paths = Artwork.AlphaPaths(chart);
            Media = chart.Events.Where(e => e.Name is "PVOVERLAY" or "AUDIO")
                .Select(e => (e.Seconds, e.Bpm, e.Name, e.Value)).ToArray();
        }
    }

    private static LaneLayout BuildLayout(SimaiDifficulty chart, bool types, SortedSet<int>? layers = null)
    {
        var lanes = chart.Notes.Where(n => layers == null || layers.Contains(n.Stream))
            .ToLookup(n => PerformanceNote(n) ? PerformanceLane : types ? TypeLane(n) : KeyLane(n));
        var rows = new List<int>();
        var assigned = new Dictionary<string,int>(chart.Notes.Count);
        var stack = new Dictionary<string,(int, int)>();
        var touchGroups = new Dictionary<string,SimaiNote[]>();
        for (int lane = types ? 11 : 1; lane <= (types ? 15 : 10); lane++)
        {
            int first = rows.Count + 1;
            rows.Add(lane);
            var notes = lanes[lane];
            if (lane == 13)
            {
                // A type lane has no key axis. Reserve a row per concurrent path so branches remain readable.
                var freeAt = new List<decimal>();
                foreach (var n in notes.OrderBy(n => n.TimeSeconds))
                {
                    int row = 0;
                    // Both endpoints are hit targets, including a tail exactly on the next head.
                    for (int i = 0; i < freeAt.Count && i < row + n.Branches.Count; i++)
                        if (freeAt[i] >= n.TimeSeconds) row = i + 1;
                    assigned[n.Id] = first + row;
                    foreach (var branch in n.Branches)
                    {
                        if (row == freeAt.Count) freeAt.Add(0);
                        freeAt[row++] = branch.Segments[^1].EndSeconds;
                    }
                }
                while (rows.Count < first + freeAt.Count - 1) rows.Add(lane);
                continue;
            }
            var groups = notes.GroupBy(n => n.TimeSeconds);
            foreach (var group in groups)
            {
                int i = 0, total = group.Count();
                if (lane is 9 or 10 or 14 or 15)
                {
                    // Draw the longest hold so that shorter tails never obscure the common attack.
                    var touches = group.OrderByDescending(n => n.EndSeconds).ToArray();
                    foreach (var n in touches)
                    {
                        assigned[n.Id] = first;
                        if (total > 1) touchGroups[n.Id] = touches;
                    }
                    continue;
                }
                foreach (var n in group)
                {
                    if (types && first + i > rows.Count) rows.Add(lane);
                    assigned[n.Id] = first + (types ? i : 0);
                    if (!types && total > 1) stack[n.Id] = (i, total);
                    i++;
                }
            }
        }
        if (chart.MajdataAlpha)
        {
            rows.Add(PerformanceLane);
            foreach (var note in lanes[PerformanceLane]) assigned[note.Id] = rows.Count;
            for (int lane = EventLane; lane <= MediaLane; lane++)
                if (layers == null || lane is EventLane or MotionLane or StyleLane or NoiseLane) rows.Add(lane);
        }
        return new(rows, assigned, stack, touchGroups);
    }
}
