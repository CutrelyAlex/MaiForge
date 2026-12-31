// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

[Flags]
internal enum ReferenceMedia { None = 0, Audio = 1, Video = 2 }

internal readonly record struct ReferenceProgress(ReferenceMedia Kind, long Received, long? Total);
internal sealed record ReferenceDownload(string File, string[] Warnings);

internal sealed record ReferenceAsset(long? Length, string? Sha256);
internal sealed record ReferenceAssets(ReferenceAsset? Track, ReferenceAsset? Video)
{
    internal ReferenceAsset? For(ReferenceMedia kind) => kind == ReferenceMedia.Audio ? Track : Video;
}

internal sealed partial class MajdataLibrary
{
    private sealed record ChartInfo(ReferenceAssets? Resources);

    internal async Task<ReferenceAssets?> MediaInfo(Guid id, CancellationToken token)
    {
        // A missing manifest means the availability is unknown. A null resource in a manifest is absent.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var bytes = await Get($"{id:D}/info", 1024 * 1024, timeout.Token);
            return JsonSerializer.Deserialize<ChartInfo>(bytes, Options)?.Resources;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is
            HttpRequestException or InvalidDataException or IOException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    private static readonly (ReferenceMedia Kind, string Route, string Name, long Limit)[] Resources =
    [
        (ReferenceMedia.Audio, "track", "track.mp3", 512L * 1024 * 1024),
        (ReferenceMedia.Video, "video", "pv.mp4", 4L * 1024 * 1024 * 1024)
    ];

    internal static ReferenceMedia Available(string chart)
    {
        if (!Path.GetFileName(chart).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)) return ReferenceMedia.None;
        string directory = Path.GetDirectoryName(chart)!;
        var present = ReferenceMedia.None;
        foreach (var asset in Resources)
            if (File.Exists(Path.Combine(directory, asset.Name))) present |= asset.Kind;
        if (File.Exists(Path.Combine(directory, "bg.mp4"))) present |= ReferenceMedia.Video;
        return present;
    }

    // Only add missing siblings. Existing media, edits, project settings and source attribution stay untouched.
    internal async Task<ReferenceDownload> Supplement(Guid id, string chart, ReferenceMedia media,
        CancellationToken token, IProgress<ReferenceProgress>? progress = null, ReferenceAssets? info = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.GetFileName(chart).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase) || !File.Exists(chart))
            throw new FileNotFoundException(Tr("文件缺失"), chart);
        media &= ~Available(chart);
        if (media == ReferenceMedia.None) return new(chart, []);
        info ??= await MediaInfo(id, token);
        var warnings = new List<string>();
        foreach (var asset in Resources)
        {
            if ((media & asset.Kind) == 0) continue;
            var expected = info?.For(asset.Kind);
            string missing = asset.Kind == ReferenceMedia.Video ? Tr("该谱面未提供视频") : Tr("该谱面未提供音频");
            if (info != null && expected == null)
            {
                warnings.Add(missing);
                continue;
            }
            string path = Path.Combine(Path.GetDirectoryName(chart)!, asset.Name);
            if (File.Exists(path)) continue;
            try
            {
                await SaveMedia($"{id:D}/{asset.Route}", path, asset.Kind, asset.Limit, expected, token, progress);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.NoContent)
            {
                warnings.Add(missing);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException or UnauthorizedAccessException)
            {
                var name = asset.Kind == ReferenceMedia.Audio ? Tr("音频") : Tr("视频");
                warnings.Add(Fmt($"{name}下载失败") + " · " + ex.Message);
            }
        }
        token.ThrowIfCancellationRequested();
        return new(chart, warnings.ToArray());
    }

    private async Task SaveMedia(string route, string path, ReferenceMedia kind, long limit,
        ReferenceAsset? expected, CancellationToken token, IProgress<ReferenceProgress>? progress)
    {
        // A long video can take minutes. Time out stalled reads, not an active transfer.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        if (expected?.Length is <= 0 || expected?.Length > limit)
            throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
        progress?.Report(new(kind, 0, expected?.Length));
        using var response = await client.GetAsync(Endpoint + route, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.NoContent)
            throw new HttpRequestException(null, null, response.StatusCode);
        var length = response.Content.Headers.ContentLength;
        if (length.HasValue && expected?.Length is long declared && length != declared)
            throw new InvalidDataException(Tr("下载大小不符，请重试。"));
        var total = length ?? expected?.Length;
        if (total is <= 0 || total > limit) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
        if (response.StatusCode == HttpStatusCode.PartialContent ||
            response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
            throw new InvalidDataException(Tr("返回的内容不是有效的媒体文件。"));

        await using var input = await response.Content.ReadAsStreamAsync(idle.Token);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        using var hash = string.IsNullOrEmpty(expected?.Sha256) ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long received = 0, nextUpdate = 0;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                idle.CancelAfter(timeout);
                int count = await input.ReadAtLeastAsync(buffer, 12, throwOnEndOfStream: false, idle.Token);
                if (count < 12 || !MediaHeader(buffer, kind))
                    throw new InvalidDataException(Tr("返回的内容不是有效的媒体文件。"));
                while (count > 0)
                {
                    received += count;
                    if (received > limit) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
                    if (received > total) throw new InvalidDataException(Tr("下载大小不符，请重试。"));
                    hash?.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), idle.Token);
                    if (Environment.TickCount64 >= nextUpdate)
                    {
                        progress?.Report(new(kind, received, total));
                        nextUpdate = Environment.TickCount64 + 120;
                    }
                    idle.CancelAfter(timeout);
                    count = await input.ReadAsync(buffer, idle.Token);
                }
                if (total.HasValue && received != total) throw new InvalidDataException(Tr("下载大小不符，请重试。"));
            }
            if (hash != null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(expected?.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Tr("媒体校验失败，请重试。"));
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: false);
            progress?.Report(new(kind, received, total));
        }
        finally { File.Delete(temp); }
    }

    private static bool MediaHeader(ReadOnlySpan<byte> data, ReferenceMedia kind)
    {
        // The service names tracks .mp3 and videos .mp4. Accept common alternate containers decoded by FFmpeg.
        if (data[4..8].SequenceEqual("ftyp"u8)) return true;
        if (kind == ReferenceMedia.Video)
            return data[..4] is [0x1A, 0x45, 0xDF, 0xA3] || data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("AVI "u8);
        return data.StartsWith("ID3"u8) || data[0] == 0xff && (data[1] & 0xe0) == 0xe0 ||
            data.StartsWith("OggS"u8) || data.StartsWith("fLaC"u8) ||
            data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WAVE"u8);
    }
}
