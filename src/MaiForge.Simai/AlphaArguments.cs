// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai;

public static class AlphaArguments
{
    internal static bool Balanced(string value)
    {
        bool quote = false;
        int depth = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (quote && c == '\\') { i++; continue; }
            if (c == '"') quote = !quote;
            if (quote) continue;
            if (c == '(') depth++;
            if (c == ')' && --depth < 0) return false;
        }
        return depth == 0 && !quote;
    }

    public static string[] Split(string value)
    {
        if (value.StartsWith('(') && value.EndsWith(')') && Balanced(value[1..^1])) value = value[1..^1];
        if (!Alpha.AlphaCommandGrammar.TrySplitValues(value, out var parts))
            throw new FormatException(value);
        return [.. parts];
    }

    public static IEnumerable<(string Target, string Value)> Targets(string value)
    {
        if (!value.Contains('=')) { yield return ("", value); yield break; }
        foreach (var item in Split(value))
        {
            int split = item.IndexOf('=');
            if (split > 0) yield return (item[..split].Trim().ToLowerInvariant(), item[(split + 1)..].Trim());
        }
    }

    public static string Target(SimaiNote note) => note.Kind switch
    {
        SimaiNoteKind.Slide or SimaiNoteKind.Wifi => "star",
        SimaiNoteKind.TouchHold => "touchhold",
        SimaiNoteKind.Touch => "touch",
        SimaiNoteKind.Hold => "hold",
        _ => note.Token.Contains('$') ? "star" : "tap"
    };

    public static double Seconds(string value, decimal bpm, double fallback = 0)
    {
        return Alpha.AlphaCommandGrammar.TryParseDuration(value, (float)bpm, out float duration) ? duration : fallback;
    }
}
