// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai;

public enum Cue { Answer, Tap, Break, Ex, Touch, Firework, Slide, BreakSlideStart, BreakSlideEnd, BreakAccent, TouchHold }
public readonly record struct SoundEvent(Cue Cue, long Frame, long End = long.MaxValue);

/// <summary>Chart-time sound events shared by playback and offline export.</summary>
public static class SoundPlan
{
    public static SoundEvent[] Build(SimaiDifficulty chart, int rate, double answerDelay = 0)
    {
        var events = new HashSet<SoundEvent>();
        long Frame(decimal time) => checked((long)Math.Round(time * rate));
        void Hit(Cue cue, decimal time) => events.Add(new(cue, Frame(time)));
        void Answer(decimal time) => Hit(Cue.Answer, time + (decimal)answerDelay);
        foreach (var note in chart.Notes)
        {
            if (note.IsFake) continue;
            var flags = Notation.Flags(note.Token);
            var start = note.TimeSeconds;
            bool hold = note.HoldLength is { Seconds: > 0 };
            if (Notation.Key(note) == 0 && !note.Mine && !note.IsFakeHead && !flags.HasFlag(NoteFlags.Headless))
            {
                Answer(start);
                Hit(Cue.Touch, start);
                if (hold)
                {
                    events.Add(new(Cue.TouchHold, Frame(start), Frame(note.EndSeconds)));
                    Answer(note.EndSeconds);
                    Hit(Cue.Touch, note.EndSeconds);
                }
                if (flags.HasFlag(NoteFlags.Firework)) Hit(Cue.Firework, note.EndSeconds);
            }
            else if (!note.Mine && !note.IsFakeHead && !flags.HasFlag(NoteFlags.Headless))
            {
                Answer(start);
                Hit(Cue.Tap, start);
                if (flags.HasFlag(NoteFlags.Ex)) Hit(Cue.Ex, start);
                if (flags.HasFlag(NoteFlags.Break))
                {
                    Hit(Cue.Break, start);
                    Hit(Cue.BreakAccent, start);
                }
                if (hold)
                {
                    Answer(note.EndSeconds);
                    Hit(flags.HasFlag(NoteFlags.Break) ? Cue.Break : Cue.Tap, note.EndSeconds);
                }
            }
            if (note.IsFakeSlide || note.Branches.Count == 0) continue;
            var parts = note.Token.Split('*');
            parts[0] = parts[0][Notation.PathParts().Match(parts[0]).Index..];
            for (int i = 0; i < parts.Length; i++)
            {
                var segments = note.Branches[i].Segments;
                if (note.Branches[i].Mine) continue;
                bool broken = note.Decoration != null ? note.Branches[i].Broken : parts[i].Contains('b');
                Hit(broken ? Cue.BreakSlideStart : Cue.Slide, segments[0].StartSeconds);
                if (broken) Hit(Cue.BreakSlideEnd, segments[^1].EndSeconds);
            }
        }
        // Overlapping TouchHolds share one continuous riser. Keep every distinct
        // head, release and firework, including releases inside a longer hold.
        var sorted = events.OrderBy(e => e.Frame).ThenBy(e => e.Cue).ToArray();
        int count = 0, riser = -1;
        foreach (var e in sorted)
        {
            if (e.Cue == Cue.TouchHold)
            {
                if (riser >= 0 && e.Frame < sorted[riser].End)
                {
                    var active = sorted[riser];
                    sorted[riser] = active with { End = Math.Max(active.End, e.End) };
                    continue;
                }
                riser = count;
            }
            sorted[count++] = e;
        }
        return count == sorted.Length ? sorted : sorted[..count];
    }
}
