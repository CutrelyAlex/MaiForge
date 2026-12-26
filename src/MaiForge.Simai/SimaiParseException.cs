// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public sealed class SimaiParseException : FormatException
{
    public SimaiParseException(string message, SourceLocation location, int offset = 0)
        : base(Fmt($"第 {location.Line} 行第 {location.Column} 列：{message}"))
    {
        Location = location;
        Reason = message;
        Offset = offset;
    }

    public SourceLocation Location { get; }
    public string Reason { get; }
    public int Offset { get; }
}
