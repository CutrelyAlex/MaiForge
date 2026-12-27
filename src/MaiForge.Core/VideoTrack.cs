// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Immutable;
using System.Text.Json.Serialization;
using static MaiForge.Core.Messages;

namespace MaiForge.Core;

public enum VideoTail { Background, Hold, Black }
public enum VideoSizing { Fill, Fit }

// Original time = processed source time + OffsetMs. An external original is optional on reopen.
public sealed record VideoOrigin(long OffsetMs, string? Source);

// Source is a file name on disk and resolved once on entry to the editor.
// Milliseconds keep adjacent edges identical across splits and JSON round trips.
public sealed record VideoClip(string Source, long SourceMs, long StartMs, long InMs, long DurationMs,
    VideoTail Tail = VideoTail.Background, VideoSizing Sizing = VideoSizing.Fill, int Brightness = 100,
    long FadeInMs = 0, long FadeOutMs = 0, long FadeInElapsedMs = 0, long FadeOutRemainingMs = 0,
    int TrackIndex = 0, double Volume = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VideoOrigin? Origin { get; init; }
    // Duration includes black frames. InMs always names the first real source frame.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long BlackLeadMs { get; init; }
    [JsonIgnore] public long ContentMs => DurationMs - BlackLeadMs;
    [JsonIgnore] public long EndMs => StartMs + DurationMs;
    public VideoClip Trim(long left, long right)
    {
        long delta = left - StartMs;
        long consumed = delta < 0 ? delta : Math.Max(0, delta - BlackLeadMs);
        return this with
        {
            StartMs = left, InMs = InMs + consumed, DurationMs = right - left,
            BlackLeadMs = Math.Min(right - left, BlackLeadMs - (delta - consumed)),
            FadeInElapsedMs = Math.Max(0, FadeInElapsedMs + consumed),
            FadeOutRemainingMs = Math.Max(0, FadeOutRemainingMs + EndMs - right)
        };
    }

    public (VideoClip Left, VideoClip Right) Split(long at)
    {
        if (at <= StartMs || at >= EndMs) throw new ArgumentOutOfRangeException(nameof(at));
        // Preserve both ramps even when the cut passes through a fade.
        return (Trim(StartMs, at), Trim(at, EndMs));
    }
}

public readonly record struct VideoSample(VideoClip? Clip, double SourceTime = 0, double Light = 1, bool Black = false);

public sealed record VideoTrack(ImmutableArray<VideoClip> Clips, bool Hidden = false)
{
    public static VideoTrack Empty { get; } = new([]);
    [JsonIgnore] public bool Visible => !Hidden && !Clips.IsDefaultOrEmpty;
    [JsonIgnore] public bool CanCopy => Clips is [var c] && c.StartMs == 0 && c.InMs == 0 &&
        c.BlackLeadMs == 0 && c.SourceMs == c.DurationMs && c.Tail == VideoTail.Hold && c.Sizing == VideoSizing.Fill &&
        c.FadeInMs == 0 && c.FadeOutMs == 0 && c.Brightness == 100 &&
        Path.GetExtension(c.Source).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

    public VideoTrack MapSources(Func<string, string> map, Func<string, string?>? mapOrigin = null) =>
        this with
        {
            Clips = [.. Clips.Select(c => c with
            {
                Source = map(c.Source),
                Origin = mapOrigin != null && c.Origin is { Source: { } file } origin
                    ? origin with { Source = mapOrigin(file) } : c.Origin
            })]
        };

    public VideoTrack Validate()
    {
        if (Clips.IsDefault) throw new FormatException(Tr("背景视频轨道无效。"));
        long end = 0;
        foreach (var c in Clips)
        {
            if (c == null || string.IsNullOrWhiteSpace(c.Source) || c.TrackIndex != 0 || c.Volume != 0 ||
                c.Origin?.OffsetMs is < int.MinValue or > int.MaxValue ||
                c.SourceMs is <= 0 or > int.MaxValue || c.StartMs < end || c.StartMs > int.MaxValue || c.EndMs > int.MaxValue ||
                c.InMs < 0 || c.DurationMs <= 0 || c.DurationMs > int.MaxValue ||
                c.BlackLeadMs < 0 || c.BlackLeadMs > c.DurationMs || c.InMs > c.SourceMs - c.ContentMs ||
                c.Brightness is < 0 or > 100 || !Enum.IsDefined(c.Sizing) || !Enum.IsDefined(c.Tail) ||
                c.FadeInMs is < 0 or > int.MaxValue || c.FadeOutMs is < 0 or > int.MaxValue ||
                c.FadeInElapsedMs is < 0 or > int.MaxValue || c.FadeOutRemainingMs is < 0 or > int.MaxValue)
                throw new FormatException(Tr("片段重叠或超出素材范围。"));
            end = c.EndMs;
        }
        return this;
    }

    public VideoTrack Replace(VideoClip? old, params VideoClip[] insert) =>
        (this with { Clips = [.. Clips.Where(c => c != old).Concat(insert).OrderBy(c => c.StartMs)] }).Validate();

    public VideoSample Sample(double seconds)
    {
        if (!Visible) return default;
        double time = Math.Round(seconds * 1000, 6);
        int lo = 0, hi = Clips.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Clips[mid].StartMs <= time) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return default;
        var c = Clips[lo - 1];
        if (time >= c.EndMs)
        {
            if (c.Tail != VideoTail.Hold) return new(null, Black: c.Tail == VideoTail.Black);
            time = c.EndMs - .01; // Never pick the first frame after a trimmed out-point.
        }
        double elapsed = time - c.StartMs - c.BlackLeadMs;
        if (elapsed < 0) return new(null, Black: true);
        double fadeIn = c.FadeInMs == 0 ? 1 : (elapsed + c.FadeInElapsedMs) / c.FadeInMs;
        double fadeOut = c.FadeOutMs == 0 ? 1 : (c.ContentMs - elapsed + c.FadeOutRemainingMs) / c.FadeOutMs;
        return new(c, (c.InMs + elapsed) / 1000, c.Brightness * .01 * Math.Min(1, fadeIn) * Math.Min(1, fadeOut));
    }
}
