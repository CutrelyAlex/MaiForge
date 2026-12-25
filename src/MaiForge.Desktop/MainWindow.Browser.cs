// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private string? _lastDirectory;
    internal bool UseNativePickers { get; set; } = OperatingSystem.IsWindows();

    private async Task<string?> PickProjectPath(bool folder, bool save)
    {
        string title = save ? "选择新建或空的工程文件夹" : folder ? "打开包含 maidata.txt 的工程文件夹" : "打开谱面或压缩包";
        if (!UseNativePickers || !(folder ? StorageProvider.CanPickFolder : StorageProvider.CanOpen))
            return await Browse(title, save ? BrowseMode.SaveFolder : BrowseMode.OpenProject, [".txt", ".zip", ".adx"], save ? SafeName() : "");
        var basePath = _lastDirectory ?? _session?.RootDirectory;
        using var initial = Directory.Exists(basePath) ? await StorageProvider.TryGetFolderFromPathAsync(basePath) : null;
        if (!folder)
        {
            var filter = new FilePickerFileType("谱面与工程包") { Patterns = ["*.txt", "*.zip", "*.adx"] };
            using var file = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, SuggestedStartLocation = initial, FileTypeFilter = [filter], AllowMultiple = false
            })).FirstOrDefault();
            var path = file?.TryGetLocalPath();
            if (path != null) _lastDirectory = Path.GetDirectoryName(path);
            return path;
        }
        using var selected = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title, SuggestedStartLocation = initial, AllowMultiple = false
        })).FirstOrDefault();
        if (selected?.TryGetLocalPath() is not { } directory) return null;
        _lastDirectory = directory;
        if (!save)
        {
            if (!File.Exists(Path.Combine(directory, "maidata.txt")))
                throw new IOException("所选目录中找不到 maidata.txt。");
            return directory;
        }
        if (!Directory.EnumerateFileSystemEntries(directory).Any() && Directory.GetParent(directory) != null)
            return directory;
        var name = new TextBox { Text = SafeName() };
        var hint = Label("所选目录已有内容，请指定新的工程子目录。");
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
            { hint.Text = "请填写有效的文件夹名。"; return false; }
            target = Path.Combine(directory, leaf);
            if (!File.Exists(target) && !Directory.Exists(target)) return true;
            hint.Text = "同名文件或目录已存在。请更换名称。";
            return false;
        }
        return await Sheet("新建工程文件夹", stack, ["继续", "取消"], accept: Validate) == 1 ? target : null;
    }
    private enum BrowseMode { OpenFile, OpenProject, Folder, SaveFile, SaveFolder }
    private Task<string?> ChooseFile(string title, string[] extensions) => Browse(title, BrowseMode.OpenFile, extensions);
    private Task<string?> ChooseFolder(string title) => Browse(title, BrowseMode.Folder, []);
    private Task<string?> ChooseOutput(string name) => Browse("选择导出位置", BrowseMode.SaveFile, [Path.GetExtension(name)], name);

    private async Task<string?> Browse(string title, BrowseMode mode, string[] extensions, string suggested = "")
    {
        bool save = mode is BrowseMode.SaveFile or BrowseMode.SaveFolder;
        bool project = mode == BrowseMode.OpenProject;
        bool folder = mode is BrowseMode.Folder or BrowseMode.SaveFolder;
        var root = _lastDirectory ?? _session?.RootDirectory ?? Environment.CurrentDirectory;
        if (!Directory.Exists(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var path = new TextBox { Text = root, PlaceholderText = "输入目录路径后按 Enter" };
        var filename = new TextBox { Text = suggested, PlaceholderText = folder ? "选择空目录，或填写新目录名" : "文件名或完整路径" };
        var list = new ListBox { Height = Math.Clamp(Bounds.Height - 350, 168, 320), Background = Brush.Parse("#14161B") };
        var hint = Label(project ? "可选中工程文件夹，或打开 maidata.txt、ZIP、ADX。" :
            folder ? "双击进入目录，也可在地址栏键入路径。" : string.Join("   ", extensions), 12);
        var sidebar = new StackPanel { Spacing = 4 };
        var panel = new StackPanel { Spacing = 10 };
        List<FileSystemInfo> entries = [];
        string? result = null;
        void Warn(string message) { hint.Text = message; hint.Foreground = Brush.Parse("#FFB48A"); }
        bool Allowed(string file) => extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);
        void Visit(string target)
        {
            try
            {
                var dir = new DirectoryInfo(target);
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                var files = dir.EnumerateFileSystemInfos("*", options)
                    .Where(e => e is DirectoryInfo || !folder && Allowed(e.Name))
                    .OrderByDescending(e => e is DirectoryInfo).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                root = dir.FullName;
                path.Text = root;
                entries = files;
                list.SelectedIndex = -1;
                list.ItemsSource = entries.Select(e => e is DirectoryInfo ? "▸    " + e.Name : "      " + e.Name).ToArray();
                if (!save) filename.Text = "";
                else if (folder) filename.Text = suggested;
                hint.Foreground = Brush.Parse("#AEBACC");
                hint.Text = project ? "选择含 maidata.txt 的文件夹，或选择 TXT、ZIP、ADX 文件。" :
                    folder ? save ? "填写新目录名，或留空使用当前空目录。" : "选中目录，或直接使用当前目录。" : string.Join("   ", extensions);
            }
            catch (Exception ex) { Warn(ex.Message); }
        }
        void Shortcut(string label, string location)
        {
            if (string.IsNullOrEmpty(location)) return;
            var btn = Btn(label, () => Visit(location));
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.Classes.Add("flat");
            ToolTip.SetTip(btn, location);
            sidebar.Children.Add(btn);
        }
        if (_session != null) Shortcut("当前工程", _session.RootDirectory);
        Shortcut("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Shortcut("文档", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Shortcut("下载", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        foreach (var drive in DriveInfo.GetDrives()) Shortcut(drive.Name, drive.Name);
        panel.Children.Add(Pair(Btn("↑ 上级", () => Visit(Directory.GetParent(root)?.FullName ?? root)), Pair(path,
            Btn("前往", () => Visit(path.Text ?? root)), "*,60"), "76,*"));
        panel.Children.Add(Pair(new ScrollViewer { Content = sidebar, Height = list.Height }, list, "116,*"));
        panel.Children.Add(RowOf(folder ? "目录" : "文件", filename));
        panel.Children.Add(hint);
        FileSystemInfo? Chosen() => list.SelectedIndex is >= 0 and var i && i < entries.Count ? entries[i] : null;
        list.SelectionChanged += (_, _) =>
        {
            if (Chosen() is { } entry && !(save && entry is DirectoryInfo && !folder))
                filename.Text = entry.Name;
        };
        bool Accept(int choice)
        {
            if (choice != 1) return true;
            try
            {
                string basePath = (path.Text ?? root).Trim().Trim('"');
                string leaf = (filename.Text ?? "").Trim().Trim('"');
                string full = Path.GetFullPath(Path.Combine(basePath, leaf));
                if (Directory.Exists(full))
                {
                    if (project && !File.Exists(Path.Combine(full, "maidata.txt"))) { Visit(full); return false; }
                    if (!folder && !project) { Visit(full); return false; }
                    if (mode == BrowseMode.SaveFolder && Directory.EnumerateFileSystemEntries(full).Any())
                    { Warn("目录中已有文件，请选择空目录或填写新目录名。"); return false; }
                }
                else if (folder)
                {
                    if (!save || File.Exists(full) || !Directory.Exists(Path.GetDirectoryName(full)))
                    { Warn("请选择已存在的目录或在有效位置创建一级新目录。"); return false; }
                }
                else if (save)
                {
                    if (leaf.Length == 0 || !Directory.Exists(Path.GetDirectoryName(full))) { Warn("请指定文件名和有效目录。"); return false; }
                    if (!Allowed(full)) full += extensions[0];
                    if (File.Exists(full) || Directory.Exists(full)) { Warn("目标已存在，请更换文件名。"); return false; }
                }
                else if (!File.Exists(full) || !Allowed(full)) { Warn("请选择受支持的文件。"); return false; }
                result = full;
                _lastDirectory = Directory.Exists(full) && !save ? full : Path.GetDirectoryName(full);
                return true;
            }
            catch (Exception ex) { Warn(ex.Message); return false; }
        }
        void Enter()
        {
            if (Chosen() is DirectoryInfo dir) Visit(dir.FullName);
            else if (Chosen() != null && !save) _acceptSheet?.Invoke();
        }
        path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            string target = (path.Text ?? root).Trim().Trim('"');
            if (File.Exists(target)) { Visit(Path.GetDirectoryName(target)!); filename.Text = Path.GetFileName(target); }
            else Visit(target);
            e.Handled = true;
        };
        list.DoubleTapped += (_, _) => Enter();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Enter(); } };
        filename.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _acceptSheet?.Invoke(); } };
        Visit(root);
        int choice = await Sheet(title, panel, [save ? "确定位置" : folder ? "选择目录" : "打开", "取消"], 730, Accept);
        return choice == 1 ? result : null;
    }
}
