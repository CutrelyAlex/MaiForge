// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;
using NAudio.Wave;

internal partial class Program
{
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
            catch (IOException ex) when (OperatingSystem.IsMacOS() && ex.Message.StartsWith("Core Audio (OSStatus "))
            {
                Console.WriteLine($"::warning::No active output, skipping hardware playback: {ex.Message}");
                break;
            }
        }
    }
}
