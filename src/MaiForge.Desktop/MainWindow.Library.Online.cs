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
        private LibraryEntry[] _onlineItems = [];
        private int _onlinePage;
        private string? _onlineStatus;
        private string _onlineSearch = "";
        private CancellationTokenSource? _remote;
        private bool _remoteBusy => _remote != null;
        private LibraryEntry? LocalCopy(LibraryEntry item) => Index.Items.FirstOrDefault(x => x.Source == item.Source && !x.Missing);

        private void CancelRemote()
        {
            _remote?.Cancel();
            _remote = null;
            _onlineStatus = Tr("已取消");
            if (Online && _session != null) Refresh();
        }

        private void SearchOnline(int page)
        {
            if (_session == null || !Online) return;
            if (page == 0) _onlineSearch = _search.Text?.Trim() ?? "";
            _onlinePage = page;
            _selected = _level = null;
            _onlineItems = [];
            _onlineStatus = Tr("正在搜索…");
            _results.Offset = default;
            Remote(async token =>
            {
                var result = await _owner.ReferenceLibrary.Search(_onlineSearch, page, token);
                token.ThrowIfCancellationRequested();
                _onlineItems = result;
                _onlineStatus = null;
            });
        }

        private async void Remote(Func<CancellationToken, Task> operation)
        {
            if (_session == null) return;
            _remote?.Cancel();
            using var remote = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
            _remote = remote;
            Refresh();
            try { await operation(remote.Token); }
            catch (OperationCanceledException) when (remote.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (_remote != remote) return;
                _onlineStatus = ex.Message;
                _owner.Error(ex.Message);
            }
            finally
            {
                if (_remote == remote) { _remote = null; Refresh(); }
            }
        }

        private async Task ChooseReferenceRoot()
        {
            var root = await _owner.ChooseFolder(Tr("参考谱面目录"), Index.ReferenceRoot);
            if (root != null) await Catalog.Update(index => index with { ReferenceRoot = root });
        }

        private void ReferenceAction(LibraryEntry item)
        {
            if (_remoteBusy || item.Source is not Guid id) return;
            if (LocalCopy(item) is { } local) { Reveal(local.File); return; }
            _owner.Run(async () =>
            {
                if (Index.ReferenceRoot == null) await ChooseReferenceRoot();
                if (Index.ReferenceRoot is not { } folder) return;
                _owner.Info(Tr("正在下载参考谱面…"));
                Remote(async token =>
                {
                    string file = await Task.Run(() => _owner.ReferenceLibrary.Download(id, folder, token), token);
                    await Catalog.Update(index => index.Add(file, source: id));
                    if (token.IsCancellationRequested) return;
                    _owner.Info(Tr("已加入本地曲库") + "   ·   " + file);
                });
            });
        }
    }
}
