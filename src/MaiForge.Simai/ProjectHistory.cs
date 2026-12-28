// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text.RegularExpressions;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>One pre-save text snapshot per automatic replacement. Never enumerate or copy media.</summary>
internal static class ProjectHistory
{
    private static readonly Regex Version = new(@"^MaiForge-[0-9]{8}-[0-9]{6}-[0-9]{7}-[a-f0-9]{8}$",
        RegexOptions.CultureInvariant);

    private static DirectoryInfo HistoryRoot(string project)
    {
        var root = Directory.CreateDirectory(Path.Combine(project, "auto-saves"));
        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(Tr("auto-saves 目录是链接，已停止写入历史版本。"));
        return root;
    }

    public static async Task<string> CaptureAsync(string project, byte[] chart, byte[]? metadata, CancellationToken token, byte[]? timeline = null)
    {
        var root = HistoryRoot(project);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string target = Path.Combine(root.FullName, $"MaiForge-{stamp}-{suffix}");
        string staging = Path.Combine(root.FullName, ".pending-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The last saved chart may itself need repair. Preserve the exact bytes, including its BOM.
            await VerifiedFile.WriteAsync(Path.Combine(staging, "maidata.txt"), chart, null, token).ConfigureAwait(false);
            if (timeline != null)
                await VerifiedFile.WriteAsync(Path.Combine(staging, AlphaAssets.Timeline), timeline, null, token).ConfigureAwait(false);
            if (metadata != null)
                await VerifiedFile.WriteAsync(Path.Combine(staging, ".maiforge", "project.json"), metadata, null, token)
                    .ConfigureAwait(false);
            Directory.Move(staging, target);
            return target;
        }
        finally
        {
            if (Directory.Exists(staging)) RemoveSnapshot(new(staging));
        }
    }

    public static void Trim(string project, string latest, int keep)
    {
        var root = HistoryRoot(project);
        // Explicitly protect the snapshot just created even if the system clock moved backwards.
        var old = root.EnumerateDirectories("MaiForge-*")
            .Where(d => d.FullName != latest && Version.IsMatch(d.Name) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(d => d.Name, StringComparer.Ordinal).Skip(keep - 1);
        foreach (var directory in old) RemoveSnapshot(directory);
    }

    private static void RemoveSnapshot(DirectoryInfo directory)
    {
        // A user may have added files to a historical copy. Leave that copy alone.
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            if (item is FileInfo { Name: "maidata.txt" or AlphaAssets.Timeline }) continue;
            if (item is not DirectoryInfo { Name: ".maiforge" } state ||
                state.EnumerateFileSystemInfos().Any(f => f is not FileInfo { Name: "project.json" } ||
                    f.Attributes.HasFlag(FileAttributes.ReparsePoint))) return;
        }
        string folder = Path.Combine(directory.FullName, ".maiforge");
        if (Directory.Exists(folder))
        {
            File.Delete(Path.Combine(folder, "project.json"));
            Directory.Delete(folder);
        }
        File.Delete(Path.Combine(directory.FullName, AlphaAssets.Timeline));
        File.Delete(Path.Combine(directory.FullName, "maidata.txt"));
        directory.Delete();
    }
}
