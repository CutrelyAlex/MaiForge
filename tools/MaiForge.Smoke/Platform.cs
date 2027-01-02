// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Security.Cryptography;
using MaiForge.Desktop;
using MaiForge.Simai;
using NAudio.Wave;

internal partial class Program
{
    private static async Task CheckMacComponent()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var package = ComponentPackage.Current;
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
            System.Runtime.InteropServices.Architecture.Arm64 ? "aarch64" : "x86_64";
        if (!package.Entry.Contains("macos-" + arch) || ComponentPackage.Executable != "ffmpeg")
            throw new Exception("Incorrect native FFmpeg architecture");
        // Exercise the real extraction, POSIX permissions, capability probe and atomic move offline.
        var wheel = Path.Combine(LocalMedia.Root, "mock-macos.whl");
        using (var archive = ZipFile.Open(wheel, ZipArchiveMode.Create))
        {
            using var file = new StreamWriter(archive.CreateEntry(package.Entry).Open());
            file.Write("""
                #!/bin/sh
                case "$3" in
                  -version) echo 'ffmpeg version 9.0' ;;
                  -encoders) printf ' A..... pcm_s16le\n V..... rawvideo\n V..... libx264\n A..... aac\n A..... libvorbis\n' ;;
                  -decoders) printf ' A..... audio\n V..... video\n' ;;
                  *) exit 1 ;;
                esac
                """);
        }
        var bytes = await File.ReadAllBytesAsync(wheel);
        var fixture = package with { Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Bytes = bytes.Length };
        var downloads = new TestDownload(wheel);
        using var client = new HttpClient(downloads);
        var tools = new MediaComponents(LocalMedia.Root, null, _ => { }, new ComponentInstaller(client, fixture), _ => null);
        await tools.Install();
        if (tools.Failed || !tools.Ready(MediaFeature.All) || !File.GetUnixFileMode(tools.Target).HasFlag(UnixFileMode.UserExecute))
            throw new Exception("Mac component installation: " + tools.Message);
        await tools.Scan(automatic: true);
        if (tools.Active?.Source != ToolSource.Managed || downloads.Count != 1) throw new Exception("Rediscovery failed");
        Console.WriteLine($"Offline {arch} FFmpeg installation, permissions and discovery OK");
    }

    private static async Task CheckPlatform()
    {
        if (!File.Exists(LocalMedia.PracticeChart) || LocalMedia.ClassicSkin() == null ||
            LocalMedia.Installed("默认") == null || Enum.GetValues<MaiForge.Simai.Cue>().Any(cue => LocalMedia.Sample(cue).Length == 0))
            throw new Exception("Missing practice chart, skin or audio");
        var chart = SimaiDocument.FromBytes(File.ReadAllBytes(LocalMedia.PracticeChart)).Difficulties.First();
        string wav = Path.GetFullPath("artifacts/ui-check/mix.wav");
        Transport.WriteMix(wav, null, chart, 1, SoundMix.Default, CancellationToken.None);
        using (var reader = new WaveFileReader(wav))
            if (reader.Length != 48000 * 4) throw new Exception("Incorrect length of offline mix");
        Console.WriteLine("Practice chart, skins, 11 sounds and offline mixer OK");
        if (OperatingSystem.IsMacOS())
        {
            // Use only a preinstalled encoder. Never download media tools as part of a build.
            var local = new MediaComponents(LocalMedia.Root, null, _ => { });
            await local.Scan();
            if (local.Ready(MediaFeature.Audio | MediaFeature.Video | MediaFeature.H264 | MediaFeature.Aac))
            {
                var decoded = await AudioTrack.Load(wav, local.Tool);
                using var art = new Artwork();
                art.LoadSkin(LocalMedia.StartupSkin());
                var scene = new Scene(SimaiDocument.Parse("&inote_5=(120){4}1,2,E").Difficulties[0]);
                var video = Path.Combine(LocalMedia.Root, "preview.mp4");
                await VideoExporter.Render(video, scene, new Display(), art, null, decoded.Path,
                    new(ExportKind.Mp4, 320, 180, 12), ExportRange.Whole(scene, decoded), _ => { }, CancellationToken.None, local.Tool);
                if (new FileInfo(video).Length < 1000) throw new Exception("Empty preview");
                Console.WriteLine($"Preinstalled FFmpeg {local.Tool.Version}: WAV import and MP4 export OK");
            }
            else Console.WriteLine("No compatible preinstalled FFmpeg, media encoding not tested");
            await CheckMacComponent();
        }
        // Hosted Macs sometimes have no audio output. A missing library or ABI mismatch still fails.
        for (int i = 0; i < 2; i++)
        {
            var data = new BufferedWaveProvider(new WaveFormat(48000, 16, 2));
            data.AddSamples(new byte[192000], 0, 192000);
            try
            {
                using var device = IAudioOutput.Start(data);
                await Task.Delay(350);
                var elapsed = device.PlayedSeconds;
                if (elapsed is not (> 0 and < 2) || data.BufferedBytes >= 192000 - 3 * 4096)
                    throw new Exception($"Output clock/callback failure: {elapsed}, {data.BufferedBytes}");
                Console.WriteLine($"Audio device advanced {elapsed:0.000}s, {data.BufferedBytes} bytes left");
            }
            catch (IOException ex) when ((OperatingSystem.IsMacOS() && ex.Message.StartsWith("Core Audio (OSStatus ")) ||
                                          (OperatingSystem.IsLinux() && ex.Message.StartsWith("PulseAudio connection failed:")))
            {
                Console.WriteLine($"::warning::No active output, skipping hardware playback: {ex.Message}");
                break;
            }
        }
    }
}
