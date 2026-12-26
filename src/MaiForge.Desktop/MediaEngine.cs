// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using MaiForge.Core;
using NAudio.Wave;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal static class Ffmpeg
{
    public static Process Start(string[] args, bool input = false)
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MaiForge", "tools", "ffmpeg.exe");
        var exe = Environment.GetEnvironmentVariable("MAIFORGE_FFMPEG") ?? (File.Exists(installed) ? installed : "ffmpeg");
        var info = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = input,
            RedirectStandardOutput = !input,
            RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        try { return Process.Start(info)!; }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException(Tr("无法启动 FFmpeg，请运行 tools\\setup-ffmpeg.ps1 或设置 MAIFORGE_FFMPEG。"), ex);
        }
    }

    public static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { }
    }
}

internal sealed record AudioTrack(string Path, byte[] Pcm, float[] Peaks)
{
    public const int Rate = 48000;
    public double Duration => (double)Pcm.Length / (Rate * 4);

    public static async Task<AudioTrack> Load(string path, CancellationToken cancel = default)
    {
        using var p = Ffmpeg.Start(["-v", "error", "-nostdin", "-i", path, "-map", "0:a:0",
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

    private static float[] BuildPeaks(byte[] bytes)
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

/// <summary>Device sample count drives both views. A silent clock allows preview without an audio device.</summary>
internal sealed class Transport : IDisposable
{
    private readonly Stopwatch _clock = new();
    private WaveOutEvent? _device;
    private PreviewStream? _stream;
    private double _origin, _rate = 1;
    public bool Running => _clock.IsRunning;
    public bool Silent => _device == null;
    private double _loopStart, _loopEnd;
    private double Raw => _origin + _rate * (_device is { PlaybackState: PlaybackState.Playing } d
        ? d.GetPosition() / (4d * AudioTrack.Rate) : _clock.Elapsed.TotalSeconds);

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

    public string? Start(double seconds, double rate, AudioTrack? track, SimaiDifficulty chart, SoundMix levels,
        bool metronome, double delay, double loopStart, double loopEnd, TimeSignature meter)
    {
        Dispose();
        _origin = seconds;
        _loopStart = loopStart; _loopEnd = loopEnd;
        _rate = rate;
        string? warning = levels.Answer > 0 && LocalMedia.Answer.Length == 0 ? Tr("未找到本地 answer.wav，正解音已静音。") : null;
        if (track != null || levels.Answer > 0 || levels.Notes > 0 || metronome)
        {
            try
            {
                _stream = new PreviewStream(track, chart, seconds, rate, levels, metronome, delay, loopStart, loopEnd, meter);
                _device = new WaveOutEvent { DesiredLatency = 70, NumberOfBuffers = 3 };
                _device.Init(_stream);
                _device.Play();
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
        _device?.Stop();
        _device?.Dispose();
        _device = null;
        _stream = null;
    }

    public static void WriteMix(string path, AudioTrack? track, SimaiDifficulty chart, double seconds,
        SoundMix levels, CancellationToken token)
    {
        var mixer = new PreviewStream(track, chart, 0, 1, levels, false, 0, 0, 0, TimeSignature.CommonTime);
        using var writer = new WaveFileWriter(path, mixer.WaveFormat);
        var block = new byte[AudioTrack.Rate * 4];
        long frames = checked((long)Math.Ceiling(seconds * AudioTrack.Rate));
        while (frames > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(AudioTrack.Rate, frames);
            mixer.Read(block, 0, count * 4);
            writer.Write(block, 0, count * 4);
            frames -= count;
        }
    }

    private sealed class PreviewStream : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new(AudioTrack.Rate, 16, 2);
        private readonly byte[] _data;
        private readonly double _rate;
        private double _sample;
        private readonly long[] _beats;
        private readonly SoundVoices _voices;
        private readonly double _from, _to;
        private int _index, _beatAge = 1200;
        public volatile SoundMix Levels;

        public PreviewStream(AudioTrack? track, SimaiDifficulty chart, double seconds, double rate, SoundMix levels,
            bool metronome, double delay, double loopStart, double loopEnd, TimeSignature meter)
        {
            _data = track?.Pcm ?? [];
            _voices = new SoundVoices(chart, delay);
            _from = loopStart * AudioTrack.Rate;
            _to = loopEnd * AudioTrack.Rate;
            Levels = levels;
            _sample = seconds * AudioTrack.Rate;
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
            _beats = hits.ToArray();
            SeekEvents();
        }

        private void SeekEvents()
        {
            _index = 0;
            while (_index < _beats.Length && _beats[_index] < _sample - 2) ++_index;
            _voices.Seek(_sample);
            _beatAge = 1200;
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            var source = MemoryMarshal.Cast<byte, short>(_data);
            var dest = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, count));
            for (int i = 0; i < dest.Length; i += 2, _sample += _rate)
            {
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
                double left = tick, right = tick;
                _voices.Mix(_sample, gains, ref left, ref right);
                int frame = (int)Math.Floor(_sample);
                for (int ch = 0; ch < 2; ++ch)
                {
                    int index = frame * 2 + ch;
                    double value = 0;
                    if (frame >= 0 && frame < source.Length / 2)
                    {
                        value = source[index];
                        if (index + 2 < source.Length) value += (source[index + 2] - value) * (_sample - frame);
                    }
                    dest[i + ch] = (short)Math.Clamp(value * gains.Music * gains.Master + (ch == 0 ? left : right), -32768, 32767);
                }
            }
            return count;
        }
    }
}
