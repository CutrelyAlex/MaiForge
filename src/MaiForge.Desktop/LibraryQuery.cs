// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Simai;

namespace MaiForge.Desktop;

internal enum LibrarySection { All, Pinned, Recent, Missing, Category, Folder, Online }
internal enum LibraryOrder { Recent, Title, Artist, Designer, Tempo, Format, Level }

[Flags]
internal enum LibraryKind { Any = 0, Basic = 1, Advanced = 2, Expert = 4, Master = 8, ReMaster = 16, Other = 32 }

internal sealed record LibraryNames(string Text, string[] Selected)
{
    public static readonly LibraryNames Any = new("", []);
    public bool Active => Text.Length != 0 || Selected.Length != 0;
    public bool Matches(string? value) => !Active || value != null && (Selected.Length > 0
        ? Selected.Contains(value, StringComparer.OrdinalIgnoreCase)
        : value.Contains(Text, StringComparison.OrdinalIgnoreCase));
}

internal sealed record LibraryFilters
{
    internal int Format { get; init; }
    internal LibraryNames Artists { get; init; } = LibraryNames.Any;
    internal LibraryNames Designers { get; init; } = LibraryNames.Any;
    internal LibraryKind Kinds { get; init; }
    internal decimal? Minimum { get; init; }
    internal decimal? Maximum { get; init; }
    internal bool HasRange => Minimum != null || Maximum != null;
    internal bool ByLevel => HasRange || Kinds != LibraryKind.Any || Designers.Active;
    internal bool Active => ByLevel || Artists.Active || Format != 0;

    internal static LibraryKind Kind(string id) => id switch
    {
        "2" => LibraryKind.Basic, "3" => LibraryKind.Advanced, "4" => LibraryKind.Expert,
        "5" => LibraryKind.Master, "6" => LibraryKind.ReMaster, _ => LibraryKind.Other
    };

    // Only a sort/range key. Never replace the level text stored in the chart.
    internal static decimal? Rating(string? level)
    {
        if (string.IsNullOrWhiteSpace(level)) return null;
        var text = level.AsSpan().Trim();
        bool plus = text[^1] is '+' or '＋';
        if (plus) text = text[..^1].TrimEnd();
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            && number is >= 0 and < 10000 ? number + (plus ? .6m : 0) : null;
    }

    internal bool Matches(LibraryDifficulty level)
    {
        if (Kinds != LibraryKind.Any && (Kinds & Kind(level.Id)) == 0 || !Designers.Matches(level.Designer)) return false;
        return !HasRange || Rating(level.Level) is decimal n && !(n < Minimum || n > Maximum);
    }
}

internal sealed record LibraryQuery(LibrarySection Section = LibrarySection.All, string? Scope = null,
    string Search = "", LibraryOrder Order = LibraryOrder.Recent, bool Descending = true)
{
    internal LibraryFilters Filters { get; init; } = new();
    internal LibraryQuery Sort(LibraryOrder order) => this with
    {
        Order = order, Descending = Order == order ? !Descending : order == LibraryOrder.Recent
    };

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

    // Filter one difficulty at a time, before grouping. Never write this projection to the catalog.
    private IEnumerable<LibraryEntry> Matches(IEnumerable<LibraryEntry> source)
    {
        var words = Search.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in source)
        {
            if (!InScope(item) || Filters.Format == 1 && item.Metadata.Alpha || Filters.Format == 2 && !item.Metadata.Alpha
                || !Filters.Artists.Matches(item.Artist)) continue;
            var levels = item.Metadata.Difficulties;
            if (Filters.ByLevel)
            {
                levels = levels.Where(Filters.Matches).ToArray();
                if (levels.Length == 0) continue;
            }
            if (!words.All(w => item.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                || item.Artist.Contains(w, StringComparison.OrdinalIgnoreCase)
                || levels.Any(d => d.Designer?.Contains(w, StringComparison.OrdinalIgnoreCase) == true
                    || d.Bpm?.ToString(CultureInfo.InvariantCulture).Contains(w, StringComparison.Ordinal) == true))) continue;
            yield return levels.Length == item.Metadata.Difficulties.Length ? item :
                item with { Metadata = item.Metadata with { Difficulties = levels } };
        }
    }

    internal LibraryEntry[][] Select(IEnumerable<LibraryEntry> source)
    {
        var groups = Matches(source).GroupBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Missing).ThenByDescending(x => x.Pinned).ThenByDescending(x => x.LastOpened).ToArray());
        if (Section == LibrarySection.Online && Order == LibraryOrder.Recent) return groups.ToArray();
        var pinned = groups.OrderByDescending(g => g.Any(x => x.Pinned));

        // Keep unknown values last in either direction, within each pin group.
        IOrderedEnumerable<LibraryEntry[]> By<T>(Func<LibraryEntry[], T> key)
        {
            var known = pinned.ThenBy(g => key(g) is null);
            return Descending ? known.ThenByDescending(key) : known.ThenBy(key);
        }
        var sorted = Order switch
        {
            LibraryOrder.Title => By(g => g[0].Title),
            LibraryOrder.Artist => By(g => string.IsNullOrWhiteSpace(g[0].Artist) ? null : g[0].Artist),
            LibraryOrder.Designer => By(g => g[0].Level().Designer),
            LibraryOrder.Tempo => By(g => g[0].Level().Bpm),
            LibraryOrder.Format => By(g => g[0].Metadata.Alpha),
            LibraryOrder.Level => By(g => g.Max(item => item.Metadata.Difficulties.Max(d => LibraryFilters.Rating(d.Level)))),
            _ => By(g => g.Max(x => x.LastOpened))
        };
        return sorted.ThenBy(g => g[0].Title).ThenBy(g => g[0].File, StringComparer.Ordinal).ToArray();
    }
}
