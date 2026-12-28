// SPDX-License-Identifier: GPL-3.0-only
// NoteSkinLibrary: project-relative skins use the template's world width and their own aspect ratio.
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed partial class Artwork
{
    private SharedAsset? _alphaLease;
    public IReadOnlyDictionary<string, SKImage> AlphaImages { get; private set; } = new Dictionary<string, SKImage>();
    public IReadOnlyDictionary<string, SKTypeface> AlphaFonts { get; private set; } = new Dictionary<string, SKTypeface>();
    public string[] MissingAlpha { get; private set; } = [];

    internal static string[] AlphaPaths(SimaiDifficulty chart)
    {
        if (!chart.MajdataAlpha) return [];
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in chart.Notes)
        {
            if (note.Decoration is { Skin.Length: > 0 } dec) paths.Add(dec.Skin);
            foreach (var branch in note.Decoration?.Carrier is { } carrier ? note.Branches.Append(carrier) : note.Branches)
            foreach (var segment in branch.Segments)
            foreach (var step in segment.Steps)
            {
                if (step.Skin.Length > 0) paths.Add(step.Skin);
                if (step.MiddleSkin.Length > 0) paths.Add(step.MiddleSkin);
            }
        }
        foreach (var e in chart.Events.Where(e => e.Name == "TEXT"))
        {
            var args = AlphaArguments.Split(e.Value);
            var font = args.Skip(1).FirstOrDefault(a => a.StartsWith("font=",StringComparison.OrdinalIgnoreCase))?[5..]
                ?? args.ElementAtOrDefault(5);
            if (font?.Trim('"') is string f && Path.GetExtension(f).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc") paths.Add(f);
        }
        return [..paths.Order(StringComparer.Ordinal)];
    }

    internal void LoadAlpha(string? root, string[] names, CancellationToken token = default)
    {
        var images = new Dictionary<string, SKImage>(StringComparer.Ordinal);
        var fonts = new Dictionary<string, SKTypeface>(StringComparer.Ordinal);
        List<string> missing = [];
        long budget = 256L * 1024 * 1024;
        void Free()
        {
            foreach (var image in images.Values) image.Dispose();
            foreach (var face in fonts.Values) face.Dispose();
        }
        try
        {
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (root == null || budget <= 0) { missing.Add(name); continue; }
                    string file = AlphaAssets.LocalPath(root, name);
                    var info = new FileInfo(file);
                    if (!info.Exists || info.Length > 32L * 1024 * 1024) { missing.Add(name); continue; }
                    if (Path.GetExtension(file).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc")
                    {
                        if (info.Length <= budget && SKTypeface.FromFile(file) is { } font)
                        {
                            fonts.Add(name, font);
                            budget -= info.Length;
                        }
                        else missing.Add(name);
                        continue;
                    }
                    using var codec = SKCodec.Create(file);
                    if (codec == null || codec.Info.Width > 8192 || codec.Info.Height > 8192 ||
                        (long)codec.Info.Width * codec.Info.Height * 4 > budget) { missing.Add(name); continue; }
                    using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                    if (bitmap == null) { missing.Add(name); continue; }
                    bitmap.SetImmutable();
                    images.Add(name, SKImage.FromBitmap(bitmap));
                    budget -= bitmap.ByteCount;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                { missing.Add(name); }
            }
        }
        catch { Free(); throw; }
        _alphaLease?.Dispose();
        _alphaLease = new SharedAsset(Free);
        AlphaImages = images;
        AlphaFonts = fonts;
        MissingAlpha = [..missing];
    }

    internal void ShareAlpha(Artwork? source)
    {
        _alphaLease?.Dispose();
        _alphaLease = source?._alphaLease?.Retain();
        AlphaImages = source?.AlphaImages ?? new Dictionary<string, SKImage>();
        AlphaFonts = source?.AlphaFonts ?? new Dictionary<string, SKTypeface>();
        MissingAlpha = source?.MissingAlpha ?? [];
    }
}

public sealed partial class MainWindow
{
    private string[] _alphaPaths = [];
    private string? _alphaDirectory;
    private CancellationTokenSource? _alphaDecode;
    private Task _alphaReady = Task.CompletedTask;

    private void PrepareAlphaImages()
    {
        var paths = Artwork.AlphaPaths(Chart);
        string? root = paths.Length == 0 ? null : AlphaRoot;
        if (_alphaDirectory == root && paths.SequenceEqual(_alphaPaths)) return;
        _alphaDecode?.Cancel();
        _alphaDirectory = root;
        _alphaPaths = paths;
        _art.ShareAlpha(null);
        _alphaReady = paths.Length == 0 ? Task.CompletedTask : Decode();

        async Task Decode()
        {
            using var stop = _alphaDecode = new();
            using var art = new Artwork();
            try
            {
                await Task.Run(() => art.LoadAlpha(root, paths, stop.Token), stop.Token);
                if (stop.IsCancellationRequested) return;
                _art.ShareAlpha(art);
                RefreshHeader();
                Redraw();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { if (!stop.IsCancellationRequested) Error(ex.Message); }
            finally { if (_alphaDecode == stop) _alphaDecode = null; }
        }
    }
}
