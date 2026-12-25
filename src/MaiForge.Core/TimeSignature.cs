// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

/// <summary>Project meter. Simai time and BPM always use quarter notes.</summary>
public readonly record struct TimeSignature(int Numerator, int Denominator)
{
    public static TimeSignature CommonTime => new(4, 4);

    public bool IsValid() => Numerator is >= 1 and <= 32 && Denominator is 1 or 2 or 4 or 8 or 16 or 32;
    public Beat AtPulse(long pulse) => new(4L * pulse, Denominator);
    public bool FitsBar(int division) => division > 0 && Numerator * division % Denominator == 0;

    public (long Bar, decimal Pulse) Locate(decimal quarterNotes)
    {
        // Remove the floating point error of a seconds -> beat round trip at a bar boundary.
        decimal pulses = Math.Round(Math.Max(0, quarterNotes) * Denominator / 4, 3);
        return ((long)Math.Floor(pulses / Numerator) + 1, pulses % Numerator + 1);
    }

    public override string ToString() => $"{Numerator}/{Denominator}";
}
