// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Security.Cryptography;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record ComponentPackage(string Url, string Sha256, long Bytes, string Entry, string Version)
{
    public static readonly ComponentPackage MacArm64 = new(
        "https://files.pythonhosted.org/packages/dc/4d/6dd3d55215c69761ffcdd5042ac761cc8b70f2777f363e0e7850336523d0/imageio_ffmpeg-0.8.2-py3-none-macosx_12_0_arm64.whl",
        "113f7c0b6ea4bbc67005ddb0d8b63ed27a35b01c13c79ea9c459442f627aa4f3", 22_625_837,
        "imageio_ffmpeg/binaries/ffmpeg-macos-aarch64-v9.0", "9.0");
    public static readonly ComponentPackage MacIntel = new(
        "https://files.pythonhosted.org/packages/9a/ba/3fec33193ac1ac28eb1a096d753955fa1db6cb09affc9eb935f3f6abbb2f/imageio_ffmpeg-0.8.2-py3-none-macosx_10_13_x86_64.whl",
        "f9cbd6416cf0238f0e94167d91b3326b22d4588eeae1fd788c2e7cac9fc0c7c5", 26_974_745,
        "imageio_ffmpeg/binaries/ffmpeg-macos-x86_64-v9.0.2", "9.0.2");

    public static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() && Environment.Is64BitOperatingSystem;
    public static ComponentPackage Current => OperatingSystem.IsMacOS()
        ? RuntimeInformation.OSArchitecture == Architecture.Arm64 ? MacArm64 : MacIntel
        : Windows;
    public static string Executable => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    // Same release as the optional PowerShell installer. No network-supplied executable paths or digests.
    public static readonly ComponentPackage Windows = new(
        "https://files.pythonhosted.org/packages/d9/07/73b19acba7237928a8199c5526d9370b842bf51db457c4cbe835d7d2b9cd/imageio_ffmpeg-0.8.2-py3-none-win_amd64.whl",
        "c5d528e1daa9c17c71d7a600c31e1a0983ca739a20dd014159b2b7431b0b1ea7", 38_893_844,
        "imageio_ffmpeg/binaries/ffmpeg-win-x86_64-v9.0.2.exe", "9.0.2");
}

internal enum InstallStage { Download, Reconnecting, Verify, Validate }
internal readonly record struct InstallProgress(InstallStage Stage, long Bytes = 0, double Rate = 0);

internal sealed class ComponentInstaller(HttpClient client, ComponentPackage package)
{
    internal static readonly ComponentInstaller Default = new(new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(30)
    }, ComponentPackage.Current);

    internal async Task Download(string file, IProgress<InstallProgress> progress, CancellationToken token)
    {
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
        int retries = 0;
        long checkpoint = 0;
        while (true)
        {
            try
            {
                await Transfer(output, progress, token);
                break;
            }
            catch (Exception e) when (!token.IsCancellationRequested &&
                (e is OperationCanceledException or HttpRequestException { StatusCode: null } ||
                 e is HttpRequestException http && (int?)http.StatusCode >= 500))
            {
                // Renew the retry budget only after meaningful progress on a slow connection.
                if (output.Position - checkpoint >= 1024 * 1024)
                {
                    retries = 0;
                    checkpoint = output.Position;
                }
                if (retries == 2) throw;
                progress.Report(new(InstallStage.Reconnecting, output.Position));
                await Task.Delay(TimeSpan.FromSeconds(1 << retries++), token);
            }
        }

        progress.Report(new(InstallStage.Verify, output.Length));
        output.Position = 0;
        var digest = await SHA256.HashDataAsync(output, token);
        if (output.Length != package.Bytes || !Convert.ToHexString(digest).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("下载校验失败，未安装任何文件。请重试。"));
    }

    private async Task Transfer(FileStream output, IProgress<InstallProgress> progress, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
        if (output.Position > 0) request.Headers.Range = new(output.Position, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
        {
            if (headers.ContentRange is not { } range || range.From != output.Position || range.Length != package.Bytes)
                throw new InvalidDataException(Tr("下载大小不符，请重试。"));
        }
        else
        {
            // A mirror can ignore Range. Restart instead of appending a second copy.
            output.SetLength(0);
            output.Position = 0;
        }
        long start = output.Position;
        if (headers.ContentLength is long length && start + length != package.Bytes)
            throw new InvalidDataException(Tr("下载大小不符，请重试。"));
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timer = Stopwatch.StartNew();
        var buffer = new byte[81920];
        long last = 0;
        while (output.Position < package.Bytes)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(90));
            int size;
            try { size = await input.ReadAsync(buffer, idle.Token); }
            catch (IOException e) { throw new HttpRequestException(e.Message, e); }
            if (size == 0) throw new HttpRequestException(Tr("下载大小不符，请重试。"));
            if (output.Position + size > package.Bytes) throw new InvalidDataException(Tr("下载大小不符，请重试。"));
            await output.WriteAsync(buffer.AsMemory(0, size), token);
            if (timer.ElapsedMilliseconds - last >= 100 || output.Position == package.Bytes)
            {
                last = timer.ElapsedMilliseconds;
                progress.Report(new(InstallStage.Download, output.Position,
                    (output.Position - start) / Math.Max(.001, timer.Elapsed.TotalSeconds)));
            }
        }
    }

    // Stage next to the destination so that the final rename never crosses volumes.
    public async Task<Ffmpeg> Install(string target, IProgress<InstallProgress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string partial = target + "." + Guid.NewGuid().ToString("N") + ".part";
        string candidate = partial + (OperatingSystem.IsWindows() ? ".exe" : ".bin");
        try
        {
            await Download(partial, progress, token);
            token.ThrowIfCancellationRequested();
            using (var zip = ZipFile.OpenRead(partial))
            {
                var entry = zip.GetEntry(package.Entry) ?? throw new InvalidDataException(Tr("下载包缺少预期的 FFmpeg 文件。"));
                await using var source = entry.Open();
                await using var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await source.CopyToAsync(output, token);
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            progress.Report(new(InstallStage.Validate, package.Bytes));
            var tool = await Ffmpeg.Probe(candidate, ToolSource.Managed, token);
            if (!tool.Supports(MediaFeature.All)) throw new InvalidDataException(Tr("下载的组件缺少必要的编解码器。"));
            token.ThrowIfCancellationRequested();
            File.Move(candidate, target, true);
            return tool with { Executable = target };
        }
        finally
        {
            foreach (string file in new[] { partial, candidate })
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.TraceWarning(e.Message); }
            }
        }
    }
}
