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
    private sealed record Manifest(string Name, int Fps, int CutFrame, int Width = 0, int Height = 0);
    // Similarity transform [a -b x; b a y]. Layer order is back to front.
    internal readonly record struct Pose(float A, float B, float X, float Y, byte Opacity)
    {
        // Interpolate around the sprite centre. Blending the matrix coefficients
        // directly shrinks rotating artwork and can collapse a half-turn to zero.
        internal Pose Between(Pose next, float t, SKImage image)
        {
            if (this == next) return this;
            float x = float.Lerp(X, next.X, t), y = float.Lerp(Y, next.Y, t);
            byte opacity = (byte)MathF.Round(float.Lerp(Opacity, next.Opacity, t));
            if (A == next.A && B == next.B) return new(A, B, x, y, opacity);
            float a = float.Lerp(A, next.A, t), b = float.Lerp(B, next.B, t);
            float cross = A * next.B - B * next.A, dot = A * next.A + B * next.B;
            if (cross == 0 && dot >= 0) return new(a, b, x, y, opacity);
            float angle = MathF.Atan2(B, A) + t * MathF.Atan2(cross, dot);
            float scale = float.Lerp(float.Hypot(A, B), float.Hypot(next.A, next.B), t);
            var (sin, cos) = MathF.SinCos(angle);
            float da = a - scale * cos, db = b - scale * sin;
            return new(scale * cos, scale * sin,
                x + .5f * (da * image.Width - db * image.Height),
                y + .5f * (db * image.Width + da * image.Height), opacity);
        }
    }
    private readonly byte[][] _images;
    private readonly byte[]? _motion;
    internal IEnumerable<byte[]> CacheInputs => _motion == null ? _images : _images.Append(_motion);
    internal Pose[][]? Layers { get; }
    internal SKImage[]? Sprites { get; }
    internal SKColor? ClosedColor { get; }
    internal SKSizeI Stage { get; }
    private int FrameCount => Layers?.Length ?? _images.Length;
    public string Name { get; }
    public int Fps { get; }
    public int CutFrame { get; }
    public double Duration => (double)FrameCount / Fps;

    private TransitionPack(Manifest info, byte[][] images, Pose[][]? layers, byte[]? motion, SKImage[]? sprites)
    {
        Name = info.Name.Trim();
        Fps = info.Fps;
        CutFrame = info.CutFrame;
        _images = images;
        Layers = layers;
        Sprites = sprites;
        _motion = motion;
        Stage = new(info.Width, info.Height);
        if (layers != null && sprites != null)
            ClosedColor = SolidPanels(layers[CutFrame], sprites, Stage);
    }

    // Two separately resampled diagonal edges can expose a hairline of the
    // background. Only combine them when the native pixels prove a solid fill.
    private static SKColor? SolidPanels(Pose[] cut, SKImage[] images, SKSizeI stage)
    {
        if (cut.Length < 2 || cut[0] != cut[1] || cut[0] is not { A: 1, B: 0, Opacity: 255 } panel ||
            panel.X != MathF.Round(panel.X) || panel.Y != MathF.Round(panel.Y) ||
            stage.Width * stage.Height > 4_194_304) return null;
        using var bitmap = new SKBitmap(stage.Width, stage.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(images[0], panel.X, panel.Y);
            canvas.DrawImage(images[1], panel.X, panel.Y);
        }
        // Premultiplied edge rounding can move a channel by one. The joint
        // must still be fully opaque at every pixel, including the seam.
        var color = bitmap.GetPixel(stage.Width / 2, 0);
        if (color.Alpha != 255) return null;
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
        foreach (uint pixel in pixels)
        {
            if (pixel == (uint)color) continue;
            var value = new SKColor(pixel);
            if (value.Alpha != 255 || Math.Abs(value.Red - color.Red) > 1 ||
                Math.Abs(value.Green - color.Green) > 1 || Math.Abs(value.Blue - color.Blue) > 1) return null;
        }
        return color;
    }

    // Snap only floating-point roundoff. A seek to a source key must reproduce
    // that exact pose, including the frame at which the background changes.
    internal double PositionAt(double remaining)
    {
        double position = Math.Min(FrameCount - 1, FrameCount - remaining * Fps);
        double nearest = Math.Round(position);
        return Math.Abs(position - nearest) < 1e-7 ? nearest : position;
    }
    public int FrameAt(double remaining) => (int)Math.Floor(PositionAt(remaining));
    public SKImage Decode(int index) => SKImage.FromEncodedData(_images[index]);

    private static bool ValidPose(Pose pose) =>
        Math.Abs(pose.A) <= 16 && Math.Abs(pose.B) <= 16 &&
        Math.Abs(pose.X) <= 65536 && Math.Abs(pose.Y) <= 65536;

    public static string Target => Path.Combine(LocalMedia.Root, "components", "transition.zip");

    // Only enumerate file names while opening the panel. Decoding and verifying
    // each frame is deferred until the user chooses one of the packs.
    internal static string[] Presets()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { LocalMedia.Transitions, Path.Combine(LocalMedia.Root, "Transitions") })
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var path in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
                {
                    if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl)) files.TryAdd(name, path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(e.Message);
            }
        }
        return files.Values.ToArray();
    }

    private static InvalidDataException Invalid() =>
        new(Tr("转场包无效或过大。请检查 transition.json、连续编号的 PNG 和分层动画数据。"));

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
        SKImage[]? sprites = null;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > MaxBytes) throw Invalid();
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            if (zip.Entries.Count is < 3 or > 301 ||
                zip.GetEntry("transition.json") is not { Length: > 0 and <= 4096 } header) throw Invalid();
            var info = JsonSerializer.Deserialize<Manifest>(Bytes(header), JsonSerializerOptions.Web);
            int count = zip.Entries.Count - 1;
            Pose[][]? layers = null;
            byte[]? motion = null;
            if (zip.GetEntry("layers.json") is { } timeline)
            {
                count--;
                if (count is < 1 or > 32 || timeline.Length is < 1 or > 1048576 ||
                    info is not { Width: >= 1 and <= 4096, Height: >= 1 and <= 4096 }) throw Invalid();
                motion = Bytes(timeline);
                layers = JsonSerializer.Deserialize<Pose[][]>(motion, JsonSerializerOptions.Web);
                if (layers is not { Length: >= 2 and <= 300 } ||
                    layers.Any(row => row == null || row.Length != count || !Array.TrueForAll(row, ValidPose)))
                    throw Invalid();
            }
            int frameCount = layers?.Length ?? count;
            if (info == null || string.IsNullOrWhiteSpace(info.Name) || info.Name.Length > 64 ||
                info.Name.Any(char.IsControl) || info.Fps is < 1 or > 120 || frameCount > info.Fps * 5 ||
                info.CutFrame < 1 || info.CutFrame >= frameCount) throw Invalid();

            var frames = new byte[count][];
            if (layers != null) sprites = new SKImage[count];
            long total = 0, area = 0;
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
                area += (long)dimensions.Width * dimensions.Height;
                if ((layers == null && size != dimensions) || dimensions.Width is < 1 or > 4096 ||
                    dimensions.Height is < 1 or > 4096 || area > (layers == null ? 540_000_000 : 16_777_216)) throw Invalid();
                using var pixels = new SKBitmap(dimensions.Width, dimensions.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) throw Invalid();
                // Validation already decoded these bounded layers off the UI thread.
                // Share immutable pixels across previews and queued exports. Complete
                // PNG sequences are much larger and remain decoded on demand.
                if (sprites != null)
                {
                    pixels.SetImmutable();
                    sprites[i] = SKImage.FromBitmap(pixels);
                }
            }
            var pack = new TransitionPack(info, frames, layers, motion, sprites);
            sprites = null;
            return pack;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException or NotSupportedException)
        {
            throw Invalid();
        }
        finally
        {
            if (sprites != null)
                foreach (var image in sprites) image?.Dispose();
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
