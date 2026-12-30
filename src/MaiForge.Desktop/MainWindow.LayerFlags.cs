// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Input;
using SkiaSharp;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private sealed record LayerFlag(double Time,int[] Ids);
    private LayerFlag[] _layerFlags = [];

    private int FirstFlag(double time)
    {
        int lo = 0, hi = _layerFlags.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_layerFlags[mid].Time < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private LayerFlag? LayerFlagAt(double x)
    {
        LayerFlag? closest = null;
        double distance = 7;
        for (int i = FirstFlag(Time(x-8)); i < _layerFlags.Length; i++)
        {
            var flag = _layerFlags[i];
            var dx = X(flag.Time) - x;
            if (dx > 8) break;
            if (Math.Abs(dx) > distance) continue;
            closest = flag;
            distance = Math.Abs(dx);
        }
        return closest;
    }

    private bool PressLayerFlag(Point p, PointerPressedEventArgs e)
    {
        if (LayerFlagAt(p.X) is not { } flag) return false;
        if (ClosestMarker(p.X) >= 0 && p.Y > 7) return false;
        if (flag.Ids.Length > 1) OpenLayerMenu(flag.Ids);
        else if (e.ClickCount >= 2) SetLayerScope(flag.Ids);
        else Seek(flag.Time,false);
        return true;
    }

    private void DrawLayerFlags(Ink d, float width)
    {
        if (_layerFlags.Length == 0) return;
        var hover = _rulerPointer is double x && !TempoPopup.IsVisible && _gesture == null ? LayerFlagAt(x) : null;
        using var path = new SKPath();
        for (int i = FirstFlag(Time(Gutter-7)); i < _layerFlags.Length; i++)
        {
            var flag = _layerFlags[i];
            float mx = X(flag.Time);
            if (mx > width+7) break;
            // Keep the lower half of a coincident manual marker available for dragging.
            float bottom = ClosestMarker(mx) >= 0 ? 7 : 12;
            path.Rewind();
            path.AddPoly([new(mx-6,1),new(mx+6,1),new(mx+6,bottom-3),new(mx,bottom),new(mx-6,bottom-3)],true);
            d.C.DrawPath(path,d.Color(flag == hover ? 0xFFE6F4u : 0xFFB5D7u));
            d.C.DrawPath(path,d.Color(0x77374F,1));
            if (flag.Ids.Length > 1)
            {
                float next = i+1 < _layerFlags.Length ? X(_layerFlags[i+1].Time) : width;
                if (next - mx > 48) d.Label("×" + flag.Ids.Length,new(mx+9,7),10,0xFFB5D7,SKTextAlign.Left);
            }
        }
        if (hover == null) return;
        string s = (hover.Ids.Length == 1 ? _streamNames[hover.Ids[0]] : "@ ×" + hover.Ids.Length) + "   ·   " + Clock(hover.Time);
        if (hover.Ids.Length == 1)
        {
            var layer = Chart.Layer(hover.Ids[0]);
            s += "   ·   " + layer.Notes.Count + " ♪   " + layer.Events.Count + " FX";
        }
        float w = LabelWidth(s)+22, y = TempoMarkerAt(X(hover.Time)) != null ? Ruler+65 : Ruler+18;
        float left = Math.Clamp(X(hover.Time)-w/2,Gutter+3,Math.Max(Gutter+3,width-w-3));
        d.Box(left,y-12,w,24,0x402735,5);
        d.Label(s,new(left+w/2,y),11,0xFFCCE3);
    }
}
