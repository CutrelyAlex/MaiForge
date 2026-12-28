// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;

namespace MaiForge.Desktop;

internal sealed record SoundMix(float Master, float Music, float Notes, float Answer, float[] Detail)
{
    public static SoundMix Default => new(1, .78f, .45f, .55f, Enumerable.Repeat(1f, LocalMedia.Names.Length).ToArray());
    public SoundMix Normalize()
    {
        static float Gain(float value) => Math.Clamp(value, 0, 1);
        return new(Gain(Master), Gain(Music), Gain(Notes), Gain(Answer),
            Detail?.Length == LocalMedia.Names.Length ? Detail.Select(Gain).ToArray() : Default.Detail);
    }
    public float Gain(Cue cue) => Master * (cue == Cue.Answer ? Answer : Notes * Detail[(int)cue]);
}

internal sealed class SoundVoices
{
    private readonly SoundEvent[] _events;
    private int _index;
    private readonly List<Voice> _voices = [];
    private record struct Voice(SoundEvent Event, short[] Samples, int Position);

    public SoundVoices(SimaiDifficulty chart, double delay, SoundEvent[]? events = null)
    {
        _events = events ?? SoundPlan.Build(chart, AudioTrack.Rate, delay);
        // Populate the cache off the audio callback thread.
        _ = LocalMedia.Answer;
    }
    public void Seek(double frame)
    {
        _index = 0;
        _voices.Clear();
        while (_index < _events.Length && _events[_index].Frame < frame)
        {
            var e = _events[_index++];
            if (frame >= e.End) continue;
            long age = (long)(frame - e.Frame);
            if (e.Cue == Cue.TouchHold || age < LocalMedia.Sample(e.Cue).Length / 2)
                Trigger(e, age);
        }
    }
    private void Trigger(SoundEvent e, long offset = 0)
    {
        var pcm = LocalMedia.Sample(e.Cue);
        if (pcm.Length == 0) return;
        _voices.Add(new Voice(e, pcm, (int)(offset % (pcm.Length / 2)) * 2));
    }
    public void Mix(double frame, SoundMix gains, ref double left, ref double right)
    {
        while (_index < _events.Length && _events[_index].Frame <= frame) Trigger(_events[_index++]);
        for (int j = _voices.Count - 1; j >= 0; j--)
        {
            var voice = _voices[j];
            var e = voice.Event;
            if (frame >= e.End) { _voices.RemoveAt(j); continue; }
            float gain = gains.Gain(e.Cue);
            if (e.Cue == Cue.TouchHold) gain *= (float)Math.Min(1, (e.End - frame) / 180);
            left += voice.Samples[voice.Position++] * gain;
            right += voice.Samples[voice.Position++] * gain;
            if (voice.Position >= voice.Samples.Length)
            {
                if (e.Cue != Cue.TouchHold) { _voices.RemoveAt(j); continue; }
                voice.Position = 0;
            }
            _voices[j] = voice;
        }
    }
}
