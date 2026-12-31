// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using MaiForge.Core;
using MaiForge.Simai;

namespace MaiForge.Desktop;

internal readonly record struct WarningSpan(int Start, int Length, bool Caution, bool Current, bool Informational = false);

// All offsets are source offsets. Only visible logical lines are shaped, including
// their wraps. Playback and diagnostics never touch the editing selection.
internal sealed partial class SimaiPresenter : DocumentColorizingTransformer, IBackgroundRenderer
{
    internal const int LargeText = 90000;
    private static readonly IBrush Muted = Palette.Muted, Timing = Palette.Warning,
        Duration = Palette.Violet, Slide = Palette.Aqua, Accent = Palette.Orange;
    [GeneratedRegex("""\|\|[^\r\n]*|\|\*[\s\S]*?\*\||<[A-Za-z][A-Za-z0-9_]*\*(?:[^"\r\n>]|"(?:\\[\s\S]|[^"\\])*")*>|\([^\r\n)]*\)|\{[^\r\n}]*\}|\[[^\r\n\]]*\]|[bxf]+|(?:pp|qq|[-<>^vVpqszw])[1-8]{1,2}""")]
    private static partial Regex Tokens();

    private readonly TextEditor _editor;
    private TextView View => _editor.TextArea.TextView;
    private readonly LineNumbers _numbers;
    private IReadOnlyList<SimaiDiagnostic> _errors = [];
    private int _currentError;
    public WarningSpan[] Warnings { get; private set; } = [];
    public int PlayingStart { get; private set; } = -1;
    private int _playingLength;
    public int MarkStart { get; private set; } = -1;
    private int _markLength;
    public KnownLayer Layer => KnownLayer.Background;

    public SimaiPresenter(TextEditor editor)
    {
        _editor = editor;
        editor.Document.Changed += DocumentEdited;
        editor.Document.UndoStack.SizeLimit = 0; // MaiForge owns the shared text/visual history.
        editor.Options.EnableEmailHyperlinks = editor.Options.EnableHyperlinks = false;
        editor.Options.EnableRectangularSelection = false;
        _numbers = new LineNumbers(this) { Margin = new Thickness(0, 0, 8, 0), MinWidthInDigits = 3 };
        editor.TextArea.LeftMargins.Add(_numbers);
        editor.TextArea.Caret.PositionChanged += (_, _) => _numbers.InvalidateVisual();
        editor.TextChanged += (_, _) => { Mark(); Track(); };
        View.LineTransformers.Add(this);
        View.BackgroundRenderers.Add(this);
    }

    // Apply visual edits as a single replacement. This retains the height index,
    // viewport, anchors and cached lines outside the changed range.
    private string? _mirror;
    private readonly List<(int Start, int End)> _multiline = [];
    private bool _indexed, _hasBlockOpener;

    private void DocumentEdited(object? sender, DocumentChangeEventArgs change)
    {
        _mirror = null;
        if (!_indexed) return;
        // On a document without any block openers, the only way to add one
        // is inside the edit or across either join (including a deletion).
        if (!_hasBlockOpener && change.InsertionLength <= 4096)
        {
            var doc = _editor.Document;
            int start = Math.Max(0, change.Offset - 1);
            int end = Math.Min(doc.TextLength, change.Offset + change.InsertionLength + 1);
            if (!doc.GetText(start, end - start).Contains("|*", StringComparison.Ordinal)) return;
        }
        _indexed = false;
    }

    public void AcceptSnapshot(string body) => _mirror = body;

    public bool Matches(ReadOnlySpan<char> expected)
    {
        if (_editor.Document.TextLength != expected.Length) return false;
        if (expected.Length <= 4096) return expected.SequenceEqual(_editor.Text);
        // A same-length replacement or backspace should not flatten the rope.
        using var reader = _editor.Document.CreateReader();
        var buffer = new char[1024];
        while (!expected.IsEmpty)
        {
            int n = reader.Read(buffer, 0, buffer.Length);
            if (n == 0 || !expected[..n].SequenceEqual(buffer.AsSpan(0, n))) return false;
            expected = expected[n..];
        }
        return true;
    }

    public void Sync(string body)
    {
        string previous = _mirror ?? _editor.Text;
        if (previous == body) { _mirror = body; return; }
        int from = previous.AsSpan().CommonPrefixLength(body);
        int suffix = 0, limit = Math.Min(previous.Length, body.Length) - from;
        while (suffix < limit && previous[^(suffix + 1)] == body[^(suffix + 1)]) suffix++;
        _editor.Document.Replace(from, previous.Length - from - suffix, body.Substring(from, body.Length - from - suffix));
        _mirror = body;
    }

    public void TextEdited()
    {
        if (!_indexed) View.Redraw();
    }

    private void IndexBlocks()
    {
        _indexed = true;
        _multiline.Clear();
        // Ordinary edits only colorize the affected lines. Keep cross-line
        // comment boundaries for Alpha without tokenizing other lines on scroll.
        string text = _mirror ?? _editor.Text;
        _hasBlockOpener = text.Contains("|*", StringComparison.Ordinal);
        if (!_hasBlockOpener) return;
        foreach (var match in Tokens().EnumerateMatches(text))
            if (text[match.Index] == '|' && text[match.Index + 1] == '*' &&
                text.AsSpan(match.Index, match.Length).ContainsAny('\r', '\n'))
                _multiline.Add((match.Index, match.Index + match.Length));
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length == 0) return;
        if (!_indexed) IndexBlocks();
        var text = _editor.Document.GetText(line);
        foreach (var match in Tokens().EnumerateMatches(text))
        {
            var color = text[match.Index] switch
            {
                '<' when text[match.Index + match.Length - 1] == '>' => Palette.Info,
                '|' => Muted, '(' or '{' => Timing, '[' => Duration, 'b' or 'x' or 'f' => Accent, _ => Slide
            };
            int start = line.Offset + match.Index;
            ChangeLinePart(start, start + match.Length, e => e.TextRunProperties.SetForegroundBrush(color));
        }
        foreach (var (from, to) in _multiline)
        {
            if (from >= line.EndOffset) break;
            if (to <= line.Offset) continue;
            ChangeLinePart(Math.Max(line.Offset, from), Math.Min(line.EndOffset, to), e => e.TextRunProperties.SetForegroundBrush(Muted));
        }
    }

    public void SetWarnings(WarningSpan[] spans)
    {
        Warnings = spans;
        View.InvalidateVisual();
    }

    public void SetErrors(IReadOnlyList<SimaiDiagnostic> errors, int current)
    {
        _errors = errors;
        _currentError = current;
        View.InvalidateVisual();
    }

    public void Reveal(int at)
    {
        if (!_editor.IsEffectivelyVisible || _editor.ViewportHeight <= 0) return;
        var loc = _editor.Document.GetLocation(Math.Clamp(at, 0, _editor.Document.TextLength));
        _editor.ScrollTo(loc.Line, loc.Column, VisualYPosition.LineTop, _editor.ViewportHeight * .35, 0);
    }

    public void Mark(int start = -1, int length = 0)
    {
        if (MarkStart == start && _markLength == length) return;
        MarkStart = start;
        _markLength = length;
        View.InvalidateVisual();
        _numbers.InvalidateVisual();
    }

    public void Track(int start = -1, int length = 0)
    {
        if (PlayingStart == start && _playingLength == length) return;
        PlayingStart = start;
        _playingLength = length;
        View.InvalidateVisual();
        _numbers.InvalidateVisual();
        if (start < 0 || start > _editor.Document.TextLength || !_editor.IsEffectivelyVisible) return;
        var location = _editor.Document.GetLocation(start);
        if (View.VisualLinesValid && View.GetVisualLine(location.Line) is { } line)
        {
            int column = line.GetVisualColumn(start - line.FirstDocumentLine.Offset);
            double y = line.GetVisualPosition(column, VisualYPosition.LineTop).Y - View.ScrollOffset.Y;
            if (y >= 18 && y + View.DefaultLineHeight <= View.Bounds.Height - 18) return;
        }
        Reveal(start);
    }

    private static readonly IBrush Playing = Brush.Parse("#5766EAC9"), ErrorBand = Brush.Parse("#36FF695A"),
        CautionBand = Brush.Parse("#36FFA737"), RiskBand = Brush.Parse("#40FF456C"), InfoBand = Brush.Parse("#3383CFFF");

    private SimaiDifficulty? _guideChart;
    private TimeSignature _guideMeter;
    private readonly List<(int Offset, bool Bar)> _guides = [];
    private static readonly IBrush PulseLine = Brush.Parse("#5597A8B5"), BarLine = Brush.Parse("#B3FF9954");
    private (int Start, int Length)[] _matches = [];

    public void SetMatches((int Start, int Length)[] matches)
    {
        _matches = matches;
        View.InvalidateVisual();
    }

    public void SetGuides(SimaiDifficulty? chart, TimeSignature meter)
    {
        if (ReferenceEquals(chart, _guideChart) && _guideMeter == meter) return;
        _guideChart = chart;
        _guideMeter = meter;
        _guides.Clear();
        if (chart != null)
        {
            for (int stream = 0; stream <= chart.Layers.Count; stream++)
            {
                var slots = chart.Layer(stream).Slots;
                for (int i = 1; i < slots.Count; i++)
                    if (SimaiFormat.OnBoundary(slots[i].Beat, meter))
                        _guides.Add((slots[i - 1].End - chart.BodySpan.Start, SimaiFormat.OnBoundary(slots[i].Beat, meter, true)));
            }
            if (chart.Layers.Count > 0) _guides.Sort();
        }
        View.InvalidateVisual();
    }

    public void Draw(TextView view, DrawingContext context)
    {
        if (!view.VisualLinesValid || view.VisualLines.Count == 0) return;
        int start = view.VisualLines[0].FirstDocumentLine.Offset;
        int end = view.VisualLines[^1].LastDocumentLine.EndOffset;
        if (_guides.Count > 0)
        {
            int at = _guides.BinarySearch((start, false));
            if (at < 0) at = ~at;
            foreach (var line in view.VisualLines)
            {
                while (at < _guides.Count && _guides[at].Offset < line.LastDocumentLine.EndOffset)
                {
                    var (offset, bar) = _guides[at++];
                    if (offset < line.FirstDocumentLine.Offset) continue;
                    int column = line.GetVisualColumn(offset - line.FirstDocumentLine.Offset);
                    var p = line.GetVisualPosition(column, VisualYPosition.LineTop) - view.ScrollOffset;
                    if (p.Y + view.DefaultLineHeight < 0 || p.Y > view.Bounds.Height) continue;
                    context.FillRectangle(bar ? BarLine : PulseLine, new Rect(p.X + view.WideSpaceWidth - 1,
                        p.Y + 2, bar ? 1.6 : 1, Math.Max(1, view.DefaultLineHeight - 4)));
                }
            }
        }
        if (_matches.Length > 0)
        {
            int index = Array.BinarySearch(_matches, (start, 0));
            if (index < 0) index = Math.Max(0, ~index - 1);
            for (; index < _matches.Length && _matches[index].Start <= end; index++)
            {
                var (offset, length) = _matches[index];
                if (offset + length < start || offset + length > view.Document.TextLength) continue;
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(view, new SimpleSegment(offset, length)))
                    context.FillRectangle(CautionBand, r);
            }
        }
        void DrawSpan(int at, int length, IBrush ink, IBrush? background, bool tracking = false, bool error = false)
        {
            if (at < 0 || at > end || at + length < start || at + length > view.Document.TextLength) return;
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(view, new SimpleSegment(at, length)))
            {
                if (background != null) context.FillRectangle(background, error ? new Rect(0, r.Top, view.Bounds.Width, r.Height) : r);
                double thickness = tracking ? 1 : 2;
                context.FillRectangle(ink, new Rect(r.Left, r.Bottom - thickness, Math.Max(r.Width, 4), thickness));
                if (!tracking) context.FillRectangle(ink, new Rect(0, r.Top + 3, 2, Math.Max(1, r.Height - 6)));
            }
        }
        if (PlayingStart >= 0) DrawSpan(PlayingStart, _playingLength, Slide, Playing, true);
        else if (MarkStart >= 0) DrawSpan(MarkStart, _markLength, Slide, Playing, true);
        foreach (var w in Warnings)
            DrawSpan(w.Start, w.Length, w.Informational ? Palette.Info : w.Caution ? Palette.Warning : Palette.Danger,
                !w.Current ? null : w.Informational ? InfoBand : w.Caution ? CautionBand : RiskBand);
        for (int i = 0; i < _errors.Count; i++)
        {
            var span = _errors[i].Span;
            DrawSpan(span.Start, span.Length, Palette.Danger, i == _currentError ? ErrorBand : null, error: true);
        }
    }

    private sealed class LineNumbers(SimaiPresenter owner) : LineNumberMargin
    {
        private readonly Dictionary<(int Number, bool Active), FormattedText> _labels = new();

        public override void Render(DrawingContext context)
        {
            if (TextView is not { VisualLinesValid: true } view) return;
            int at = owner.PlayingStart >= 0 ? owner.PlayingStart : owner.MarkStart;
            int active = at < 0 || at > Document.TextLength ? owner._editor.TextArea.Caret.Line : Document.GetLineByOffset(at).LineNumber;
            if (_labels.Count > 256) _labels.Clear();
            foreach (var line in view.VisualLines)
            {
                int number = line.FirstDocumentLine.LineNumber;
                bool current = number == active;
                if (!_labels.TryGetValue((number, current), out var text))
                    _labels[(number, current)] = text = new FormattedText(number.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, Typeface, 11, current ? Slide : Muted);
                double y = line.VisualTop - view.ScrollOffset.Y;
                if (y < 0 && line.TextLines.Count > 1)
                    y += Math.Floor(-y / view.DefaultLineHeight) * view.DefaultLineHeight;
                context.DrawText(text, new Point(Bounds.Width - text.Width, y + (view.DefaultLineHeight - text.Height) / 2));
            }
        }
    }
}
