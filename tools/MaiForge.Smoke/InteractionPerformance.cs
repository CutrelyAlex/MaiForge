// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Desktop;
using MaiForge.Core;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    // Opt in separately from the regression suite. Use isolated chart copies
    // and the existing injected picker so human selection time is not included.
    private static async Task MeasureInteractions(MainWindow w, string? input, Action<string?> pick, bool mediaOnly)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        T Field<T>(string name) => (T)typeof(MainWindow).GetField(name,flags)!.GetValue(w)!;
        T Find<T>(string name) where T : Control => w.FindControl<T>(name)!;
        var panel = Find<StackPanel>("Inspector");
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var data = Directory.CreateTempSubdirectory("MaiForge-UI-");
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(8) };
        var clock = Stopwatch.StartNew();
        double last = 0, gap = 0;
        void Tick()
        {
            double at = clock.Elapsed.TotalMilliseconds;
            gap = Math.Max(gap, at - last);
            last = at;
        }
        timer.Tick += (_,_) => Tick();
        timer.Start();
        async Task Sample(string name, Func<Task> action, bool waitForEdits = true)
        {
            await Task.Delay(70);
            double start = last = clock.Elapsed.TotalMilliseconds;
            gap = 0;
            var jit = JitInfo.GetCompilationTime(true);
            var pause = GC.GetTotalPauseDuration();
            long alloc = GC.GetAllocatedBytesForCurrentThread();
            int gc = GC.CollectionCount(2);
            Task pending = action();
            double returned = clock.Elapsed.TotalMilliseconds - start;
            await pending;
            if (waitForEdits) await (Task)Call("AwaitEdits")!;
            double done = clock.Elapsed.TotalMilliseconds - start;
            await Dispatcher.UIThread.InvokeAsync(() => {},DispatcherPriority.Background);
            Tick();
            double idle = last - start;
            double jitMs = (JitInfo.GetCompilationTime(true) - jit).TotalMilliseconds;
            double pauseMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds;
            await Task.Delay(100);
            Tick();
            Console.WriteLine($"{name,-17} sync={returned,7:F1} done={done,7:F1} idle={idle,7:F1} maxGap={gap,7:F1}ms uiKB={(GC.GetAllocatedBytesForCurrentThread()-alloc)/1024,7} gc2={GC.CollectionCount(2)-gc} jit={jitMs:F1} pause={pauseMs:F1}");
        }
        async Task Repeat(string name, Action show, Action hide)
        {
            for (int i = 0; i < 3; i++)
            {
                await Sample(name + (i+1), () => { show(); return Task.CompletedTask; });
                hide();
            }
        }
        try
        {
            async Task Open(string path)
            {
                pick(path);
                await (Task)Call("Open")!;
                if (!Find<Control>("Layout").IsEnabled) throw new Exception("Open left editor disabled");
            }
            var txt = Path.Combine(data.FullName,"maidata.txt");
            var zip = Path.Combine(data.FullName,"package.zip");
            if (mediaOnly)
            {
                // Isolate decoding from large-chart parsing. Compare both orders.
                string image = Path.Combine(data.FullName, "bg.png");
                File.WriteAllText(txt, "&inote_5=(150){4}1,2,3,E");
                await Task.Run(() =>
                {
                    using var pixels = new SKBitmap(3840, 2160);
                    pixels.Erase(SKColors.SteelBlue);
                    using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(image, png.ToArray());
                    using var package = ZipFile.Open(zip, ZipArchiveMode.Create);
                    package.CreateEntryFromFile(txt, "maidata.txt");
                    package.CreateEntryFromFile(image, "bg.png");
                });
                var art = Field<Artwork>("_art");
                foreach (var path in new[] { txt, zip, zip, txt })
                {
                    var old = Field<SimaiDocumentEditor>("_editor");
                    await Sample("open" + Path.GetExtension(path) + "+4k", () => Open(path));
                    if (old == Field<SimaiDocumentEditor>("_editor") ||
                        art.Background is not { Width: 3840, Height: 2160, IsImmutable: true } bg ||
                        bg.GetPixel(0,0) != SKColors.SteelBlue)
                        throw new Exception("Background not loaded for " + path);
                }
                await File.WriteAllTextAsync(image, "broken");
                await Open(txt);
                if (art.Background != null) throw new Exception("Stale background after decode failure");
                return;
            }
            var menu = Find<Menu>("Commands").Items.OfType<MenuItem>().First();
            await Repeat("file", () => menu.IsSubMenuOpen = true, () => menu.IsSubMenuOpen = false);
            await Sample("picker(cancel)", () => (Task)Call("Open")!);
            var basic = SimaiDocument.Parse("&inote_5=(150){4}6>6[4:1]V42[4:1]*-1[4:1]-3[4:1],E");
            Call("ResetSong",new SimaiDocumentEditor(basic),null,"Simai",null,null);
            Call("SelectNotes",new[]{basic.Difficulties[0].Notes.Single()},true);
            await Task.Delay(120);
            var box = panel.GetVisualDescendants().OfType<ComboBox>().First(b => b.ItemCount >= 13);
            await Repeat("shape", () => box.IsDropDownOpen = true, () => box.IsDropDownOpen = false);
            var alpha = SimaiDocument.Parse("&inote_5=(120){4}XC[4:1]/XA2[4:1]/1," +
                string.Concat(Enumerable.Repeat("@*{4}2,*@,", 64)) + "E",majdataAlpha:true);
            Call("ResetSong",new SimaiDocumentEditor(alpha),null,"Streams",null,null);
            var write = Find<Button>("WriteStream");
            void ClosePicker()
            {
                var flyout = Field<Flyout>("_streamPicker");
                var list = ((StackPanel)flyout.Content!).GetVisualDescendants().OfType<ItemsControl>().First();
                Console.WriteLine($"entries={list.ItemCount} realized={list.GetVisualDescendants().OfType<Button>().Count()} bounds={list.Bounds}");
                flyout.Hide();
            }
            await Repeat("streams", () => Click(write), ClosePicker);
            var noise = alpha.Difficulties[0].Events.First(e => e.Name == "NOISE");
            await Sample("noise(select)", () => { Call("SelectEvent",noise); return Task.CompletedTask; });
            void Toggle() => Click(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content?.ToString() == "＋ 位置"));
            await Repeat("noise(+)", Toggle, Toggle);
            if (input == null) return;

            File.Copy(input,txt);
            using (var package = ZipFile.Open(zip,ZipArchiveMode.Create))
                package.CreateEntryFromFile(txt,"maidata.txt");
            bool CheckOpen()
            {
                var editor = Field<SimaiDocumentEditor>("_editor");
                var doc = editor.Document;
                var chart = doc.Difficulties.Single(c => c.Id == editor.ActiveDifficulty);
                var code = Find<AvaloniaEdit.TextEditor>("Code");
                var text = code.Text ?? "";
                if (!doc.Text.AsSpan(chart.BodySpan.Start, chart.BodySpan.Length).SequenceEqual(text) ||
                    Field<Scene>("_scene").Chart != chart)
                    throw new Exception("Loaded chart, preview and source do not match");
                int end = Math.Max(0, text.Length - 1);
                if (code.Document.GetLocation(end).Line != SimaiDocument.LocateInBody(text, end).Line)
                    throw new Exception("Wrapped line index at the end of the chart is wrong");
                Console.WriteLine($"loaded {text.Length} chars, {chart.Events.Count} events, {chart.Layers.Count} streams");
                return chart.MajdataAlpha && chart.Layers.Count > 0;
            }
            await Sample("open(txt)", () => Open(txt));
            await Task.Delay(300);
            if (CheckOpen()) await Repeat("big-streams", () => Click(write), ClosePicker);
            var session = Field<MaiForgeProjectSession>("_session");
            session.SetTimeline([.1], 0, 1);
            await Sample("recovery first", () => session.SaveDraftAsync());
            await Sample("recovery repeat", () => session.SaveDraftAsync());
            await session.DiscardDraftAsync();
            Call("ResetSong",new SimaiDocumentEditor(basic),null,"Simai",null,null);
            await Task.Delay(180);
            await Sample("open(zip)", () => Open(zip));
            await Task.Delay(300);
            CheckOpen();
            var code = Find<AvaloniaEdit.TextEditor>("Code");
            var board = Find<StudioCanvas>("Field");
            var editor = Field<SimaiDocumentEditor>("_editor");
            SimaiDifficulty Chart() => Field<Scene>("_scene").Chart;
            SimaiNote Tap() => Chart().Notes.First(n => n.Token.Length == 1 && n.Token[0] is >= '1' and <= '8');
            Task Run(Action action) { action(); return Task.CompletedTask; }
            if (Chart().Notes.Any(n => n.Token.Length == 1 && n.Token[0] is >= '1' and <= '8'))
            {
                var tap = Tap();
                await Sample("locate", () => Run(() => Call("RevealAlpha", tap.Span)));
                if (code.SelectedText != tap.Token || !code.IsKeyboardFocusWithin) throw new Exception("Locate missed the source");
                await Sample("caret", () => Run(() => { code.TextArea.ClearSelection(); code.CaretOffset++; }));
                board.Focus();
                await Sample("resize", () => Run(() => code.Width = code.Bounds.Width - 8));
                var view = code.TextArea.TextView;
                Console.WriteLine($"visible={view.VisualLines.Count}/{code.LineCount}, width={view.Bounds.Width:F1}");
                if (view.VisualLines.Count == 0 || code.LineCount > 500 && view.VisualLines.Count >= code.LineCount)
                    throw new Exception("Editor did not virtualize the chart");
                await Sample("tap", () => Run(() => Call("SelectNotes",new[] { tap },true)));
                await Sample("same tap", () => Run(() => Call("SelectNotes",new[] { tap },true)));
                Call("SelectTab",2);
                var inputs = Field<object>("_projectInputs");
                var title = ((TextBox[])inputs.GetType().GetProperty("Fields")!.GetValue(inputs)!)[0];
                title.Focus();
                title.Text = "MaiForge perf";
                await Sample("title blur", () => Run(() => board.Focus()));
                if (editor.Document.Metadata.Title != title.Text) throw new Exception("Metadata edit failed");
                var before = editor.Document.Text;
                tap = Tap();
                await Sample("edit tap", () => Run(() => Call("Change",new[]{tap},new[]{tap.At(tap.Token=="1"?"2":"1")},"test")));
                if (before == editor.Document.Text || !ReferenceEquals(Chart(), editor.Document.Difficulties.Single(c => c.Id == editor.ActiveDifficulty)))
                    throw new Exception("Tap edit did not reach the scene");
                await Sample("undo", () => Run(() => Call("History",false)));
                if (before != editor.Document.Text) throw new Exception("Undo did not restore source");
                // Exercise the typing path before debounce, separately from parsing.
                code.TextArea.Focus();
                int pos = Tap().Span.Start - Chart().BodySpan.Start;
                var debounce = Field<DispatcherTimer>("_debounce");
                await Sample("type", () => Run(() =>
                {
                    code.Document.Insert(pos, " ");
                    debounce.Stop(); // A delayed test runner must not start a background parse before erase.
                }), waitForEdits: false);
                await Sample("erase", () => Run(() => code.Document.Remove(pos, 1)));
                if (before != editor.Document.Text) throw new Exception("Temporary input changed the chart");
            }
            Call("ResetSong",new SimaiDocumentEditor(basic),null,"Simai",null,null);
        }
        finally
        {
            timer.Stop();
            data.Delete(true);
        }
    }
}
