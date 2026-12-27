// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Desktop;

// Read MiaCode's background/outlines directory in place. The PNG files stay outside the project.
internal sealed class BoardThemes
{
    private static string LibraryPath => Path.Combine(LocalMedia.Root, "outlines.txt");
    public string? Line { get; private set; }
    public string? Dots { get; private set; }
    public IReadOnlyList<(string Name, string File)> Entries { get; private set; } = [];

    public BoardThemes()
    {
        try
        {
            string directory = File.Exists(LibraryPath) ? File.ReadAllText(LibraryPath).Trim() : Path.Combine(LocalMedia.Root, "outlines");
            if (Path.IsPathFullyQualified(directory) && Directory.Exists(directory)) Read(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            System.Diagnostics.Trace.TraceWarning(ex.Message);
        }
    }

    public bool Discover(string file)
    {
        string? directory = Path.GetDirectoryName(file);
        if (directory == null) return false;
        if (Path.GetFileName(file) is "outline_point.png" or "outline_line.png")
            directory = Path.Combine(directory, "outlines");
        if (!string.Equals(Path.GetFileName(directory), "outlines", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(directory)) return false;
        Read(directory);
        Directory.CreateDirectory(LocalMedia.Root);
        File.WriteAllText(LibraryPath, directory);
        return true;
    }

    private void Read(string directory)
    {
        static (int Order, string Name, string File) Entry(string file)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            int split = name.IndexOf('.');
            return split > 0 && split < name.Length - 1 && int.TryParse(name.AsSpan(0, split), out int order)
                ? (order, name[(split + 1)..], file) : (int.MaxValue, name, file);
        }
        Entries = Directory.EnumerateFiles(directory)
            .Where(path => Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            .Select(Entry).OrderBy(e => e.Order).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.Name, e.File)).ToArray();
        string? Sibling(string name)
        {
            string path = Path.GetFullPath(Path.Combine(directory, "..", name));
            return File.Exists(path) ? path : null;
        }
        Line = Sibling("outline_line.png");
        Dots = Sibling("outline_point.png");
    }

    public string? Source(LayerOptions layers) => layers.Skin switch
    {
        BoardSkin.Custom => layers.FramePath,
        BoardSkin.DotsAndRing => Line,
        BoardSkin.Dots => Dots,
        _ => null
    };
}
