// SPDX-License-Identifier: GPL-3.0-only
using static MaiForge.Core.Messages;

namespace MaiForge.Core;

/// <summary>Local settings are never included in the song folder or its exports.</summary>
public sealed record MaiForgeUserSettings
{
    public int SchemaVersion { get; init; } = 1;
    public int UndoLimit { get; init; } = 100;
    public int AutoSaveSeconds { get; init; } = 30;
    public int DeviceOffsetMilliseconds { get; init; }

    public void Validate()
    {
        if (SchemaVersion != 1)
            throw new NotSupportedException(Tr("不支持此版本的用户偏好。"));
        if (UndoLimit is < 1 or > 10000 || AutoSaveSeconds is < 1 or > 3600)
            throw new FormatException(Tr("撤销上限须为 1–10000，自动保存间隔须为 1–3600 秒。"));
    }
}
