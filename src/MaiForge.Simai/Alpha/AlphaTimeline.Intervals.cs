// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

public enum AlphaEnding { Trigger, Timed, Restore, Replaced, Open }

// End includes the release. Only Restore owns the second command.
public readonly record struct AlphaInterval(AlphaEnding Ending, double End, double Attack = 0,
    double Release = 0, AlphaEvent? Tail = null)
{
    // Visual adjacency only. Unlike Tail, the next value is edited independently.
    public AlphaEvent? NextValue { get; init; }
}

public sealed partial class AlphaTimeline
{
    private readonly record struct StatePoint(AlphaEvent Cue, bool Reset, double Transition);
    private readonly Dictionary<(string Key,int Stream,string Target),List<StatePoint>> _pendingChannels = [];
    private readonly Dictionary<AlphaEvent,AlphaInterval> _intervals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AlphaEvent,AlphaEvent> _owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AlphaEvent,string> _restores = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AlphaEvent> _mixed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AlphaEvent> _registered = new(ReferenceEqualityComparer.Instance);

    public AlphaInterval Interval(AlphaEvent e) =>
        _intervals.GetValueOrDefault(e,new(AlphaEnding.Trigger,(double)e.Seconds));
    public AlphaEvent Owner(AlphaEvent e) => _owners.GetValueOrDefault(e,e);

    private void RecordTimed(AlphaEvent e,double length,double attack,double release)
    {
        if (length > 0) _intervals[e] = new(AlphaEnding.Timed,(double)e.Seconds + length,attack,release);
    }
    private void RecordState(AlphaEvent e,string key,string target,bool reset,double transition)
    {
        // Camera, filters, captions and display state are shared across streams.
        bool local = AlphaCommandGrammar.TryFind(e.Name,out var spec) && spec?.category == AlphaCommandCategory.Note;
        var channel = (key,local ? e.Stream : -1,target);
        if (!_pendingChannels.TryGetValue(channel,out var list)) _pendingChannels[channel] = list = [];
        if (!_registered.Add(e)) _mixed.Add(e);
        list.Add(new(e,reset,transition));
    }
    public string? RestoreCommand(AlphaEvent e) => _restores.GetValueOrDefault(e);

    // Closing an override must restore the preceding value if one exists. Never guess
    // how to resume an interrupted envelope, a shared stream or a multi-target command.
    private void PrepareRestore(AlphaEvent e,StatePoint? prior)
    {
        if (!AlphaCommandGrammar.TryFind(e.Name,out var spec) || spec == null) return;
        string? command = null;
        if (prior is { Reset:false, Cue:var previous })
        {
            if (previous.Stream != e.Stream || previous.Name != e.Name || _mixed.Contains(previous) ||
                prior.Value.Transition > 0 || previous.Value.Contains('(') && spec.category == AlphaCommandCategory.Note) return;
            command = $"<{previous.Name}*{previous.Value}>";
        }
        else if (spec.category == AlphaCommandCategory.Note)
        {
            int separator = e.Value.IndexOf('=');
            var field = separator < 0 ? spec.scalar : spec.TypedValueSpec;
            var reset = field?.allowsNull == true ? "NULL" :
                field?.allowsFalseReset == true || e.Name == "FAKE" && separator < 0 ? "False" : null;
            if (reset != null) command = $"<{e.Name}*{e.Value[..(separator+1)]}{reset}>";
        }
        else if (e.Name == "JLINE") command = "<JLINE*(NULL)>";
        else if (spec.SupportsDefaultReset) command = $"<{e.Name}*(Default)>";
        else if (spec.kind == AlphaCommandKind.Effect || e.Name is "JUDGELINEEXPAND" or "AUDIO" or "PVOVERLAY")
            command = $"<{e.Name}*(False)>";
        if (command != null && AlphaCommandGrammar.TryValidate(command[1..^1],(float)e.Bpm,out _)) _restores[e] = command;
    }

    private void FinishIntervals()
    {
        foreach (var items in _pendingChannels.Values)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var (e,reset,attack) = items[i];
                if (reset || _mixed.Contains(e) || i > 0 && items[i-1].Cue.Seconds == e.Seconds) continue;
                if (i+1 == items.Count)
                {
                    _intervals[e] = new(AlphaEnding.Open,double.PositiveInfinity,attack);
                    PrepareRestore(e,i == 0 ? null : items[i-1]);
                    continue;
                }
                var (next,off,release) = items[i+1];
                double edge = (double)next.Seconds;
                if (_mixed.Contains(next) || e.Stream != next.Stream || e.Name != next.Name ||
                    e.Seconds >= next.Seconds || (double)e.Seconds + attack > edge + 1e-6 ||
                    i+2 < items.Count && (items[i+2].Cue.Seconds == next.Seconds ||
                        off && (double)items[i+2].Cue.Seconds < edge + release - 1e-6)) continue;
                if (!off) _intervals[e] = new(AlphaEnding.Replaced,edge,attack) { NextValue = next };
                else
                {
                    _intervals[e] = new(AlphaEnding.Restore,edge + release,attack,release,next);
                    _owners[next] = e;
                }
            }
        }
        _pendingChannels.Clear();
        _registered.Clear();
        _mixed.Clear();
    }
}
