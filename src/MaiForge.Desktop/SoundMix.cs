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
    private const int FadeFrames = 180;
    private const double Release = 1d / (AudioTrack.Rate * .040);
    private double _limiter = 1;
    private readonly List<Voice> _voices = [];
    private record struct Voice(SoundEvent Event, short[] Samples, int Position);

    public SoundVoices(SimaiDifficulty chart, double delay)
    {
        _events = SoundPlan.Build(chart, AudioTrack.Rate, delay);
        // Fade the previous sample just before the next attack of the same
        // kind. Scheduling this here also makes seeking skip superseded tails.
        Span<long> next = stackalloc long[LocalMedia.Names.Length];
        next.Fill(long.MaxValue);
        for (int i = _events.Length - 1; i >= 0; i--)
        {
            var e = _events[i];
            if (e.Cue == Cue.TouchHold) continue;
            _events[i] = e with { End = next[(int)e.Cue] };
            next[(int)e.Cue] = e.Frame;
        }
        // Populate the cache off the audio callback thread.
        _ = LocalMedia.Answer;
    }
    public void Seek(double frame)
    {
        _index = 0;
        _limiter = 1;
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
        double l = 0, r = 0;
        float loudest = 0;
        int audible = 0;
        for (int j = _voices.Count - 1; j >= 0; j--)
        {
            var voice = _voices[j];
            var e = voice.Event;
            if (frame >= e.End) { _voices.RemoveAt(j); continue; }
            float gain = gains.Gain(e.Cue);
            if (gain > 0)
            {
                loudest = Math.Max(loudest, gain);
                audible++;
            }
            if (e.End - frame < FadeFrames) gain *= (float)((e.End - frame) / FadeFrames);
            l += voice.Samples[voice.Position++] * gain;
            r += voice.Samples[voice.Position++] * gain;
            if (voice.Position >= voice.Samples.Length)
            {
                if (e.Cue != Cue.TouchHold) { _voices.RemoveAt(j); continue; }
                voice.Position = 0;
            }
            _voices[j] = voice;
        }

        // Different cues can still coincide. Allow 3 dB over the loudest cue,
        // link both channels and release smoothly. Leave music and clicks alone.
        if (audible == 0)
        {
            _limiter = 1;
            return;
        }
        if (_limiter < 1)
        {
            _limiter += (1 - _limiter) * Release;
            // Finish release below 1/30 of one PCM step. Otherwise attenuation
            // persists indefinitely and truncates integer samples after a peak.
            if (1 - _limiter < 1e-6) _limiter = 1;
        }
        if (audible > 1)
        {
            double peak = Math.Max(Math.Abs(l), Math.Abs(r));
            double ceiling = 32768 * Math.Min(.96 * gains.Master, Math.Sqrt(2) * loudest);
            if (peak * _limiter > ceiling) _limiter = ceiling / peak;
        }
        left += l * _limiter;
        right += r * _limiter;
    }
}
