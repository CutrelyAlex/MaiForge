// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai.Alpha;

// FAKE is read in source order, including commands between two notes in a single slot.
internal sealed class AlphaFakeState
{
    private readonly Dictionary<string,(bool Enabled, AlphaEvent Source)> _states = new(StringComparer.OrdinalIgnoreCase);

    public void Apply(AlphaEvent e)
    {
        foreach (var (target, raw) in AlphaArguments.Targets(e.Value))
        {
            var value = AlphaCommandGrammar.Unwrap(raw);
            if (value.Equals("NULL", StringComparison.OrdinalIgnoreCase)) _states.Remove(target);
            else if (value is "1" or "0") _states[target] = (value == "1", e);
            else if (bool.TryParse(value, out bool enabled)) _states[target] = (enabled, e);
        }
    }

    public (bool Enabled, AlphaEvent? Source) Resolve(string target, bool broken, bool each)
    {
        if (broken && _states.TryGetValue("break", out var b)) return b;
        if (each && _states.TryGetValue("each", out var pair)) return pair;
        return _states.TryGetValue(target, out var typed) ? typed : _states.GetValueOrDefault("");
    }
}
