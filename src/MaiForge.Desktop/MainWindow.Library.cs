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
    private readonly LibraryCatalog _catalog = new(LocalMedia.Root);
    internal MajdataLibrary ReferenceLibrary { get; init; } = MajdataLibrary.Shared;
    private LibraryPage? _libraryPage;
    private string? _libraryOpenLevel;

    private void WireLibrary()
    {
        LibraryMode.Click += (_, _) => Guard(ShowLibrary);
        Closed += (_, _) =>
        {
            _libraryPage?.CancelDownload();
            _libraryPage?.Stop();
        };
    }

    private void ShowLibrary()
    {
        LibraryMode.IsChecked = true;
        if (LibraryHost.IsVisible) return;
        Pause();
        CancelGesture();
        SetPreview(false);
        Record.IsChecked = EditMode.IsChecked = false;
        LibraryHost.IsVisible = true;
        AudioInfo.IsVisible = false;
        ApplyPanels();
        (_libraryPage ??= new LibraryPage(this)).Start();
    }

    private void HideLibrary()
    {
        if (!LibraryHost.IsVisible) return;
        _libraryPage?.Stop();
        LibraryHost.IsVisible = false;
        LibraryMode.IsChecked = false;
        AudioInfo.IsVisible = true;
        EditMode.IsChecked = true;
        ApplyPanels();
        Info("");
    }

    private async void RememberChart(string file)
    {
        try
        {
            await _catalog.Update(index => index.Add(file, opened: true));
            if (LibraryHost.IsVisible) _libraryPage?.Refresh();
        }
        catch (Exception ex)
        {
            if (LibraryHost.IsVisible) Error(ex.Message);
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private sealed partial class LibraryPage
    {
        private readonly MainWindow _owner;
        private LibraryCatalog Catalog => _owner._catalog;
        private LibraryIndex Index => Catalog.Current;
        private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(15) };
        private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private readonly DispatcherTimer _resize = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private CancellationTokenSource? _session;
        private LibraryQuery _query = new();
        private bool Online => _query.Section == LibrarySection.Online;
        private LibraryEntry[][] _groups = [];
        private string? _selected, _level;
        private int _page, _columns = 1;
        private bool _scanning;
        private int _skipped;
        private int PageSize => Online ? MajdataLibrary.PageSize : Index.List ? 50 : 32;
        private readonly Border _sidebar = new(), _details = new(), _footer = new(), _heading = new(), _actions = new();
        private readonly ScrollViewer _results = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        private readonly Grid _grid = new() { ColumnSpacing = 9 };
        internal void FocusSearch() => _search.Focus();
        private readonly TextBox _search = new() { Height = 34, MaxLength = 240, VerticalContentAlignment = VerticalAlignment.Center };
        private bool Compact => _owner.Bounds.Width < 1220;

        internal LibraryPage(MainWindow owner)
        {
            _owner = owner;
            _covers = new LibraryCovers(owner.ReferenceLibrary);
            _watch.Tick += (_, _) => { if (!_owner._busy && !Online) _ = Scan(false); };
            _searchDelay.Tick += (_, _) =>
            {
                _searchDelay.Stop();
                if (!Online && _query.Search != _search.Text)
                    Filter(_query with { Search = _search.Text ?? "" });
            };
            _resize.Tick += (_, _) => { _resize.Stop(); LayoutPage(); };
            _search.TextChanged += (_, _) =>
            {
                if (Online || _session == null) return;
                _searchDelay.Stop(); _searchDelay.Start();
            };
            _owner.LibraryHost.SizeChanged += (_, _) =>
            {
                if (_session != null) { _resize.Stop(); _resize.Start(); }
            };
            var search = Pair(LineIcon(SearchIcon, Palette.Muted, 15), _search, "Auto,*");
            var header = new Border { Padding = new Thickness(14, 12), BorderBrush = Palette.Line,
                BorderThickness = new Thickness(0, 0, 0, 1), Child = Pair(Pair(_heading, search, "Auto,*"), _actions, "*,Auto") };
            _grid.Children.Add(Surface(_sidebar));
            _grid.Children.Add(At(Surface(Rows("Auto,*,Auto", header, _results, _footer)), 1));
            _grid.Children.Add(At(Surface(_details), 2));
            _owner.LibraryHost.Child = _grid;
            WireQueryMenus();
        }

        internal void Start()
        {
            _session = new();
            if (Online) _query = new();
            _search.Text = _query.Search;
            LayoutPage();
            _watch.Start();
            _owner.Info(_owner._shortcuts.Caption(Shortcut.LibrarySearch, Tr("双击打开制谱    ·    ↑ ↓ 切换曲目") + "    ·    " + Tr("搜索")));
            LoadIndex(_session);
        }

        private async void LoadIndex(CancellationTokenSource session)
        {
            try
            {
                var before = Index;
                var saved = await Catalog.Update(index => index, session.Token);
                if (session != _session) return;
                if (!ReferenceEquals(before, saved)) Refresh();
                await Scan(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (_session == session) _owner.Error(ex.Message); }
        }

        internal void Stop()
        {
            CloseQueryMenu();
            _filterDelay.Stop();
            _watch.Stop(); _resize.Stop(); _searchDelay.Stop();
            _session?.Cancel(); _session?.Dispose(); _session = null;
            SelectMedia(null);
            CancelRemote();
            if (_inspector.Parent is Grid pane) pane.Children.Remove(_inspector);
            _inspector.Content = null;
            _results.Content = _details.Child = null;
            _cards.Clear();
        }

        private void LayoutPage()
        {
            double width = Math.Max(920, _owner.Bounds.Width);
            int left = Compact ? 152 : (int)Math.Clamp(width * .13, 180, 245);
            int right = Compact ? 230 : (int)Math.Clamp(width * .20, 275, 370);
            _grid.ColumnDefinitions = new ColumnDefinitions($"{left},*,{right}");
            _columns = Math.Clamp((int)((width - left - right - 65) / (width >= 1650 ? 245 : 198)), 2, 8);
            Refresh();
        }

        private async Task Scan(bool manual)
        {
            if (_scanning || _session == null) return;
            _scanning = true;
            int previousSkipped = _skipped;
            var session = _session;
            var token = session.Token;
            try
            {
                if (manual) Sidebar();
                var before = Index;
                int skipped = 0;
                var result = await Catalog.Update(index => index.Scan(manual, token, out skipped), token);
                _skipped = skipped;
                if (_session != null && !ReferenceEquals(before, result)) Refresh();
                if (manual && _session == session) _owner.Info(Fmt($"扫描完成，共 {result.Items.Length} 份谱面，跳过 {skipped} 项。"));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (_session == session) _owner.Error(ex.Message); }
            finally
            {
                _scanning = false;
                if (_session != null && (manual || previousSkipped != _skipped || _scanIndicator)) Sidebar();
                if (_session != null && session != _session) _ = Scan(false);
            }
        }

        internal void Refresh(bool firstPage = false)
        {
            if (_session == null) return;
            _filterDelay.Stop();
            _groups = _query.Select(Online ? _onlineItems : Index.Items);
            _page = Math.Clamp(_page, 0, Math.Max(0, (_groups.Length - 1) / PageSize));
            int index = Array.FindIndex(_groups, g => g.Any(v => v.File == _selected));
            if (firstPage)
            {
                _page = 0;
                _results.Offset = default;
                if (index >= PageSize) index = -1;
            }
            if (index < 0)
            {
                _selected = _groups.ElementAtOrDefault(_page * PageSize)?[0].File;
                _level = null;
            }
            else _page = index / PageSize;
            Sidebar();
            Header();
            if (_queryMenu.IsVisible) Dispatcher.UIThread.Post(PositionQueryMenu, DispatcherPriority.Loaded);
            RenderResults();
            Details();
        }

        private void Filter(LibraryQuery query, string? select = null)
        {
            CloseQueryMenu();
            if (Online)
            {
                _remote?.Cancel();
                _remote = null;
                _onlineItems = [];
                _onlinePage = 0;
            }
            _query = query;
            _page = 0;
            _selected = select;
            _level = null;
            if (_search.Text != query.Search) _search.Text = query.Search;
            _results.Offset = default;
            Refresh();
        }

        private void Change(Func<LibraryIndex, LibraryIndex> edit) => _owner.Run(async () =>
        {
            await Catalog.Update(edit);
            Refresh();
        });

        private void Activate(LibraryEntry item)
        {
            if (Online) { ReferenceAction(item); return; }
            if (item.Missing) { AddFile(item); return; }
            var level = item.Level(_level).Id;
            _owner.Run(async () =>
            {
                if (!await _owner.CanLeave()) return;
                _owner._libraryOpenLevel = level;
                try { await _owner.ImportProject(item.File); }
                finally { _owner._libraryOpenLevel = null; }
            });
        }

        internal void Keys(KeyEventArgs e)
        {
            if (_queryMenu.IsVisible)
            {
                if (e.Key == Key.Escape) { CloseQueryMenu(); e.Handled = true; return; }
                if (_queryMenu.IsKeyboardFocusWithin) return;
            }
            var command = _owner._shortcuts.Resolve(e, ShortcutScope.Library);
            if (InTextBox(_owner.WorkspaceFocus()) && !TextShortcut(e, command)) command = Shortcut.None;
            if (command == Shortcut.LibrarySearch) { _search.Focus(); _search.SelectAll(); }
            else if (command == Shortcut.New) _owner.Run(_owner.NewSong);
            else if (command == Shortcut.Open) _owner.Run(_owner.Open);
            else if (command is Shortcut.Save or Shortcut.SaveAs)
                _owner.Run(() => _owner.SaveProject(command == Shortcut.SaveAs));
            else if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(_search.Text)) _search.Text = "";
                else _owner.SetPreview(false);
            }
            else if (e.Key == Key.Enter && _search.IsFocused && Online) SearchOnline(0);
            else if (e.Source is ComboBox or Button || _search.IsFocused && e.Key != Key.Enter) return;
            else if (e.Key == Key.Enter && Selected is { } item) Activate(item);
            else if (_groups.Length > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                int step = Index.List ? 1 : _columns;
                int delta = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -step, _ => step };
                int pos = Math.Clamp(Array.IndexOf(_groups, SelectedGroup) + delta, 0, _groups.Length - 1);
                if (_page != pos / PageSize) { _page = pos / PageSize; RenderResults(); }
                Select(_groups[pos][0]);
                if (_cards.TryGetValue(_groups[pos][0].Group, out var card)) card.BringIntoView();
            }
            else return;
            e.Handled = true;
        }

        private LibraryEntry[] SelectedGroup => _groups.FirstOrDefault(g => g.Any(v => v.File == _selected)) ?? [];
        private LibraryEntry? Selected => SelectedGroup.FirstOrDefault(v => v.File == _selected);
    }
}
