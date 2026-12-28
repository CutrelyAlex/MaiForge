// SPDX-License-Identifier: GPL-3.0-only
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// MajdataEdit saves into its input directory. Only expose a disposable copy
// containing this revision, including in-memory changes and bound media.
internal sealed class AlphaSession : IAsyncDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("MaiForge-Alpha-");
    internal AlphaPlayer Player { get; private set; } = null!;
    private AlphaSession() { }

    internal static async Task<AlphaSession> Open(ExportSnapshot source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var component = source.NativeAlpha ?? throw new InvalidOperationException();
        if (source.Audio == null) throw new IOException(Tr("原版组件需要工程音频。"));
        component.Verify();
        var session = new AlphaSession();
        try
        {
            if (source.Composition is { } pv)
            {
                if (pv.Track.CanCopy) source = source with { Video = pv.Files.Single() };
                else
                {
                    using var lease = pv.Open();
                    var path = Path.Combine(session._folder.FullName, "pv.mp4");
                    var end = Math.Max(source.PackageEnd, pv.Track.Clips.Max(c => c.EndMs) / 1000d);
                    await VideoExporter.Render(path, null, source.Display, source.Art!, pv.Track, null,
                        new(ExportKind.Mp4, 1280, 720, 60), new(0, end), _ => { }, token,
                        source.Tool ?? throw new InvalidOperationException(Tr("需要音视频组件")));
                    // Already in place. Package must still resolve &video=pv.mp4.
                    source = source with { Video = ExportFile.Capture(path) };
                }
            }
            await ExportWriter.Package(source, ExportKind.Folder, session._folder.FullName,
                new Progress<ExportProgress>(), token);
            token.ThrowIfCancellationRequested();
            component.Verify();
            session.Player = new AlphaPlayer(component.Root);
            await session.Player.Open(session._folder.FullName, source.Difficulty, token);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    internal static async Task<AlphaTiming> Record(ExportSnapshot source, ExportOptions options,
        string raw, CancellationToken token)
    {
        // v0.6.2 occasionally misses its first window/recording handshake.
        // Retry only before any frames have been delivered, with a fresh private
        // process and batch. Leave parser errors and mid-song failures visible.
        for (int attempt = 0; ; attempt++)
        {
            await using var session = await Open(source, token);
            try
            {
                await session.Player.Record(raw, options.Width, options.Height, options.Fps, token);
                return await session.Player.ReadTiming(token);
            }
            catch (AlphaPlayer.StartupFailure) when (attempt == 0 && !token.IsCancellationRequested) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Player != null) await Player.DisposeAsync(); }
        finally { MainWindow.CleanupArchive(_folder.FullName); }
    }
}
