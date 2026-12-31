// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using MaiForge.Core;
using NAudio.Wave;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record AudioTrack(string Path, byte[] Pcm, float[] Peaks)
{
    public const int Rate = 48000;
    public double Duration => (double)Pcm.Length / (Rate * 4);

    public static async Task<AudioTrack> Load(string path, Ffmpeg tool, CancellationToken cancel = default, double? maxSeconds = null)
    {
        string[] limit = maxSeconds is > 0 ? ["-t", MediaEdit.N(maxSeconds.Value)] : [];
        using var p = tool.Start(["-v", "error", "-nostdin", "-i", path, .. limit, "-map", "0:a:0",
            "-ac", "2", "-ar", "48000", "-f", "s16le", "pipe:1"]);
        using var kill = cancel.Register(() => Ffmpeg.Stop(p));
        var stderr = p.StandardError.ReadToEndAsync();
        using var buffer = new MemoryStream();
        try
        {
            byte[] block = new byte[65536];
            int n;
            while ((n = await p.StandardOutput.BaseStream.ReadAsync(block, cancel).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + n > 512 * 1024 * 1024) throw new IOException(Tr("解码后超过 512 MiB，请截取所需片段。"));
                buffer.Write(block, 0, n);
            }
            await p.WaitForExitAsync(cancel).ConfigureAwait(false);
            if (p.ExitCode != 0 || buffer.Length < 4) throw new IOException(Tr("音频解码失败 ") + await stderr);
            var data = buffer.ToArray();
            return new AudioTrack(path, data, BuildPeaks(data));
        }
        finally { Ffmpeg.Stop(p); }
    }

    internal static float[] BuildPeaks(byte[] bytes)
    {
        var samples = MemoryMarshal.Cast<byte, short>(bytes);
        var peaks = new float[(samples.Length + 479) / 480];
        for (var i = 0; i < samples.Length; ++i)
        {
            var level = Math.Abs((int)samples[i]) / 32768f;
            if (level > peaks[i / 480]) peaks[i / 480] = level;
        }
        return peaks;
    }
}

// An editor-only listening bus. Export and final preview never attach one.
internal sealed record ListeningGuide(AudioTrack? Solo, long[] Clicks);

/// <summary>Device sample count drives both views. A silent clock allows preview without an audio device.</summary>
internal sealed class Transport : IDisposable
{
    private readonly Stopwatch _clock = new();
    private IAudioOutput? _device;
    private PreviewStream? _stream;
    private double _origin, _rate = 1;
    public bool Running => _clock.IsRunning;
    public bool Silent => _device == null;
    private double _loopStart, _loopEnd;
    private double Raw => _origin + _rate * (_device?.PlayedSeconds ?? _clock.Elapsed.TotalSeconds);

    public double Position
    {
        get
        {
            double t = Raw;
            return _loopEnd > _loopStart && t >= _loopEnd ? _loopStart + (t - _loopEnd) % (_loopEnd - _loopStart) : t;
        }
    }

    public void SetVolume(SoundMix mix)
    {
        if (_stream != null) _stream.Levels = mix;
    }

    public void SetGuide(ListeningGuide guide)
    {
        if (_stream?.Guide != null) _stream.Guide = guide;
    }

    public string? Start(double seconds, double rate, AudioTrack? track, SimaiDifficulty chart, SoundMix levels,
        bool metronome, double delay, double loopStart, double loopEnd, TimeSignature meter, long? limit = null, IntroSequence intro = default, long mainStart = 0,
        LeadIn lead = default, ClockCues cues = default, TrimPreview? trim = null, ListeningGuide? guide = null)
    {
        Dispose();
        _origin = seconds;
        _loopStart = loopStart; _loopEnd = loopEnd;
        _rate = rate;
        string? warning = levels.Answer > 0 && LocalMedia.Answer.Length == 0 ? Tr("未找到本地 answer.wav，正解音已静音。") : null;
        if (track != null || levels.Answer > 0 || levels.Notes > 0 || metronome || intro.Duration > 0 || cues.Count > 0)
        {
            try
            {
                _stream = new PreviewStream(track, chart, seconds, rate, levels, metronome, delay, loopStart, loopEnd, meter, cues, guide)
                {
                    Trim = trim, Limit = limit, Intro = intro, MainStart = mainStart, LeadSamples = (long)Math.Round(lead.Duration * AudioTrack.Rate)
                };
                _device = IAudioOutput.Start(_stream);
            }
            catch (Exception e)
            {
                Dispose();
                warning = Tr("音频设备不可用，继续静音预览 · ") + e.Message;
            }
        }
        _clock.Restart();
        return warning;
    }

    public void Dispose()
    {
        _clock.Reset();
        _device?.Dispose();
        _device = null;
        _stream = null;
    }

    public static void WriteMix(string path, AudioTrack? track, SimaiDifficulty chart, double seconds,
        SoundMix levels, CancellationToken token) =>
        WriteRange(path, track, chart, new ExportRange(0, seconds), levels, token);

    public static void WriteRange(string path, AudioTrack? track, SimaiDifficulty chart, ExportRange range,
        SoundMix levels, CancellationToken token, Action<int>? progress = null, double intro = 0, double? trailer = null,
        LeadIn lead = default, ClockCues cues = default, IntroSettings opening = default)
    {
        // A clean music stem is already PCM. Copy it by block, padding the
        // portion outside the track with silence without synthesizing cues.
        bool original = levels is { Master: 1, Music: 1, Notes: 0, Answer: 0 };
        var mixer = original ? null : new PreviewStream(track, chart, range.Start, 1, levels, false, 0, 0, 0, TimeSignature.CommonTime);
        using var writer = new WaveFileWriter(path, mixer?.WaveFormat ?? new WaveFormat(AudioTrack.Rate, 16, 2));
        var block = new byte[AudioTrack.Rate * 4];
        long length = (long)Math.Round(intro * AudioTrack.Rate);
        long leadSamples = (long)Math.Round(lead.Duration * AudioTrack.Rate);
        if ((length + leadSamples + range.Samples) * 4 + 64 > uint.MaxValue) throw new IOException(Tr("区间无效或超出 WAV 文件大小限制。"));
        if (intro > 0)
        {
            for (long i = 0; i < length; i += AudioTrack.Rate)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(AudioTrack.Rate, length - i);
                new IntroSequence(intro, trailer, opening).Audio(MemoryMarshal.Cast<byte, short>(track?.Pcm ?? []),
                    MemoryMarshal.Cast<byte, short>(block.AsSpan(0, count * 4)), i, levels);
                writer.Write(block, 0, count * 4);
            }
        }
        for (long left = leadSamples; left > 0; left -= AudioTrack.Rate)
        {
            token.ThrowIfCancellationRequested();
            int bytes = (int)Math.Min(AudioTrack.Rate, left) * 4;
            cues.Render(MemoryMarshal.Cast<byte, short>(block.AsSpan(0, bytes)), left, leadSamples, levels.Master);
            writer.Write(block, 0, bytes);
        }
        long frames = range.Samples;
        progress?.Invoke(0);
        int last = 0;
        while (frames > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(AudioTrack.Rate, frames);
            if (mixer != null) mixer.Read(block, 0, count * 4);
            else
            {
                long start = range.Limit - frames;
                long first = Math.Max(start, 0);
                long end = Math.Min(start + count, track?.Pcm.Length / 4 ?? 0);
                if (end - first < count) Array.Clear(block, 0, count * 4);
                if (first < end) Buffer.BlockCopy(track!.Pcm, (int)first * 4, block, (int)(first - start) * 4, (int)(end - first) * 4);
            }
            cues.MixSong(MemoryMarshal.Cast<byte, short>(block.AsSpan(0, count * 4)), range.Samples - frames,
                leadSamples, levels.Master);
            writer.Write(block, 0, count * 4);
            frames -= count;
            int percent = (int)((range.Samples - frames) * 100 / range.Samples);
            if (percent != last) progress?.Invoke(last = percent);
        }
    }

    internal sealed class PreviewStream : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new(AudioTrack.Rate, 16, 2);
        private readonly byte[] _data;
        private readonly double _rate;
        private double _sample;
        public TrimPreview? Trim { get; init; }
        public long? Limit { get; init; }
        public IntroSequence Intro { get; init; }
        public long MainStart { get; init; }
        public long LeadSamples { get; init; }
        private readonly ClockCues _countIn;
        private readonly long[] _beats;
        private readonly SoundVoices _voices;
        private readonly double _from, _to;
        private int _index, _beatAge = 1200;
        public volatile SoundMix Levels;
        public volatile ListeningGuide? Guide;
        private const int FadeFrames = 384;
        private int _fade, _clickIndex, _clickAge = 720;
        private byte[] _playing, _previous = [];
        private long[] _clicks;

        public PreviewStream(AudioTrack? track, SimaiDifficulty chart, double seconds, double rate, SoundMix levels,
            bool metronome, double delay, double loopStart, double loopEnd, TimeSignature meter, ClockCues cues = default,
            ListeningGuide? guide = null)
        {
            _data = track?.Pcm ?? [];
            Guide = guide;
            _playing = guide?.Solo?.Pcm ?? _data;
            _clicks = guide?.Clicks ?? [];
            _voices = new SoundVoices(chart, delay);
            _from = loopStart * AudioTrack.Rate;
            _to = loopEnd * AudioTrack.Rate;
            Levels = levels;
            _sample = Math.Round(seconds * AudioTrack.Rate);
            _rate = rate;
            List<long> hits = [];
            if (metronome)
            {
                double end = Math.Max(track?.Duration ?? 0, (double)chart.Notes.Select(n => n.EndSeconds).DefaultIfEmpty().Max() + 10);
                int start = (int)Math.Max(0, Math.Floor(chart.Tempo.BeatAtSeconds((decimal)Math.Min(seconds, loopStart)) * meter.Denominator / 4));
                for (int i = start; i < start + 100000; ++i)
                {
                    var frame = chart.Tempo.SampleAt(meter.AtPulse(i), AudioTrack.Rate);
                    if (frame > end * AudioTrack.Rate) break;
                    hits.Add(frame);
                }
            }
            _countIn = cues;
            _beats = hits.ToArray();
            SeekEvents();
        }

        private void SeekEvents()
        {
            _index = 0;
            while (_index < _beats.Length && _beats[_index] < _sample - 2) ++_index;
            _voices.Seek(_sample);
            _beatAge = 1200;
            SeekClicks();
        }

        private void SeekClicks()
        {
            int first = Array.BinarySearch(_clicks, (long)Math.Ceiling(_sample - .001));
            _clickIndex = first < 0 ? ~first : first;
            _clickAge = 720;
        }

        private static double ReadSample(ReadOnlySpan<short> data, int frame, int channel, double fraction)
        {
            if ((uint)frame >= (uint)(data.Length / 2)) return 0;
            int index = frame * 2 + channel;
            double sample = data[index];
            return index + 2 < data.Length ? sample + (data[index + 2] - sample) * fraction : sample;
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            var source = MemoryMarshal.Cast<byte, short>(_data);
            var dest = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, count));
            if (Trim is { } cut)
            {
                for (int i = 0; i < dest.Length; i += 2, _sample++)
                {
                    int index = (int)_sample * 2;
                    double level = cut.Level(_sample / AudioTrack.Rate);
                    for (int ch = 0; ch < 2; ++ch)
                        dest[i + ch] = (uint)(index + ch) < source.Length
                            ? (short)Math.Clamp(source[index + ch] * level, short.MinValue, short.MaxValue) : (short)0;
                }
                return count;
            }
            if ((Intro.Duration > 0 || LeadSamples > 0) && _sample < MainStart)
            {
                int frames = (int)Math.Min(dest.Length / 2, MainStart - _sample);
                var preRoll = dest[..(frames * 2)];
                long untilLead = MainStart - LeadSamples - (long)_sample;
                int introFrames = (int)Math.Clamp(untilLead, 0, frames);
                if (introFrames > 0)
                {
                    long offsetFrames = (long)Math.Round(Intro.Duration * AudioTrack.Rate) - untilLead;
                    Intro.Audio(source, preRoll[..(introFrames * 2)], offsetFrames, Levels);
                }
                if (frames > introFrames)
                    _countIn.Render(preRoll[(introFrames * 2)..], MainStart - (long)_sample - introFrames, LeadSamples, Levels.Master);
                dest = dest[(frames * 2)..];
                _sample += frames;
                if (_sample >= MainStart) SeekEvents();
            }
            if (Guide is { } guide)
            {
                // Swap sources at the existing sample position without restarting the device.
                var current = guide.Solo?.Pcm ?? _data;
                if (current != _playing && _fade == 0)
                {
                    _previous = _playing;
                    _playing = current;
                    _fade = FadeFrames;
                }
                if (guide.Clicks != _clicks) { _clicks = guide.Clicks; SeekClicks(); }
                source = MemoryMarshal.Cast<byte, short>(_playing);
            }
            long songOffset = (long)_sample - MainStart;
            var previous = MemoryMarshal.Cast<byte, short>(_previous);
            for (int i = 0; i < dest.Length; i += 2, _sample += _rate)
            {
                if (Limit.HasValue && _sample >= Limit.Value)
                {
                    dest[i..].Clear();
                    break;
                }
                if (_to > _from && _sample >= _to)
                {
                    _sample = _from + (_sample - _to) % (_to - _from);
                    SeekEvents();
                }
                while (_index < _beats.Length && _beats[_index] <= _sample)
                {
                    _index++;
                    _beatAge = 0;
                }
                var gains = Levels;
                double tick = _beatAge < 1200 ? 9000 * gains.Master * Math.Sin(_beatAge * .14) * Math.Exp(-_beatAge / 145d) : 0;
                if (_beatAge < 1200) ++_beatAge;
                while (_clickIndex < _clicks.Length && _clicks[_clickIndex] <= _sample)
                {
                    _clickIndex++;
                    _clickAge = 0;
                }
                if (_clickAge < 720)
                {
                    tick += 8200 * gains.Master * Math.Sin(_clickAge * .32) * Math.Exp(-_clickAge / 104d);
                    _clickAge++;
                }
                double left = tick, right = tick;
                _voices.Mix(_sample, gains, ref left, ref right);
                int frame = (int)Math.Floor(_sample);
                for (int ch = 0; ch < 2; ++ch)
                {
                    double value = ReadSample(source, frame, ch, _sample - frame);
                    if (_fade > 0)
                        value += (ReadSample(previous, frame, ch, _sample - frame) - value) * _fade / FadeFrames;
                    dest[i + ch] = (short)Math.Clamp(value * gains.Music * gains.Master + (ch == 0 ? left : right), -32768, 32767);
                }
                if (_fade > 0 && --_fade == 0) _previous = [];
            }
            if (_countIn.Count > 0)
            {
                int frames = Limit is long end ? (int)Math.Clamp(end - MainStart - songOffset, 0, dest.Length / 2) : dest.Length / 2;
                _countIn.MixSong(dest[..(frames * 2)], songOffset, LeadSamples, Levels.Master);
            }
            return count;
        }
    }
}
