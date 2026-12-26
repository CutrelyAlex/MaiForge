// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using MaiForge.Core;
using static MaiForge.Core.Messages;

namespace MaiForge.Simai;

/// <summary>Reads a small subset of Simai headers for preview. Does not parse or rewrite notes.</summary>
public static class SimaiMetadataReader
{
    public static async Task<ChartMetadata> ReadAsync(TextReader input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        string? title = null;
        string? artist = null;
        decimal? firstBeat = null;
        var lineNumber = 0;

        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            lineNumber++;
            var separator = line.IndexOf('=');
            if (separator < 0 || !line.TrimStart().StartsWith('&'))
                continue;

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length == 0)
                continue;

            switch (key)
            {
                case "&title":
                    title = value;
                    break;
                case "&artist":
                    artist = value;
                    break;
                case "&first":
                    const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
                    if (!decimal.TryParse(value, styles, CultureInfo.InvariantCulture, out var offset))
                        throw new FormatException(Fmt($"第 {lineNumber} 行的 &first 应为以秒为单位的数字。"));

                    firstBeat = offset;
                    break;
            }
        }

        if (title is null && artist is null && firstBeat is null)
            throw new FormatException(Tr("未找到可预览的 &title、&artist 或 &first 字段。"));

        return new ChartMetadata(title, artist, firstBeat);
    }
}
