// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MaiForge.Desktop;

internal partial class Program
{
    private sealed class ReleaseFixture : HttpMessageHandler
    {
        internal readonly Version Next = new(AppUpdates.Current.Major, AppUpdates.Current.Minor + 10, 0);
        internal Version? Version;
        internal bool BadDigest, Missing, Stall, Preview, Offline;
        internal int Checks, Downloads;
        internal TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[] Data = new byte[1147283];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Offline) throw new HttpRequestException();
            string uri = request.RequestUri!.AbsoluteUri;
            var tag = "v" + (Version ?? Next);
            if (uri == AppUpdates.Latest)
            {
                Interlocked.Increment(ref Checks);
                await Gate.Task.WaitAsync(token);
                if (request.Headers.UserAgent.Count == 0) throw new Exception("GitHub requires a User-Agent");
                var packages = new[] { "macos-arm64", "macos-x64", "win-x64" };
                var json = JsonSerializer.Serialize(new
                {
                    tag_name = tag, draft = false, prerelease = Preview,
                    assets = packages.Where(_ => !Missing).Select(p => new
                    {
                        state = "uploaded", name = $"MaiForge-{tag[1..]}-{p}.zip",
                        size = Data.Length, digest = "sha256:" + (BadDigest ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(Data)))
                    })
                });
                return new(HttpStatusCode.OK) { Content = new StringContent(json) };
            }
            if (uri != $"https://github.com/CutrelyAlex/MaiForge/releases/download/{tag}/MaiForge-{tag[1..]}-{AppUpdates.Platform}.zip")
                throw new Exception("Wrong asset URL " + uri);
            Downloads++;
            if (Stall) await Task.Delay(Timeout.Infinite, token);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) };
        }
    }

    private static async Task CheckAppUpdates(MainWindow window, ReleaseFixture fixture, AppUpdates updates,
        Action<string> pick, Action<string> snapshot, string? localZip)
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Updates: " + reason);
        }
        var button = window.FindControl<Button>("UpdateAvailable")!;
        var modal = window.FindControl<Grid>("ModalLayer")!;
        var library = window.FindControl<Border>("LibraryHost")!;
        var layout = window.FindControl<Control>("Layout")!;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MainWindow).GetMethod("ShowLibrary", flags)!.Invoke(window, null);
        void Run()
        {
            var menu = window.FindControl<Menu>("Commands")!.Items.OfType<MenuItem>().Single(m => m.Header as string == "软件与帮助");
            menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "检查更新")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        async Task Wait(Func<bool> ready)
        {
            for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(15);
            Check(ready(), "timeout " + string.Join(" ", modal.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)));
        }
        bool Has(string text) => modal.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains(text) == true);
        async Task Press(string name, bool click = true)
        {
            Button? Find() => modal.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == name);
            await Wait(() => Find() != null);
            Check(modal.IsVisible && !layout.IsEnabled && library.IsVisible, "modal over library");
            if (click) Find()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Task Done() => Wait(() => !(bool)typeof(MainWindow).GetField("_busy", flags)!.GetValue(window)! && !modal.IsVisible && layout.IsEnabled);
        await Wait(() => fixture.Checks == 1);
        Check(!button.IsVisible && !modal.IsVisible && layout.IsEnabled, "slow startup request blocked the editor");
        fixture.Gate.SetResult();
        await Wait(() => button.IsEffectivelyVisible && button.Bounds.Width > 0);
        Check(window.FindControl<TextBlock>("UpdateVersion")!.Text == "v" + fixture.Next &&
            !modal.IsVisible && layout.IsEnabled && fixture.Downloads == 0, "silent startup prompt");
        snapshot("updates-startup");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Press("更新到新版本", false);
        await Press("取消");
        await Done();
        Check(fixture.Checks == 1 && button.IsVisible && fixture.Downloads == 0, "reuse startup release");
        foreach (var platform in new[] { "win-x64", "macos-x64", "macos-arm64" })
        {
            var result = await updates.Check(default, platform);
            Check(result.Package?.Entry == $"MaiForge-{fixture.Next}-{platform}.zip", "selected " + platform);
        }
        fixture.Version = new(0, 0, 0);
        Check((await updates.Check(default)).Package == null, "no downgrade");
        fixture.Version = AppUpdates.Current;
        Run();
        await Wait(() => Has("当前已是最新版本"));
        await Press("关闭");
        await Done();
        Check(!button.IsVisible, "manual check clears stale release");
        fixture.Version = null;
        fixture.Preview = true;
        try { await updates.Check(default); throw new Exception("prerelease accepted"); }
        catch (InvalidDataException) { }
        await window.CheckStartupUpdate();
        fixture.Preview = false;
        fixture.Missing = true;
        Check((await updates.Check(default)).Package == null, "no matching asset");
        await window.CheckStartupUpdate();
        fixture.Missing = false;
        fixture.Offline = true;
        await window.CheckStartupUpdate();
        Check(!button.IsVisible && !modal.IsVisible && layout.IsEnabled, "offline or unavailable startup");
        fixture.Offline = false;
        fixture.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int prior = fixture.Checks;
        var pending = window.CheckStartupUpdate();
        await Wait(() => fixture.Checks > prior);
        fixture.Offline = true;
        Run();
        await Wait(() => Has("无法连接到 GitHub"));
        await Wait(() => pending.IsCompleted);
        fixture.Gate.SetResult();
        fixture.Offline = false;
        await Press("重试");
        await Press("更新到新版本", false);
        snapshot("updates-available");
        await Press("更新到新版本");
        await Press("确认下载", false);
        Check(Has("1.09 MiB") && Has(fixture.Next.ToString()), "expected package size and version");
        snapshot("updates-confirm");
        await Press("取消");
        await Done();
        Check(button.IsVisible && fixture.Downloads == 0, "manual refresh, no download before confirmation");
        var root = Directory.CreateTempSubdirectory("MaiForge-Updates-");
        try
        {
            async Task Download()
            {
                pick(root.FullName);
                Run();
                await Press("更新到新版本");
                await Press("确认下载");
            }
            fixture.Stall = true;
            await Download();
            await Wait(() => fixture.Downloads == 1);
            await Press("取消下载");
            await Done();
            Check(!root.EnumerateFileSystemInfos().Any(), "cancel cleanup");
            fixture.Stall = false;
            fixture.BadDigest = true;
            await Download();
            await Wait(() => Has("下载校验失败"));
            await Press("关闭");
            await Done();
            Check(!root.EnumerateFileSystemInfos().Any(), "invalid digest cleanup");
            if (OperatingSystem.IsWindows())
            {
                using var stage = StagedUpdate.Create(root.FullName, AppUpdates.Current.ToString());
                if (localZip != null) await stage.Unpack(localZip, default);
                else
                {
                    Directory.CreateDirectory(stage.Payload);
                    File.WriteAllText(Path.Combine(stage.Payload, "MaiForge.Desktop.exe"), "new");
                    Directory.CreateDirectory(Path.Combine(stage.Payload, "Assets"));
                    File.WriteAllText(Path.Combine(stage.Payload, "Assets", "test"), "data");
                }
                string exe = Path.Combine(root.FullName, "MaiForge.Desktop.exe");
                string example = Path.Combine(root.FullName, "Example", "maidata.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(example)!);
                File.WriteAllText(example, "user data");
                File.WriteAllText(exe, "original");
                try { stage.ReplaceAndLaunch(_ => throw new IOException("start failure")); throw new Exception("rollback skipped"); }
                catch (IOException ex) when (ex.Message == "start failure") { }
                Check(File.ReadAllText(exe) == "original" && File.ReadAllText(example) == "user data" &&
                    !Directory.EnumerateFiles(Path.Combine(root.FullName, "Assets"), "*", SearchOption.AllDirectories).Any(), "rollback");
            }
            using var bad = StagedUpdate.Create(root.FullName, fixture.Next.ToString());
            var archive = Path.Combine(bad.Work, "package.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                zip.CreateEntry(Path.GetFileName(bad.Payload) + "/Assets/../../../unexpected").Open().Dispose();
            try { await bad.Unpack(archive, default); throw new Exception("unsafe archive accepted"); }
            catch (InvalidDataException) { }
            Check(!File.Exists(Path.Combine(root.FullName, "unexpected")), "escaped extraction folder");
        }
        finally { root.Delete(true); }
        Console.WriteLine("Updates OK: silent startup, cached prompt, manual refresh, three platforms, confirmation, retry, cancellation, SHA-256, extraction and rollback");
    }
}
