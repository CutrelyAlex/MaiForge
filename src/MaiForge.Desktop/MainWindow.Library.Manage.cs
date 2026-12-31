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
        private LibraryEntry? _removed;

        private void AddFile(LibraryEntry? replace) => _owner.Run(async () =>
        {
            var file = await _owner.ChooseFile(replace == null ? Tr("添加谱面") : Tr("重新定位"), [".txt", ".zip", ".adx"]);
            if (file == null) return;
            bool merge = replace != null && !LibraryIndex.Paths.Equals(replace.File, file) && Index.Find(file) != null;
            if (merge && await _owner.Dialog(Tr("合并曲库记录"), [Label(replace!.File), Label(file),
                Label(Tr("新路径已在曲库中。合并后沿用原记录的分类，保留两者的置顶状态。源文件不变。"))],
                Tr("合并"), Tr("取消")) != 1) return;
            string? category = replace == null && _query.Section == LibrarySection.Category ? _query.Scope : null;
            await Catalog.Update(index =>
            {
                var next = index.Add(file, replace: replace?.File, merge: merge);
                return category == null ? next : next.Edit(file, e => e with { Category = category });
            });
            Reveal(file);
        });

        private void Reveal(string file)
        {
            Filter(new(), file);
            if (Index.Find(file) is { } item)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_cards.TryGetValue(item.Group, out var card)) card.BringIntoView();
                }, DispatcherPriority.Loaded);
            }
        }

        private void RemoveFile(LibraryEntry item) => _owner.Run(async () =>
        {
            if (await _owner.Dialog(Tr("从曲库移除"), [Label(item.File), Label(Tr("只移除路径，保留源文件。自动扫描会跳过此路径。"))],
                Tr("移除"), Tr("取消")) != 1) return;
            // Query results can contain only the matching difficulties. Undo needs the full entry.
            LibraryEntry? removed = null;
            await Catalog.Update(index =>
            {
                removed = index.Find(item.File);
                return index.Remove(item.File);
            });
            _removed = removed;
            Refresh();
        });

        private void UndoRemove() => _owner.Run(async () =>
        {
            if (_removed is not { } item) return;
            await Catalog.Update(index => index.Find(item.File) == null ? index.Put(item) : index);
            _removed = null;
            Reveal(item.File);
        });

        private void NewCategory(LibraryEntry? assign) => _owner.Run(async () =>
        {
            var name = new TextBox { MaxLength = 40, PlaceholderText = Tr("分类名称") };
            if (await _owner.Dialog(Tr("新增分类"), [name], Tr("添加"), Tr("取消")) != 1) return;
            string text = name.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            await Catalog.Update(index =>
            {
                var category = index.Categories.FirstOrDefault(x => x.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? text;
                var next = index with { Categories = index.Categories.Append(category).Distinct().ToArray() };
                return assign == null ? next : next.Edit(assign.File, e => e with { Category = category });
            });
            Refresh();
        });

        private void RemoveCategory() => _owner.Run(async () =>
        {
            string? category = _query.Scope;
            if (category == null || await _owner.Dialog(Tr("移除分类"), [Label(category), Label(Tr("保留分类中的所有谱面。"))],
                Tr("移除"), Tr("取消")) != 1) return;
            await Catalog.Update(index => index with
            {
                Categories = index.Categories.Where(x => x != category).ToArray(),
                Items = index.Items.Select(x => x.Category == category ? x with { Category = null } : x).ToArray()
            });
            Filter(new());
        });

        private async Task AddFolder()
        {
            var path = await _owner.ChooseFolder(Tr("添加扫描文件夹"));
            if (path == null) return;
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            await Catalog.Update(index => index with
            {
                Folders = index.Folders.Append(new LibraryFolder(path)).DistinctBy(x => x.Path, LibraryIndex.Paths).ToArray()
            });
            Filter(new(LibrarySection.Folder, path));
            await Scan(true);
        }

        private async Task ManageFolders()
        {
            var folders = Index.Folders.ToList();
            var rows = new StackPanel { Spacing = 9 };
            void Show()
            {
                rows.Children.Clear();
                rows.Children.Add(Label(Tr("自动扫描会在打开曲库时查找新谱面。移除文件夹只停止扫描，保留已入库的谱面。")));
                foreach (var folder in folders.ToArray())
                {
                    var auto = new CheckBox { IsChecked = folder.Automatic, Content = Tr("自动扫描") };
                    auto.IsCheckedChanged += (_, _) =>
                    {
                        int pos = folders.FindIndex(x => x.Path == folder.Path);
                        if (pos >= 0) folders[pos] = folder with { Automatic = auto.IsChecked == true };
                    };
                    var remove = Icon(Remove, Tr("停止扫描"), () => { folders.RemoveAll(x => x.Path == folder.Path); Show(); });
                    rows.Children.Add(Pair(Label(folder.Path), Inline(auto, remove), "*,Auto"));
                }
            }
            Show();
            int result = await _owner.Sheet(Tr("扫描管理"), rows, [Tr("应用"), Tr("添加文件夹"), Tr("取消")], 670);
            if (result is not (1 or 2)) return;
            await Catalog.Update(index => index with { Folders = folders.ToArray() });
            if (_query.Section == LibrarySection.Folder && !folders.Any(x => x.Path == _query.Scope)) Filter(new());
            else Refresh();
            if (result == 2) await AddFolder();
            else await Scan(false);
        }
    }
}
