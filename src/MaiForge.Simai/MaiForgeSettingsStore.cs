// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

public static class MaiForgeSettingsStore
{
    public static async Task<MaiForgeUserSettings> LoadAsync(string path, CancellationToken token = default)
    {
        var bytes = await VerifiedFile.ReadOptionalAsync(path, token).ConfigureAwait(false);
        var settings = bytes is null ? new MaiForgeUserSettings()
            : JsonSerializer.Deserialize<MaiForgeUserSettings>(bytes, VerifiedFile.Json)
                ?? throw new FormatException(Tr("用户设置为空。"));
        settings.Validate();
        return settings;
    }

    public static async Task SaveAsync(string path, MaiForgeUserSettings settings, CancellationToken token = default)
    {
        settings.Validate();
        var previous = await VerifiedFile.ReadOptionalAsync(path, token).ConfigureAwait(false);
        await VerifiedFile.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(settings, VerifiedFile.Json),
            previous, token, backup: true).ConfigureAwait(false);
    }
}
