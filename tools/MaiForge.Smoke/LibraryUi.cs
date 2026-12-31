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
                await Until(() => host.IsVisible && host.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "制作中"));
                var song = w.FindControl<TextBlock>("SongName")!;
                if (w.FindControl<ToggleButton>("LibraryMode")!.IsChecked != true ||
                    w.FindControl<Grid>("Workspace")!.IsVisible || song.IsVisible)
                    throw new Exception("Startup should show the library without a placeholder chart");
                await Task.Delay(450);
                Capture("covers");
                Press(w.FindControl<ToggleButton>("EditMode")!);
                if (host.IsVisible || !song.IsVisible || song.Text?.StartsWith("新谱面") != true)
                    throw new Exception("Expected an empty chart when leaving the library");
                Press(w.FindControl<ToggleButton>("LibraryMode")!);
                await Until(() => host.IsVisible && host.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "制作中"));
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
                Button Column(LibraryOrder column) => host.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, column));
                Press(Column(LibraryOrder.Tempo));
                await Until(() => AutomationProperties.GetName(Column(LibraryOrder.Tempo)) == "BPM · 升序");
                Press(Column(LibraryOrder.Tempo));
                await Until(() => AutomationProperties.GetName(Column(LibraryOrder.Tempo)) == "BPM · 降序");
                Press(Find("排序"));
                await Task.Delay(90);
                Capture("sort");
                Press(Find("升序"));
                await Until(() => AutomationProperties.GetName(Column(LibraryOrder.Tempo)) == "BPM · 升序");
                Press(Find("筛选"));
                await Until(() => host.GetVisualDescendants().OfType<LibraryLevelRange>().Any());
                var range = host.GetVisualDescendants().OfType<LibraryLevelRange>().Single();
                await Task.Delay(125);
                if (range.Bounds.Width < 220) throw new Exception("Missing slider track");
                void DragLevel(double from, double to)
                {
                    w.UpdateLayout();
                    var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                    Point AtStep(double ratio) => range.TranslatePoint(new Point(11 + (range.Bounds.Width - 22) * ratio, 14), w)!.Value;
                    var start = AtStep(from);
                    var end = AtStep(to);
                    if (w.InputHitTest(start) is not Control target || target != range && !range.IsVisualAncestorOf(target))
                        throw new Exception($"Difficulty slider not reachable at {start} {range.Bounds}, actual {w.InputHitTest(start)}");
                    var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                    target.RaiseEvent(new PointerPressedEventArgs(target, pointer, w, start, 0, down, 0, 1));
                    range.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, range, pointer, w, end, 1, down, 0));
                    range.RaiseEvent(new PointerReleasedEventArgs(range, pointer, w, end, 2,
                        new PointerPointProperties(0, PointerUpdateKind.LeftButtonReleased), 0, MouseButton.Left));
                }
                DragLevel(0, .57);
                DragLevel(1, .94);
                if (range.Minimum is not > 8 || range.Maximum is not < 15.6m || range.Maximum < 14.6m)
                    throw new Exception("Unexpected difficulty limits " + range.Caption);
                Press(Find("MASTER"));
                var designerFilter = host.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "搜索谱师");
                designerFilter.Text = "Sec";
                await Until(() => host.GetVisualDescendants().OfType<CheckBox>().Any(c => AutomationProperties.GetName(c) == "Second"));
                host.GetVisualDescendants().OfType<CheckBox>().First(c => AutomationProperties.GetName(c) == "Second").IsChecked = true;
                host.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "搜索曲师").Text = "Ech";
                await Task.Delay(270);
                Capture("filters");
                var filter = Find("筛选");
                if (!filter.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "4") ||
                    ToolTip.GetTip(filter) is not string tip || !tip.Contains("MASTER") || !tip.Contains("Second") ||
                    !tip.Contains("Ech") || !tip.Contains("难度")) throw new Exception("Filter summary incomplete");
                if (charts.Length == 0 && (host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("ADVANCED  ") == true)
                    || !host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "2 首曲目  ·  2 份谱面")))
                    throw new Exception("Unmatched level visible in details");
                var artistField = host.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "搜索曲师");
                artistField.Text = "NoSuchArtistHere";
                await Until(() => host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "没有匹配的曲目"));
                Press(Find("重置"));
                await Task.Delay(100);
                if (host.GetVisualDescendants().OfType<LibraryLevelRange>().Single().Minimum != null) throw new Exception("Reset failed");
                host.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                if (host.GetVisualDescendants().OfType<LibraryLevelRange>().Any() || !host.IsVisible)
                    throw new Exception("Escape did not close just the filter dropdown");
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
                Press(Find("筛选"));
                await Task.Delay(95);
                Capture("filter-compact");
                Press(Find("MASTER"));
                Press(Find("EXPERT"));
                Press(Find("筛选"));
                await Task.Delay(50);
                var active = Find("筛选");
                if (!active.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "1"))
                    throw new Exception("Two chart types count as one category");
                ((MenuItem)active.ContextMenu!.Items[0]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                if (Find("筛选").ContextMenu != null) throw new Exception("Quick filter reset failed");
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
                Press(Find("筛选"));
                await Task.Delay(70);
                Press(Find("MASTER"));
                Press(Find("筛选"));
                await Task.Delay(60);
                if (!host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("ADVANCED") == true))
                    throw new Exception("Page filter hid download contents");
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
                search.Focus();
                Press(Find("扫描管理"));
                var modal = w.FindControl<Grid>("ModalLayer")!;
                await Until(() => modal.IsVisible);
                Press(modal.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "取消"));
                await Until(() => !modal.IsVisible);
                if (!search.IsFocused) throw new Exception("Library search lost focus");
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
                Console.WriteLine("Library UI: grid, column sorting, live filters, both slider thumbs, compact view, full chart download, 3 versions and opening ADVANCED passed.");
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        try { root.Delete(true); } catch (IOException) { }
    }
}
