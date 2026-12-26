// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using MaiForge.Core;

namespace MaiForge.Desktop;

internal static class InterfaceLanguage
{
    internal const string Default = "zh-CN";
    internal static readonly (string Code, string Name)[] Choices =
        [(Default, "简体中文"), ("en-US", "English"), ("ja-JP", "日本語")];

    internal static string Normalize(string? code) =>
        Choices.FirstOrDefault(c => c.Code == code).Code ?? Default;

    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new();
    private static ResourceDictionary? _resources;
    internal static string Current { get; private set; } = Default;

    internal static IReadOnlyDictionary<string, string> Catalog(string code)
    {
        if (!Catalogs.TryGetValue(code, out var entries))
        {
            using var stream = typeof(InterfaceLanguage).Assembly.GetManifestResourceStream($"MaiForge.Locales.{code}.json")
                ?? throw new InvalidOperationException($"Missing locale: {code}");
            entries = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
            Catalogs.Add(code, entries);
        }
        return entries;
    }

    internal static void Apply(string code)
    {
        code = Normalize(code);
        if (Current == code && _resources != null) return;
        var translations = code == Default ? null : Catalog(code);
        var resources = new ResourceDictionary();
        foreach (string source in Catalog("en-US").Keys)
            resources["ui." + source] = translations?.GetValueOrDefault(source) ?? source;

        var dictionaries = Application.Current!.Resources.MergedDictionaries;
        if (_resources == null) dictionaries.Add(resources);
        else dictionaries[dictionaries.IndexOf(_resources)] = resources;
        _resources = resources;
        Messages.UseTranslations(translations);
        Current = code;
    }
}
