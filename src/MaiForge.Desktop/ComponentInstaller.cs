// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record ComponentPackage(string Url, string Sha256, long Bytes, string Entry, string Version)
{
    // Same release as the optional offline provisioning script. No network-supplied executable paths or digests.
    public static readonly ComponentPackage Windows = new(
        "https://files.pythonhosted.org/packages/d9/07/73b19acba7237928a8199c5526d9370b842bf51db457c4cbe835d7d2b9cd/imageio_ffmpeg-0.8.2-py3-none-win_amd64.whl",
        "c5d528e1daa9c17c71d7a600c31e1a0983ca739a20dd014159b2b7431b0b1ea7", 38_893_844,
        "imageio_ffmpeg/binaries/ffmpeg-win-x86_64-v9.0.2.exe", "9.0.2");
}

internal enum InstallStage { Download, Verify, Validate }
internal readonly record struct InstallProgress(InstallStage Stage, long Bytes = 0, double Rate = 0);

internal sealed class ComponentInstaller(HttpClient client, ComponentPackage package)
{
    internal static readonly ComponentInstaller Default = new(new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(30)
    }, ComponentPackage.Windows);

    private async Task Download(string file, IProgress<InstallProgress> progress, CancellationToken token)
    {
        using var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != package.Bytes)
            throw new InvalidDataException(Tr("下载大小不符，请重试。"));
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var timer = Stopwatch.StartNew();
        var buffer = new byte[81920];
        long received = 0, last = 0;
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            int size = await input.ReadAsync(buffer, idle.Token);
            if (size == 0) break;
            received += size;
            if (received > package.Bytes) throw new InvalidDataException(Tr("下载大小不符，请重试。"));
            await output.WriteAsync(buffer.AsMemory(0, size), token);
            hash.AppendData(buffer, 0, size);
            if (timer.ElapsedMilliseconds - last >= 100 || received == package.Bytes)
            {
                last = timer.ElapsedMilliseconds;
                progress.Report(new(InstallStage.Download, received, received / Math.Max(.001, timer.Elapsed.TotalSeconds)));
            }
        }
        progress.Report(new(InstallStage.Verify));
        if (received != package.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("下载校验失败，未安装任何文件。请重试。"));
    }

    // Stage next to the destination so that the final rename never crosses volumes.
    public async Task<Ffmpeg> Install(string target, IProgress<InstallProgress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string partial = target + "." + Guid.NewGuid().ToString("N") + ".part";
        string candidate = partial + ".exe";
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
            progress.Report(new(InstallStage.Validate));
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
