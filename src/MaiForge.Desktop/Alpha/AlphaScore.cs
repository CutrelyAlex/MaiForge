// SPDX-License-Identifier: GPL-3.0-only
// MajdataViewAlpha ObjectCounter.UpdateMainOutput, for autoplay without misses.
using MaiForge.Core;
using MaiForge.Simai;
using MaiForge.Simai.Alpha;
using SkiaSharp;

namespace MaiForge.Desktop;

internal sealed class AlphaScore
{
    private readonly (double Time, int Score, int Extra)[] _points;

    public AlphaScore(SimaiDifficulty chart)
    {
        List<(double Time, int Score, int Extra)> points = [];
        void Add(decimal time, bool broken, int weight) => points.Add(((double)time, broken ? 2500 : weight, broken ? 1 : 0));
        foreach (var note in chart.Notes)
        {
            var flags = Notation.Flags(note.Token);
            if (!note.Mine && !note.IsFakeHead && !flags.HasFlag(NoteFlags.Headless))
                Add(note.TimeSeconds + (note.HoldLength?.Seconds ?? 0), flags.HasFlag(NoteFlags.Break),
                    note.HoldLength == null ? 500 : 1000);
            if (!note.IsFakeSlide)
                foreach (var branch in note.Branches)
                    if (!branch.Mine) Add(branch.Segments[^1].EndSeconds, branch.Broken, 1500);
        }
        _points = [.. points.OrderBy(p => p.Time)];
        for (int i = 1; i < _points.Length; i++)
        {
            _points[i].Score += _points[i - 1].Score;
            _points[i].Extra += _points[i - 1].Extra;
        }
    }

    public void Draw(Ink ink, AlphaDisplay state, double time, Impact[] hits)
    {
        if (_points.Length == 0) return;
        int lo = 0, hi = _points.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_points[mid].Time <= time) lo = mid + 1; else hi = mid;
        }
        int count = lo;
        var current = count > 0 ? _points[count - 1] : default;
        var total = _points[^1];
        int score = current.Score + current.Extra * 100;
        double bonus = total.Extra > 0 ? (double)current.Extra / total.Extra : 0;
        double rate = current.Score * 100d / total.Score + bonus;
        static uint White(float alpha) => ((uint)Math.Clamp(255 * alpha, 1, 255) << 24) | 0xFFFFFF;
        if (state.ComboMode != 0 && state.ComboAlpha > 0)
        {
            string value = state.ComboMode switch
            {
                2 => $"{score:#,##0}",
                3 => $"{score * 100d / total.Score:F2}%",
                4 => $"{100 + current.Extra * 10000d / total.Score:F2}%",
                11 => $"{rate:F4}%",
                12 => $"{100 + bonus:F4}%",
                13 => $"{count * 3}",
                101 => $"{Math.Round(total.Score * rate / 500) * 5:#,##0}",
                102 => $"{Math.Round(total.Score * (100 + bonus) / 500) * 5:#,##0}",
                _ => count > 0 ? count.ToString() : ""
            };
            ink.Label(value, default, state.ComboMode == 1 ? 74 : 50, White(state.ComboAlpha));
        }
        if (state.ComboInfo > 0) ink.Label($"COMBO  {count}", new(0, -74), 23, White(state.ComboInfo));
        if (state.JudgeInfo > 0) ink.Label($"CRITICAL PERFECT  {count}", new(0, 78), 20, White(state.JudgeInfo));
        if (state.JudgeText <= 0) return;
        lo = 0; hi = hits.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (hits[mid].Time < time - .22) lo = mid + 1; else hi = mid;
        }
        for (int i = lo; i < hits.Length && hits[i].Time <= time; ++i)
        {
            var hit = hits[i];
            ink.Label("CRITICAL PERFECT", new SKPoint(hit.At.X * .78f, hit.At.Y * .78f), 16,
                White(state.JudgeText * (float)(1 - (time - hit.Time) / .22)));
        }
    }
}
