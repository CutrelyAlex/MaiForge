// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static void CheckAlpha()
    {
        const string chart = """
            &title=MaiForge
            &first=0
            &lv_5=12
            &inote_5=(120){4}
            ,,<TEXT*("ALPHA",2,origin=Center,size=44,color=00BBFF)><COLOR*00BBFF><SIZE*1.5>1,2,<ALPHA*0.5>3,<COLOR*NULL><SIZE*NULL><ALPHA*NULL>4,
            <ROTATE*(True,45,4:1)>5,6,<ROTATE*(False,4:1)>7,8,,E
            """;
        var scene = new Scene(SimaiDocument.Parse(chart, majdataAlpha: true).Difficulties.Single());
        using var art = new Artwork();
        art.LoadSkin(LocalMedia.StartupSkin());
        var display = new Display(Speed: 7.5, TouchSpeed: 7.5);
        using var sheet = new SKBitmap(920, 690);
        using var output = new SKCanvas(sheet);
        using var bitmap = new SKBitmap(720, 720);
        using var canvas = new SKCanvas(bitmap);
        using var ink = new Ink(canvas);
        for (int i = 0; i < 12; i++)
        {
            double at = 14d / 60 + .5 * i;
            Playfield.Draw(ink, 720, 720, scene, at, display, art);
            if (i == 1 && !bitmap.Pixels.Any(c => c.Blue > 210 && c.Green > 125 && c.Red < 40))
                throw new Exception("Missing Alpha note color");
            var pixels = bitmap.Bytes;
            Playfield.Draw(ink, 720, 720, scene, 8, display, art);
            Playfield.DrawBase(ink, 720, 720, display, null, effect: scene.Alpha!.Frame(at));
            Playfield.DrawNotes(ink, 720, 720, scene, at, display, art);
            if (!pixels.SequenceEqual(bitmap.Bytes)) throw new Exception("Preview and export disagree after seek");
            output.DrawBitmap(bitmap, SKRect.Create(i % 4 * 230, i / 4 * 230, 230, 230));
        }
        Directory.CreateDirectory("artifacts/ui-check");
        using var png = sheet.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes("artifacts/ui-check/alpha.png", png.ToArray());
        CheckAlphaPackage().GetAwaiter().GetResult();
        Console.WriteLine("Alpha preview and export agree at 12 sample times. Nested ZIP and folder overwrite OK.");
    }

    private static async Task CheckAlphaPackage()
    {
        var temp = Directory.CreateTempSubdirectory("MaiForge-AlphaExport-");
        try
        {
            var root = temp.FullName;
            var doc = SimaiDocument.Parse("&inote_1=(120){4}1~[art/a.png],2~[alt/a.png],E", majdataAlpha: true);
            foreach (var folder in new[] { "art", "alt" })
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                await File.WriteAllTextAsync(Path.Combine(root, folder, "a.png"), folder).ConfigureAwait(false);
            }
            var extras = AlphaAssets.Collect(doc, root).ToDictionary(f => f.Key, f => ExportFile.Capture(f.Value)!);
            using var snapshot = new ExportSnapshot(doc, "1", new(), null, null, null, null, null, null, null, null, 0, extras);
            var output = Path.Combine(root, "folder");
            Directory.CreateDirectory(Path.Combine(output, "art"));
            File.WriteAllText(Path.Combine(output, "art", "a.png"), "old");
            foreach (var kind in new[] { ExportKind.Folder, ExportKind.Zip })
            {
                var target = kind == ExportKind.Folder ? output : Path.Combine(root, "song.zip");
                var job = new ExportJob(snapshot, new(kind), target);
                job.Replacements = job.Outputs.Where(File.Exists).Select(f => ExportFile.Capture(f)!).ToArray();
                await ExportWriter.Write(job, new Progress<ExportProgress>(), default).ConfigureAwait(false);
                if (kind == ExportKind.Zip)
                {
                    target = Path.Combine(root, "unpacked");
                    await ChartPackage.ExtractAsync(job.Target, target).ConfigureAwait(false);
                }
                foreach (string folder in new[] { "art", "alt" })
                    if (File.ReadAllText(Path.Combine(target, folder, "a.png")) != folder)
                        throw new Exception("Lost nested asset");
                if (File.ReadAllText(Path.Combine(target, "maidata.txt")) != doc.Text)
                    throw new Exception("Alpha source changed in package");
            }
        }
        finally { temp.Delete(true); }
    }
}
