// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace MaiForge.Desktop;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            if (window.Screens.Primary is { } screen &&
                (screen.WorkingArea.Width / screen.Scaling < window.Width + 16 ||
                 screen.WorkingArea.Height / screen.Scaling < window.Height + 36))
                window.WindowState = Avalonia.Controls.WindowState.Maximized;
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
