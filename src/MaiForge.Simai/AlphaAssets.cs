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

    // Only for files explicitly picked in the editor. Chart references always go through LocalPath.
    public static async Task<string> ImportAsync(string root, string picked, CancellationToken token = default)
    {
        var relative = Path.GetRelativePath(root, picked).Replace('\\', '/');
        if (!Supported(relative) || Path.GetExtension(picked).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("工程的素材路径或类型无效。") + " " + relative);
        static bool Safe(char ch) => char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-';
        if (!Path.IsPathRooted(relative) && !relative.StartsWith("../", StringComparison.Ordinal)
            && relative.All(ch => Safe(ch) || ch == '/'))
        {
            if (!File.Exists(LocalPath(root, relative))) throw new FileNotFoundException(picked);
            return relative;
        }
        var folder = LocalPath(root, "media");
        Directory.CreateDirectory(folder);
        var stem = new string(Path.GetFileNameWithoutExtension(picked).Take(88).Select(ch => Safe(ch) ? ch : '_').ToArray());
        if (string.IsNullOrWhiteSpace(stem)) stem = "asset";
        string ext = Path.GetExtension(picked).ToLowerInvariant();
        string temp = LocalPath(root, "media/" + Guid.NewGuid().ToString("N") + ".tmp");
        await using var input = File.OpenRead(picked);
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await input.CopyToAsync(output, token);
            for (int i = 0; ; ++i)
            {
                token.ThrowIfCancellationRequested();
                string name = "media/" + stem + (i == 0 ? "" : "_" + i) + ext;
                string dest = LocalPath(root, name);
                if (Path.Exists(dest))
                {
                    if (File.Exists(dest) && new FileInfo(dest).Length == input.Length &&
                        await SameContent(temp, dest, token)) return name;
                    continue;
                }
                try { File.Move(temp, dest); return name; }
                catch (IOException) when (Path.Exists(dest)) { }
            }
        }
        finally { File.Delete(temp); }
    }

    private static async Task<bool> SameContent(string first, string second, CancellationToken token)
    {
        await using var a = File.OpenRead(first);
        await using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        byte[] left = new byte[65536], right = new byte[left.Length];
        int count;
        while ((count = await a.ReadAsync(left, token)) > 0)
        {
            await b.ReadExactlyAsync(right.AsMemory(0, count), token);
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
        }
        return true;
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
