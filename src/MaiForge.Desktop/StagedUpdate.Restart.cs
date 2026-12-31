// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

internal sealed partial class StagedUpdate
{
    private static string Helper => Mac ? "MaiForge.Update" : "MaiForge.Update.exe";
    private string Id => Path.GetFileName(Work)[Prefix.Length..];

    // A running single-file .NET host can still load assemblies from its original
    // path. Run a private copy of the current host and wait for the editor to exit.
    internal async Task HandOff()
    {
        string copy = Path.Combine(Work, Helper);
        await Task.Run(() => File.Copy(Environment.ProcessPath!, copy));
        using var child = Process.Start(new ProcessStartInfo(copy)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Parent,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--apply-update", Environment.ProcessId.ToString(), version }
        }) ?? throw new IOException(Tr("无法启动更新程序。"));
        try
        {
            if (await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)) != "READY")
                throw new IOException(Tr("无法启动更新程序。"));
            await child.StandardInput.WriteLineAsync("INSTALL");
            _handedOff = true;
        }
        finally { child.StandardInput.Close(); }
    }

    internal static bool RunHelper(string[] args)
    {
        if (args is not ["--apply-update", var id, var version]) return false;
        var work = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var name = Path.GetFileName(work);
        if (Path.GetFileName(Environment.ProcessPath) != Helper || !name.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[Prefix.Length..], "N", out _) || !int.TryParse(id, out var pid) ||
            !Version.TryParse(version, out var next) || next <= AppUpdates.Current || next.Build < 0 || next.ToString(3) != version ||
            !Console.IsInputRedirected || !Console.IsOutputRedirected) return true;

        var stage = new StagedUpdate(work, version);
        try
        {
            using var editor = Process.GetProcessById(pid);
            string target = Path.Combine(stage.Destination, stage.Executable);
            if (!File.Exists(target) || (File.GetAttributes(work) & FileAttributes.ReparsePoint) != 0) return true;
            stage.ValidatePayload();
            // A modified application bundle can contain user files. Do not replace it in place.
            if (Mac && !VerifyBundle(stage.Destination)) return true;
            Console.WriteLine("READY");
            if (Console.ReadLine() != "INSTALL" || !editor.WaitForExit(90000)) return true;
            void Start(string path, string result)
            {
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    WorkingDirectory = stage.Parent, UseShellExecute = false,
                    ArgumentList = { result, stage.Id, Environment.ProcessId.ToString() }
                }) ?? throw new IOException();
                // A process handle alone does not mean that the new runtime can start.
                if (result == "--updated" && process.WaitForExit(2500) && process.ExitCode != 0)
                    throw new IOException();
            }
            try { stage.ReplaceAndLaunch(path => Start(path, "--updated")); }
            catch (Exception ex) when (ex is not AggregateException) { Start(target, "--update-failed"); }
            if (Directory.Exists(stage.Backup)) Directory.Delete(stage.Backup, true);
            if (Directory.Exists(stage.Payload)) Directory.Delete(stage.Payload, true);
        }
        catch (Exception ex)
        {
            // Never remove a backup after an incomplete rollback.
            try { File.WriteAllText(Path.Combine(work, "update-error.log"), ex.ToString()); }
            catch (Exception) { Trace.TraceError(ex.Message); }
        }
        return true;
    }

    internal static bool Failed { get; private set; }

    internal static void FinishRestart(string[] args)
    {
        if (args is not ["--updated" or "--update-failed", var id, var parent] ||
            !Guid.TryParseExact(id, "N", out _) || !int.TryParse(parent, out var pid) || Installation is not { } root) return;
        Failed = args[0] == "--update-failed";
        _ = Task.Run(() =>
        {
            try
            {
                try
                {
                    using var helper = Process.GetProcessById(pid);
                    if (!helper.WaitForExit(20000)) return;
                }
                catch (ArgumentException) { /* The helper already exited. */ }
                string work = Path.Combine(root, Prefix + id);
                if ((File.GetAttributes(work) & FileAttributes.ReparsePoint) != 0) return;
                File.Delete(Path.Combine(work, Helper));
                Directory.Delete(work, false);
            }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        });
    }
}
