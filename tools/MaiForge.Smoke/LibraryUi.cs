// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MaiForge.Desktop;

internal partial class Program
{
    // Optional read-only sources for a populated screenshot. Only the disposable fixture is opened.
    private static void LibraryUi(string[] charts)
    {
        var root = Directory.CreateTempSubdirectory("MaiForge-LibraryUI-");
        Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", root.FullName);
        new StudioSettings(SetupComplete: true, AutoSaveEnabled: false, IdlePreRender: false).Save();
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Environment.ExitCode = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                string file = Path.Combine(root.FullName, "maidata.txt");
                File.WriteAllText(file, LibraryChart);
                var catalog = new LibraryCatalog(root.FullName);
                await catalog.Update(index =>
                {
                    foreach (var chart in charts)
                    {
                        try { index = index.Add(chart); }
                        catch (Exception ex) { Console.WriteLine(ex.Message); }
                    }
                    string[] categories = ["制作中", "演出研究", "参考谱面"];
                    index = index.Add(file) with { Categories = categories, ReferenceRoot = Path.Combine(root.FullName, "downloads") };
                    var variant = Path.Combine(root.FullName, "alternate", "maidata.txt");
                    Directory.CreateDirectory(Path.GetDirectoryName(variant)!);
                    File.WriteAllText(variant, LibraryChart.Replace("Second", "Alternate"));
                    index = index.Add(variant);
                    string missing = Path.Combine(root.FullName, "offline", "maidata.txt");
                    index = index.Put(new LibraryEntry(missing, index.Find(file)!.Metadata with { Title = "Lost Signal" }, "", null, Missing: true));
                    return index with { Items = index.Items.Select((item, i) =>
                        item with { Pinned = i < 4, Category = categories[i % 3], LastOpened = DateTime.UtcNow.AddHours(-i) }).ToArray() };
                });
                using var server = new ChartServer { NoVideo = true };
                using var client = new HttpClient(server);
                var w = new MainWindow
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(-11000, -11000),
                    ShowInTaskbar = false, ShowActivated = false, ReferenceLibrary = new MajdataLibrary(client)
                };
                w.Show();
                w.Width = 1920; w.Height = 1080;
                var host = w.FindControl<Border>("LibraryHost")!;
                static void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Button Find(string name) => host.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => AutomationProperties.GetName(b) == name || b.Content as string == name)
                    ?? throw new Exception("Missing control " + name);
                void Capture(string name)
                {
                    string folder = "artifacts/ui-check";
                    Directory.CreateDirectory(folder);
                    using var bitmap = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height), new Vector(96, 96));
                    bitmap.Render(w);
                    bitmap.Save(Path.Combine(folder, "library-" + name + ".png"), new PngBitmapEncoderOptions());
                }
                async Task Until(Func<bool> condition)
                {
                    for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(40);
                    if (!condition()) throw new Exception("Library UI timeout: " + w.FindControl<TextBlock>("Status")?.Text);
                }
                Press(w.FindControl<ToggleButton>("LibraryMode")!);
                await Until(() => host.IsVisible && host.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "制作中"));
                await Task.Delay(450);
                Capture("covers");
                if (charts.Length >= 4)
                {
                    for (int i = 0; i < 2; i++) host.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                    await Task.Delay(150);
                    Capture("group");
                }
                Press(Find("列表视图"));
                await Until(() => host.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "曲名"));
                await Task.Delay(180);
                Capture("list");
                Press(Find("文件缺失"));
                await Task.Delay(130);
                Capture("missing");
                if (!Find("重新定位").IsEnabled) throw new Exception("Relinking unavailable");
                Press(Find("全部曲目"));
                w.Width = 920; w.Height = 580;
                await Task.Delay(330);
                Press(Find("封面墙"));
                await Task.Delay(260);
                Capture("compact");
                w.Width = 1280; w.Height = 760;
                await Task.Delay(260);
                Press(Find("MajdataNet"));
                await Until(() => host.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "下载参考谱面" && b.IsEnabled));
                CheckBox Media(string name) => host.GetVisualDescendants().OfType<CheckBox>()
                    .Single(c => AutomationProperties.GetName(c) == name);
                await Until(() => host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "未提供"));
                if (Media("视频").IsEnabled || !Media("音频").IsEnabled) throw new Exception("Absent media still selectable");
                server.NoVideo = false;
                Press(Find("搜索"));
                await Until(() => host.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text?.EndsWith("MiB") == true) == 2);
                if (Media("音频").IsChecked == true || Media("视频").IsChecked == true) throw new Exception("Media not opt-in");
                if (host.GetVisualDescendants().OfType<Button>().Any(b => b.Content is TextBlock t && t.Text?.StartsWith("ADVANCED") == true)
                    || !host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("ADVANCED") == true))
                    throw new Exception("Online difficulty badges must be read-only");
                Media("音频").IsChecked = true;
                await Task.Delay(80);
                Capture("media");
                Press(Find("下载参考谱面"));
                await Until(() => host.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "查看本地谱面" && b.IsEnabled));
                if (Media("音频").IsEnabled || Media("音频").IsChecked != true || !Media("视频").IsEnabled)
                    throw new Exception("Downloaded media state");
                Press(Find("查看本地谱面"));
                await Until(() => host.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == "补齐所选媒体"));
                if (Find("补齐所选媒体").IsEnabled) throw new Exception("No new media selected");
                Media("视频").IsChecked = true;
                if (!Find("补齐所选媒体").IsEnabled) throw new Exception("Cannot add video");
                Press(Find("补齐所选媒体"));
                await Until(() => Media("视频").IsChecked == true && !Media("视频").IsEnabled &&
                    !host.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "取消下载"));
                var copy = Directory.GetFiles(Path.Combine(root.FullName, "downloads"), "maidata.txt", SearchOption.AllDirectories).Single();
                if (File.ReadAllText(copy) != LibraryChart) throw new Exception("Expected every difficulty in download");
                if (MajdataLibrary.Available(copy) != (ReferenceMedia.Audio | ReferenceMedia.Video)) throw new Exception("Media not saved");
                // Do not pass test byte streams to the editor's decoders.
                File.Delete(Path.Combine(Path.GetDirectoryName(copy)!, "track.mp3"));
                File.Delete(Path.Combine(Path.GetDirectoryName(copy)!, "pv.mp4"));
                var search = host.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "曲名、曲师、谱师或 BPM");
                search.Text = "River";
                await Task.Delay(320);
                Capture("versions");
                var pin = host.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) is "置顶" or "取消置顶");
                var state = AutomationProperties.GetName(pin);
                Press(pin);
                await Until(() => host.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == (state == "置顶" ? "取消置顶" : "置顶")));
                if (!host.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == "同曲谱面  ·  3")) throw new Exception("No version picker");
                var choose = host.GetVisualDescendants().OfType<Button>().First(b => b.Content is TextBlock t && t.Text?.StartsWith("ADVANCED") == true);
                Press(choose);
                Press(Find("打开制谱"));
                await Until(() => !host.IsVisible && w.FindControl<TextBlock>("SongName")!.Text?.Contains("ADVANCED") == true);
                await Task.Delay(110);
                Capture("editor");
                if (!w.FindControl<Grid>("Workspace")!.IsVisible) throw new Exception("Editor not restored");
                Press(w.FindControl<ToggleButton>("LibraryMode")!);
                Press(w.FindControl<ToggleButton>("PrepareMode")!);
                if (host.IsVisible || !w.FindControl<Control>("ExportPane")!.IsVisible) throw new Exception("Preprocessing not restored");
                w.Close();
                Environment.ExitCode = 0;
                Console.WriteLine("Library UI: grid, list, compact view, simulated download, 3 versions, opening ADVANCED and switching to preprocessing passed.");
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        try { root.Delete(true); } catch (IOException) { }
    }
}
