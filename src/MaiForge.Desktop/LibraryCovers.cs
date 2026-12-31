// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace MaiForge.Desktop;

// Only small thumbnails survive a view switch. Limit concurrent reads of large packages and online images.
internal sealed class LibraryCovers(MajdataLibrary onlineLibrary)
{
    private readonly SemaphoreSlim _limit = new(3);
    private readonly ConcurrentDictionary<string, byte[]> _cache = new();
    private readonly ConcurrentQueue<string> _keys = new();

    internal async Task<Bitmap?> Load(LibraryEntry item, bool online, CancellationToken token)
    {
        if (!online && item.Cover == null) return null;
        var key = item.File + "\n" + item.Stamp;
        await _limit.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_cache.TryGetValue(key, out var bytes))
            {
                if (item.Missing) return null;
                var original = online ? await onlineLibrary.Thumbnail(item.Source!.Value, token).ConfigureAwait(false)
                    : LibraryReader.ReadCover(item);
                token.ThrowIfCancellationRequested();
                if (original == null || Resize(original) is not { } thumb) return null;
                bytes = thumb;
                if (_cache.TryAdd(key, bytes)) _keys.Enqueue(key);
                while (_cache.Count > 128 && _keys.TryDequeue(out var expired)) _cache.TryRemove(expired, out _);
            }
            token.ThrowIfCancellationRequested();
            return new Bitmap(new MemoryStream(bytes));
        }
        finally { _limit.Release(); }
    }

    private static byte[]? Resize(byte[] original)
    {
        using var codec = SKCodec.Create(new MemoryStream(original));
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > 32_000_000) return null;
        int min = Math.Min(codec.Info.Width, codec.Info.Height);
        if (min <= 0) return null;
        var size = codec.GetScaledDimensions(Math.Min(1, 384f / min));
        using var image = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (image == null) return null;
        int crop = Math.Min(image.Width, image.Height);
        int side = Math.Min(384, crop);
        using var scaled = new SKBitmap(side, side);
        using var canvas = new SKCanvas(scaled);
        int left = (image.Width - crop) / 2, top = (image.Height - crop) / 2;
        canvas.DrawBitmap(image, SKRect.Create(left, top, crop, crop), SKRect.Create(side, side));
        using var data = scaled.Encode(SKEncodedImageFormat.Jpeg, 89);
        return data?.ToArray();
    }
}
