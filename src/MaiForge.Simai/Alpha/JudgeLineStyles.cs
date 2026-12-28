// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Jian04/MajdataViewAlpha v0.6.2, Assets/MajdataCore/JudgeLineStyles.cs
// MaiForge changes: namespace, nullable context and host-independent diagnostics.
#nullable disable warnings
using System;
using System.Globalization;

namespace MaiForge.Simai.Alpha
{
    public static class JudgeLineStyles
    {
        public static readonly int[] Available = { 0, 1, 2, 3 };
        public static bool TryParse(string text, out int style)
        {
            if (string.Equals(text.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            { style = 0; return true; }
            // Reserve positive IDs for additional styles without changing the chart format.
            return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out style)
                && style >= 0 && style <= 65535;
        }
        public static int Supported(int style) => Array.IndexOf(Available, style) >= 0 ? style : 1;
    }
}
