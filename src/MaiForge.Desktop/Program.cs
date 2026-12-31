// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;

namespace MaiForge.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (StagedUpdate.RunHelper(args)) return;
        StagedUpdate.FinishRestart(args);
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}
