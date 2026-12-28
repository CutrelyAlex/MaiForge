// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Text.Json;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

// The executable is a user-selected local installation, never a chart asset.
internal sealed record AlphaComponent(string Root, string Version, ExportFile Editor, ExportFile View)
{
    private static string Settings => Path.Combine(LocalMedia.Root, "alpha-component.json");
    private sealed record Binding(AlphaComponent? Current, AlphaComponent? Previous);
    private static Binding Read()
    {
        if (OperatingSystem.IsWindows() && File.Exists(Settings))
        {
            try { return JsonSerializer.Deserialize<Binding>(File.ReadAllBytes(Settings)) ?? new(null, null); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
        }
        return new(null, null);
    }

    internal static AlphaComponent? Current => Read().Current;
    internal static AlphaComponent? Previous => Read().Previous;
    internal static AlphaComponent Inspect(string folder)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(Tr("原版 MajdataViewAlpha 仅支持 Windows。"));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string[] candidates = [folder, Path.Combine(folder, "MajdataAlpha"), Path.GetDirectoryName(folder) ?? folder];
        var root = candidates.FirstOrDefault(p => AlphaPlayer.FindEditor(p) != null)
            ?? throw new FileNotFoundException(Tr("请选择包含 App 目录的 MajdataAlpha 完整发行包。"));
        var editor = AlphaPlayer.FindEditor(root)!;
        var view = Path.Combine(root, "App", "MajdataView", "MajdataView.exe");
        var version = FileVersionInfo.GetVersionInfo(editor).ProductVersion?.Split('+')[0] ?? "?";
        return new(root, version, ExportFile.Capture(editor)!, ExportFile.Capture(view)!);
    }

    internal static AlphaComponent Require() => Current ??
        throw new InvalidOperationException(OperatingSystem.IsWindows()
            ? Tr("请在 MaiForge 设置 → 组件中选择 MajdataViewAlpha。") : Tr("原版 MajdataViewAlpha 仅支持 Windows。"));

    internal static AlphaComponent? ForExport(bool alpha, ExportOptions options)
    {
        if (!alpha || options.Edit != null) return null;
        if (options.Video) return Require();
        return options.Kind == ExportKind.Wav && options.Mix != null ? Current : null;
    }

    internal void Verify()
    {
        if (Inspect(Root) != this) throw new IOException(Tr("原版组件已变化，请重新选择目录。"));
    }

    internal static void Select(AlphaComponent? next)
    {
        next?.Verify();
        var old = Read();
        if (next == old.Current) return;
        var previous = old.Current != null && old.Current.Root != next?.Root ? old.Current : old.Previous;
        Directory.CreateDirectory(LocalMedia.Root);
        var temp = Settings + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new Binding(next, previous)));
            File.Move(temp, Settings, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
