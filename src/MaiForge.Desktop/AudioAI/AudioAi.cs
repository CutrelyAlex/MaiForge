// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml.Linq;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal enum AudioModel { Demucs, Dettato }

internal sealed partial class AudioAi
{
    private static Stream Resource(string ext) =>
        typeof(AudioAi).Assembly.GetManifestResourceStream("MaiForge.AudioAI." + ext)!;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly string Platform = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? "win-x64" : OperatingSystem.IsMacOS() ? RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? "osx-arm64" : "osx-x64" : "";
    private readonly string _root, _runtime, _python, _pythonVersion;
    private readonly bool _external;
    private readonly ComponentPackage[] _wheels;
    private readonly ComponentPackage? _cuda;
    internal readonly Dictionary<AudioModel, ComponentPackage[]> Models = [];

    internal AudioAi(string? root = null, string? python = null)
    {
        _root = root ?? Path.Combine(LocalMedia.Root, "AudioAI");
        _runtime = Path.Combine(_root, "runtime-v1");
        python ??= Environment.GetEnvironmentVariable("MAIFORGE_AI_PYTHON");
        _external = !string.IsNullOrEmpty(python) && Path.IsPathFullyQualified(python);
        _python = _external ? python! : Path.Combine(_runtime, "env",
            OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
        using var xml = Resource("xml");
        var manifest = XElement.Load(xml);
        var runtime = manifest.Element("runtime")!;
        _pythonVersion = (string)runtime.Attribute("python")!;
        static ComponentPackage FileSpec(XElement item, string url) =>
            new(url, (string)item.Attribute("sha256")!, (long)item.Attribute("bytes")!, new Uri(url).Segments[^1], "");
        _wheels = runtime.Elements("wheel").Where(x => (string?)x.Attribute("platform") is "any" ||
                (string?)x.Attribute("platform") == Platform)
            .Select(x => FileSpec(x, (string)x.Attribute("url")!)).ToArray();
        if (!_external && runtime.Element("cuda") is { } cuda && (string?)cuda.Attribute("platform") == Platform)
            _cuda = FileSpec(cuda, (string)cuda.Attribute("url")!);
        foreach (var m in manifest.Elements("model"))
        {
            string url = $"https://huggingface.co/{m.Attribute("repository")!.Value}/resolve/{m.Attribute("revision")!.Value}/";
            Models[Enum.Parse<AudioModel>(m.Attribute("id")!.Value)] = m.Elements("file")
                .Select(f => FileSpec(f, url + f.Attribute("name")!.Value)).ToArray();
        }
    }

    internal bool Supported => _external || Platform.Length > 0;
    private string Stamp => Path.Combine(_runtime, "ready");
    internal bool HasRuntime => File.Exists(_python) && (_external || File.Exists(Stamp));
    private string CudaRoot => Path.Combine(_runtime, "torch-cu128");
    internal bool HasCuda => _cuda != null && File.Exists(Path.Combine(CudaRoot, "torch", "lib", "torch_cuda.dll")) &&
        File.Exists(Path.Combine(CudaRoot, "ready"));
    internal bool OfferCuda => _cuda != null && File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"));
    internal long CudaBytes => _cuda?.Bytes ?? 0;
    internal long RuntimeBytes => _external ? 0 : _wheels.Sum(w => w.Bytes);
    internal long ModelBytes(AudioModel id) => Models[id].Sum(w => w.Bytes);
    internal string Folder(AudioModel id) => Path.Combine(_root, id.ToString());
    internal bool Ready(AudioModel id) => HasRuntime && Models[id].All(m =>
        new FileInfo(Path.Combine(Folder(id), m.Entry)) is { Exists: true } info && info.Length == m.Bytes);

    private sealed class Transfer(Action<InstallProgress> update) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => update(value);
    }

    private FileStream InstallLock()
    {
        Directory.CreateDirectory(_root);
        return new FileStream(Path.Combine(_root, "install.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
    }

    internal async Task InstallCuda(IProgress<string> progress, CancellationToken cancel, HttpClient? client = null)
    {
        if (_cuda == null || !HasRuntime) throw new PlatformNotSupportedException();
        using var lease = InstallLock();
        if (HasCuda) return;
        string candidate = CudaRoot + ".partial", archive = CudaRoot + ".whl";
        Clean(candidate);
        File.Delete(archive);
        try
        {
            var transfer = new Transfer(p => progress.Report(p.Stage switch
            {
                InstallStage.Reconnecting => Tr("正在重连"),
                InstallStage.Verify => Tr("验证组件"),
                _ => $"CUDA  {p.Bytes * 100 / _cuda.Bytes}%"
            }));
            await new ComponentInstaller(client ?? Client, _cuda).Download(archive, transfer, cancel).ConfigureAwait(false);
            progress.Report(Tr("安装运行环境") + "  ·  CUDA");
            // A pure wheel overlay needs no second Python environment or uv cache.
            await ZipFile.ExtractToDirectoryAsync(archive, candidate, cancel).ConfigureAwait(false);
            progress.Report(Tr("验证组件") + "  ·  CUDA");
            await Worker("check-cuda", candidate, _runtime, null, cancel, candidate).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(candidate, "ready"), _cuda.Sha256, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            Clean(CudaRoot);
            Directory.Move(candidate, CudaRoot);
        }
        finally
        {
            Clean(candidate);
            File.Delete(archive);
        }
    }

    internal async Task Install(AudioModel id, IProgress<string> progress, CancellationToken cancel, HttpClient? client = null)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        using var lease = InstallLock();
        string staging = Directory.CreateTempSubdirectory("maiforge-install-").FullName;
        try
        {
            async Task Download(ComponentPackage[] parts, string directory, string label)
            {
                long done = 0, total = parts.Sum(p => p.Bytes);
                foreach (var part in parts)
                {
                    var transfer = new Transfer(p => progress.Report(p.Stage == InstallStage.Reconnecting
                        ? Tr("正在重连") : $"{label}  {(done + p.Bytes) * 100 / total}%"));
                    await new ComponentInstaller(client ?? Client, part)
                        .Download(Path.Combine(directory, part.Entry), transfer, cancel).ConfigureAwait(false);
                    done += part.Bytes;
                }
            }
            if (HasRuntime && !_external)
            {
                progress.Report(Tr("验证组件"));
                try { await Worker("check", staging, staging, null, cancel).ConfigureAwait(false); }
                catch (InvalidDataException)
                {
                    // Make the full download size visible before a retry that would repair the runtime.
                    File.Delete(Stamp);
                    throw;
                }
            }
            if (!HasRuntime && !_external)
            {
                if (File.Exists(Stamp)) File.Delete(Stamp);
                progress.Report(Tr("下载运行环境"));
                await Download(_wheels, staging, Tr("运行环境")).ConfigureAwait(false);
                progress.Report(Tr("安装运行环境"));
                await Bootstrap(staging, cancel).ConfigureAwait(false);
            }
            if (!HasRuntime || _external)
            {
                progress.Report(Tr("验证组件"));
                await Worker("check", staging, staging, null, cancel).ConfigureAwait(false);
                if (!_external) await File.WriteAllTextAsync(Stamp, _pythonVersion, cancel).ConfigureAwait(false);
            }
            // Commit a verified model as a directory on the same volume. Failed transfers keep the previous version.
            string final = Folder(id), candidate = final + ".partial", backup = final + ".old";
            if (Directory.Exists(backup) && !Directory.Exists(final)) Directory.Move(backup, final);
            Clean(candidate);
            Directory.CreateDirectory(candidate);
            try
            {
                await Download(Models[id], candidate, id.ToString()).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                Clean(backup);
                if (Directory.Exists(final)) Directory.Move(final, backup);
                try { Directory.Move(candidate, final); }
                catch
                {
                    if (Directory.Exists(backup)) Directory.Move(backup, final);
                    throw;
                }
                Clean(backup);
            }
            finally { Clean(candidate); }
        }
        finally { Clean(staging); }
    }

    private async Task Bootstrap(string staging, CancellationToken cancel)
    {
        string executable = OperatingSystem.IsWindows() ? "uv.exe" : "uv";
        string uv = Path.Combine(staging, executable);
        var tool = _wheels.Single(p => p.Entry.StartsWith("uv-", StringComparison.Ordinal));
        using (var zip = ZipFile.OpenRead(Path.Combine(staging, tool.Entry)))
            zip.Entries.Single(e => e.Name == executable).ExtractToFile(uv);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(uv, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        // The venv must stay at its creation path. Neither Python nor libraries go on the system PATH.
        string env = Path.Combine(_runtime, "env");
        Clean(env);
        Directory.CreateDirectory(_runtime);
        await Execute(uv, ["venv", "--no-config", "--no-project", "--managed-python", "--python", _pythonVersion, env],
            staging, null, cancel, true).ConfigureAwait(false);
        await Execute(uv, ["pip", "install", "--offline", "--no-config", "--no-deps", "--no-index",
            "--only-binary", ":all:", "--python", _python, .. _wheels.Where(w => w != tool).Select(w => w.Entry)],
            staging, null, cancel, true).ConfigureAwait(false);
    }

    private static void Clean(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
    }

    private async Task Execute(string program, string[] args, string work, Action<string>? output,
        CancellationToken cancel, bool installer = false)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = work, RedirectStandardError = true, RedirectStandardOutput = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        if (installer)
        {
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("UV_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(_runtime, "python");
            start.Environment["UV_CACHE_DIR"] = Path.Combine(work, "cache");
            start.Environment["UV_LINK_MODE"] = "copy";
        }
        using var process = Process.Start(start) ?? throw new IOException(Tr("无法启动音频分析"));
        using var stop = cancel.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                { Trace.TraceWarning(e.Message); }
        });
        var error = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line) output?.Invoke(line);
        await process.WaitForExitAsync().ConfigureAwait(false);
        string message = (await error.ConfigureAwait(false)).Trim();
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            Trace.TraceError(message);
            throw new InvalidDataException(Tr("音频组件运行失败") + "  ·  " +
                (message.Length == 0 ? process.ExitCode.ToString() : message.Split('\n')[^1]));
        }
    }

    private Task Worker(string job, string models, string work, Action<string>? output, CancellationToken cancel,
        string overlay = "", bool forceCpu = false)
    {
        using var reader = new StreamReader(Resource("py"));
        return Execute(_python, ["-I", "-B", "-X", "utf8", "-c", reader.ReadToEnd(), job, models, work,
                overlay, forceCpu ? "cpu" : "auto"],
            work, output, cancel);
    }

    private async Task Verify(AudioModel id, CancellationToken cancel)
    {
        foreach (var package in Models[id])
        {
            using var file = File.OpenRead(Path.Combine(Folder(id), package.Entry));
            if (file.Length != package.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(file, cancel)
                    .ConfigureAwait(false)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Tr("模型校验失败，请重新安装。"));
        }
    }
}
