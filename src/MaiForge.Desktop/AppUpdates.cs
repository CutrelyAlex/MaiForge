// SPDX-License-Identifier: GPL-3.0-only
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed record AppRelease(Version Version, ComponentPackage? Package)
{
    public string Page => $"https://github.com/CutrelyAlex/MaiForge/releases/tag/v{Version}";
}

internal sealed class AppUpdates(HttpClient client)
{
    internal const string Latest = "https://api.github.com/repos/CutrelyAlex/MaiForge/releases/latest";
    internal static readonly AppUpdates Shared = new(new HttpClient(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 2 * 1024 * 1024
    });
    internal static readonly Version Current = Version.Parse(typeof(AppUpdates).Assembly.GetName().Version!.ToString(3));
    internal static string? Platform => (RuntimeInformation.OSArchitecture, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS()) switch
    {
        (Architecture.X64 or Architecture.Arm64, true, _) => "win-x64",
        (Architecture.Arm64, _, true) => "macos-arm64",
        (Architecture.X64, _, true) => "macos-x64",
        _ => null
    };

    private sealed record Release([property: JsonPropertyName("tag_name")] string? Tag,
        bool Draft, bool Prerelease, Asset[]? Assets);
    private sealed record Asset(string? Name, string? State, long Size, string? Digest);

    internal async Task<AppRelease> Check(CancellationToken token, string? platform = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd($"MaiForge/{Current}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<Release>(token);
        if (release is not { Draft: false, Prerelease: false, Tag: ['v', ..] } ||
            !Version.TryParse(release.Tag[1..], out var version) || version.Build < 0 || version.Revision != -1 ||
            release.Tag != $"v{version}")
            throw new InvalidDataException(Tr("无法识别正式版信息。"));
        if (version <= Current) return new(version, null);

        platform ??= Platform;
        var name = $"MaiForge-{version}-{platform}.zip";
        var asset = release.Assets?.FirstOrDefault(a => a.Name == name && a.State == "uploaded");
        if (platform == null || asset == null) return new(version, null);
        if (asset.Size is <= 0 or > 1024L * 1024 * 1024 || asset.Digest is not { Length: 71 } digest ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigit))
            throw new InvalidDataException(Tr("发行包大小或 SHA-256 信息无效，已停止更新。"));

        // Never run a URL from release notes or an arbitrary asset supplied by a response.
        var url = $"https://github.com/CutrelyAlex/MaiForge/releases/download/v{version}/{name}";
        return new(version, new(url, digest[7..], asset.Size, name, version.ToString()));
    }

    internal async Task<StagedUpdate> Prepare(ComponentPackage package, string parent,
        IProgress<InstallProgress> progress, CancellationToken token)
    {
        var stage = StagedUpdate.Create(parent, package.Version);
        try
        {
            string archive = Path.Combine(stage.Work, "package.zip");
            await new ComponentInstaller(client, package).Download(archive, progress, token);
            progress.Report(new(InstallStage.Validate, package.Bytes));
            await Task.Run(() => stage.Unpack(archive, token), token);
            File.Delete(archive);
            token.ThrowIfCancellationRequested();
            return stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }
}
