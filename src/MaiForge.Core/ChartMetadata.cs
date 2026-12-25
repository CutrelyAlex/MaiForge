// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

/// <summary>Song metadata shared by all difficulties. Offset is relative to the audio start.</summary>
public sealed record ChartMetadata(string? Title, string? Artist, decimal? FirstBeatSeconds);
