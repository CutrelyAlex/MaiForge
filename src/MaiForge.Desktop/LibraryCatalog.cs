// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record LibraryFolder(string Path, bool Automatic = true);
internal sealed record LibraryEntry(string File, LibraryMetadata Metadata, string Stamp, string? Cover,
    bool Pinned = false, string? Category = null, DateTime? LastOpened = null, bool Missing = false, Guid? Source = null, ReferenceMedia Media = ReferenceMedia.None)
{
    [JsonIgnore] public string Title => Metadata.Title ??
        (System.IO.Path.GetFileName(File).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(File)) : null) ?? System.IO.Path.GetFileNameWithoutExtension(File);
    [JsonIgnore] public string Artist => Metadata.Artist ?? "";
    [JsonIgnore] public string Group => string.IsNullOrWhiteSpace(Metadata.Title) ? "file:" + File :
        Title.Trim().Normalize() + "\n" + Artist.Trim().Normalize();
    public LibraryDifficulty Level(string? id = null) =>
        Metadata.Difficulties.FirstOrDefault(d => d.Id == id) ??
        Metadata.Difficulties.FirstOrDefault(d => d.Id == "5") ?? Metadata.Difficulties[^1];
}

internal sealed record LibraryIndex
{
    public LibraryEntry[] Items { get; init; } = [];
    public LibraryFolder[] Folders { get; init; } = [];
    public string[] Excluded { get; init; } = [];
    public string[] Categories { get; init; } = [];
    public bool List { get; init; }
    public string? ReferenceRoot { get; init; }

    internal static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal LibraryEntry? Find(string file) => Items.FirstOrDefault(x => Paths.Equals(x.File, file));
    internal LibraryIndex Edit(string file, Func<LibraryEntry, LibraryEntry> edit) =>
        this with { Items = Items.Select(i => Paths.Equals(i.File, file) ? edit(i) : i).ToArray() };

    internal LibraryIndex Remove(string file) => this with
    {
        Items = Items.Where(i => !Paths.Equals(i.File, file)).ToArray(),
        Excluded = Excluded.Append(file).Distinct(Paths).ToArray()
    };

    internal LibraryIndex Put(LibraryEntry entry) => this with
    {
        Items = Items.Where(i => !Paths.Equals(i.File, entry.File)).Append(entry).ToArray(),
        Excluded = Excluded.Where(x => !Paths.Equals(x, entry.File)).ToArray()
    };

    internal LibraryIndex Add(string file, bool opened = false, string? replace = null, Guid? source = null,
        bool merge = false)
    {
        file = Path.GetFullPath(file);
        if (opened && Excluded.Contains(file, Paths)) return this;
        var old = Find(replace ?? file);
        if (replace != null && !Paths.Equals(replace, file) && Find(file) is { } target)
        {
            if (!merge || old == null) throw new IOException(Tr("此路径已在曲库中。"));
            old = target with
            {
                Pinned = target.Pinned || old.Pinned,
                Category = old.Category ?? target.Category,
                Source = target.Source ?? old.Source,
                LastOpened = Nullable.Compare(target.LastOpened, old.LastOpened) >= 0 ? target.LastOpened : old.LastOpened
            };
        }
        var entry = LibraryReader.Read(file, old);
        if (opened) entry = entry with { LastOpened = DateTime.UtcNow };
        if (source.HasValue) entry = entry with { Source = source };
        if (entry.Source.HasValue) entry = entry with { Media = MajdataLibrary.Available(file) };
        var next = replace == null ? this : Remove(replace);
        return next.Put(entry);
    }

    // Scan a snapshot. A disconnected drive or damaged package never drops a saved entry.
    internal LibraryIndex Scan(bool manual, CancellationToken token, out int skipped)
    {
        var files = Items.ToDictionary(d => d.File, Paths);
        var seen = new HashSet<string>(Excluded, Paths);
        int errors = 0;
        void Inspect(string file)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(file)) return;
            files.TryGetValue(file, out var old);
            if (!System.IO.File.Exists(file))
            {
                if (old is { Missing: false }) files[file] = old with { Missing = true };
                return;
            }
            try { files[file] = LibraryReader.Read(file, old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                or FormatException or InvalidOperationException or ArgumentException or NotSupportedException or JsonException)
            {
                errors++;
            }
        }
        foreach (var item in Items) Inspect(item.File);
        foreach (var root in Folders.Where(f => manual || f.Automatic))
        {
            var todo = new Stack<string>();
            todo.Push(root.Path);
            while (todo.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    foreach (var path in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if ((path.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (path is DirectoryInfo)
                        {
                            if (!path.Name.StartsWith('.') && !path.Name.Equals("auto-saves", StringComparison.OrdinalIgnoreCase)
                                && !path.Name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
                                todo.Push(path.FullName);
                        }
                        else if (path.Name.Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)
                            || path.Extension.ToLowerInvariant() is ".zip" or ".adx") Inspect(path.FullName);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors++; }
            }
        }
        skipped = errors;
        return Items.Length == files.Count && Items.All(d => ReferenceEquals(d, files[d.File]))
            ? this : this with { Items = files.Values.ToArray() };
    }
}

internal static class LibraryReader
{
    private static readonly string[] Stems = ["bg", "background", "jacket"];
    private static readonly string[] Images = [".jpg", ".png", ".jpeg", ".webp"];
    internal const int MaxChart = 32 * 1024 * 1024;
    internal const int MaxImage = 16 * 1024 * 1024;

    private static byte[] Bytes(Stream stream, long size, int limit)
    {
        if (size < 1 || size > limit) throw new InvalidDataException(Tr("文件为空或超出读取上限。"));
        var buffer = new byte[(int)size];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static byte[] Bytes(string file, int limit)
    {
        using var stream = File.OpenRead(file);
        return Bytes(stream, stream.Length, limit);
    }

    private static byte[] Bytes(ZipArchiveEntry entry, int limit)
    {
        using var stream = entry.Open();
        return Bytes(stream, entry.Length, limit);
    }

    internal static byte[]? ReadCover(LibraryEntry entry)
    {
        if (entry.Cover == null) return null;
        if (!Package(entry.File)) return Bytes(entry.Cover, MaxImage);
        using var zip = ZipFile.OpenRead(entry.File);
        return zip.GetEntry(entry.Cover) is { } image ? Bytes(image, MaxImage) : null;
    }

    private static bool Package(string file) => Path.GetExtension(file).ToLowerInvariant() is ".zip" or ".adx";
    private static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? $"{info.Length}-{info.LastWriteTimeUtc.Ticks}" : "";
    }

    internal static LibraryEntry Read(string file, LibraryEntry? prior)
    {
        bool zip = Package(file);
        var dir = Path.GetDirectoryName(file)!;
        var state = Path.Combine(dir, ".maiforge", "project.json");
        var stamp = Stamp(file);
        if (!zip) stamp += $":{Stamp(state)}:{Directory.GetLastWriteTimeUtc(dir).Ticks}";
        var media = prior?.Source == null ? ReferenceMedia.None : MajdataLibrary.Available(file);
        if (prior is { Missing: false } && LibraryIndex.Paths.Equals(prior.File, file) && prior.Stamp == stamp)
            return prior.Media == media ? prior : prior with { Media = media };
        LibraryMetadata metadata;
        string? cover;
        if (zip)
        {
            using var package = ZipFile.OpenRead(file);
            var charts = package.Entries.Where(e => !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(e.FullName.Replace('\\', '/')).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (charts.Length != 1) throw new FormatException(Tr("压缩包内需要且只能有一份 maidata.txt。"));
            var prefix = charts[0].FullName[..^"maidata.txt".Length];
            metadata = SimaiDocument.Index(Bytes(charts[0], MaxChart), package.GetEntry(prefix + AlphaAssets.Timeline) != null ? true : null);
            cover = package.Entries.FirstOrDefault(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)
                && !e.FullName.AsSpan(prefix.Length).ContainsAny('/', '\\')
                && Stems.Contains(Path.GetFileNameWithoutExtension(e.FullName), StringComparer.OrdinalIgnoreCase)
                && Images.Contains(Path.GetExtension(e.FullName), StringComparer.OrdinalIgnoreCase))?.FullName;
        }
        else
        {
            bool? alpha = null;
            cover = null;
            if (Path.GetFileName(file).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase) && File.Exists(state))
            {
                using var json = JsonDocument.Parse(Bytes(state, MaxChart));
                if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                foreach (var field in json.RootElement.EnumerateObject())
                {
                    if (field.Name.Equals("majdataAlpha", StringComparison.OrdinalIgnoreCase) && field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        alpha = field.Value.GetBoolean();
                    if (field.Name.Equals("backgroundFile", StringComparison.OrdinalIgnoreCase) && field.Value.ValueKind == JsonValueKind.String &&
                        field.Value.GetString() is { Length: > 0 } name && name == Path.GetFileName(name) && Images.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                        cover = Path.Combine(dir, name);
                }
            }
            if (!File.Exists(cover)) cover = null;
            cover ??= Stems.SelectMany(stem => Images.Select(ext => Path.Combine(dir, stem + ext))).FirstOrDefault(File.Exists);
            metadata = SimaiDocument.Index(Bytes(file, MaxChart), alpha);
        }
        return prior == null ? new(file, metadata, stamp, cover) :
            prior with { File = file, Metadata = metadata, Stamp = stamp, Cover = cover, Missing = false, Media = media };
    }
}

// Serialize discovery, explicit edits and saves so a late scan cannot undo a removal.
internal sealed class LibraryCatalog(string directory)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _index = Path.Combine(directory, "library.json");
    private volatile LibraryIndex? _current;
    internal LibraryIndex Current => _current ?? new();

    internal Task<LibraryIndex> Update(Func<LibraryIndex, LibraryIndex> change, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(token);
            try
            {
                _current ??= File.Exists(_index)
                    ? JsonSerializer.Deserialize<LibraryIndex>(await File.ReadAllBytesAsync(_index, token))
                        ?? throw new InvalidDataException(Tr("无法读取曲库。"))
                    : new LibraryIndex();
                var next = change(_current);
                if (ReferenceEquals(next, _current)) return next;
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(directory);
                var staging = _index + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(staging, JsonSerializer.SerializeToUtf8Bytes(next), token);
                    File.Move(staging, _index, true);
                }
                finally { File.Delete(staging); }
                return _current = next;
            }
            finally { _gate.Release(); }
        }, token);
}
