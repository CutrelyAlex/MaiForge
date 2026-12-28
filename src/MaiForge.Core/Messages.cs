// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;

namespace MaiForge.Core;

/// <summary>Shared by the parser and the editor. The CLI defaults to the original messages.</summary>
public static class Messages
{
    private static volatile IReadOnlyDictionary<string, string>? _translations;

    public static string Language { get; private set; } = "zh-CN";

    public static void UseTranslations(IReadOnlyDictionary<string, string>? translations, string language = "zh-CN")
    {
        Language = language;
        _translations = translations;
    }

    public static string Tr(string source) => _translations?.GetValueOrDefault(source) ?? source;

    // Translate the template before formatting. Chart data and paths are never used as lookup keys.
    public static string Fmt(FormattableString message) =>
        string.Format(CultureInfo.CurrentCulture, Tr(message.Format), message.GetArguments());
}
