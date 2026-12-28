// SPDX-License-Identifier: GPL-3.0-only
// From MajdataEdit MediaTimelineProject, MajdataPlayAlpha AlphaMediaTimeline
// and MajdataViewAlpha MediaTimelineController. All times are chart seconds.
using System.Text.Json;
using System.Text.Json.Serialization;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai.Alpha;

public sealed record AlphaMediaClip
{
    public int Track { get; init; }
    public int TrackIndex { get; init; }
    public string SourcePath { get; init; } = "";
    public double TimelineStart { get; init; }
    public double SourceOffset { get; init; }
    public double SourceDuration { get; init; }
    public double Duration { get; init; } = 1;
    public bool IsStillImage { get; init; }
    public double Volume { get; init; } = 1;
    public double FadeIn { get; init; }
    public double FadeOut { get; init; }
    public double Brightness { get; init; }
    public double Opacity { get; init; } = 1;
    [JsonIgnore] public double Cutoff { get; init; } = double.PositiveInfinity;
    [JsonIgnore] public double End => Math.Min(Cutoff, TimelineStart + Duration);
    [JsonIgnore] public bool Overlay => TrackIndex >= 2;

    public double Gain(double at) => at < TimelineStart || at >= End ? 0 :
        Math.Min(FadeIn > 0 ? Math.Min(1, (at - TimelineStart) / FadeIn) : 1,
            FadeOut > 0 ? Math.Min(1, (TimelineStart + Duration - at) / FadeOut) : 1);

    internal AlphaMediaClip Normalize()
    {
        if (string.IsNullOrWhiteSpace(SourcePath)) throw new InvalidDataException(Tr("工程的素材路径或类型无效。"));
        double duration = Math.Max(.01, Duration);
        return this with
        {
            TrackIndex = Math.Clamp(TrackIndex, 0, 1), TimelineStart = Math.Max(0, TimelineStart),
            SourcePath = SourcePath.Trim().Replace('\\', '/'), SourceOffset = Math.Max(0, SourceOffset),
            Duration = duration, SourceDuration = Math.Max(SourceDuration, Math.Max(0, SourceOffset) + duration),
            Volume = Math.Clamp(Volume, 0, 4), FadeIn = Math.Clamp(FadeIn, 0, duration),
            FadeOut = Math.Clamp(FadeOut, 0, duration), Opacity = Math.Clamp(Opacity, 0, 1),
            Brightness = Math.Clamp(Brightness, -1, 1)
        };
    }
}

public sealed class AlphaMediaPlan
{
    private sealed record Project(AlphaMediaClip?[]? Clips);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public AlphaMediaClip[] Clips { get; }
    public double End { get; }
    public bool HasAudio { get; }
    public bool HasVideo { get; }
    public static readonly AlphaMediaPlan Empty = new([]);

    private AlphaMediaPlan(AlphaMediaClip[] clips)
    {
        Clips = clips;
        End = clips.Where(c => double.IsFinite(c.End)).Select(c => c.End).DefaultIfEmpty(0).Max();
        HasAudio = clips.Any(c => c.Track == 1);
        HasVideo = clips.Any(c => c.Track == 0);
    }

    public static AlphaMediaPlan Read(SimaiDifficulty chart, string? root)
    {
        if (!chart.MajdataAlpha) return Empty;
        List<AlphaMediaClip> clips = [];
        if (root != null && File.Exists(AlphaAssets.LocalPath(root, AlphaAssets.Timeline)))
        {
            var file = AlphaAssets.LocalPath(root, AlphaAssets.Timeline);
            if (new FileInfo(file).Length > 8 * 1024 * 1024) throw new InvalidDataException(Tr("压缩包内容超出工程读取上限。"));
            foreach (var item in JsonSerializer.Deserialize<Project>(File.ReadAllBytes(file), Json)?.Clips ?? [])
            {
                if (item == null || item.Track is not (0 or 1)) continue;
                var clip = item.Normalize();
                if (!AlphaAssets.Supported(clip.SourcePath) || clip.End > int.MaxValue / 1000d || clip.SourceDuration > int.MaxValue / 1000d)
                    throw new InvalidDataException(Tr("工程的素材路径或类型无效。") + " " + clip.SourcePath);
                AlphaAssets.LocalPath(root, clip.SourcePath);
                clips.Add(clip);
            }
        }
        foreach (string name in new[] { "AUDIO", "PVOVERLAY" })
        {
            int previous = -1, outgoing = -1, lane = 2;
            foreach (var item in chart.Events.Where(e => e.Name == name).OrderBy(e => e.Seconds))
            {
                var args = AlphaArguments.Split(item.Value);
                double at = (double)item.Seconds;
                bool on = args.Length > 0 && bool.TryParse(args[0], out bool enabled) && enabled;
                double fade = args.Length > (on ? 2 : 1) && name == "PVOVERLAY"
                    ? Math.Max(0, AlphaArguments.Seconds(args[^1], item.Bpm)) : 0;
                if (outgoing >= 0 && clips[outgoing].End > at)
                    clips[outgoing] = clips[outgoing] with { Cutoff = at };
                outgoing = previous;
                if (previous != -1)
                {
                    var last = clips[previous];
                    clips[previous] = last with { Duration = at - last.TimelineStart + fade, FadeOut = fade };
                    previous = -1;
                }
                if (args.Length < 2 || !on) continue;
                string path = args[1].Trim('"').Replace('\\', '/');
                if (root != null) AlphaAssets.LocalPath(root, path);
                previous = clips.Count;
                clips.Add(new()
                {
                    Track = name == "AUDIO" ? 1 : 0, TrackIndex = lane, SourcePath = path,
                    TimelineStart = at, Duration = double.PositiveInfinity, FadeIn = fade,
                    IsStillImage = Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg"
                });
                lane = lane == 2 ? 3 : 2;
            }
        }
        return clips.Count == 0 ? Empty : new([.. clips.Where(c => c.Duration > 0).OrderBy(c => Math.Min(2, c.TrackIndex)).ThenBy(c => c.TimelineStart)]);
    }
}
