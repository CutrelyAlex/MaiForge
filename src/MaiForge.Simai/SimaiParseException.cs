// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;

namespace MaiForge.Simai;

public sealed class SimaiParseException : FormatException
{
    public SimaiParseException(string message, SourceLocation location)
        : base($"第 {location.Line} 行第 {location.Column} 列：{message}")
    {
        Location = location;
    }

    public SourceLocation Location { get; }
}
