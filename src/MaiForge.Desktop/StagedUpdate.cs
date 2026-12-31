// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// Only the application bundle (macOS) or files supplied by the release (Windows)
// are replaced. The installation directory can also contain the user's songs and outputs.
internal sealed partial class StagedUpdate(string work, string version) : IDisposable
{
    private const string Prefix = ".maiforge-update-";
    private const string WindowsExe = "MaiForge.Desktop.exe";
    private const string MacExe = "Contents/MacOS/MaiForge.Desktop";
    private static bool Mac => OperatingSystem.IsMacOS();
    internal string Work => work;
    private string Parent => Path.GetDirectoryName(work)!;
    private string Folder => Mac ? "MaiForge.app" : $"MaiForge-{version}";
    internal string Payload => Path.Combine(work, Folder);
    private string Backup => Path.Combine(work, "previous");
    private string Destination => Mac ? Path.Combine(Parent, Folder) : Parent;
    private string Executable => Mac ? MacExe : WindowsExe;
    private bool _handedOff;

    internal static StagedUpdate Create(string parent, string version)
    {
        var path = Path.Combine(Path.GetFullPath(parent), Prefix + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new(path, version);
    }

    // A source checkout, IDE build or unpackaged dotnet invocation must never be overwritten.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "An empty Location is the intended test for a bundled assembly.")]
    internal static string? Installation
    {
        get
        {
            var path = Environment.ProcessPath;
            if (path == null || !string.IsNullOrEmpty(typeof(StagedUpdate).Assembly.Location)) return null;
            if (OperatingSystem.IsWindows() && Path.GetFileName(path) == WindowsExe)
                return Path.GetDirectoryName(path);
            const string suffix = "/MaiForge.app/" + MacExe;
            return Mac && path.EndsWith(suffix, StringComparison.Ordinal) && !path.Contains("/AppTranslocation/")
                ? path[..^suffix.Length] : null;
        }
    }

    private static InvalidDataException Invalid() => new(Tr("发行包内容与所选版本不符，未安装更新。"));

    internal async Task Unpack(string archive, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        long remaining = 2L * 1024 * 1024 * 1024;
        if (zip.Entries.Count > 12000) throw Invalid();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName;
            bool directory = name.EndsWith('/');
            if (directory) name = name[..^1];
            if ((name != Folder && !name.StartsWith(Folder + "/", StringComparison.Ordinal)) ||
                name.Contains('\\') || name.Contains(':') || !names.Add(name) ||
                name.Split('/').Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                ((entry.ExternalAttributes >> 16) & 0xf000) is not (0 or 0x4000 or 0x8000) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                (remaining -= entry.Length) < 0)
                throw Invalid();
            if (directory) continue;
            if (name == Folder || entry.Length == 0 && name.EndsWith("/" + Executable, StringComparison.Ordinal))
                throw Invalid();
            if (!Mac && !PackageFile(name[(Folder.Length + 1)..])) throw Invalid();
            string path = Path.Combine(Work, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = entry.Open())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await input.CopyToAsync(output, token);
                if (output.Length != entry.Length) throw Invalid();
            }
            if (!OperatingSystem.IsWindows() && (entry.ExternalAttributes >> 16 & 0x49) != 0)
                File.SetUnixFileMode(path, (UnixFileMode)(entry.ExternalAttributes >> 16 & 0x1ff));
        }
        ValidatePayload();
    }

    private static bool PackageFile(string name) =>
        name is WindowsExe or "LICENSE" or "AvaloniaEdit.LICENSE.txt" or "README-发布说明.txt" ||
        name.StartsWith("Assets/", StringComparison.Ordinal) || name.StartsWith("Example/", StringComparison.Ordinal);

    private void ValidatePayload()
    {
        var exe = Path.Combine(Payload, Executable);
        var assets = Mac ? Path.Combine(Payload, "Contents/Resources") : Payload;
        if (!File.Exists(exe) || !File.Exists(Path.Combine(assets, "Assets/Audio/answer.wav")) ||
            !File.Exists(Path.Combine(assets, "Example/maidata.txt"))) throw Invalid();
        if (!Mac)
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (info.ProductName != "MaiForge" || info.OriginalFilename != "MaiForge.Desktop.dll" ||
                info.ProductVersion?.Split('+')[0] != version) throw Invalid();
            return;
        }
        var plist = XDocument.Load(Path.Combine(Payload, "Contents/Info.plist"));
        string? Value(string key) => plist.Descendants("key").FirstOrDefault(x => x.Value == key)
            ?.ElementsAfterSelf().FirstOrDefault()?.Value;
        if (Value("CFBundleIdentifier") != "io.github.cutrelyalex.maiforge" ||
            Value("CFBundleShortVersionString") != version || Value("CFBundleExecutable") != "MaiForge.Desktop") throw Invalid();
        if (!VerifyBundle(Payload)) throw Invalid();
    }

    private static bool VerifyBundle(string bundle)
    {
        using var verify = Process.Start(new ProcessStartInfo("/usr/bin/codesign")
        {
            UseShellExecute = false, ArgumentList = { "--verify", "--deep", "--strict", bundle }
        });
        return verify != null && verify.WaitForExit(15000) && verify.ExitCode == 0;
    }

    internal string InstallSeparately()
    {
        string destination = Path.Combine(Parent, Folder);
        Directory.Move(Payload, destination); // Never merge into or replace an existing developer folder.
        return destination;
    }

    private static void CheckPath(string root, string relative)
    {
        var path = root;
        foreach (var part in relative.Split('/'))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Invalid();
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
        }
    }

    internal void ReplaceAndLaunch(Action<string> launch)
    {
        var undo = new Stack<Action>();
        try
        {
            if (Mac)
            {
                CheckPath(Parent, Folder);
                Directory.Move(Destination, Backup);
                undo.Push(() => Directory.Move(Backup, Destination));
                Directory.Move(Payload, Destination);
                undo.Push(() => Directory.Move(Destination, Payload));
            }
            else
            {
                // Move the executable last. Preserve existing example charts, including local edits.
                var files = Directory.EnumerateFiles(Payload, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false
                }).Select(path => Path.GetRelativePath(Payload, path).Replace('\\', '/'))
                  .OrderBy(name => name == WindowsExe).ToArray();
                foreach (string name in files)
                {
                    if (!PackageFile(name)) throw Invalid();
                    CheckPath(Destination, name);
                    string target = Path.Combine(Destination, name);
                    string previous = Path.Combine(Backup, name);
                    string source = Path.Combine(Payload, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (File.Exists(target))
                    {
                        if (name.StartsWith("Example/", StringComparison.Ordinal)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                        File.Replace(source, target, previous);
                        undo.Push(() => File.Move(previous, target, true));
                    }
                    else
                    {
                        File.Move(source, target);
                        undo.Push(() => File.Delete(target));
                    }
                }
            }
            launch(Path.Combine(Destination, Executable));
        }
        catch
        {
            List<Exception> errors = [];
            while (undo.TryPop(out var restore))
                try { restore(); }
                catch (Exception ex) { errors.Add(ex); }
            if (errors.Count != 0) throw new AggregateException(errors);
            throw;
        }
    }

    public void Dispose()
    {
        if (_handedOff) return;
        try { Directory.Delete(work, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
    }
}
