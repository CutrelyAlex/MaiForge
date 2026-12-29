// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private string? _lastDirectory;
    private readonly Func<PickerOptions, Task<string?>> _showPicker;

    private async Task<string?> ShowNativePicker(PickerOptions options)
    {
        using IStorageItem? selection = options switch
        {
            FilePickerOpenOptions open when StorageProvider.CanOpen =>
                (await StorageProvider.OpenFilePickerAsync(open)).FirstOrDefault(),
            FolderPickerOpenOptions folder when StorageProvider.CanPickFolder =>
                (await StorageProvider.OpenFolderPickerAsync(folder)).FirstOrDefault(),
            FilePickerSaveOptions save when StorageProvider.CanSave =>
                await StorageProvider.SaveFilePickerAsync(save),
            _ => throw new IOException(Tr("无法打开系统文件对话框。"))
        };
        if (selection == null) return null;
        return selection.TryGetLocalPath() ?? throw new IOException(Tr("请选择可在本机访问的文件或文件夹。"));
    }

    private async Task<string?> PickPath(PickerOptions options, string? preferred = null)
    {
        // An old network or removable drive can take a long time to respond.
        string?[] candidates = [preferred, _lastDirectory, _session?.RootDirectory];
        var start = await Task.Run(() => candidates.Distinct().FirstOrDefault(Directory.Exists));
        using var folder = start == null ? null : await StorageProvider.TryGetFolderFromPathAsync(start);
        options.SuggestedStartLocation = folder;
        var path = await _showPicker(options);
        if (path != null)
            _lastDirectory = options is FolderPickerOpenOptions ? path : Path.GetDirectoryName(path);
        return path;
    }

    private async Task<string?> ChooseFile(string title, string[] extensions)
    {
        var filter = new FilePickerFileType(Tr("支持的文件")) { Patterns = extensions.Select(e => "*" + e).ToArray() };
        var path = await PickPath(new FilePickerOpenOptions
        {
            Title = title, FileTypeFilter = [filter], AllowMultiple = false
        });
        if (path != null && !extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new IOException(Tr("请选择支持的文件格式。"));
        return path;
    }

    private Task<string?> ChooseFolder(string title, string? preferred = null) =>
        PickPath(new FolderPickerOpenOptions { Title = title, AllowMultiple = false }, preferred);

    private async Task<string?> ChooseOutput(string name, string? preferred)
    {
        string ext = Path.GetExtension(name);
        var filter = new FilePickerFileType(ext[1..].ToUpperInvariant() + Tr(" 文件")) { Patterns = ["*" + ext] };
        var path = await PickPath(new FilePickerSaveOptions
        {
            Title = Tr("选择导出位置"), SuggestedFileName = name, DefaultExtension = ext[1..],
            FileTypeChoices = [filter], ShowOverwritePrompt = false
        }, preferred);
        if (path == null) return null;
        if (!path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) path += ext;
        if (Directory.Exists(path)) throw new IOException(Tr("输出路径已被文件夹占用。") + " " + path);
        return path;
    }

    private async Task<string?> ChooseDestinationFolder(string title, string? preferred = null, bool export = false)
    {
        var directory = await ChooseFolder(title, preferred);
        if (directory == null) return null;
        if (export && File.Exists(Path.Combine(directory, "maidata.txt"))) return directory;
        if (!Directory.EnumerateFileSystemEntries(directory).Any() && Directory.GetParent(directory) != null)
            return directory;
        var name = new TextBox { Text = SafeName() };
        var hint = Label(Tr("请为新建的子文件夹命名，原目录中的文件会保留。"));
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(Label(directory));
        stack.Children.Add(name);
        stack.Children.Add(hint);
        string? target = null;
        bool Validate(int choice)
        {
            if (choice != 1) return true;
            var leaf = (name.Text ?? "").Trim();
            if (leaf is "" or "." or ".." || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || leaf.EndsWith('.'))
            { hint.Text = Tr("请填写有效的文件夹名。"); return false; }
            target = Path.Combine(directory, leaf);
            if (!File.Exists(target) && (export || !Directory.Exists(target))) return true;
            hint.Text = Tr("同名文件或目录已存在。请更换名称。");
            return false;
        }
        return await Sheet(Tr("新建子文件夹"), stack, [Tr("继续"), Tr("取消")], accept: Validate) == 1 ? target : null;
    }
}
