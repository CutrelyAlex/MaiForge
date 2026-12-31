// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace MaiForge.Desktop;

internal enum LibrarySection { All, Pinned, Recent, Missing, Category, Folder, Online }
internal enum LibraryOrder { Recent, Title, Artist, Designer, Tempo }
internal sealed record LibraryQuery(LibrarySection Section = LibrarySection.All, string? Scope = null,
    string Search = "", int Format = 0, string? Difficulty = null, LibraryOrder Order = LibraryOrder.Recent)
{
    internal bool InScope(LibraryEntry item) => Section switch
    {
        LibrarySection.Pinned => item.Pinned,
        LibrarySection.Recent => item.LastOpened != null,
        LibrarySection.Missing => item.Missing,
        LibrarySection.Category => item.Category == Scope,
        LibrarySection.Folder => item.File.StartsWith(Path.EndsInDirectorySeparator(Scope!) ? Scope! : Scope + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
        _ => true
    };

    // Filter versions before grouping. Opening a result must never silently choose a hidden version.
    internal LibraryEntry[][] Select(IEnumerable<LibraryEntry> source)
    {
        var words = Search.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool Matches(LibraryEntry item)
        {
            if (!InScope(item) || Format == 1 && item.Metadata.Alpha || Format == 2 && !item.Metadata.Alpha) return false;
            if (Difficulty != null && !item.Metadata.Difficulties.Any(x => x.Id == Difficulty)) return false;
            return words.All(w => item.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                || item.Artist.Contains(w, StringComparison.OrdinalIgnoreCase)
                || item.Metadata.Difficulties.Any(d => d.Designer?.Contains(w, StringComparison.OrdinalIgnoreCase) == true
                    || d.Bpm?.ToString(CultureInfo.InvariantCulture).Contains(w, StringComparison.Ordinal) == true));
        }
        var groups = source.Where(Matches).GroupBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Missing).ThenByDescending(x => x.Pinned).ThenByDescending(x => x.LastOpened).ToArray());
        if (Section == LibrarySection.Online) return groups.ToArray();
        var pinned = groups.OrderByDescending(g => g.Any(x => x.Pinned));
        var sorted = Order switch
        {
            LibraryOrder.Title => pinned.ThenBy(g => g[0].Title),
            LibraryOrder.Artist => pinned.ThenBy(g => g[0].Artist),
            LibraryOrder.Designer => pinned.ThenBy(g => g[0].Level(Difficulty).Designer),
            LibraryOrder.Tempo => pinned.ThenBy(g => g[0].Level(Difficulty).Bpm ?? decimal.MaxValue),
            _ => pinned.ThenByDescending(g => g.Max(x => x.LastOpened))
        };
        return sorted.ThenBy(g => g[0].Title).ToArray();
    }
}
