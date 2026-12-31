// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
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
        internal bool NoVideo, NoInfo, BadDigest, Truncate, VideoGone;
        // Synthetic byte streams, never contacts the service or decodes media.
        internal readonly byte[] Audio = Sample("ID3", 192 * 1024);
        internal readonly byte[] Video = Sample("....ftyp", 1280 * 1024);

        private static byte[] Sample(string prefix, int length)
        {
            var bytes = new byte[length];
            Encoding.ASCII.GetBytes(prefix).CopyTo(bytes, 0);
            return bytes;
        }

        private HttpResponseMessage Info()
        {
            object Asset(byte[] bytes) => new
            {
                length = bytes.Length,
                sha256 = BadDigest ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(bytes))
            };
            var info = new { resources = new { track = Asset(Audio), video = NoVideo ? null : Asset(Video) } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(info)) };
        }

        private HttpResponseMessage SendBytes(byte[] bytes)
        {
            var body = new ByteArrayContent(Truncate ? bytes[..^1] : bytes);
            body.Headers.ContentLength = bytes.Length;
            return new(HttpStatusCode.OK) { Content = body };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            lock (Requests) Requests.Add(uri.PathAndQuery);
            if (uri.Host != "majdata.net" || !uri.AbsolutePath.StartsWith("/api3/api/maichart/"))
                throw new Exception("Unexpected host or route");
            var response = uri.Segments[^1] switch
            {
                "info" => NoInfo ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Info(),
                "track" => SendBytes(Audio),
                "video" => VideoGone ? new HttpResponseMessage(HttpStatusCode.NotFound) : SendBytes(Video),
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

    private sealed class TransferProbe(Action<ReferenceProgress> report) : IProgress<ReferenceProgress>
    {
        public void Report(ReferenceProgress value) => report(value);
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
            var advanced = new LibraryQuery { Filters = new() { Format = 2, Kinds = LibraryKind.Master } };
            Check(advanced.Select(index.Items) is [{ Length: 2 }], "filters");
            var narrow = new LibraryQuery { Filters = new()
            {
                Artists = new("cho", []), Designers = new("", ["second", "Alternate"]), Minimum = 14.6m, Maximum = 14.6m,
                Kinds = LibraryKind.Master | LibraryKind.Expert
            } };
            Check(narrow.Select(index.Items) is [var versions] && versions.Length == 3 &&
                versions.All(v => v.Metadata.Difficulties is [{ Id: "5", Level: "14+" }]), "name choices and exact numeric plus range");
            Check(index.Items.All(x => x.Metadata.Difficulties.Length == 2), "catalog is not filtered in place");
            var mismatch = narrow with { Filters = narrow.Filters with { Designers = new("orig", []) } };
            Check(mismatch.Select(index.Items).Length == 0, "different difficulties cannot satisfy a combined filter");
            Check(new LibraryQuery { Filters = new() { Kinds = LibraryKind.Advanced } }.Select(index.Items)[0][0].Level().Id == "3",
                "open matching level, not default master");
            Check(LibraryFilters.Kind("7") == LibraryKind.Other && LibraryFilters.Kind("10") == LibraryKind.Other &&
                LibraryFilters.Kind("1") == LibraryKind.Other && LibraryFilters.Kind("6") == LibraryKind.ReMaster, "other slots");
            var all = new LibraryQuery();
            var one = index.Find(song)!;
            LibraryEntry Make(string name, string level, decimal? bpm) => one with
            {
                File = name, Metadata = new(name, "Artist " + name, false, [new("7", level, "Designer " + name, bpm)])
            };
            LibraryEntry[] samples = [Make("A", "14.2", 180), Make("B", "9+", 150), Make("C", "?", null),
                Make("D", "12", 120) with { Pinned = true }];
            string Order(LibraryQuery q) => string.Concat(q.Select(samples).Select(g => g[0].Title));
            Check(Order(all.Sort(LibraryOrder.Level)) == "DBAC" && Order(all.Sort(LibraryOrder.Level).Sort(LibraryOrder.Level)) == "DABC",
                "numeric level order, pinned first, unknown last");
            Check(Order(all.Sort(LibraryOrder.Tempo)) == "DBAC" && Order(all.Sort(LibraryOrder.Tempo).Sort(LibraryOrder.Tempo)) == "DABC",
                "tempo order, unknown last");
            Check(Order(all.Sort(LibraryOrder.Artist)) == "DABC" && Order(all.Sort(LibraryOrder.Designer).Sort(LibraryOrder.Designer)) == "DCBA",
                "text sort directions");
            Check(Order(all with { Filters = new() { Kinds = LibraryKind.Other, Minimum = 9.6m, Maximum = 12m } }) == "DB",
                "inclusive range, exclude unknown level");
            Check(Order(all with { Section = LibrarySection.Online }) == "ABCD", "online service order by default");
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
            var file = (await online.Download(ChartId, root, default)).File;
            string output = Path.GetDirectoryName(file)!;
            Check(File.ReadAllText(file) == LibraryChart && File.Exists(Path.Combine(output, "bg.jpg")) &&
                File.ReadAllText(Path.Combine(output, "SOURCE.txt")).Contains(ChartId.ToString()), "reference files");
            var copy = (await online.Download(ChartId, root, default)).File;
            Check(file != copy && File.Exists(file) && server.Requests.Count == 6, "download without overwrite or extra media");
            const ReferenceMedia both = ReferenceMedia.Audio | ReferenceMedia.Video;
            int Calls(string path) => server.Requests.Count(s => s.EndsWith($"/{ChartId:D}/" + path));
            string Track(string chart) => Path.Combine(Path.GetDirectoryName(chart)!, "track.mp3");
            string Video(string chart) => Path.Combine(Path.GetDirectoryName(chart)!, "pv.mp4");
            var first = await online.Download(ChartId, root, default, ReferenceMedia.Audio);
            Check(first.Warnings.Length == 0 && File.ReadAllBytes(Track(first.File)).SequenceEqual(server.Audio)
                && Calls("track") == 1 && Calls("video") == 0 && Calls("info") == 1, "audio only");
            var saved = new LibraryIndex().Add(first.File, source: ChartId);
            Check(saved.Find(first.File)?.Media == ReferenceMedia.Audio, "media indexed");
            File.AppendAllText(first.File, "\n|| local edits");
            File.WriteAllText(Track(first.File), "my mix");
            var settings = Path.Combine(Path.GetDirectoryName(first.File)!, ".maiforge", "project.json");
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(settings, "{}");
            var reports = new List<ReferenceProgress>();
            var extra = await online.Supplement(ChartId, first.File, both, default, new TransferProbe(reports.Add));
            Check(extra.Warnings.Length == 0 && Calls("track") == 1 && Calls("video") == 1 &&
                reports.Last() == new ReferenceProgress(ReferenceMedia.Video, server.Video.Length, server.Video.Length) &&
                File.ReadAllBytes(Video(first.File)).SequenceEqual(server.Video) && File.ReadAllText(Track(first.File)) == "my mix" &&
                File.ReadAllText(settings) == "{}" && File.ReadAllText(first.File).EndsWith("local edits") &&
                !File.Exists(Video(file)), "progress and supplement target only the selected version");
            Check(saved.Scan(false, default, out _).Find(first.File)?.Media == both, "scan refreshes media state");
            int before = server.Requests.Count;
            await online.Supplement(ChartId, first.File, both, default);
            Check(server.Requests.Count == before, "all present, no requests");
            var complete = await online.Download(ChartId, root, default, both);
            Check(complete.Warnings.Length == 0 && MajdataLibrary.Available(complete.File) == both, "both assets");
            server.NoVideo = true;
            var partial = await online.Download(ChartId, root, default, both);
            Check(partial.Warnings.Length == 1 && MajdataLibrary.Available(partial.File) == ReferenceMedia.Audio &&
                Calls("video") == 2, "null resource is skipped");
            server.NoVideo = false;
            server.VideoGone = true;
            var gone = await online.Supplement(ChartId, file, ReferenceMedia.Video, default);
            Check(gone.Warnings.Length == 1 && !File.Exists(Video(file)), "removed from storage");
            server.VideoGone = false;
            server.BadDigest = true;
            var corrupt = await online.Supplement(ChartId, file, ReferenceMedia.Audio, default);
            Check(corrupt.Warnings.Length == 1 && !File.Exists(Track(file)), "bad SHA-256");
            server.BadDigest = false;
            server.Truncate = true;
            var shortFile = await online.Supplement(ChartId, file, ReferenceMedia.Video, default);
            Check(shortFile.Warnings.Length == 1 && !File.Exists(Video(file)), "short response");
            server.Truncate = false;
            using var cancel = new CancellationTokenSource();
            var probe = new TransferProbe(p => { if (p.Kind == ReferenceMedia.Video && p.Received > 0) cancel.Cancel(); });
            try { await online.Supplement(ChartId, file, both, cancel.Token, probe); throw new Exception("Expected mid-stream cancellation"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Check(File.Exists(Track(file)) && !File.Exists(Video(file)), "finished sibling kept after cancellation");
            server.NoInfo = true;
            var retry = await online.Supplement(ChartId, file, ReferenceMedia.Video, default);
            Check(retry.Warnings.Length == 0 && MajdataLibrary.Available(file) == both, "video only without manifest");
            using var stop = new CancellationTokenSource();
            try { await online.Download(ChartId, root, stop.Token, both, new TransferProbe(p =>
                { if (p.Received > 0) stop.Cancel(); })); throw new Exception("Expected staged cancellation"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check(!Directory.EnumerateFiles(root, "*.part", SearchOption.AllDirectories).Any(), "no partial files");
            try { await online.Download(ChartId, root, new CancellationToken(true)); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
            Check(!Directory.EnumerateDirectories(root, ".reference-*").Any(), "no unfinished reference");
            Console.WriteLine("Library: metadata, grouping, filters, scan, relink, exclusions, persistence and offline MajdataNet checks passed.");
        }
        finally { Directory.Delete(root, true); }
    }
}
