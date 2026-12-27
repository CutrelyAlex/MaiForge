// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text.Json;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// A pack is data, never a web page or plug-in. Keep compressed frames in
// memory so queued jobs survive an upgrade/removal without holding file locks.
internal sealed class TransitionPack
{
    private const int MaxBytes = 96 * 1024 * 1024;
    private sealed record Manifest(string Name, int Fps, int CutFrame);
    private readonly byte[][] _frames;
    internal IReadOnlyList<byte[]> Frames => _frames;
    public string Name { get; }
    public int Fps { get; }
    public int CutFrame { get; }
    public double Duration => (double)_frames.Length / Fps;

    private TransitionPack(Manifest info, byte[][] frames)
    {
        Name = info.Name.Trim();
        Fps = info.Fps;
        CutFrame = info.CutFrame;
        _frames = frames;
    }

    public int FrameAt(double remaining) => _frames.Length - Math.Max(1, (int)Math.Ceiling(remaining * Fps - 1e-7));
    public SKImage Decode(int frame) => SKImage.FromEncodedData(_frames[frame]);

    public static string Target => Path.Combine(LocalMedia.Root, "components", "transition.zip");

    private static InvalidDataException Invalid() =>
        new(Tr("转场包无效或过大。需要 transition.json 和从 0 开始连续编号的 PNG 帧。"));

    private static byte[] Bytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        byte[] data = new byte[checked((int)entry.Length)];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw Invalid();
        return data;
    }

    public static TransitionPack Read(string path, CancellationToken token)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > MaxBytes) throw Invalid();
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            if (zip.Entries.Count is < 3 or > 301 ||
                zip.GetEntry("transition.json") is not { Length: > 0 and <= 4096 } header) throw Invalid();
            var info = JsonSerializer.Deserialize<Manifest>(Bytes(header), JsonSerializerOptions.Web);
            int count = zip.Entries.Count - 1;
            if (info == null || string.IsNullOrWhiteSpace(info.Name) || info.Name.Length > 64 ||
                info.Name.Any(char.IsControl) || info.Fps is < 1 or > 120 || count > info.Fps * 5 ||
                info.CutFrame < 1 || info.CutFrame >= count) throw Invalid();

            var frames = new byte[count][];
            long total = 0;
            SKSizeI? size = null;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (zip.GetEntry($"{i}.png") is not { Length: > 0 } entry || entry.Length > MaxBytes - total)
                    throw Invalid();
                total += entry.Length;
                var bytes = frames[i] = Bytes(entry);
                using var stream = new SKMemoryStream(bytes);
                using var codec = SKCodec.Create(stream);
                if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png) throw Invalid();
                var dimensions = codec.Info.Size;
                size ??= dimensions;
                if (size != dimensions || dimensions.Width is < 1 or > 4096 || dimensions.Height is < 1 or > 4096 ||
                    (long)dimensions.Width * dimensions.Height * count > 540_000_000) throw Invalid();
                using var pixels = new SKBitmap(dimensions.Width, dimensions.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) throw Invalid();
            }
            return new(info, frames);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException or NotSupportedException)
        {
            throw Invalid();
        }
    }

    // Accept only an explicit ZIP release asset. Source trees, HTML and scripts
    // are not installable. Redirects stay within GitHub's release storage.
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static async Task Download(string link, string path, CancellationToken token, HttpClient client)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
            uri is not { Scheme: "https", Host: "github.com", IsDefaultPort: true, UserInfo: "", Fragment: "", Query: "" } ||
            uri.Segments is not ["/", _, _, "releases/", "download/", _, _] and
                not ["/", _, _, "releases/", "latest/", "download/", _] ||
            !uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("请粘贴 GitHub Release 的 ZIP 附件链接。"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        for (int i = 0; i < 4; ++i)
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (response.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "",
                    Host: "release-assets.githubusercontent.com" or "objects.githubusercontent.com" } next)
                    throw Invalid();
                uri = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw Invalid();
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(path);
            byte[] buffer = new byte[81920];
            int n;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                if (output.Length + n > MaxBytes) throw Invalid();
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            return;
        }
        throw Invalid();
    }

    public static async Task<TransitionPack> Install(string source, bool online, CancellationToken token, HttpClient? client = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        string temp = Target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            token.ThrowIfCancellationRequested();
            if (online) await Download(source, temp, token, client ?? Client);
            else
            {
                if (new FileInfo(source).Length > MaxBytes) throw Invalid();
                File.Copy(source, temp);
            }
            var pack = Read(temp, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, Target, true);
            return pack;
        }
        finally { File.Delete(temp); }
    }
}
