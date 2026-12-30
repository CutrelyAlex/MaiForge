// SPDX-License-Identifier: GPL-3.0-only
using NAudio.Wave;
using Cue = MaiForge.Simai.Cue;

namespace MaiForge.Desktop;

internal static class LocalMedia
{
    internal static string Root => Environment.GetEnvironmentVariable("MAIFORGE_SETTINGS") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaiForge");
    // In a signed .app, read-only resources live alongside MacOS, never in the writable profile.
    private static string ContentRoot => OperatingSystem.IsMacOS() &&
        Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) == "MacOS"
        ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources")) : AppContext.BaseDirectory;
    public static string PracticeChart => Path.Combine(ContentRoot, "Example", "maidata.txt");
    private static string Bundled => Path.Combine(ContentRoot, "Assets");
    internal static string CoverAssets => Path.Combine(Bundled, "Cover");
    internal static string Outlines => Path.Combine(Bundled, "Outlines");
    internal static string Transitions => Path.Combine(Bundled, "Transitions");
    internal static string BeatModels => Path.Combine(Bundled, "BeatThis");
    private static string SkinChoice => Path.Combine(Root, "skin.txt");
    public static string? Installed(string name)
    {
        var path = Path.Combine(Bundled, "Skins", name);
        return File.Exists(Path.Combine(path, "tap.png")) ? path : null;
    }
    public static string? ClassicSkin() => Installed("经典");
    public static string? StartupSkin()
    {
        if (File.Exists(SkinChoice))
        {
            var last = File.ReadAllText(SkinChoice).Trim();
            if (last is "默认" or "经典") return Installed(last);
            if (Directory.Exists(last) && !last.Equals(Path.Combine(Root, "Skins", "默认"), StringComparison.OrdinalIgnoreCase))
                return last;
        }
        var configured = Environment.GetEnvironmentVariable("MAIFORGE_SKIN");
        return Directory.Exists(configured) ? configured : Installed("默认") ?? ClassicSkin();
    }
    public static void RememberSkin(string? folder)
    {
        Directory.CreateDirectory(Root);
        string? name = folder == Installed("默认") ? "默认" : folder == ClassicSkin() ? "经典" : folder;
        File.WriteAllText(SkinChoice, name ?? "");
    }

    public static readonly string[] Names = ["answer", "judge", "break", "judge_ex", "touch", "hanabi", "slide",
        "break_slide_start", "break_slide", "judge_break", "touchHold_riser"];
    public static short[] Answer => Sample(Cue.Answer);
    private static readonly Lazy<short[][]> Bank = new(() => Enum.GetValues<Cue>().Select(Read).ToArray());
    public static short[] Sample(Cue cue) => Bank.Value[(int)cue];
    private static readonly Lazy<short[]> CountIn = new(() => ReadPcm(Path.Combine(Bundled, "Audio", "clock.wav")));
    public static ReadOnlySpan<short> Clock => CountIn.Value;
    private static readonly Lazy<short[]> Intro = new(() => ReadPcm(Path.Combine(Bundled, "Audio", "track_start.wav")));
    public static ReadOnlySpan<short> TrackStart => Intro.Value;
    private static short[] Read(Cue cue)
    {
        string path = Path.Combine(Bundled, "Audio", Names[(int)cue] + ".wav");
        if (cue == Cue.Answer) path = Environment.GetEnvironmentVariable("MAIFORGE_ANSWER") ?? path;
        return ReadPcm(path);
    }

    private static short[] ReadPcm(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            using var reader = new WaveFileReader(path);
            var format = reader.WaveFormat;
            if (format.SampleRate != AudioTrack.Rate || format.Channels != 2 || format.BitsPerSample != 16 ||
                format.Encoding != WaveFormatEncoding.Pcm || reader.Length > 8_000_000 || reader.Length % 4 != 0) return [];
            byte[] bytes = new byte[reader.Length];
            reader.ReadExactly(bytes);
            var samples = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
            return samples;
        }
        catch (Exception) { return []; }
    }
}
