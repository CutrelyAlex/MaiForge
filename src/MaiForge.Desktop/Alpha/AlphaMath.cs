// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;

namespace MaiForge.Desktop;

internal static class AlphaMath
{
    public const float Deg2Rad = MathF.PI / 180;
    public const float Rad2Deg = 180 / MathF.PI;
    public static float Repeat(float x, float period) => x - MathF.Floor(x / period) * period;
    public static int CeilToInt(float x) => (int)MathF.Ceiling(x);
    public static float DeltaAngle(float from, float to) => Repeat(to - from + 180, 360) - 180;
    public static float SignedAngle(Vector3 a, Vector3 b) =>
        MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector3.Dot(a, b)) * Rad2Deg;
}
