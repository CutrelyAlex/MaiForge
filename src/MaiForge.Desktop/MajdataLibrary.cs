// SPDX-License-Identifier: GPL-3.0-only
using System.Net.Http;
using System.Text.Json;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Media requests are opt-in per reference. Browsing only fetches metadata and thumbnails.
internal sealed partial class MajdataLibrary(HttpClient client)
{
    private const string Endpoint = "https://majdata.net/api3/api/maichart/";
    internal static readonly MajdataLibrary Shared = new(new HttpClient { Timeout = TimeSpan.FromSeconds(25) });
    internal const int PageSize = 30;
    private sealed record Result(Guid Id, string? Title, string? Artist, string? Designer, string?[]? Levels);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private async Task<byte[]> Get(string part, int limit, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(Endpoint + part, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (length > limit) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        while (await stream.ReadAsync(buffer, timeout.Token) is int n && n > 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
            output.Write(buffer, 0, n);
        }
        if (output.Length == 0) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
        return output.ToArray();
    }

    internal async Task<LibraryEntry[]> Search(string query, int page, CancellationToken token)
    {
        var data = await Get($"list?sort=&page={page}&search={Uri.EscapeDataString(query)}", 4 * 1024 * 1024, token);
        var results = JsonSerializer.Deserialize<Result[]>(data, Options) ?? [];
        return results.Where(x => x.Id != Guid.Empty).DistinctBy(x => x.Id).Take(PageSize).Select(x =>
        {
            var levels = (x.Levels ?? []).Take(32).Select((lv, i) => new LibraryDifficulty((i + 1).ToString(),
                lv, x.Designer, null)).Where(d => !string.IsNullOrWhiteSpace(d.Level)).ToArray();
            if (levels.Length == 0) levels = [new("?", null, x.Designer, null)];
            return new LibraryEntry(x.Id.ToString("D"), new(x.Title, x.Artist, false, levels), "", null, Source: x.Id);
        }).ToArray();
    }

    internal Task<byte[]> Thumbnail(Guid id, CancellationToken token) =>
        Get($"{id:D}/image", LibraryReader.MaxImage, token);

    internal async Task<ReferenceDownload> Download(Guid id, string folder, CancellationToken token,
        ReferenceMedia media = ReferenceMedia.None, IProgress<ReferenceProgress>? progress = null,
        ReferenceAssets? info = null)
    {
        var bytes = await Get($"{id:D}/chart?intent=download", LibraryReader.MaxChart, token);
        var meta = SimaiDocument.Index(bytes);
        byte[]? jacket = null;
        try
        {
            var image = await Get($"{id:D}/image?fullImage=true", LibraryReader.MaxImage, token);
            using var codec = SKCodec.Create(new MemoryStream(image));
            if (codec is { Info.Width: > 0 and <= 8192, Info.Height: > 0 and <= 8192 }) jacket = image;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or InvalidDataException or OperationCanceledException)
        {
            // The chart remains usable without a jacket.
        }
        var title = new string((meta.Title ?? "").Take(64).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_').ToArray()).Trim();
        if (title.Length == 0) title = "Simai";
        Directory.CreateDirectory(folder);
        string prefix = Path.Combine(folder, $"{title} [{id:D}]");
        var dest = prefix;
        for (int n = 2; Directory.Exists(dest) || File.Exists(dest); n++) dest = $"{prefix} ({n})";
        var staging = Path.Combine(folder, ".reference-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(staging, "maidata.txt"), bytes, token);
            if (jacket != null) await File.WriteAllBytesAsync(Path.Combine(staging, "bg.jpg"), jacket, token);
            await File.WriteAllTextAsync(Path.Combine(staging, "SOURCE.txt"), $"https://majdata.net/song?id={id:D}\n", token);
            var result = await Supplement(id, Path.Combine(staging, "maidata.txt"), media, token, progress, info);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, dest);
            return result with { File = Path.Combine(dest, "maidata.txt") };
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}
