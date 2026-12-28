// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaiForge.Core;

/// <summary>Editor state belongs to .maiforge/project.json. The chart always stays in maidata.txt.</summary>
public sealed record MaiForgeProjectFile
{
    public int SchemaVersion { get; init; } = 1;
    public bool MajdataAlpha { get; init; }
    public string? SelectedDifficulty { get; init; }
    public string? AudioFile { get; init; }
    public string? BackgroundFile { get; init; }
    public string? VideoFile { get; init; }
    public VideoTrack? VideoTrack { get; init; }
    public TimeSignature Meter { get; init; } = TimeSignature.CommonTime;
    public double[] Markers { get; init; } = [];
    public double LoopStart { get; init; }
    public double LoopEnd { get; init; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}
