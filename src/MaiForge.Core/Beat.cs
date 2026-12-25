// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;

namespace MaiForge.Core;

/// <summary>Exact position in quarter notes. The default value is zero.</summary>
public readonly record struct Beat : IComparable<Beat>
{
    private readonly BigInteger _denominatorMinusOne;
    public BigInteger Numerator { get; }
    public BigInteger Denominator => _denominatorMinusOne + 1;

    public Beat(BigInteger numerator, BigInteger denominator)
    {
        if (denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(denominator));
        var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
        Numerator = numerator / gcd;
        _denominatorMinusOne = denominator / gcd - 1;
    }

    public static Beat operator +(Beat a, Beat b) =>
        new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);

    public static Beat operator -(Beat a, Beat b) =>
        new(a.Numerator * b.Denominator - b.Numerator * a.Denominator, a.Denominator * b.Denominator);

    public static Beat FromInterval(decimal seconds, decimal bpm)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bpm);
        static (BigInteger Mantissa, int Scale) Parts(decimal value)
        {
            var bits = decimal.GetBits(value);
            var mantissa = ((BigInteger)(uint)bits[2] << 64) + ((BigInteger)(uint)bits[1] << 32) + (uint)bits[0];
            return (mantissa, (bits[3] >> 16) & 255);
        }
        var s = Parts(seconds);
        var b = Parts(bpm);
        return new Beat(s.Mantissa * b.Mantissa, 60 * BigInteger.Pow(10, s.Scale + b.Scale));
    }

    public int CompareTo(Beat other) =>
        (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

    public decimal ToDecimal()
    {
        // Convert only at the playback boundary, even after many different subdivisions.
        var whole = BigInteger.DivRem(Numerator, Denominator, out var remainder);
        const decimal scale = 1000000000000000000000000m;
        return (decimal)whole + (decimal)(remainder * (BigInteger)scale / Denominator) / scale;
    }

    public override string ToString() => Denominator.IsOne ? Numerator.ToString() : $"{Numerator}/{Denominator}";
}
