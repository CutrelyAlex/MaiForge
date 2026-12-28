// SPDX-License-Identifier: GPL-3.0-only
// MajdataEdit MediaTimelineProject. Rewrite only the selected clip's changed
// fields so IDs, unrelated lanes and newer, unknown project keys survive.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai.Alpha;

public sealed class AlphaMediaSheet
{
    private const int Limit = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static readonly AlphaMediaSheet Empty = new(null);
    internal byte[]? Original { get; }
    public IReadOnlyList<AlphaMediaClip> Clips { get; }

    public static AlphaMediaSheet Load(string? root)
    {
        if (root == null) return Empty;
        var path = AlphaAssets.LocalPath(root, AlphaAssets.Timeline);
        if (!File.Exists(path)) return Empty;
        if (new FileInfo(path).Length > Limit) throw new InvalidDataException(Tr("压缩包内容超出工程读取上限。"));
        var sheet = new AlphaMediaSheet(File.ReadAllBytes(path));
        foreach (var clip in sheet.Clips) AlphaAssets.LocalPath(root, clip.SourcePath);
        return sheet;
    }

    public byte[] Encode() => Original == null ? """{"Version":1,"Clips":[]}"""u8.ToArray() : (byte[])Original.Clone();

    private JsonObject Tree()
    {
        var bytes = Original ?? Encode();
        var content = bytes.AsSpan();
        if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
        return JsonNode.Parse(content, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject
            ?? throw new JsonException(AlphaAssets.Timeline);
    }

    internal AlphaMediaSheet(byte[]? bytes)
    {
        if (bytes?.Length > Limit) throw new InvalidDataException(Tr("压缩包内容超出工程读取上限。"));
        Original = bytes;
        if (bytes == null) { Clips = []; return; }
        if (Tree()["Clips"] is not JsonArray items) throw new JsonException(AlphaAssets.Timeline);
        var clips = new List<AlphaMediaClip>();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i]?.Deserialize<AlphaMediaClip>(Json);
            if (item == null || item.Track is not (0 or 1)) continue;
            var clip = item.Normalize() with { Index = i };
            if (!AlphaAssets.Supported(clip.SourcePath) || clip.SourcePath.Equals(AlphaAssets.Timeline, StringComparison.OrdinalIgnoreCase)
                || clip.End > int.MaxValue / 1000d || clip.SourceDuration > int.MaxValue / 1000d)
                throw new InvalidDataException(Tr("工程的素材路径或类型无效。") + " " + clip.SourcePath);
            clips.Add(clip);
        }
        Clips = clips.AsReadOnly();
    }

    public AlphaMediaSheet Edit(AlphaMediaClip? previous, AlphaMediaClip? next)
    {
        if (previous == next) return this;
        if (previous != null && !Clips.Any(c => ReferenceEquals(c, previous)))
            throw new InvalidOperationException(Tr("谱面已更新，请重新选择音符。"));
        if (next != null && (next.Track is not (0 or 1) || next.TrackIndex is not (0 or 1) ||
            next.TimelineStart < 0 || next.SourceOffset < 0 || next.Duration < .01 ||
            next.Volume is < 0 or > 4 || next.Brightness is < -1 or > 1 || next.Opacity is < 0 or > 1 ||
            next.FadeIn < 0 || next.FadeOut < 0 || next.FadeIn > next.Duration || next.FadeOut > next.Duration ||
            !next.IsStillImage && next.SourceDuration > 0 && next.Duration + next.SourceOffset > next.SourceDuration + .000001))
            throw new ArgumentOutOfRangeException(nameof(next), Tr("请检查标出的参数"));
        var root = Tree();
        var items = root["Clips"]!.AsArray();
        if (next == null) items.RemoveAt(previous!.Index);
        else
        {
            var fields = JsonSerializer.SerializeToNode(next, Json)!.AsObject();
            if (previous == null)
            {
                fields["Id"] = Guid.NewGuid().ToString("N");
                fields["Name"] = Path.GetFileName(next.SourcePath);
                items.Add(fields);
            }
            else
            {
                var old = JsonSerializer.SerializeToNode(previous, Json)!.AsObject();
                var item = items[previous.Index]!.AsObject();
                foreach (var (key, value) in fields)
                    if (!JsonNode.DeepEquals(old[key], value)) item[key] = value?.DeepClone();
            }
        }
        return new(JsonSerializer.SerializeToUtf8Bytes(root, Json));
    }
}
