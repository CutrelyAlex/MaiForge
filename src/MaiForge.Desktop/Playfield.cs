// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;
using MaiForge.Simai.Alpha;
using static MaiForge.Desktop.FieldGeometry;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed partial class Artwork : IDisposable
{
    private SharedAsset? _images, _backdrop, _frame;

    public Artwork Snapshot(bool includeBackground = true) => new()
    {
        _alphaLease = includeBackground ? _alphaLease?.Retain() : null,
        AlphaImages = includeBackground ? AlphaImages : new Dictionary<string, SKImage>(),
        AlphaFonts = includeBackground ? AlphaFonts : new Dictionary<string, SKTypeface>(),
        MissingAlpha = includeBackground ? MissingAlpha : [],
        Skin = Skin, BeatMasks = BeatMasks, SkinFolder = SkinFolder, Background = includeBackground ? Background : null,
        _images = _images?.Retain(), _backdrop = includeBackground ? _backdrop?.Retain() : null,
        BoardFrame = BoardFrame, BoardFramePath = BoardFramePath, _frame = _frame?.Retain()
    };

    public SKImage? BoardFrame { get; private set; }
    public string? BoardFramePath { get; private set; }
    public void LoadBoardFrame(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.Info.Width != codec.Info.Height || codec.Info.Width is < 1 or > 4096 ||
            codec.Info.AlphaType == SKAlphaType.Opaque || SKBitmap.Decode(codec) is not { } bitmap)
            throw new IOException(Tr("请选择带透明背景的正方形 PNG 或 WebP 图片，边长不超过 4096 像素。"));
        using (bitmap)
        {
            bitmap.SetImmutable();
            var image = SKImage.FromBitmap(bitmap);
            _frame?.Dispose();
            BoardFrame = image;
            BoardFramePath = path;
            _frame = new SharedAsset(image.Dispose);
        }
    }

    public void ShareBoardFrame(Artwork? source)
    {
        if (BoardFrame == source?.BoardFrame) return;
        _frame?.Dispose();
        BoardFrame = source?.BoardFrame;
        BoardFramePath = source?.BoardFramePath;
        _frame = source?._frame?.Retain();
    }

    public SKBitmap? Background { get; private set; }
    public BackgroundPreview? Video { get; private set; }
    public void SetVideo(BackgroundPreview? video)
    {
        Video?.Dispose();
        Video = video;
    }
    public Dictionary<string, SKImage> Skin { get; private set; } = [];
    public void LoadBackground(string? path)
    {
        var next = path == null ? null : SKBitmap.Decode(path) ?? throw new IOException(Tr("背景图片无法解码。"));
        next?.SetImmutable();
        _backdrop?.Dispose();
        _backdrop = next == null ? null : new SharedAsset(next.Dispose);
        Background = next;
    }
    public void ShareBackground(Artwork? source)
    {
        if (Background == source?.Background) return;
        var next = source?._backdrop?.Retain();
        _backdrop?.Dispose();
        _backdrop = next;
        Background = source?.Background;
    }
    public string? SkinFolder { get; private set; }
    public Dictionary<string, SKPath> BeatMasks { get; private set; } = [];

    // Beat rings are large and mostly transparent. Compute conservative bounds
    // from the actual skin once, so solid or nonstandard skins still work.
    private static SKPath? BeatMask(SKBitmap image)
    {
        if (image.AlphaType == SKAlphaType.Opaque || image.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888) ||
            image.Width != image.Height || image.Width < 256) return null;
        float center = image.Width / 2f;
        float inner = float.PositiveInfinity, outer = 0;
        var bytes = image.GetPixelSpan();
        for (int y = 0; y < image.Height; y++)
        {
            float dy = y + .5f - center;
            for (int x = 0; x < image.Width; x++)
            {
                if (bytes[y * image.RowBytes + 4 * x + 3] == 0) continue;
                float dx = x + .5f - center;
                float r2 = dx * dx + dy * dy;
                inner = Math.Min(inner, r2);
                outer = Math.Max(outer, r2);
            }
        }
        if (outer == 0 || inner < center * center * .36f) return null;
        var mask = new SKPath { FillType = SKPathFillType.EvenOdd };
        mask.AddCircle(0, 0, MathF.Sqrt(outer) + 6);
        mask.AddCircle(0, 0, MathF.Sqrt(inner) - 6);
        return mask;
    }

    public void LoadSkin(string? folder)
    {
        Dictionary<string, SKImage> next = [];
        Dictionary<string, SKPath> masks = [];
        void Read(string source)
        {
            foreach (var path in Directory.EnumerateFiles(source, "*.png"))
            {
                string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                if (name.Split('_')[0] is not ("star" or "tap" or "hold" or "touch" or "touchhold" or "wifi" or "slide" or "beat")
                    && !OverlayAssets.Sprites.Contains(name)) continue;
                if (next.ContainsKey(name)) continue;
                using var bitmap = SKBitmap.Decode(path);
                if (bitmap == null) continue;
                if (name.StartsWith("beat_line", StringComparison.Ordinal) && BeatMask(bitmap) is { } mask) masks[name] = mask;
                bitmap.SetImmutable();
                next[name] = SKImage.FromBitmap(bitmap);
            }
        }
        try
        {
            if (folder != null)
            {
                Read(folder);
                if (next.Count == 0) throw new IOException(Tr("目录中未找到可用皮肤。"));
                if (LocalMedia.Installed("默认") is { } fallback && folder != fallback) Read(fallback);
                OverlayAssets.LoadJudgements(next, folder == LocalMedia.ClassicSkin());
            }
        }
        catch
        {
            foreach (var image in next.Values) image.Dispose();
            foreach (var mask in masks.Values) mask.Dispose();
            throw;
        }
        _images?.Dispose();
        _images = folder == null ? null : new SharedAsset(() =>
        {
            foreach (var image in next.Values) image.Dispose();
            foreach (var mask in masks.Values) mask.Dispose();
        });
        Skin = next;
        BeatMasks = masks;
        SkinFolder = folder;
    }
    public void Dispose() { SetMedia(null); SetVideo(null); LoadBackground(null); LoadSkin(null); ShareBoardFrame(null); ShareAlpha(null); }
}

internal enum BoardSkin { DotsAndRing, Dots, None, Custom }

internal sealed record LayerOptions(bool Labels = false, int Opacity = 50, bool Rings = true, bool Rays = true, bool Effects = true,
    bool Follow = true, bool Zones = true, bool Guides = false, BoardSkin Skin = BoardSkin.DotsAndRing,
    bool KeyNumbers = false, string? FramePath = null);

internal sealed record Display(bool Zones = true, bool Guides = false, float Zoom = 1,
    double Speed = 8, double TouchSpeed = 8, int Brightness = 35, double StarLead = 0)
{
    public LayerOptions Layers { get; init; } = new();
    // Editing keeps the native board scale. Video previews and exports supply their own diameter.
    public VideoLayers Video { get; init; } = new() { RingPercent = null };
    public bool HasVideoCard { get; init; }
    public Display ForVideo(VideoLayers? layers, bool card) => layers == null ? this :
        this with { Video = layers, HasVideoCard = card, Zoom = 1 };
    [System.Text.Json.Serialization.JsonIgnore] public bool WideFrame { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ReverseTouchHold { get; init; }
    public float FieldScale(float width, float height, bool alpha = false) =>
        Video.RingPercent is { } percent ? Math.Min(width, height) * percent / 96000f
        : Math.Min(width, height) * Zoom / (WideFrame ? 1300 : alpha ? 1080 : 1140);

    // Field units per second. A note grows at the spawn ring, then travels at full size.
    private const float Ring = 4.8f, Travel = 3.5750003f;
    public float Velocity => 107.25f / (71.41845f * MathF.Pow((float)Speed + .9975f, -.9855586f));
    public double Approach => 6.0750003f / Velocity;
    public double TouchApproach => 3.2093856f * MathF.Pow((float)TouchSpeed, -.9549622f);
    public const double MinStarLead = -3, MaxStarLead = 3;
    public double StarSeconds => StarLead == 0 ? 3.926913f / Velocity : StarLead;
    public double LookAhead => Math.Max(Approach, Math.Max(TouchApproach, StarSeconds));
    public bool ShowSlide(double hit, double seconds) => seconds >= hit - StarSeconds;
    public float Radius(double lead) => 100 * (Ring - Math.Clamp((float)lead * Velocity, 0, Travel));
    public float Growth(double lead)
    {
        float distance = (float)lead * Velocity;
        return distance <= Travel ? 1 : Math.Clamp((Ring - distance) * .4f + .51f, 0, 1);
    }
}

internal static partial class Playfield
{
    public const uint Mint = 0x67DFC3, Ice = 0x5DE8FF, Coral = 0xFF7737;
    public static uint Tint(VisualNote v) => v.Note.Mine ? 0x9299A5 : v.Flags.HasFlag(NoteFlags.Break) ? Coral :
        v.Each ? 0xFFCE42u : v.Note.Kind switch
        {
            SimaiNoteKind.Slide or SimaiNoteKind.Wifi => 0x35BCFF,
            SimaiNoteKind.Touch => 0x31D5FC,
            SimaiNoteKind.TouchHold => Mint,
            _ => 0xFF437F
        };

    public static void Draw(Ink d, float width, float height, Scene scene, double seconds, Display options,
        Artwork art, ISet<string>? selected = null, int active = 0, Func<SimaiNote, bool>? hidden = null, MuriReport? judgement = null,
        SimaiNote? focus = null, AlphaTimeline? filterPreview = null)
    {
        int target = 0;
        if (focus != null)
        {
            active = Notation.Key(focus);
            if (focus.Branches.Count > 0) target = focus.Branches[0].Segments[^1].Path[^1] - '0';
        }
        Compose(d, width, height, scene, seconds, options, art, art.Video?.Current ?? art.Background,
            active: active, target: target, selected: selected, hidden: hidden, judgement: judgement, filterPreview: filterPreview);
    }

    internal static void Compose(Ink d, float width, float height, Scene scene, double seconds, Display options,
        Artwork art, SKBitmap? background, float fade = 0, int active = 0, int target = 0, ISet<string>? selected = null,
        Func<SimaiNote, bool>? hidden = null, MuriReport? judgement = null, bool videoReady = false,
        AlphaTimeline? filterPreview = null, Action<Ink>? transition = null)
    {
        double frameTime = d.Preview?.SampleTime(seconds, scene) ?? seconds;
        using var composite = scene.Alpha == null ? null : art.Media?.Composite(background,
            Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)), seconds, art.Media.Playing,
            square: !options.Video.ExtendBackground);
        void Render(Ink ink, double at)
        {
            DrawBase(ink, width, height, options, composite ?? background, active, target, videoReady && composite == null, fade, art.BoardFrame,
                scene.Alpha?.Frame(at, options.Brightness / 100f), scene.FireworkAt(at, hidden));
            DrawNotes(ink, width, height, scene, at, options, art, selected, hidden, judgement);
        }
        var filters = ScreenFilters.At(filterPreview ?? scene.Alpha, frameTime);
        if (d.Preview is { } preview)
        {
            preview.Draw(d, width, height, scene, frameTime, options, art, composite ?? background, active, target,
                fade, judgement, hidden, filters, Render, transition == null ? null : FinalLayer);
            if (transition != null) return;
        }
        else if (filters != null) filters.Draw(d, width, height, Render);
        else Render(d, frameTime);
        FinalLayer(d);

        void FinalLayer(Ink ink)
        {
            DrawMetadata(ink, width, height, scene, seconds, options);
            transition?.Invoke(ink);
        }
    }

    private static void Center(SKCanvas c, float width, float height, Display options, bool alpha)
    {
        c.Save();
        c.Translate(width / 2, height / 2);
        c.Scale(options.FieldScale(width, height, alpha));
    }

    internal static void DrawBase(Ink d, float width, float height, Display options, SKBitmap? background,
        int active = 0, int target = 0, bool videoReady = false, float fade = 0, SKImage? frame = null, AlphaFrame? effect = null,
        Firework? firework = null)
    {
        var c = d.C;
        bool circleOnly = !options.Video.ExtendBackground;
        if (!videoReady)
        {
            float w = width, h = height;
            if (circleOnly)
            {
                c.DrawRect(0, 0, width, height, BackdropPaint);
                c.Save();
                c.Translate(width / 2, height / 2);
                float scale = options.FieldScale(width, height, effect.HasValue);
                c.Scale(scale);
                TransformFrame(c, width, height, options, effect, false);
                using var circle = new SKPath();
                circle.AddCircle(0, 0, 480);
                c.ClipPath(circle, SKClipOperation.Intersect, true);
                c.Translate(-480, -480);
                w = h = 960;
            }
            if (effect is { } pose && (pose.PvRotation != 0 || pose.PvX != 0 || pose.PvY != 0 || pose.FullFlip != null))
                DrawTransformedPv(c, w, h, background, circleOnly ? pose with { FullFlip = null } : pose);
            else DrawBackdrop(c, w, h, background);
            if (circleOnly) c.Restore();
        }
        if (videoReady || background != null)
        {
            float inner = effect?.Display.Inner ?? options.Brightness / 100f;
            float outer = effect?.Display.Outer ?? options.Brightness / 100f;
            if (inner == outer) Shade(outer);
            else
            {
                using var circle = new SKPath();
                circle.AddCircle(width / 2, height / 2, options.FieldScale(width, height, true) * 480);
                c.Save(); c.ClipPath(circle, SKClipOperation.Intersect); Shade(inner); c.Restore();
                c.Save(); c.ClipPath(circle, SKClipOperation.Difference); Shade(outer); c.Restore();
            }
            void Shade(float light)
            {
                if (light >= 1) return;
                uint alpha = (uint)Math.Clamp((1 - light) * 255, 1, 255);
                c.DrawRect(0, 0, width, height, d.Color((alpha << 24) | (effect.HasValue ? 0u : 0x101218u)));
            }
        }
        if (fade > 0)
        {
            var paint = d.Color(0x000000);
            paint.Color = SKColors.Black.WithAlpha((byte)(255 * fade));
            c.DrawRect(0, 0, width, height, paint);
        }
        Center(c, width, height, options, effect.HasValue);
        var fieldMatrix = firework.HasValue && effect.HasValue ? c.TotalMatrix : default;
        TransformFrame(c, width, height, options, effect, false);
        var state = effect?.Display;
        if (state?.Line is { } style)
        {
            var skin = style switch { 0 => BoardSkin.None, 3 => options.Layers.Skin, _ => BoardSkin.DotsAndRing };
            options = options with { Layers = options.Layers with { Skin = skin } };
            if (style != 3) frame = null;
        }
        Guides(d, options, active, target, state?.Zones(options.Zones) ?? (options.Zones ? 1 : 0));
        if (firework is { } burst)
        {
            // Apply the note camera only to the burst. The skin stays above it.
            c.Save();
            if (effect.HasValue)
            {
                c.SetMatrix(fieldMatrix);
                TransformFrame(c, width, height, options, effect, true);
            }
            burst.Draw(c, options.WideFrame ? 650 : 540);
            c.Restore();
        }
        Board(d, options, active, target, frame, effect?.LineColor ?? 0xFFFFFF, state?.LineOpacity ?? 1);
        if (state?.Expansion is { } amount && amount != 0)
        {
            c.RotateDegrees(22.5f * amount);
            for (int k = 1; k <= 8; ++k) d.Ring(Key(k), 14, 0xFFFFFF);
        }
        c.Restore();
    }

    private static readonly SKPaint BackdropPaint = new() { Color = new SKColor(0xff131519) };

    internal static void DrawBackdrop(SKCanvas c, float width, float height, SKBitmap? background)
    {
        c.DrawRect(0, 0, width, height, BackdropPaint);
        if (background != null)
        {
            float ratio = Math.Max(width / background.Width, height / background.Height);
            float w = background.Width * ratio, h = background.Height * ratio;
            c.DrawBitmap(background, SKRect.Create((width - w) / 2, (height - h) / 2, w, h));
        }
    }

    internal static void DrawNotes(Ink d, float width, float height, Scene scene, double seconds, Display options,
        Artwork art, ISet<string>? selected = null, Func<SimaiNote, bool>? hidden = null, MuriReport? judgement = null)
    {
        var pose = scene.Alpha?.Frame(seconds);
        var state = pose?.Display ?? default;
        if (options.Video.Center != null || state.ComboAlpha > 0 || state.JudgeInfo > 0 || state.ComboInfo > 0)
            DrawCounters(d, width, height, scene, seconds, options, state);
        Center(d.C, width, height, options, scene.Alpha != null);
        TransformFrame(d.C, width, height, options, pose, true);
        if (scene.Alpha is { HasNoise: true } noise) DrawNoise(d, noise, seconds, (float)options.TouchSpeed, hidden);
        Notes(d, scene, seconds, options, art, selected, hidden, judgement);
        if (options.Layers.Effects) DrawImpacts(d, scene, seconds, hidden);
        DrawJudgements(d, scene, seconds, art, options.Video, state.JudgeText, hidden);
        d.C.Restore();
        if (scene.Alpha is { HasCaptions: true } alpha) DrawCaptions(d, width, height, alpha, seconds, art);
    }

    public static void Star(Ink ink, SKPoint p, float radius, uint color)
    {
        using var path = new SKPath();
        path.MoveTo(p + Polar(-90, radius));
        for (int i = 1; i < 10; i++) path.LineTo(p + Polar(-90 + i * 36, radius * (i % 2 == 0 ? 1 : .54)));
        path.Close();
        ink.C.DrawPath(path, ink.Color(0x0D1F32));
        ink.C.DrawPath(path, ink.Color(0xEAFBFF, radius * .27f));
        ink.C.DrawPath(path, ink.Color(color, radius * .17f));
    }

    private static void Guides(Ink d, Display options, int active, int target, float zones)
    {
        var c = d.C;
        var layers = options.Layers;
        uint alpha = (uint)(layers.Opacity * 255 * zones / 100) << 24;
        if (alpha > 0)
        {
            for (int i = 1; i <= 8; ++i)
            {
                bool on = i == active || i == target;
                c.Save();
                c.RotateDegrees((i - 1) * 45);
                c.DrawPath(AreaD, d.Color(alpha | 0x222630));
                c.DrawPath(AreaA, d.Color(alpha | (on ? 0x244353u : 0x2D323E)));
                c.DrawPath(AreaA, d.Color(alpha | 0x788399, 2));
                c.DrawPath(AreaB, d.Color(alpha | (on ? 0x304D5Bu : 0x353B4B)));
                c.DrawPath(AreaB, d.Color(alpha | 0x737D91, 2));
                c.DrawPath(AreaE, d.Color(alpha | 0x41495C));
                c.DrawPath(AreaE, d.Color(alpha | 0x738096, 2));
                c.Restore();
            }
            c.DrawPath(AreaC, d.Color(alpha | 0x282E3B));
            c.DrawPath(AreaC, d.Color(alpha | 0x677184, 2));
            if (layers.Labels)
                foreach (var z in Zones) d.Label(z, Zone(z), z[0] is 'A' or 'C' ? 31 : 26, alpha | 0xEBF2FF);
        }
        if (options.Guides && layers.Rings)
            for (int r = 120; r < 480; r += 120) d.Ring(default, r, 0x667E91A5, 2);
        if (options.Guides && layers.Rays)
            for (int j = 0; j < 16; ++j)
                for (int r = 25; r < 475; r += 21) d.Line(Polar(j * 22.5, r), Polar(j * 22.5, r + 8), 0x77949BB0, 2);
    }

    private static void Board(Ink d, Display options, int active, int target, SKImage? frame, uint line, float opacity)
    {
        var c = d.C;
        var layers = options.Layers;
        if (opacity > 0 && opacity < 1)
        {
            using var alphaPaint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(opacity * 255)) };
            c.SaveLayer(alphaPaint);
        }
        if (opacity > 0 && frame != null && layers.Skin != BoardSkin.None)
        {
            // Both MiaCode canvas sizes put the judgement line 480 px from the centre.
            float half = frame.Width == 1300 ? 650 : 540;
            var bounds = new SKRect(-half, -half, half, half);
            if (line == 0xFFFFFF) c.DrawImage(frame, bounds, Linear);
            else
            {
                using var tint = SKColorFilter.CreateBlendMode(new SKColor(line | 0xFF000000), SKBlendMode.Modulate);
                using var paint = new SKPaint { ColorFilter = tint };
                c.DrawImage(frame, bounds, Linear, paint);
            }
        }
        else if (opacity > 0 && layers.Skin == BoardSkin.DotsAndRing) d.Ring(default, 480, line, 6);
        for (int k = 1; k <= 8; k++)
        {
            bool on = k == active || k == target;
            var point = Key(k);
            if (opacity > 0 && frame == null && layers.Skin is BoardSkin.DotsAndRing or BoardSkin.Dots)
                d.Ring(point, 14, line);
            if (on) d.Ring(point, 23, Ice, 4);
            if (layers.KeyNumbers)
            {
                var p = Key(k, 528);
                d.Label(k.ToString(), p + new SKPoint(0, 2), 35, 0xE0080B14);
                d.Label(k.ToString(), p, 35, on ? Ice : 0xF3F7FF);
            }
        }
        if (opacity > 0 && opacity < 1) c.Restore();
    }
}
