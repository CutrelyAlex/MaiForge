// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

[Flags]
internal enum MediaFeature
{
    None = 0, Audio = 1, Video = 2, H264 = 4, Aac = 8, Vorbis = 16, Gif = 32,
    All = Audio | Video | H264 | Aac | Vorbis
}

internal enum ToolSource { Selected, Environment, Managed, System }

// Each media operation retains the executable it checked, including background readers.
internal sealed record Ffmpeg(string Executable, ToolSource Source, string Version, MediaFeature Features,
    long Size, DateTime Modified)
{
    public bool Supports(MediaFeature required) => (Features & required) == required;

    public bool Unchanged()
    {
        var file = new FileInfo(Executable);
        return file.Exists && file.Length == Size && file.LastWriteTimeUtc == Modified;
    }

    public Process Start(string[] args, bool input = false) => Launch(Executable, args, input);

    private static Process Launch(string executable, string[] args, bool input = false)
    {
        var info = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = input, RedirectStandardOutput = !input, RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        try { return Process.Start(info)!; }
        catch (Win32Exception ex)
        {
            throw new IOException(Tr("无法启动 FFmpeg，请在 MaiForge 设置的组件页重新检测。"), ex);
        }
    }

    internal static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
    }

    private static async Task<string> Inspect(string path, string option, CancellationToken token)
    {
        using var process = Launch(path, ["-nostdin", "-hide_banner", option]);
        using var stop = token.Register(() => Stop(process));
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0) throw new InvalidDataException(Tr("所选程序不是可用的 FFmpeg。"));
        return await output;
    }

    internal static async Task<Ffmpeg> Probe(string path, ToolSource source, CancellationToken token)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException(Tr("找不到 FFmpeg 文件。"), path);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            string banner = await Inspect(path, "-version", limit.Token);
            const string prefix = "ffmpeg version ";
            if (!banner.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException(Tr("所选程序不是可用的 FFmpeg。"));
            string version = banner[prefix.Length..].Split([' ', '\r', '\n'], 2)[0];
            var encoders = await Inspect(path, "-encoders", limit.Token);
            var decoders = await Inspect(path, "-decoders", limit.Token);
            var features = ParseFeatures(encoders, decoders);
            if (features == MediaFeature.None || version.Length == 0)
                throw new InvalidDataException(Tr("所选程序不是可用的 FFmpeg。"));
            return new(file.FullName, source, version, features, file.Length, file.LastWriteTimeUtc);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(Tr("检测 FFmpeg 超时，请重试或选择其他文件。"));
        }
    }

    internal static MediaFeature ParseFeatures(string encoders, string decoders)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in encoders.Split('\n'))
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length >= 2 && columns[0].Length == 6) names.Add(columns[1].TrimEnd());
        }
        bool Decoder(char type) => decoders.Split('\n').Any(line =>
            line.TrimStart() is [var first, _, _, _, _, _, ' ', not '=', ..] && first == type);
        var result = MediaFeature.None;
        if (names.Contains("pcm_s16le") && Decoder('A')) result |= MediaFeature.Audio;
        if (names.Contains("rawvideo") && Decoder('V')) result |= MediaFeature.Video;
        if (names.Contains("libx264")) result |= MediaFeature.H264;
        if (names.Contains("aac")) result |= MediaFeature.Aac;
        if (names.Contains("gif")) result |= MediaFeature.Gif;
        if (names.Contains("libvorbis")) result |= MediaFeature.Vorbis;
        return result;
    }
}
