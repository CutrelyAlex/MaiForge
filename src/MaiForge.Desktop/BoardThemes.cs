// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Desktop;

// Keep bundled choices portable across app upgrades and external paths intact.
internal sealed class BoardThemes
{
    private const string BuiltIn = "builtin:";
    private static string LibraryPath => Path.Combine(LocalMedia.Root, "outlines.txt");
    public string? Line { get; private set; }
    public string? Dots { get; private set; }
    public IReadOnlyList<(string Name, string File)> Entries { get; private set; } = [];

    public BoardThemes()
    {
        try
        {
            Read(null);
            string directory = File.Exists(LibraryPath) ? File.ReadAllText(LibraryPath).Trim() : Path.Combine(LocalMedia.Root, "outlines");
            if (Path.IsPathFullyQualified(directory) && Directory.Exists(directory) && !IsBundled(directory)) Read(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            System.Diagnostics.Trace.TraceWarning(ex.Message);
        }
    }

    private static bool IsBundled(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(LocalMedia.Outlines,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public bool Discover(string file)
    {
        string? directory = Path.GetDirectoryName(file);
        if (directory == null) return false;
        if (Path.GetFileName(file) is "outline_point.png" or "outline_line.png")
            directory = Path.Combine(directory, "outlines");
        if (!string.Equals(Path.GetFileName(directory), "outlines", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(directory) || IsBundled(directory)) return false;
        Read(directory);
        Directory.CreateDirectory(LocalMedia.Root);
        File.WriteAllText(LibraryPath, directory);
        return true;
    }

    private static (int Order, string Name, string File) Entry(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        int split = name.IndexOf('.');
        return split > 0 && split < name.Length - 1 && int.TryParse(name.AsSpan(0, split), out int order)
            ? (order, name[(split + 1)..], file) : (int.MaxValue, name, file);
    }

    private void Read(string? directory)
    {
        static IEnumerable<string> Files(string? folder) => Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).Where(path => Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            : [];
        var themes = new Dictionary<string, (int Order, string Name, string File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Files(LocalMedia.Outlines).Concat(Files(directory)).Select(Entry))
        {
            int order = themes.TryGetValue(entry.Name, out var existing) ? existing.Order : entry.Order;
            themes[entry.Name] = (order, entry.Name, entry.File);
        }
        Entries = themes.Values.OrderBy(e => e.Order).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.Name, e.File)).ToArray();
        if (directory == null) return;
        string? Sibling(string name)
        {
            string path = Path.GetFullPath(Path.Combine(directory, "..", name));
            return File.Exists(path) ? path : null;
        }
        Line = Sibling("outline_line.png");
        Dots = Sibling("outline_point.png");
    }

    public static string? Remember(string? path) =>
        path != null && Path.GetDirectoryName(path) == LocalMedia.Outlines ? BuiltIn + Entry(path).Name : path;

    public string? Restore(string? path)
    {
        if (path == null || !path.StartsWith(BuiltIn, StringComparison.Ordinal)) return path;
        string name = path[BuiltIn.Length..];
        return Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).File;
    }

    public string? Source(LayerOptions layers) => layers.Skin switch
    {
        BoardSkin.Custom => layers.FramePath,
        BoardSkin.DotsAndRing => Line,
        BoardSkin.Dots => Dots,
        _ => null
    };
}
