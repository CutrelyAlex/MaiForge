// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MaiForge.Desktop;
using MaiForge.Simai;
using SkiaSharp;

internal partial class Program
{
    private static async Task CheckPlacementHover(MainWindow w, Action<string> snapshot)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w, args);
        T Read<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(w)!;
        var axis = w.FindControl<StudioCanvas>("Timeline")!;
        var overlay = w.FindControl<StudioCanvas>("PlacementOverlay")!;
        using var mouse = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        float X(double time) => (float)Call("X", time)!;
        float Y(int row) => (float)Call("Y", row)!;
        Point At(double time, int row) => axis.TranslatePoint(new Point(X(time), Y(row)), w)!.Value;
        void Move(double time, int row, KeyModifiers mods = 0, bool exit = false)
        {
            axis.RaiseEvent(new PointerEventArgs(exit ? InputElement.PointerExitedEvent : InputElement.PointerMovedEvent,
                axis, mouse, w, At(time, row), 1, new PointerPointProperties(), mods));
        }
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception("Placement hover: " + why + " " + Read<object?>("_placementImage"));
        }
        void CheckImage(double time, int row, int key)
        {
            Check(overlay.IsVisible && !overlay.IsHitTestVisible && overlay.Opacity is > 0 and < 1, "overlay");
            Check(Read<int>("_hoverKey") == key, "board key");
            using var bitmap = new SKBitmap((int)axis.Bounds.Width, (int)axis.Bounds.Height);
            using var canvas = new SKCanvas(bitmap);
            using var ink = new Ink(canvas);
            overlay.Draw!(ink, bitmap.Width, bitmap.Height);
            int x = (int)X(time), y = (int)Y(row);
            Check(Enumerable.Range(y - 6, 13).Any(j => Enumerable.Range(x - 6, 13).Any(i =>
                bitmap.GetPixel(i, j).Alpha > 0)), "missing snapped sprite");
        }

        var editor = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(150){16}3h[4:1],,,,E"));
        Call("ResetSong", editor, null, "Hover", null, null);
        Call("GroupTracks", false);
        var before = (editor.Revision, editor.CursorSeconds, editor.Selected.Count);
        await Task.Delay(90);
        foreach (var (tool, row) in new[] { (Tool.Tap, 1), (Tool.Hold, 3), (Tool.Slide, 2),
                     (Tool.Wifi, 8), (Tool.Touch, 9), (Tool.TouchHold, 10) })
        {
            Call("SetTool", tool);
            Move(1.32, row);
            CheckImage(1.3, row, row <= 8 ? row : 0);
            w.UpdateLayout();
            if (tool == Tool.Slide) snapshot("hover-slide");
        }
        Call("SetTool", Tool.Slide);
        var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        axis.RaiseEvent(new PointerPressedEventArgs(axis, mouse, w, At(1.2, 1), 0, down, 0, 1));
        Move(2.4, 6);
        CheckImage(1.2, 1, 6);
        CheckImage(2.4, 6, 6);
        Call("CancelGesture");
        Check(!overlay.IsVisible, "cancel slide");
        Call("SetTool", Tool.Hold);
        Move(.4, 3);
        Check(!overlay.IsVisible, "tail resize");
        Move(1, 2);
        CheckImage(1, 2, 2);
        w.FindControl<ToggleButton>("ExLock")!.IsChecked = true;
        Move(1, 2, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        var image = Read<object>("_placementImage");
        Check((NoteFlags)image.GetType().GetProperty("Flags")!.GetValue(image)! == (NoteFlags.Break | NoteFlags.Ex), "modifiers");
        Read<HashSet<int>>("_locked").Add(2);
        Move(1, 2);
        Check(!overlay.IsVisible, "locked lane");
        Read<HashSet<int>>("_locked").Clear();
        Call("GroupTracks", true);
        Move(1.68, 2);
        CheckImage(1.7, 2, 0);
        Move(1, 2, exit: true);
        Check(!overlay.IsVisible && Read<int>("_hoverKey") == 0, "exit");
        Call("GroupTracks", false);
        Move(1, 0);
        Check(!overlay.IsVisible && Read<int>("_hoverKey") == 0, "waveform");
        Call("SetTool", Tool.Select);
        Move(1, 2);
        Check(!overlay.IsVisible && Read<int>("_hoverKey") == 0, "selection");
        Check(before == (editor.Revision, editor.CursorSeconds, editor.Selected.Count), "changed editor state");
        var alpha = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4}1,@*{4}2,*@3,E", majdataAlpha: true));
        Call("ResetSong", alpha, null, "Layers", null, null);
        Call("SetLayerScope", new int[] { 1 });
        Call("SetTool", Tool.Tap);
        Move(.25, 4);
        Check(!overlay.IsVisible, "before layer start");
        Move(.75, 4);
        CheckImage(.75, 4, 4);
        Call("SetLayerScope", Array.Empty<int>());
        Check(!overlay.IsVisible, "no writable layer");
        Console.WriteLine("Timeline placement hover OK");
    }
}
