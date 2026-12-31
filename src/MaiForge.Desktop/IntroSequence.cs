// SPDX-License-Identifier: GPL-3.0-only
using SkiaSharp;
using MaiForge.Simai;
using MaiForge.Core;

namespace MaiForge.Desktop;

// Separate timing for a whole song and a selected excerpt. Chart seconds stay
// independent of both the optional intro and this short lead-in.
internal readonly record struct LeadIn(double Duration, bool Frozen)
{
    public static LeadIn Whole => new(2, false);
    public static LeadIn Excerpt => new(1.5, true);

    public void Draw(Ink ink, float w, float h, Scene scene, Display display, Artwork art,
        SKBitmap? background, double at, double remaining)
    {
        Playfield.Compose(ink, w, h, scene, at, display, art, background, fade: Frozen ? 0 : (float)Math.Min(1, remaining));
    }

    public void DrawFreezeIndicator(Ink ink, float w, float h)
    {
        if (!Frozen) return;
        var c = new SKPoint(w / 2, h / 2);
        ink.Ring(c, h * .084f, 0xAD10151F);
        for (int i = -1; i <= 1; i += 2)
            ink.Box(c.X + i * h * .019f - h * .009f, c.Y - h * .036f, h * .018f, h * .072f, 0xECFFFFFF, .003f * h);
    }
}

internal enum CountInPlacement { Countdown, FillIntoSong, Song }

internal readonly record struct ClockCues(int Count, double Bpm, CountInPlacement Placement = CountInPlacement.Countdown)
{
    public static ClockCues For(SimaiDocument doc, SimaiDifficulty chart, CountInPlacement placement = CountInPlacement.Countdown)
    {
        double bpm = (double)chart.Tempo.BpmAt(default);
        if (bpm <= 0) bpm = (double)(doc.WholeBpm ?? 0);
        return bpm > 0 ? new(doc.ClockCount > 0 ? doc.ClockCount : 4, bpm, placement) : default;
    }

    // Count backwards from the first music sample. Rounding each beat
    // separately avoids accumulated drift at fractional tempos.
    private long BeforeStart(int beat) => (long)Math.Round(beat * 60d * AudioTrack.Rate / Bpm);

    // Round up to a value the seconds field can accept without losing a sample.
    public double MinimumSeconds => Count > 0 && Bpm > 0
        ? Math.Ceiling(BeforeStart(Count) * 1000d / AudioTrack.Rate) / 1000 : 0;

    public int Fitting(long leadSamples)
    {
        if (leadSamples <= 0 || Bpm <= 0 || Placement == CountInPlacement.Song) return 0;
        int count = Count;
        while (count > 0 && BeforeStart(count) > leadSamples) --count;
        return count;
    }

    // The caller supplies only the countdown part of the buffer. A seek
    // inside a tick resumes its tail, and no sample can spill into the song.
    public void Render(Span<short> stereo, long untilStart, long leadSamples, float master)
    {
        stereo.Clear();
        if (Count == 0 || master <= 0 || untilStart <= 0) return;
        Mix(stereo, untilStart, Fitting(leadSamples), 1, master);
    }

    // Mix into existing PCM. Placement never changes the song origin or shifts the video.
    public void MixSong(Span<short> stereo, long sinceStart, long leadSamples, float master)
    {
        if (Placement == CountInPlacement.Countdown || Count == 0 || Bpm <= 0 || master <= 0 ||
            stereo.IsEmpty || sinceStart < 0 || sinceStart >= BeforeStart(Count) + LocalMedia.Clock.Length / 2) return;
        int remaining = Count - Fitting(leadSamples);
        if (remaining > 0) Mix(stereo, -sinceStart, 0, 1 - remaining, master);
    }

    private void Mix(Span<short> stereo, long untilStart, int first, int last, float master)
    {
        var tick = LocalMedia.Clock;
        for (int i = first; i >= last; --i)
        {
            long offset = (untilStart - BeforeStart(i)) * 2;
            if (offset >= stereo.Length) break;
            if (offset <= -tick.Length) continue;
            int src = Math.Max(0, -(int)offset), dst = Math.Max(0, (int)offset);
            int length = Math.Min(stereo.Length - dst, tick.Length - src);
            for (int j = 0; j < length; ++j)
                stereo[dst + j] = (short)Math.Clamp(stereo[dst + j] + tick[src + j] * master, short.MinValue, short.MaxValue);
        }
    }
}

internal enum WipeStyle { MiaCode, External, Circle, Magical }
internal enum IntroSound { Default, None, Custom }
internal readonly record struct IntroSettings(WipeStyle Style, IntroSound Sound, AudioTrack? Custom, TransitionPack? Pack = null);

// The reference clock is MiaCode's IntroConfig.h at 60 fps. Transport, WAV,
// the interactive preview and encoded frames all sample this same clock.
internal readonly record struct IntroSequence(double Duration, double? Source, IntroSettings Settings = default)
{
    public const double ForgeDuration = 2.04;
    public bool IsForge => Settings.Style is WipeStyle.Circle or WipeStyle.Magical;
    public const double Classic = 349d / 60;
    public const double Preview = 664d / 60;
    public bool IsPreview => Source.HasValue;
    public double Hold => IsPreview ? 8.5 : 3.25;
    public double ForgeTime(double elapsed) => elapsed - Duration + ForgeDuration;
    // Keep the cursor for side-by-side comparisons, unless the new wipe is
    // off-screen. In that case, show the user its fully assembled design.
    public double? PreviewCue(double elapsed)
    {
        if (Settings.Style == WipeStyle.External && Settings.Pack is { } pack)
            return elapsed >= Duration - pack.Duration && elapsed < Duration ? null
                : Duration - pack.Duration + (double)pack.CutFrame / pack.Fps;
        if (IsForge)
            return ForgeTime(elapsed) is >= .35 and < 1.91 ? null : Duration - ForgeDuration + 1;
        return elapsed > Hold && elapsed < Duration ? null : Hold + 1.25;
    }

    public bool ShowingCard(double elapsed)
    {
        if (Settings.Style == WipeStyle.External && Settings.Pack is { } pack)
            return pack.FrameAt(Duration - elapsed) < pack.CutFrame;
        return IsForge ? elapsed < Duration - ForgeDuration + 1 : (int)(Time(elapsed) * 60 + .5) < (int)(Hold * 60) + 75;
    }
    public double Time(double elapsed) => Math.Clamp(elapsed / Duration, 0, 1) * (IsPreview ? Preview : Classic);
    public double MediaTime(double elapsed) => Math.Max(0, Source ?? 0) + Math.Min(elapsed, Hold);

    private static double Ease(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    // Shared PCM for a live seek (including a seek inside the intro) and the
    // file writer. No answer/notes spill into the PV excerpt.
    public void Audio(ReadOnlySpan<short> samples, Span<short> output, long first, SoundMix mix)
    {
        output.Clear();
        if (Settings.Sound == IntroSound.None) return;
        if (!IsPreview || Settings.Sound == IntroSound.Custom)
        {
            // Play the complete stereo effect once at native speed. Keep the
            // remaining frames silent until the lead-in, including after seeks.
            ReadOnlySpan<short> effect = Settings.Sound == IntroSound.Custom
                ? System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(Settings.Custom?.Pcm ?? [])
                : LocalMedia.TrackStart;
            if (first >= effect.Length / 2 || first <= -output.Length / 2) return;
            if (first < 0) output = output[(int)(-first * 2)..];
            else effect = effect[((int)first * 2)..];
            int count = Math.Min(effect.Length, output.Length);
            if (mix.Master == 1) effect[..count].CopyTo(output);
            else for (int i = 0; i < count; i++)
                output[i] = (short)Math.Clamp(effect[i] * mix.Master, short.MinValue, short.MaxValue);
            return;
        }

        long origin = (long)Math.Round(Math.Max(0, Source ?? 0) * AudioTrack.Rate);
        for (int i = 0; i < output.Length; i += 2)
        {
            long index = first + i / 2;
            double t = Time(index / (double)AudioTrack.Rate);
            long pos = (origin + index) * 2;
            if (pos < 0 || pos + 1 >= samples.Length || t >= 9.75) break;
            double gain = Ease(t / .8) * Ease((9.75 - t) / 3) * mix.Music * mix.Master;
            for (int ch = 0; ch < 2; ch++)
                output[i + ch] = (short)Math.Clamp(samples[(int)pos + ch] * gain, short.MinValue, short.MaxValue);
        }
    }
}

internal sealed partial class CoverRenderer
{
    private SKImage? _wipeImage;
    private SKImage? _stillCard;
    private (CoverCard Card, SKBitmap? Jacket, int Width, int Height) _stillKey;
    private TransitionPack? _lastPack;
    private int _wipeFrame;

    public void ClearWipe()
    {
        _wipeImage?.Dispose();
        _wipeImage = null;
        _stillCard?.Dispose();
        _stillCard = null;
        _stillKey = default;
        _lastPack = null;
    }

    // The clock, not playback order, selects each frame. A seek and a
    // second encoding pass therefore use the same cut and the same pixels.
    private void DrawPack(SKCanvas canvas, float width, float height, TransitionPack pack, double remaining)
    {
        double position = pack.PositionAt(remaining);
        if (position < 0 || remaining <= 0) return;
        int frame = (int)position;
        if (pack.Layers is { } layers)
        {
            DrawLayers(canvas, width, height, pack, layers[frame],
                layers[Math.Min(frame + 1, layers.Length - 1)], (float)(position - frame));
            return;
        }
        if (_lastPack != pack)
        {
            ClearWipe();
            _lastPack = pack;
        }
        if (_wipeFrame != frame || _wipeImage == null)
        {
            _wipeImage?.Dispose();
            _wipeImage = pack.Decode(frame);
            _wipeFrame = frame;
        }
        float scale = Math.Max(width / _wipeImage.Width, height / _wipeImage.Height);
        float w = _wipeImage.Width * scale, h = _wipeImage.Height * scale;
        canvas.Save();
        canvas.ClipRect(SKRect.Create(width, height));
        canvas.DrawImage(_wipeImage, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), Smooth);
        canvas.Restore();
    }

    private static void DrawLayers(SKCanvas canvas, float width, float height, TransitionPack pack,
        TransitionPack.Pose[] poses, TransitionPack.Pose[] next, float fraction)
    {
        var stageSize = pack.Stage;
        var sprites = pack.Sprites!;
        float scale = Math.Max(width / stageSize.Width, height / stageSize.Height);
        using var paint = new SKPaint { IsAntialias = true };
        using var stage = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(SKRect.Create(width, height));
        canvas.Translate((width - stageSize.Width * scale) / 2, (height - stageSize.Height * scale) / 2);
        canvas.Scale(scale);
        int first = 0;
        if (pack.ClosedColor is { } color)
        {
            var panel = pack.Layers![pack.CutFrame][0];
            if (poses[0] == panel && poses[1] == panel && (fraction == 0 || next[0] == panel && next[1] == panel))
            {
                canvas.DrawColor(color);
                first = 2;
            }
        }
        for (int i = first; i < poses.Length; ++i)
        {
            var p = fraction == 0 ? poses[i] : poses[i].Between(next[i], fraction, sprites[i]);
            if (p.Opacity == 0) continue;
            var matrix = new SKMatrix(p.A, -p.B, p.X, p.B, p.A, p.Y, 0, 0, 1);
            canvas.Save();
            canvas.Concat(in matrix);
            paint.Color = SKColors.White.WithAlpha(p.Opacity);
            canvas.DrawImage(sprites[i], 0, 0, new SKSamplingOptions(SKFilterMode.Linear), paint);
            canvas.Restore();
        }
    }

    public void DrawMovieIntro(Ink ink, float w, float h, CoverCard card, IntroSequence intro,
        double elapsed, SKBitmap? pv, Scene scene, double at, Display display, Artwork art)
    {
        var jacket = art.Background;
        void Reveal() => Playfield.Compose(ink, w, h, scene, at, display, art, null);
        if (ink.Preview is { } preview &&
            intro.Settings is { Style: WipeStyle.External, Pack: { Layers: not null } pack })
        {
            // Keep the layers above the chart filters and counters, with just
            // one readback per frame on both sides of the background switch.
            if (intro.ShowingCard(elapsed))
                preview.DrawTransition(ink, w, h, target =>
                    DrawIntro(target, w, h, card, jacket, intro, elapsed, pv, Reveal));
            else
                Playfield.Compose(ink, w, h, scene, at, display, art, null,
                    transition: target => DrawPack(target.C, w, h, pack, intro.Duration - elapsed));
            return;
        }
        DrawIntro(ink, w, h, card, jacket, intro, elapsed, pv, Reveal,
            cacheStill: ink.Preview == null && intro.Settings.Pack?.Layers != null);
    }

    public void DrawIntro(Ink ink, float w, float h, CoverCard card, SKBitmap? jacket,
        IntroSequence intro, double elapsed, SKBitmap? pv, Action reveal, bool cacheStill = false)
    {
        int frame = (int)(intro.Time(elapsed) * 60 + .5);
        int wipe = frame - (int)(intro.Hold * 60);
        var c = ink.C;
        var pack = intro.Settings.Style == WipeStyle.External ? intro.Settings.Pack : null;
        bool showing = intro.ShowingCard(elapsed);
        int stage = frame - (intro.IsPreview ? 12 : 34);
        if (cacheStill && showing && !intro.IsPreview && stage >= 19)
        {
            // Export has a fixed pixel grid. Reuse the fully revealed title and
            // blurred shadow underneath the moving layers, never a PV sample.
            var key = (card, jacket, (int)w, (int)h);
            if (_stillCard == null || _stillKey != key)
            {
                using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var still = new Ink(surface.Canvas);
                DrawTitle(still);
                _stillCard?.Dispose();
                _stillCard = surface.Snapshot();
                _stillKey = key;
            }
            c.DrawImage(_stillCard, 0, 0);
        }
        else if (showing) DrawTitle(ink);
        else
        {
            ink.Box(0, 0, w, h, 0x03030A);
            if (pack != null || intro.IsForge || wipe >= 131) reveal();
        }

        void DrawTitle(Ink target)
        {
            target.Box(0, 0, w, h, 0x03030A);
            float fade = Math.Clamp(intro.IsPreview ? frame / 24f : (frame - 15) / 12f, 0, 1);
            if (intro.IsPreview) Playfield.DrawBackdrop(target.C, w, h, pv ?? jacket);
            else DrawCardBackground(target, w, h, jacket, card.Layout);
            if (fade < 1)
            {
                using var cover = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(255 * Math.Pow(1 - fade, 3))) };
                target.C.DrawRect(0, 0, w, h, cover);
            }
            if (stage >= 0)
            {
                var cardLayer = card.Layout.Layers.FirstOrDefault(l => l.Kind == CoverElement.Card && l.Visible);
                DrawCard(target, w, h, card, jacket, cardLayer?.Shadow ?? true, false, Math.Min(stage, 19));
            }
        }
        if (showing && pack == null && wipe < 0 && (intro.IsForge || intro.IsPreview || frame >= 36)) return;
        if (pack != null)
        {
            DrawPack(c, w, h, pack, intro.Duration - elapsed);
            return;
        }
        if (intro.IsForge)
        {
            DrawForge(ink, w, h, (float)intro.ForgeTime(elapsed), intro.Settings.Style);
            return;
        }

        // Two opposing diagonal panels and a geometric crest, drawn at output resolution.
        float t = wipe < 0 ? 1 - frame / 36f : wipe < 75 ? wipe / 75f : 1 - Math.Max(0, wipe - 131) / 23f;
        t = Math.Clamp(t, 0, 1);
        t = 1 - MathF.Pow(1 - t, 3);
        c.Save();
        c.Translate(w / 2, h / 2);
        c.RotateDegrees(-32);
        float reach = (w * .53f + h * .85f) / 2 + 1;
        float edge = reach * (1 - t);
        for (int i = 0; i < 2; i++)
        {
            c.RotateDegrees(180);
            ink.Box(-w, edge, w * 2, h * 2, 0xCFB0FF);
            ink.Box(-w, edge + 17 * (h / 1080), w * 2, h * 2, i == 0 ? 0x864ED9u : 0xA975F2u);
            ink.Box(-w, edge + h * .072f, w * 2, h * 2, 0xF5F1FF);
            for (int j = -10; j <= 10; ++j)
                ink.Box((j + t * 2) * h * .17f, edge + h * .035f, h * .105f, h * .012f, 0xF2DEFF, h * .006f);
        }
        c.Restore();
        if (t <= .62f) return;
        float size = (t - .62f) / .38f * h * .135f;
        var center = new SKPoint(w / 2, h / 2);
        ink.Ring(center, size, 0xFFFFFF);
        ink.Ring(center, size * .92f, 0x9662E5);
        ink.Ring(center, size * .8f, 0xFDEEFF, size * .04f);
        c.Save();
        c.Translate(center.X, center.Y);
        c.RotateDegrees(180 * (1 - t));
        Playfield.Star(ink, new(0, 0), size * .64f, 0xFFFFFF);
        c.Restore();
    }
}
