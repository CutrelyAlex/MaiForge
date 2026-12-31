// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;
using System.Text.Json;
using SkiaSharp;

namespace MaiForge.Desktop;

// Optional local artwork only. No runtime dependency on a viewer or its executables.
internal static class OverlayAssets
{
    private static readonly Lazy<string?> LocalEditor = new(() =>
    {
        try
        {
            var path = Path.Combine(LocalMedia.Root, "alpha-component.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 65536) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("Current", out var current) && current.ValueKind == JsonValueKind.Object &&
                current.TryGetProperty("Root", out var root) && root.ValueKind == JsonValueKind.String &&
                root.GetString() is { } folder && Path.IsPathFullyQualified(folder) &&
                !folder.StartsWith(@"\\") && !folder.StartsWith("//"))
                return Path.Combine(folder, "App", "MajdataEdit");
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    });

    public static readonly string[] Sprites = ["judge_text_cperfect", "judge_text_break", "just_str_l",
        "just_str_r", "just_curv_l", "just_curv_r", "just_wifi_u", "just_wifi_d"];

    public static void LoadJudgements(Dictionary<string, SKImage> skin, bool classic)
    {
        if (LocalEditor.Value is not { } root) return;
        foreach (var sprite in Sprites)
        {
            if (skin.ContainsKey(sprite)) continue;
            var file = sprite == "judge_text_cperfect" ? "judge_text_cPerfect" : sprite;
            string path = Path.Combine(root, "Skin", classic ? "sd" : "dx", file + ".png");
            try
            {
                if (!File.Exists(path)) continue;
                using var bitmap = SKBitmap.Decode(path);
                if (bitmap == null) continue;
                bitmap.SetImmutable();
                skin[sprite] = SKImage.FromBitmap(bitmap);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static readonly Lazy<SKTypeface> Default = new(() =>
    {
        string? installed = CoverRenderer.Fonts.Value.FirstOrDefault(f => f.Contains("Rodin", StringComparison.OrdinalIgnoreCase));
        if (installed != null && SKTypeface.FromFamilyName(installed, SKFontStyle.Bold) is { } face) return face;
        foreach (string? dir in new[] { LocalMedia.Root, LocalEditor.Value })
        {
            if (dir == null) continue;
            string path = Path.Combine(dir, "Fonts", "FOT-NewRodin Pro EB.otf");
            try
            {
                if (File.Exists(path) && SKTypeface.FromFile(path) is { } local) return local;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return SKTypeface.FromFamilyName(OperatingSystem.IsMacOS() ? "Helvetica Neue" : "Arial Black", SKFontStyle.Bold)
            ?? SKTypeface.Default;
    });

    private static readonly ConditionalWeakTable<string, SKTypeface> Faces = new();
    public static SKTypeface Font(VideoLayers layers) => layers.Font.Length == 0 ? Default.Value :
        Faces.GetValue(layers.Font, static family => SKTypeface.FromFamilyName(family) ?? Default.Value);
}
