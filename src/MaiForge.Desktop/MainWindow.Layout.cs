// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using System.Text.Json;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record WorkspaceSettings(double Left, double Right, double Bottom, Display Display, bool Types,
        int Division, double Scale, double Volume, double ClickLevel, double Offset, bool Advance, double AnswerDelay = 0);

    private static string LayoutPath => Path.Combine(LocalMedia.Root, "workspace.json");

    private void SaveLayout()
    {
        if (_preview) SetPreview(false);
        var cols = Workspace.ColumnDefinitions;
        var state = new WorkspaceSettings(cols[1].ActualWidth, cols[5].ActualWidth, Timeline.Bounds.Height,
            _display, Types, Division, _pps, Volume.Value, _mix.Answer, _offsetMs, _advance, _answerDelayMs);
        Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
        string temp = LayoutPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state));
            File.Move(temp, LayoutPath, true);
        }
        finally { File.Delete(temp); }
        Info("已保存启动布局和预览设置");
    }

    private void LoadLayout()
    {
        if (!File.Exists(LayoutPath)) return;
        var state = JsonSerializer.Deserialize<WorkspaceSettings>(File.ReadAllText(LayoutPath));
        if (state?.Display == null) return;
        Workspace.ColumnDefinitions[1].Width = new GridLength(Math.Clamp(state.Left, 150, Bounds.Width * .3));
        Workspace.ColumnDefinitions[5].Width = new GridLength(Math.Clamp(state.Right, 218, Bounds.Width * .3));
        Layout.RowDefinitions[5].Height = new GridLength(Math.Clamp(state.Bottom, 170, Bounds.Height * .45));
        SetDisplay(state.Display with
        {
            Zoom = Math.Clamp(state.Display.Zoom, .4f, 1.8f),
            Speed = Math.Clamp(state.Display.Speed, 1, 20),
            TouchSpeed = Math.Clamp(state.Display.TouchSpeed, 1, 20),
            StarLead = Math.Clamp(state.Display.StarLead, 0, 5),
            Brightness = Math.Clamp(state.Display.Brightness, 0, 95), Layers = state.Display.Layers ?? new()
        });
        GroupTracks(state.Types);
        _pps = Math.Clamp(state.Scale, 20, 2000);
        if (Array.IndexOf(_divs, state.Division) is >= 0 and var index) GridSize.SelectedIndex = index;
        Volume.Value = Math.Clamp(state.Volume, 0, 100);
        _mix = _mix with { Answer = (float)Math.Clamp(state.ClickLevel, 0, 1) };
        _offsetMs = Math.Clamp(state.Offset, -1000, 1000);
        _advance = state.Advance;
        _answerDelayMs = Math.Clamp(state.AnswerDelay, -1000, 1000);
    }
}
