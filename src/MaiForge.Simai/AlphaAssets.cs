// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Simai.Alpha;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

// The portable references used by MajdataViewAlpha's ChartPackage and MediaTimelineProject.
// Copy referenced files only. Never recursively publish the user's project directory.
public static class AlphaAssets
{
    public const string Timeline = "media_timeline.json";
    private static readonly string[] Types = [".mp3", ".ogg", ".wav", ".flac", ".aac", ".m4a", ".opus",
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".apng", ".webp", ".mp4", ".webm", ".avi", ".mov",
        ".mkv", ".ttf", ".otf", ".ttc"];

    internal static bool Supported(string name) => Types.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
        || name.Equals(Timeline, StringComparison.OrdinalIgnoreCase);

    public static string LocalPath(string root, string relative)
    {
        string current = Path.GetFullPath(root);
        foreach (var part in relative.Replace('\\', '/').Split('/'))
        {
            if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') || part.Contains(':') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException(Tr("素材名称无效或重复。") + " " + relative);
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget != null || Path.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(Tr("工程的素材路径或类型无效。") + " " + relative);
        }
        return current;
    }

    public static Dictionary<string, string> Collect(SimaiDocument doc, string? root, AlphaMediaSheet? edited = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!doc.MajdataAlpha) return result;
        void Add(string name, bool optional = false)
        {
            name = name.Trim().Trim('"').Replace('\\', '/');
            if (!Supported(name)) throw new InvalidDataException(Tr("工程的素材路径或类型无效。") + " " + name);
            string path = LocalPath(root ?? ".", name);
            if (root == null || !File.Exists(path))
            {
                if (optional) return;
                throw new FileNotFoundException(Tr("缺少素材") + "  " + name);
            }
            if (!result.TryAdd(name, path) && result[name] != path &&
                !OperatingSystem.IsWindows()) throw new InvalidDataException(Tr("素材名称无效或重复。") + " " + name);
        }

        foreach (var e in doc.Difficulties.SelectMany(d => d.Events))
        {
            if (e.Name is "AUDIO" or "PVOVERLAY")
            {
                var args = AlphaArguments.Split(e.Value);
                if (args.Length > 1 && bool.TryParse(args[0], out bool enabled) && enabled) Add(args[1]);
            }
            else if (e.Name == "TEXT")
            {
                var args = AlphaArguments.Split(e.Value);
                var font = args.Skip(1).FirstOrDefault(x => x.Split('=')[0].Trim().Equals("font", StringComparison.OrdinalIgnoreCase));
                font = (font == null ? args.ElementAtOrDefault(5) : font[(font.IndexOf('=') + 1)..])?.Trim().Trim('"');
                if (font != null && Path.GetExtension(font).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc")
                    Add(font, optional: !font.Contains('/') && !font.Contains('\\')); // Shared player fonts may omit directories.
            }
        }
        foreach (var name in doc.Difficulties.SelectMany(chart => chart.Notes)
            .SelectMany(Skins).Distinct(StringComparer.Ordinal)) Add(name);
        static IEnumerable<string> Skins(MaiForge.Core.SimaiNote note)
        {
            if (note.Decoration is { Skin.Length: > 0 } info) yield return info.Skin;
            foreach (var branch in infoBranches(note))
                foreach (var segment in branch.Segments)
                    foreach (var step in segment.Steps)
                    {
                        if (!string.IsNullOrEmpty(step.Skin)) yield return step.Skin;
                        if (!string.IsNullOrEmpty(step.MiddleSkin)) yield return step.MiddleSkin;
                    }

            static IEnumerable<MaiForge.Core.SlideBranch> infoBranches(MaiForge.Core.SimaiNote n) =>
                n.Decoration?.Carrier == null ? n.Branches : n.Branches.Append(n.Decoration.Carrier);
        }
        if (root == null) return result;
        foreach (var name in new[] { "cover.png", "cover.jpg", "cover.jpeg", "cover.bmp", "cover.apng", "cover.gif",
                     "cover.mp4", "bg.bmp", "bg.apng", "bg.gif", "mv.mp4", Timeline })
            Add(name, optional: true);
        if (edited != null) result.Remove(Timeline);
        if (edited != null || result.ContainsKey(Timeline))
            foreach (var clip in (edited ?? AlphaMediaSheet.Load(root)).Clips) Add(clip.SourcePath);
        return result;
    }
}
