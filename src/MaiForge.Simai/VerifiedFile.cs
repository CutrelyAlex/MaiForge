// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Stage on the same volume, verify bytes, and check for external changes before committing.</summary>
internal static class VerifiedFile
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<byte[]?> ReadOptionalAsync(string path, CancellationToken token)
    {
        try { return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static async Task CheckAsync(string path, byte[]? expected, CancellationToken token)
    {
        var disk = await ReadOptionalAsync(path, token).ConfigureAwait(false);
        if (disk is null != (expected is null) || !disk.AsSpan().SequenceEqual(expected))
            throw new IOException(Fmt($"{Path.GetFileName(path)} 已被外部修改，请先导出副本或重新打开。"));
    }

    public static async Task WriteAsync(string path, byte[] data, byte[]? expected, CancellationToken token,
        bool chart = false, bool backup = false)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".maiforge-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16384, FileOptions.Asynchronous | FileOptions.WriteThrough))
                await stream.WriteAsync(data, token).ConfigureAwait(false);
            var bytes = await File.ReadAllBytesAsync(temp, token).ConfigureAwait(false);
            if (!bytes.AsSpan().SequenceEqual(data))
                throw new IOException(Tr("写入校验失败，已保留原文件。"));
            if (chart)
                _ = SimaiDocument.FromBytes(bytes);

            await CheckAsync(path, expected, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (expected is null)
                File.Move(temp, path);
            else
                File.Replace(temp, path, backup ? path + ".bak" : null);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
