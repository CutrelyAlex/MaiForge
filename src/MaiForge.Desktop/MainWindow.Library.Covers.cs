// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MaiForge.Simai;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class LibraryPage
    {
        private readonly LibraryCovers _covers;
        private Control Jacket(LibraryEntry item)
        {
            var target = new Image { Stretch = Stretch.UniformToFill, Opacity = item.Missing ? .32 : 1 };
            var layer = new Grid { Background = Palette.Input };
            layer.Children.Add(LineIcon(MusicIcon, item.Missing ? Palette.Danger : Palette.Muted, 24));
            layer.Children.Add(target);
            bool online = Online;
            CancellationTokenSource? loading = null;
            target.AttachedToVisualTree += async (_, _) =>
            {
                if (_session == null) return;
                var source = loading = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
                var token = source.Token;
                try
                {
                    var bitmap = await Task.Run(() => _covers.Load(item, online, token), token);
                    if (token.IsCancellationRequested) bitmap?.Dispose();
                    else target.Source = bitmap;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            };
            target.DetachedFromVisualTree += (_, _) =>
            {
                loading?.Cancel(); loading?.Dispose(); loading = null;
                var bitmap = target.Source;
                target.Source = null;
                (bitmap as IDisposable)?.Dispose();
            };
            return layer;
        }
    }
}
