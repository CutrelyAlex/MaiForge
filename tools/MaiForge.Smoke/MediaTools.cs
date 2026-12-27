// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using System.Reflection;
using NAudio.Wave;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckMediaTools(MainWindow w, Action<string, double> snapshot, double scale)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        var tools = (MediaComponents)typeof(MainWindow).GetField("_components", flags)!.GetValue(w)!;
        await tools.Scan();
        var tool = tools.Tool;
        var root = Directory.CreateTempSubdirectory("MaiForge-MediaTest-");
        string At(string name) => Path.Combine(root.FullName, name);
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        try
        {
            using (var wave = new WaveFileWriter(At("source.wav"), new WaveFormat(48000, 16, 1)))
            {
                var samples = new short[8 * 48000];
                for (int second = 1; second < 8; second++)
                {
                    var random = new Random(712 + second);
                    for (int i = 0; i < 48000; i++) samples[second * 48000 + i] = (short)random.Next(-12000, 12000);
                }
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
                wave.Write(bytes, 0, bytes.Length);
            }
            await MediaProcessing.Run(tool, ["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=9", "-i", At("source.wav"),
                "-af", "adelay=460:all=1", "-c:a", "aac", "-c:v", "libx264", At("source.mp4")], default);
            var match = await MediaProcessing.Align(At("source.wav"), At("source.mp4"), tool, default);
            Console.WriteLine("Alignment " + match);
            Check(Math.Abs(match.OffsetMs + 460) < 15, "alignment");
            var waveJob = new MediaEdit(ExportFile.Capture(At("source.wav"))!, false, .5, 2, .25, -1, .1, .1, 44100, -16);
            await ExportAndWait(w, At("edit.wav"), new(ExportKind.Media, Edit: waveJob));
            using (var reader = new WaveFileReader(At("edit.wav")))
            {
                Check(reader.WaveFormat.SampleRate == 44100 && Math.Abs(reader.TotalTime.TotalSeconds - 1.75) < .001, "wave");
                var data = new byte[22000];
                reader.ReadExactly(data);
                Check(data.All(b => b == 0), "leading silence");
            }
            var movie = new MediaEdit(ExportFile.Capture(At("source.mp4"))!, true, .5, 2, .25, LimitMB:.15);
            await ExportAndWait(w, At("small.mp4"), new(ExportKind.Media, Edit: movie));
            Check(new FileInfo(At("small.mp4")).Length <= 150000, "budget");
            using var decoder = new BackgroundReader(320, 180, 30, tool);
            using var bitmap = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
            decoder.Read(new(new(At("small.mp4"), 1750, 0, 0, 1750), .05), bitmap, default);
            Check(bitmap.GetPixel(100,100).Red < 10, "black lead");
            try { await MediaProcessing.Align(At("source.wav"), At("small.mp4"), tool, default); throw new Exception("silent video accepted"); }
            catch (IOException) { }
            Call("OpenMediaTools");
            await Task.Delay(120);
            snapshot("media-tools", scale);
            Call("CloseExport");
            Console.WriteLine("Media processing, measured loudness, silence, black, two-pass and missing audio OK");
        }
        finally { root.Delete(true); }
    }
}
