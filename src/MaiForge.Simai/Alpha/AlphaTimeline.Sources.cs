// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

public sealed partial class AlphaTimeline
{
    private readonly Dictionary<int,double[]> _liveTimes;
    private readonly Dictionary<int,(AlphaEvent? Head, AlphaEvent? Slide)> _fakeSources = [];

    private void IndexFakeSources(SimaiDifficulty chart)
    {
        if (!chart.Events.Any(e => e.Name == "FAKE")) return;
        var notes = chart.Notes.ToLookup(n => n.Stream);
        foreach (var stream in chart.Events.Where(e => e.Name == "FAKE").GroupBy(e => e.Stream))
        {
            var states = new AlphaFakeState();
            var events = stream.OrderBy(e => e.Span.Start).ToArray();
            var chords = notes[stream.Key].ToLookup(n => n.TimeSeconds);
            int at = 0;
            foreach (var n in notes[stream.Key])
            {
                if (n.Carrier) continue;
                while (at < events.Length && events[at].Span.Start < n.Span.Start) states.Apply(events[at++]);
                bool each = chords[n.TimeSeconds].Skip(1).Any();
                var flags = Notation.Flags(n.Token);
                var head = states.Resolve(AlphaArguments.Target(n), flags.HasFlag(NoteFlags.Break), each);
                var slide = n.Branches.Count > 0 ? states.Resolve("slide",flags.HasFlag(NoteFlags.SlideBreak),each) : default;
                if (head.Source != null || slide.Source != null) _fakeSources[n.Span.Start] = (head.Source,slide.Source);
            }
        }
    }

    // A V command can affect a head before its hit, or partway through a hold.
    // Visit only source changes during that object's lifetime, never every frame.
    public AlphaEvent[] Sources(SimaiNote n, float speed, float touchSpeed, double starLead)
    {
        var sources = new HashSet<AlphaEvent>(ReferenceEqualityComparer.Instance);
        var flags = Notation.Flags(n.Token);
        bool broken = flags.HasFlag(NoteFlags.Break);
        var type = AlphaArguments.Target(n);
        double hit = (double)n.TimeSeconds;
        if (_fakeSources.TryGetValue(n.Span.Start, out var fake))
        {
            if (fake.Head != null && !flags.HasFlag(NoteFlags.Headless)) sources.Add(fake.Head);
            if (fake.Slide != null) sources.Add(fake.Slide);
        }
        void Add(Change? change)
        {
            if (change != null) sources.Add(change.Source);
        }
        void StyleAt(string target, bool isBreak, bool? mine, double time)
        {
            var (size,angle,opacity,color) = ResolveStyle(n,target,isBreak,time,mine);
            Add(size); Add(angle); Add(opacity); Add(color);
        }
        void During(double start,double end,Action<double> sample)
        {
            if (start > end) return;
            sample(start);
            if (!_liveTimes.TryGetValue(n.Stream,out var times)) return;
            int index = Array.BinarySearch(times,start);
            for (int i=index < 0 ? ~index : index+1; i<times.Length && times[i]<=end; i++) sample(times[i]);
        }
        if (!flags.HasFlag(NoteFlags.Headless))
        {
            bool touch = n.Kind is SimaiNoteKind.Touch or SimaiNoteKind.TouchHold;
            var scroll = Scroll(n,type,broken);
            string channel = n.Mine && Is("mine") ? "mine" : broken && Is("break") ? "break" :
                _each.Contains((n.Stream,BeatTime(n))) && Is("each") ? "each" : Is(type) ? type : "";
            bool Is(string key) => ReferenceEquals(scroll,_scroll.GetValueOrDefault((n.Stream,key)));
            if (!n.Carrier || n.HoldLength != null)
            {
                void MotionState(string key) => Add(Typed(n,key,type,broken,hit) ?? Lookup(n.Stream,key,"",hit));
                MotionState("HS");
                if (!touch && !n.Carrier)
                {
                    MotionState("SPAWN"); MotionState("DESTROY"); MotionState("SPAWNMODE"); MotionState("BOUNCE");
                }
            }
            double start = n.Carrier ? hit : Math.Min(hit,Motion(n,hit,speed,touchSpeed).Appearance);
            double end = n.Carrier || n.HoldLength != null ? (double)n.EndSeconds : hit;
            During(start,end,t =>
            {
                StyleAt(type,broken,null,t);
                if (!n.Carrier && !touch) Add(LineSource(n,broken,t));
                if (!n.Carrier || n.HoldLength != null)
                    Add(Lookup(n.Stream,"SV",channel,t) ?? Lookup(n.Stream,"SV","",t));
            });
        }
        if (n.Branches.Count > 0)
        {
            Add(Lookup(n.Stream,"HS","slide",hit));
            double start = SlideFade(n,hit,starLead).Appearance;
            foreach (var branch in n.Branches)
            {
                double end = (double)branch.Segments[^1].EndSeconds;
                During(start,end,t =>
                {
                    StyleAt("slide",branch.Broken,branch.Mine,t);
                    StyleAt("slidestar",branch.Broken,branch.Mine,t);
                });
                During((double)branch.Segments[0].StartSeconds,end,t => Add(Lookup(n.Stream,"SV","slide",t)));
            }
        }
        return sources.OrderBy(e=>e.Seconds).ThenBy(e=>e.Span.Start).ToArray();
    }
}
