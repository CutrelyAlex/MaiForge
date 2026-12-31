// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using System.Text;
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private const string LibraryChart = "&title=River\n&artist=Echo\n&des=Original\n&wholebpm=120\n&lv_3=8\n&inote_3=(112){4}2,E\n&lv_5=14+\n&des_5=Second\n&inote_5=\n|| (99)\n(155.5){4}1,E\n";
    private static readonly Guid ChartId = Guid.Parse("24fd50fa-85cd-412b-ba95-7b3f41903903");

    private sealed class ChartServer : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Requests.Add(uri.PathAndQuery);
            if (uri.Host != "majdata.net" || !uri.AbsolutePath.StartsWith("/api3/api/maichart/"))
                throw new Exception("Unexpected host or route");
            var response = uri.Segments[^1] switch
            {
                "list" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[{\"id\":\"" + ChartId + "\",\"title\":\"River\",\"artist\":\"Echo\",\"designer\":\"Second\",\"levels\":[null,\"\",\"8\",null,\"14+\"]}]")
                },
                "chart" when uri.Query == "?intent=download" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LibraryChart) },
                "image" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")) },
                _ => throw new Exception("Unexpected request: " + uri)
            };
            return Task.FromResult(response);
        }
    }

    private static async Task CheckLibrary()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("Library: " + name);
        }
        var temp = Directory.CreateTempSubdirectory("MaiForge-Library-");
        string root = temp.FullName;
        try
        {
            string song = Path.Combine(root, "local", "one", "maidata.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(song)!);
            File.WriteAllText(song, LibraryChart, new UTF8Encoding(true));
            var meta = SimaiDocument.Index(File.ReadAllBytes(song));
            Check(!meta.Alpha && meta.Difficulties is [{ Designer: "Original", Bpm: 112m }, { Designer: "Second", Bpm: 155.5m }], "BOM and per-difficulty data");
            string local = Path.Combine(root, "local");
            foreach (var ext in new[] { ".zip", ".adx" })
            {
                using var archive = ZipFile.Open(Path.Combine(local, "version" + ext), ZipArchiveMode.Create);
                using (var text = new StreamWriter(archive.CreateEntry("chart/maidata.txt").Open()))
                    text.Write(LibraryChart.Replace("1,E", "1m,E").Replace("Second", "Alternate"));
                using var jacket = archive.CreateEntry("chart/bg.png").Open();
                jacket.Write([1, 2, 3]);
            }
            Directory.CreateDirectory(Path.Combine(local, "auto-saves"));
            File.Copy(song, Path.Combine(local, "auto-saves", "maidata.txt"));
            File.WriteAllText(Path.Combine(local, "invalid.zip"), "invalid");
            LibraryIndex index = new() { Folders = [new(local, false)] };
            Check(index.Scan(false, default, out _).Items.Length == 0, "disabled scan");
            index = index.Scan(true, default, out int skipped);
            Check(skipped == 1 && index.Items.Length == 3 && index.Items.Count(x => x.Metadata.Alpha) == 2, "packages, invalid ZIP, ignored history");
            Check(LibraryReader.ReadCover(index.Items.First(x => x.Cover != null)) is [1, 2, 3], "package cover");
            Check(new LibraryQuery().Select(index.Items) is [{ Length: 3 }], "same song");
            Check(new LibraryQuery(Search: "Echo Second 155").Select(index.Items) is [[{ Metadata.Alpha: false }]], "search versions");
            Check(new LibraryQuery(Format: 2, Difficulty: "5").Select(index.Items) is [{ Length: 2 }], "filters");
            index = index.Edit(song, v => v with { Pinned = true, Category = "test" });
            string moved = Path.Combine(local, "moved", "maidata.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
            File.Move(song, moved);
            index = index.Scan(false, default, out _);
            Check(index.Find(song) is { Missing: true, Pinned: true }, "missing preserved");
            var discovered = index.Scan(true, default, out _);
            Check(discovered.Find(moved) != null && discovered.Find(song) is { Missing: true }, "rescan sees both paths");
            index = discovered.Add(moved, replace: song, merge: true);
            Check(index.Items.Length == 3 && index.Find(song) == null, "merge discovered path exactly once");
            Check(index.Find(moved) is { Missing: false, Pinned: true, Category: "test" }, "relink");
            var catalog = new LibraryCatalog(root);
            await catalog.Update(_ => index with { List = true });
            await catalog.Update(x => x.Remove(moved));
            var reopened = await new LibraryCatalog(root).Update(x => x.Scan(true, default, out _));
            Check(reopened.List && reopened.Find(moved) == null && File.ReadAllText(moved) == LibraryChart, "persistence, no resurrection, source intact");
            Check(reopened.Add(moved).Find(moved) != null, "explicit re-add");
            using var server = new ChartServer();
            using var client = new HttpClient(server);
            var online = new MajdataLibrary(client);
            var results = await online.Search("a & b", 1, default);
            Check(results is [{ Source: not null }] && results[0].Level().Id == "5" && server.Requests[0].EndsWith("page=1&search=a%20%26%20b"), "online mapping");
            await online.Thumbnail(ChartId, default);
            var file = await online.Download(ChartId, root, default);
            string output = Path.GetDirectoryName(file)!;
            Check(File.ReadAllText(file) == LibraryChart && File.Exists(Path.Combine(output, "bg.jpg")) &&
                File.ReadAllText(Path.Combine(output, "SOURCE.txt")).Contains(ChartId.ToString()), "reference files");
            var copy = await online.Download(ChartId, root, default);
            Check(file != copy && File.Exists(file) && server.Requests.Count == 6, "download without overwrite or extra media");
            try { await online.Download(ChartId, root, new CancellationToken(true)); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
            Check(!Directory.EnumerateDirectories(root, ".reference-*").Any(), "no unfinished reference");
            Console.WriteLine("Library: metadata, grouping, filters, scan, relink, exclusions, persistence and offline MajdataNet checks passed.");
        }
        finally { Directory.Delete(root, true); }
    }
}
