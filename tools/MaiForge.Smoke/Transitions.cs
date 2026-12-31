// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using MaiForge.Desktop;
using SkiaSharp;

internal partial class Program
{
    private static void CheckBoardLibrary()
    {
        var themes = new BoardThemes();
        using var art = new Artwork();
        if (themes.Entries.Count < 17 || themes.Entries[0].Name != "maimai" || themes.Entries[13].Name != "CiRCLE")
            throw new Exception("Bundled theme order");
        foreach (var (_, file) in themes.Entries)
        {
            if (themes.Restore(BoardThemes.Remember(file)) != file || themes.Discover(file))
                throw new Exception("Unstable bundled theme path");
            art.LoadBoardFrame(file);
        }
        var source = themes.Entries[13].File;
        var extra = Directory.CreateDirectory(Path.Combine(LocalMedia.Root, "outlines")).FullName;
        var copy = Path.Combine(extra, "CiRCLE.png");
        File.Copy(source, copy);
        File.Copy(source, Path.Combine(extra, "User.png"));
        var merged = new BoardThemes();
        if (merged.Entries.Count != themes.Entries.Count + 1 || merged.Entries[13].File != copy ||
            merged.Restore(BoardThemes.Remember(source)) != copy) throw new Exception("External theme priority");
        Console.WriteLine("Decoded {0} bundled themes, portable settings and external overrides OK", themes.Entries.Count);
    }

    private static void CheckLayerPacks()
    {
        var card = new CoverCard(CoverLayout.Default, "Test", "", "EXPERT", "12", "", 1, "120", true);
        using var renderer = new CoverRenderer(card.Layout);
        using var bitmap = new SKBitmap(1920, 1080);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        foreach (string name in new[] { "FESTiVAL", "MAGiCAL" })
        {
            var pack = TransitionPack.Read(Path.Combine(LocalMedia.Transitions, name + ".zip"), default);
            if (pack.Layers?.Length != 123 || pack.Fps != 60 || pack.CutFrame != 62 || pack.Name != name)
                throw new Exception("Layered preset metadata: " + name);
            var settings = new IntroSettings(WipeStyle.External, IntroSound.None, null, pack);
            var intro = new IntroSequence(IntroSequence.Classic, null, settings);
            void Frame(IntroSequence sequence, double frame) =>
                renderer.DrawIntro(ink, bitmap.Width, bitmap.Height, card, null, sequence,
                    sequence.Duration - pack.Duration + frame / 60d, null, () => canvas.Clear(SKColors.Red));
            foreach (int frame in new[] { 21, 105 })
            {
                Frame(intro, frame);
                var first = bitmap.Bytes;
                Frame(intro, frame + .5);
                var half = bitmap.Bytes;
                Frame(intro, frame + 1);
                if (half.AsSpan().SequenceEqual(first) || half.AsSpan().SequenceEqual(bitmap.GetPixelSpan()))
                    throw new Exception($"120 fps wipe repeated a neighbouring key: {name} {frame}");
                Frame(intro, frame + .5);
                if (!half.AsSpan().SequenceEqual(bitmap.GetPixelSpan()))
                    throw new Exception($"Non-deterministic transition seek: {name} {frame}");
            }
            double cutTime = intro.Duration - pack.Duration + pack.CutFrame / 60d;
            if (!intro.ShowingCard(cutTime - 1d / 120) || intro.ShowingCard(cutTime))
                throw new Exception("Layered wipe cut moved: " + name);
            foreach (int i in new[] { 21, 34, 62, 106, 115 })
            {
                Frame(intro, i);
                using var file = File.Create($"artifacts/ui-check/{name}-layer-{i}.png");
                bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
            }
            Frame(intro, 62);
            var expected = name == "FESTiVAL" ? new SKColor(0xFFCEA5FC) : new SKColor(0xFFEFFFFC);
            if (bitmap.GetPixel(960, 540) != expected) throw new Exception("Unexpected layer palette: " + name);
            var cut = bitmap.Bytes;
            Frame(intro, 62.5);
            if (!cut.AsSpan().SequenceEqual(bitmap.GetPixelSpan())) throw new Exception("Hold moved: " + name);
            Frame(intro, 122);
            if (bitmap.GetPixel(960, 540) != SKColors.Red) throw new Exception("Layered reveal");
            Frame(new IntroSequence(IntroSequence.Preview, .1, settings), 61);
            if (!cut.AsSpan().SequenceEqual(bitmap.GetPixelSpan())) throw new Exception("Background leaked at cut: " + name);
            Console.WriteLine("Layered wipe, reverse seek, PV and classic cut OK: " + name);
        }
        string invalid = Path.Combine(LocalMedia.Root, "incomplete-layers.zip");
        File.Copy(Path.Combine(LocalMedia.Transitions, "FESTiVAL.zip"), invalid);
        using (var zip = ZipFile.Open(invalid, ZipArchiveMode.Update)) zip.GetEntry("19.png")!.Delete();
        try { TransitionPack.Read(invalid, default); throw new Exception("Missing sprite was accepted"); }
        catch (InvalidDataException) { }
        finally { File.Delete(invalid); }
    }

    private static void CheckForgeWipes(CoverCard card)
    {
        using var renderer = new CoverRenderer(card.Layout);
        foreach (int width in new[] { 1600, 1200, 900 })
        {
            using var bitmap = new SKBitmap(width, 900);
            using var canvas = new SKCanvas(bitmap);
            using var ink = new Ink(canvas);
            foreach (var style in new[] { WipeStyle.Circle, WipeStyle.Magical })
            {
                var settings = new IntroSettings(style, IntroSound.None, null);
                var intro = new IntroSequence(IntroSequence.Classic, null, settings);
                double cut = intro.Duration - IntroSequence.ForgeDuration + 1;
                void Frame(IntroSequence seq, double elapsed) =>
                    renderer.DrawIntro(ink, width, 900, card, null, seq, elapsed, null, () => canvas.Clear(SKColors.Red));
                Frame(intro, cut);
                var field = style == WipeStyle.Circle ? new SKColor(0xFFFE5ABF) : new SKColor(0xFFEFFFFC);
                var mark = style == WipeStyle.Circle ? new SKColor(0xFFFDB7F2) : new SKColor(0xFF55D9A1);
                if (bitmap.GetPixel(width / 2, 450) != mark || bitmap.GetPixel(width / 2, 342) != field ||
                    !intro.ShowingCard(cut - .01) || intro.ShowingCard(cut))
                    throw new Exception("Incorrect logo, palette or switch time: " + style);
                using (var file = File.Create($"artifacts/ui-check/{style}-{width}.png"))
                    bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
                var assembled = bitmap.Bytes;
                Frame(intro, intro.Duration - .12);
                Frame(intro, cut - 1d / 60);
                if (!assembled.AsSpan().SequenceEqual(bitmap.GetPixelSpan()))
                    throw new Exception("Background leaked across " + style + " cut");
                var pv = new IntroSequence(IntroSequence.Preview, .25, settings);
                Frame(pv, pv.Duration - IntroSequence.ForgeDuration + 1);
                if (!assembled.AsSpan().SequenceEqual(bitmap.GetPixelSpan()))
                    throw new Exception("Inconsistent classic / PV frame: " + style);
            }
        }
    }

    private sealed class PackDownload(byte[] bytes) : HttpMessageHandler
    {
        public bool Reject;
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (Reject) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (request.RequestUri?.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/example");
                return Task.FromResult(redirect);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    private static async Task CheckTransitionPack(string zipPath)
    {
        static void Check(bool value, string reason)
        {
            if (!value) throw new Exception("Transition pack: " + reason);
        }
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var json = new StreamWriter(zip.CreateEntry("transition.json").Open()))
                json.Write("""{"name":"Test wipe","fps":4,"cutFrame":2}""");
            using var frame = new SKBitmap(160, 90);
            int i = 0;
            foreach (var color in new[] { SKColors.Transparent, SKColors.Orange, SKColors.Blue, SKColors.Transparent })
            {
                frame.Erase(color);
                using var file = zip.CreateEntry($"{i++}.png").Open();
                frame.Encode(file, SKEncodedImageFormat.Png, 100);
            }
        }
        byte[] fixture = await File.ReadAllBytesAsync(zipPath);
        var mock = new PackDownload(fixture);
        using var client = new HttpClient(mock);
        const string link = "https://github.com/example/test/releases/download/v1/wipe.zip";
        var pack = await TransitionPack.Install(link, true, default, client);
        Check(mock.Requests == 2 && pack.Duration == 1 && pack.Fps == 4, "release redirect and duration");
        var intro = new IntroSequence(IntroSequence.Classic, null, new(WipeStyle.External, IntroSound.None, null, pack));
        Check(intro.ShowingCard(intro.Duration - .501) && !intro.ShowingCard(intro.Duration - .5), "declared cut frame");
        mock.Reject = true;
        try { await TransitionPack.Install(link, true, default, client); throw new Exception("missing release"); }
        catch (HttpRequestException) { }
        try { await TransitionPack.Install("https://example.org/wipe.zip", true, default, client); throw new Exception("unexpected host"); }
        catch (InvalidDataException) { }
        try { await TransitionPack.Install(link, true, new CancellationToken(true), client); throw new Exception("cancel"); }
        catch (OperationCanceledException) { }
        var bad = zipPath + ".bad";
        File.Copy(zipPath, bad);
        using (var zip = ZipFile.Open(bad, ZipArchiveMode.Update))
        {
            zip.GetEntry("2.png")!.Delete();
            zip.CreateEntry("script.js");
        }
        try { await TransitionPack.Install(bad, false, default); throw new Exception("unexpected file"); }
        catch (InvalidDataException) { }
        Check(mock.Requests == 3 && File.ReadAllBytes(TransitionPack.Target).AsSpan().SequenceEqual(fixture) &&
            !Directory.EnumerateFiles(Path.GetDirectoryName(TransitionPack.Target)!, "*.part").Any(),
            "atomic replacement and cancellation");
        File.Delete(TransitionPack.Target);
        using var bitmap = new SKBitmap(160, 90);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        using var renderer = new CoverRenderer(CoverLayout.Default);
        var card = new CoverCard(CoverLayout.Default, "Test", "", "EXPERT", "12", "", 1, "120", true);
        foreach (var (remaining, color) in new[] { (.5, SKColors.Blue), (.75, SKColors.Orange), (.25, SKColors.Lime), (.5, SKColors.Blue) })
        {
            renderer.DrawIntro(ink, 160, 90, card, null, intro, intro.Duration - remaining, null, () => canvas.Clear(SKColors.Lime));
            Check(bitmap.GetPixel(80, 45) == color, "out-of-order seek and transparent reveal after removal");
        }
        Console.WriteLine("Offline release, cancellation, invalid pack, seek and queued frames OK");
    }
}
