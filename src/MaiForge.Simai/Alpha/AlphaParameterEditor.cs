// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Simai.Alpha;

/// <summary>Build switch targets from the same schemas as the AlphaSimai validator.
/// Keep values with matching roles across forms, including duration and the optional PV switch.</summary>
public static class AlphaParameterEditor
{
    public static AlphaArgumentForm? Match(AlphaCommandDescriptor desc, string[] args, float bpm)
    {
        var kind = AlphaCommandGrammar.ClassifyForm(args[0]);
        return desc.forms.FirstOrDefault(f => f.kind == kind && f.Accepts(args.Length) &&
            args.Select((value, i) => f.slots[i].Matches(value, bpm)).All(valid => valid))
            ?? desc.FormFor(kind, args.Length) ?? desc.FormFor(AlphaArgumentFormKind.Plain, args.Length);
    }

    public static Dictionary<string, string> Modes(AlphaCommandDescriptor desc, string[] args, float bpm)
    {
        Dictionary<string, string> modes = new(StringComparer.OrdinalIgnoreCase);
        if (args.Length == 0) return modes;
        var current = Match(desc, args, bpm);
        bool reset = desc.SupportsDefaultReset && args[0].Equals("Default", StringComparison.OrdinalIgnoreCase);
        if (!reset && (current == null || current.kind == AlphaArgumentFormKind.Plain)) return modes;
        var existing = new List<(AlphaValueKind Kind, string Value)>();
        for (int i = 1; i < args.Length; ++i)
            existing.Add((reset ? AlphaValueKind.Duration : current!.slots[i].kind, args[i]));
        foreach (var (kind, name) in new[]
        {
            (AlphaArgumentFormKind.StateOn, "True"),
            (AlphaArgumentFormKind.StateOff, "False"),
            (AlphaArgumentFormKind.Instant, "Instant")
        })
        {
            int best = -1;
            foreach (var target in desc.forms.Where(f => f.kind == kind))
            {
                var next = new List<string> { name };
                var remaining = new List<(AlphaValueKind Kind, string Value)>(existing);
                int score = 0, count = target.MinimumCount;
                foreach (var slot in target.slots.Skip(1))
                {
                    int index = remaining.FindIndex(pair => pair.Kind == slot.kind && slot.Matches(pair.Value, bpm));
                    if (index >= 0)
                    {
                        next.Add(remaining[index].Value);
                        remaining.RemoveAt(index);
                        score++;
                        count = Math.Max(count, next.Count);
                    }
                    else next.Add(slot.defaultText);
                }
                if (score <= best) continue;
                string result = "(" + string.Join(",", next.Take(count)) + ")";
                if (!AlphaCommandGrammar.TryValidate($"{desc.name}*{result}", bpm, out _)) continue;
                modes[name] = result;
                best = score;
            }
        }
        if (desc.SupportsDefaultReset)
        {
            string? duration = existing.FirstOrDefault(pair => pair.Kind == AlphaValueKind.Duration).Value;
            modes["Default"] = duration == null ? "(Default)" : "(Default," + duration + ")";
        }
        return modes;
    }
}
