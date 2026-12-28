// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MaiForge.Core;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    // Opt-in only. The supplied source is parsed in memory, without the audio,
    // video, the project session or a write path.
    private static async Task MeasureAlphaEditor(MainWindow window, string input, bool playback)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window,args);
        object? Field(string name) => typeof(MainWindow).GetField(name,flags)!.GetValue(window);
        var doc = SimaiDocument.Parse(File.ReadAllText(input),majdataAlpha:true);
        var editor = new SimaiDocumentEditor(doc);
        var chart = doc.Difficulties.MaxBy(d => d.BodySpan.Length)!;
        var body = doc.Text[chart.BodySpan.Start..chart.BodySpan.End];
        var code = window.FindControl<TextBox>("Code")!;
        code.Width = 360;
        code.Height = 505;
        Call("ResetSong",editor,null,"Editor performance",null,null);
        if (chart.Id != (string?)Field("_id")) Call("SelectDifficulty", chart.Id);
        await Task.Delay(800);
        if (playback)
        {
            void Set(string name, object value) => typeof(MainWindow).GetField(name,flags)!.SetValue(window, value);
            var transport = (Transport)Field("_transport")!;
            var ticker = (Avalonia.Threading.DispatcherTimer)Field("_timer")!;
            var display = (Display)Field("_display")!;
            var field = window.FindControl<StudioCanvas>("Field")!;
            var draw = field.Draw!;
            var axis = window.FindControl<StudioCanvas>("Timeline")!;
            var drawAxis = axis.Draw!;
            int axisDraws = 0;
            axis.Draw = (ink,w,h) => { ++axisDraws; drawAxis(ink,w,h); };
            var busiest = chart.Events.GroupBy(e => (int)e.Seconds).MaxBy(g => g.Count())?.Key ?? 0;
            double start = Math.Max(0, Math.Min(busiest - 5, (double)chart.Notes.Max(n => n.TimeSeconds) - 12));
            Console.WriteLine($"silent playfield draw intervals from {start:F1}s, 10s each, window={window.Bounds.Size}");
            var clock = new Stopwatch();
            List<double> samples = [];
            double previous = 0;
            field.Draw = (ink, width, height) =>
            {
                draw(ink, width, height);
                if (!clock.IsRunning) return;
                double now = clock.Elapsed.TotalMilliseconds;
                if (previous > 0) samples.Add(now - previous);
                previous = now;
            };
            try
            {
                foreach (var (name, follow, timeline, output) in new[]
                {
                    ("edit",true,true,0), ("no-follow",false,true,0), ("no-timeline",true,false,0),
                    ("neither",false,false,0), ("preview",false,false,1), ("export",false,false,2)
                })
                {
                    Set("_showTimeline",timeline);
                    Set("_display",display with { Layers = display.Layers with { Follow = follow } });
                    if (output == 1) Call("SetPreview",true);
                    else if (output == 2) Call("ToggleExport");
                    else Call("ApplyPanels");
                    if (output == 0) Call("Seek",start,true);
                    else { Call("SeekOutput",start); Set("_auditionEnd",start+12); }
                    await Task.Delay(400);
                    transport.Start(start,1,null,chart,new SoundMix(0,0,0,0,[]),false,0,0,0,TimeSignature.CommonTime);
                    ticker.Start();
                    await Task.Delay(500);
                    samples.Clear(); previous = 0; axisDraws = 0;
                    int gc = GC.CollectionCount(0);
                    clock.Restart();
                    await Task.Delay(10000);
                    clock.Stop();
                    Call("Pause");
                    samples.Sort();
                    if (samples.Count == 0) throw new Exception("No offscreen draws for " + name);
                    Console.WriteLine($"{name} n={samples.Count} median={samples[samples.Count / 2]:F1}ms p95={samples[(int)(samples.Count*.95)]:F1}ms over33={samples.Count(s => s > 33)} gc0={GC.CollectionCount(0)-gc} timeline={axisDraws}");
                }
            }
            finally
            {
                clock.Stop();
                field.Draw = draw;
                axis.Draw = drawAxis;
                ticker.Stop();
                transport.Dispose();
            }
            return;
        }
        var text = code.GetVisualDescendants().OfType<SimaiPresenter>().Single();
        var line = code.GetVisualDescendants().OfType<LineNumbers>().Single();
        var rows = text.Rows;
        var scroll = text.FindAncestorOfType<ScrollViewer>()!;
        Console.WriteLine($"source={body.Length}, rows={rows.Length}, logical={rows[^1].Number}, width={text.Bounds.Width}, viewport={scroll.Viewport}, cues={chart.Events.Count}");
        using var bitmap = new RenderTargetBitmap(new PixelSize(360,505),new Vector(96,96));
        double[] times = new double[24];
        long bytes = 0;
        var timer = new Stopwatch();
        for (int i = -3; i < times.Length; ++i)
        {
            var row = rows[(4 + (i + 3) % 15) % rows.Length];
            text.Track(row.Line.FirstTextSourceIndex, 3);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            using (var dc = bitmap.CreateDrawingContext()) line.Render(dc);
            timer.Stop();
            if (i < 0) continue;
            bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
            times[i] = timer.Elapsed.TotalMilliseconds;
        }
        Array.Sort(times);
        Console.WriteLine($"LineNumbers median={times[12]:F3}ms p95={times[22]:F3}ms allocated={bytes/24d/1024:F1}KiB");
        var elapsed = new Stopwatch();
        var canvas = window.FindControl<StudioCanvas>("Field")!;
        var render = canvas.Draw!;
        var tracks = window.FindControl<StudioCanvas>("Timeline")!;
        var paint = tracks.Draw!;
        double preview = -1, marker = -1;
        tracks.Draw = (ink,w,h) =>
        {
            paint(ink,w,h);
            if (marker < 0 && editor.Revision == 0 && Field("_preparingCue") != null) marker = elapsed.Elapsed.TotalMilliseconds;
        };
        canvas.Draw = (ink,w,h) =>
        {
            render(ink,w,h);
            if (preview < 0 && Field("_filterPreview") != null) preview = elapsed.Elapsed.TotalMilliseconds;
        };
        elapsed.Start();
        Call("InsertAlphaCommand","<BRIGHTNESS*(True,2)>",default(Beat),0);
        var returned = elapsed.Elapsed.TotalMilliseconds;
        bool pending = Field("_preparingCue") != null;
        double last = returned, worst = 0, applied = -1, ready = -1;
        int ticks = 0;
        double? scrubbed = null;
        while (elapsed.Elapsed.TotalSeconds < 40)
        {
            await Task.Delay(10);
            var now = elapsed.Elapsed.TotalMilliseconds;
            worst = Math.Max(worst,now-last);
            last = now;
            ++ticks;
            if (preview >= 0 && editor.Revision == 0 && scrubbed == null)
            {
                Call("Seek", (double)Field("_seconds")! + .125, false);
                scrubbed = (double)Field("_seconds")!;
            }
            if (editor.Revision != 0 && applied < 0) applied = now;
            if (ready < 0 && Field("_preparingCue") == null && Field("_deferredCode") == null) ready = now;
            if (ready >= 0 && now - ready >= 400) break;
        }
        canvas.Draw = render;
        tracks.Draw = paint;
        if (scrubbed != null && (double)Field("_seconds")! != scrubbed)
            throw new Exception("Applying the filter reset the playhead");
        if (Field("_filterPreview") != null) throw new Exception("Filter draft survived reload");
        var edited = editor.Document.Difficulties.Single(d => d.Id == chart.Id);
        if (applied < 0 || ready < 0 || code.IsReadOnly || edited.Events.Count != chart.Events.Count + 1 ||
            !editor.Document.Text.Contains("<BRIGHTNESS*(True,2)>") ||
            code.Text != editor.Document.Text[edited.BodySpan.Start..edited.BodySpan.End] || text.Rows.Length == 0)
            throw new Exception("Effect insert failed: " + window.FindControl<TextBlock>("Status")!.Text);
        Console.WriteLine($"insert handler={returned:F2}ms pending={pending} marker draw={marker:F1}ms filter draw={preview:F1}ms apply observed={applied:F1}ms text ready={ready:F1}ms max UI sampling interval={worst:F1}ms ticks={ticks}");
    }
}
