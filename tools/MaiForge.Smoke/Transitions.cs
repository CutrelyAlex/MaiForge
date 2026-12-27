// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using MaiForge.Desktop;
using SkiaSharp;

internal partial class Program
{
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
