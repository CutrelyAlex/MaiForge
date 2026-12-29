// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Xml.Linq;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal enum BeatEngine { Small, Final, Signal }

internal sealed record BeatModel(string Id, ComponentPackage Package)
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    public static readonly BeatModel Final = Read("final0"), Small = Read("small0");
    public static BeatModel? For(BeatEngine engine) => engine switch
    {
        BeatEngine.Final => Final, BeatEngine.Small => Small, _ => null
    };

    private static BeatModel Read(string id)
    {
        using var stream = typeof(BeatModel).Assembly.GetManifestResourceStream("MaiForge.BeatThis.xml")!;
        var item = XElement.Load(stream).Elements("model").Single(m => (string?)m.Attribute("id") == id);
        return new(id, new((string)item.Attribute("url")!, (string)item.Attribute("sha256")!,
            (long)item.Attribute("bytes")!, "", id));
    }

    private string Name => $"beat-this-{Id}.onnx";
    public string Managed => Path.Combine(LocalMedia.Root, "Models", Name);
    public string Bundled => Path.Combine(LocalMedia.BeatModels, Name);
    public string? Location => File.Exists(Managed) ? Managed : File.Exists(Bundled) ? Bundled : null;

    // Do not pass unverified model bytes or a file that can change after verification to a native runtime.
    internal byte[] Load(string path, CancellationToken cancel)
    {
        using var file = File.OpenRead(path);
        if (file.Length != Package.Bytes) throw new InvalidDataException(Tr("模型校验失败，请重新安装。"));
        var data = new byte[checked((int)file.Length)];
        file.ReadExactly(data);
        cancel.ThrowIfCancellationRequested();
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(Package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr("模型校验失败，请重新安装。"));
        return data;
    }

    internal async Task Install(IProgress<InstallProgress> progress, CancellationToken cancel, HttpClient? client = null)
    {
        string target = Managed;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string part = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await new ComponentInstaller(client ?? Client, Package).Download(part, progress, cancel);
            cancel.ThrowIfCancellationRequested();
            File.Move(part, target, true);
        }
        finally { File.Delete(part); }
    }
}
