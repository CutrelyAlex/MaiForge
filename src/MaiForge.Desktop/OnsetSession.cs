// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using MaiForge.Core;

namespace MaiForge.Desktop;

// Listening sources live only for the current decoded recording. They are not project media.
internal sealed class OnsetSession(AudioTrack music)
{
    internal enum Part { File, Percussion, Drums, Bass, Vocals, Other }
    internal sealed record Stem(AudioTrack Audio, AudioTrack Minus, Part Kind)
    {
        internal bool Extracted => Kind == Part.Percussion;
        internal bool Separated => Kind >= Part.Drums;
    }
    internal RhythmPulse[]? DrumHits;
    // null until the user asks to analyze this recording. Drum monitoring has independent visibility.
    internal bool? RegularVisible;
    internal bool ShowDrums, DrumsVisible = true;
    internal bool Showing => ShowDrums ? DrumsVisible : RegularVisible == true;
    internal readonly AudioTrack Music = music;
    internal readonly List<Stem> Stems = [];
    internal Stem? Selected;
    internal int Listen, Source;
    internal AudioTrack? Solo => Listen switch { 1 => Selected?.Audio, 2 => Selected?.Minus, _ => null };
    internal AudioTrack Reference => Source switch
    {
        0 => Solo ?? Music, 1 => Music, _ => Selected?.Audio ?? Music
    };

    private readonly Dictionary<AudioTrack, OnsetAnalysis> _cache = new();
    private readonly Dictionary<AudioTrack, OnsetAnalysis> _blends = new();

    internal void Remove(Stem stem)
    {
        Stems.Remove(stem);
        _cache.Remove(stem.Audio);
        _cache.Remove(stem.Minus);
        _blends.Remove(stem.Audio);
        if (Selected == stem)
        {
            Selected = Stems.FirstOrDefault();
            Listen = Source = 0;
        }
    }

    internal async Task<OnsetAnalysis> Analyze(CancellationToken cancel)
    {
        var track = Reference;
        bool blend = Source == 3 && track != Music;
        if (blend && _blends.TryGetValue(track, out var found)) return found;
        var result = await Read(track);
        if (!blend) return result;
        var original = await Read(Music);
        var mixed = await Task.Run(() => original.Blend(result, cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        return _blends[track] = mixed;

        async Task<OnsetAnalysis> Read(AudioTrack audio)
        {
            cancel.ThrowIfCancellationRequested();
            if (_cache.TryGetValue(audio, out var cached)) return cached;
            var curve = await Task.Run(() => OnsetAnalysis.Analyze(MemoryMarshal.Cast<byte, short>(audio.Pcm), cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            return _cache[audio] = curve;
        }
    }

    internal Stem Prepare(AudioTrack? input, CancellationToken cancel, IProgress<int>? progress = null, Part kind = Part.File)
    {
        cancel.ThrowIfCancellationRequested();
        if (input == null)
        {
            kind = Part.Percussion;
            var pcm = new byte[Music.Pcm.Length];
            Percussion.Extract(MemoryMarshal.Cast<byte, short>(Music.Pcm), MemoryMarshal.Cast<byte, short>(pcm.AsSpan()), cancel, progress);
            input = new("", pcm, AudioTrack.BuildPeaks(pcm));
        }
        var diff = new byte[Music.Pcm.Length];
        var music = MemoryMarshal.Cast<byte, short>(Music.Pcm);
        var source = MemoryMarshal.Cast<byte, short>(input.Pcm);
        var output = MemoryMarshal.Cast<byte, short>(diff.AsSpan());
        for (int i = 0; i < output.Length; i++)
        {
            if ((i & 65535) == 0) cancel.ThrowIfCancellationRequested();
            int sample = music[i] - (i < source.Length ? source[i] : 0);
            output[i] = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
        }
        return new(input, new("", diff, AudioTrack.BuildPeaks(diff)), kind);
    }
}
