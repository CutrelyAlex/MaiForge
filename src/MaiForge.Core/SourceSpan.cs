// SPDX-License-Identifier: GPL-3.0-only
namespace MaiForge.Core;

/// <summary>A zero-based range in the source document.</summary>
public readonly record struct SourceSpan(int Start, int Length)
{
    public int End => checked(Start + Length);
}

/// <summary>A one-based source location suitable for diagnostics.</summary>
public readonly record struct SourceLocation(int Line, int Column);
