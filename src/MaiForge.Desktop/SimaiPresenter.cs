// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using System.Text.RegularExpressions;
using MaiForge.Simai;

namespace MaiForge.Desktop;

internal readonly record struct WarningSpan(int Start, int Length, bool Caution, bool Current, bool Informational = false);

/// <summary>Keep Avalonia's own composition, cursor, selection and wrapping, adding Simai colour spans.</summary>
internal sealed partial class SimaiPresenter : TextPresenter
{
    internal const int LargeText = 90000;
    private static readonly IBrush Muted = Palette.Muted, Timing = Palette.Warning,
        Duration = Palette.Violet, Slide = Palette.Aqua, Accent = Palette.Orange;
    [GeneratedRegex("""\|\|[^\r\n]*|\|\*[\s\S]*?\*\||<[A-Za-z][A-Za-z0-9_]*\*(?:[^"\r\n>]|"(?:\\[\s\S]|[^"\\])*")*>|\([^\r\n)]*\)|\{[^\r\n}]*\}|\[[^\r\n\]]*\]|[bxf]+|(?:pp|qq|[-<>^vVpqszw])[1-8]{1,2}""")]
    private static partial Regex Tokens();

    public IReadOnlyList<SimaiDiagnostic> Errors { get; private set; } = [];
    public int CurrentError { get; private set; }

    public WarningSpan[] Warnings { get; private set; } = [];
    public void SetWarnings(WarningSpan[] spans)
    {
        Warnings = spans;
        if (this.GetVisualParent() is Grid panel && panel.Children.Count > 1) panel.Children[1].InvalidateVisual();
    }

    public void SetErrors(IReadOnlyList<SimaiDiagnostic> errors, int current)
    {
        Errors = errors;
        CurrentError = current;
        if (this.GetVisualParent() is Grid panel) panel.Children[1].InvalidateVisual();
    }

    // TextLayout.TextLines materializes the entire collection. Index it only once
    // per layout, keeping logical line numbers distinct from visual wraps.
    private TextLayout? _indexed;
    private Row[] _rows = [];
    internal readonly record struct Row(TextLine Line, double Top, int Number, bool First);
    internal Row[] Rows
    {
        get
        {
            var layout = TextLayout;
            if (_indexed == layout) return _rows;
            var lines = layout.TextLines;
            var rows = new Row[lines.Count];
            double top = 0;
            int number = 0;
            for (int i = 0; i < rows.Length; ++i)
            {
                bool first = i == 0 || lines[i - 1].NewLineLength > 0;
                if (first) ++number;
                rows[i] = new(lines[i], top, number, first);
                top += lines[i].Height;
            }
            _indexed = layout;
            return _rows = rows;
        }
    }

    internal static int FindRow(Row[] rows, int offset, double? y = null)
    {
        int lo = 0, hi = rows.Length;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (y.HasValue ? rows[mid].Top <= y.Value : rows[mid].Line.FirstTextSourceIndex <= offset) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    public void Reveal(int at)
    {
        if (this.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        var rows = Rows;
        if (rows.Length == 0) return;
        double y = rows[FindRow(rows, at)].Top + Bounds.Top;
        scroll.Offset = new Vector(0, Math.Max(0, y - scroll.Viewport.Height * .35));
    }

    public int MarkStart { get; private set; } = -1;
    public int MarkLength { get; private set; }
    public void Mark(int start = -1, int length = 0)
    {
        if (MarkStart == start && MarkLength == length) return;
        MarkStart = start;
        MarkLength = length;
        if (this.GetVisualParent() is Grid panel) panel.Children[1].InvalidateVisual();
    }
    public int PlayingStart { get; private set; } = -1;
    public int PlayingLength { get; private set; }

    public void Track(int start = -1, int length = 0)
    {
        if (PlayingStart == start && PlayingLength == length) return;
        PlayingStart = start;
        PlayingLength = length;
        if (this.GetVisualParent() is Grid panel) panel.Children[1].InvalidateVisual();
        if (start < 0 || this.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        var rows = Rows;
        if (rows.Length == 0) return;
        var bounds = rows[FindRow(rows, start)];
        var y = bounds.Top + Bounds.Top;
        if (y < scroll.Offset.Y + 18 || y + bounds.Line.Height > scroll.Offset.Y + scroll.Viewport.Height - 18)
            scroll.Offset = new Vector(0, Math.Max(0, y - scroll.Viewport.Height * .35));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            Mark();
            _indexed = null;
            _rows = [];
            if (_prepared is { } cached && cached.Text != Text)
            {
                _prepared = null;
                cached.Layout.Dispose();
            }
        }
        if (change.Property == TextProperty || change.Property == CaretIndexProperty || change.Property == BoundsProperty)
            if (this.GetVisualParent() is Grid panel && panel.Children.Count == 2)
                panel.Children[1].InvalidateVisual();
    }

    // Background workers only receive a snapshot of the layout parameters.
    // A resize, font/theme change or IME composition invalidates the snapshot.
    internal sealed record LayoutStyle(Typeface Face, double Size, Color Ink, TextAlignment Alignment,
        TextWrapping Wrapping, FlowDirection Direction, double Width, double Height, double Leading, double Spacing)
    {
        internal TextLayout? Shape(string text)
        {
            try
            {
                return new TextLayout(text, Face, Size, new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Ink),
                    Alignment, Wrapping, TextTrimming.None, null, Direction, Width, Height, Leading, Spacing, 0, null, null);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                // A platform without worker-thread font services uses the normal presenter.
                return null;
            }
        }
    }

    private (LayoutStyle Style, string Text, TextLayout Layout)? _prepared;
    // At fractional DPI the measure pass may initially see e.g. 193.87 DIP,
    // then arrange at 194. Use the final pixel grid for both layout passes.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (UseLayoutRounding && double.IsFinite(availableSize.Width))
            availableSize = availableSize.WithWidth(LayoutHelper.RoundLayoutValue(availableSize.Width, LayoutHelper.GetLayoutScale(this)));
        return base.MeasureOverride(availableSize);
    }

    internal LayoutStyle? CaptureStyle(bool forOpen = false)
    {
        if (!IsEffectivelyVisible || !string.IsNullOrEmpty(PreeditText) || (!forOpen && Text is not { Length: > LargeText }) ||
            Foreground is not ISolidColorBrush ink || FontFeatures is { Count: > 0 } || Bounds.Width <= 0) return null;
        // The editor wraps to the arranged width inside a vertical ScrollViewer.
        // Asking for TextLayout during an open could typeset the outgoing song.
        return new(new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, ink.Color, TextAlignment,
            TextWrapping, FlowDirection, forOpen ? Bounds.Width : TextLayout.MaxWidth,
            forOpen ? double.PositiveInfinity : TextLayout.MaxHeight, LineHeight, LetterSpacing);
    }

    internal void OfferLayout(LayoutStyle style, string text, TextLayout layout)
    {
        _prepared?.Layout.Dispose();
        _prepared = (style, text, layout);
    }

    protected override TextLayout CreateTextLayout()
    {
        if (_prepared is { } cached)
        {
            _prepared = null;
            var style = cached.Style;
            if (cached.Text == Text && string.IsNullOrEmpty(PreeditText) && style.Size == FontSize &&
                Math.Abs(style.Width - Bounds.Width) < 1 && style.Leading.Equals(LineHeight) &&
                style.Spacing == LetterSpacing && style.Alignment == TextAlignment && style.Wrapping == TextWrapping &&
                style.Direction == FlowDirection && FontFeatures is not { Count: > 0 } &&
                Foreground is ISolidColorBrush ink && ink.Color == style.Ink &&
                style.Face == new Typeface(FontFamily, FontStyle, FontWeight, FontStretch))
                return cached.Layout;
            cached.Layout.Dispose();
        }
        var original = base.CreateTextLayout();
        if (!string.IsNullOrEmpty(PreeditText) || string.IsNullOrEmpty(Text) || Text.Length > LargeText) return original;
        var face = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        List<ValueSpan<TextRunProperties>> spans = [];
        foreach (Match match in Tokens().Matches(Text))
        {
            var color = match.Value[0] switch
            {
                 '<' when match.Value.EndsWith('>') => Palette.Info, '|' => Muted, '(' or '{' => Timing, '[' => Duration, 'b' or 'x' or 'f' => Accent, _ => Slide
            };
            var properties = new GenericTextRunProperties(face, FontSize, foregroundBrush: color);
            spans.Add(new ValueSpan<TextRunProperties>(match.Index, match.Length, properties));
        }
        if (spans.Count == 0) return original;
        var result = new TextLayout(Text, face, FontSize, Foreground, TextAlignment, TextWrapping, TextTrimming.None, null,
            FlowDirection, original.MaxWidth, original.MaxHeight, LineHeight, LetterSpacing, 0, FontFeatures, spans);
        original.Dispose();
        return result;
    }

}

internal sealed class LineNumbers : Control
{
    private static readonly IBrush Error = Palette.Danger, ErrorBand = Brush.Parse("#36FF695A");
    private static readonly IBrush Caution = Palette.Warning, Risk = Palette.Danger,
        Information = Palette.Info;
    private static readonly IBrush CautionBand = Brush.Parse("#36FFA737"), RiskBand = Brush.Parse("#40FF456C"),
        InformationBand = Brush.Parse("#3383CFFF");
    private static readonly Pen Underline = new(Error, 2);
    private static readonly IBrush Playing = Brush.Parse("#5766EAC9");
    private static readonly IBrush Muted = Palette.Muted, Slide = Palette.Aqua;
    private ScrollViewer? _scroll;
    private readonly Dictionary<(int Number, bool Active), FormattedText> _labels = new();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroll = this.FindAncestorOfType<ScrollViewer>();
        if (_scroll != null) _scroll.ScrollChanged += Scrolled;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scroll != null) _scroll.ScrollChanged -= Scrolled;
        _scroll = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Scrolled(object? sender, ScrollChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (this.GetVisualParent() is not Grid panel || panel.Children[0] is not SimaiPresenter editor ||
            string.IsNullOrEmpty(editor.Text) || editor.Rows is not { Length: > 0 } rows) return;
        var origin = new Vector(editor.Bounds.Left - Bounds.Left, editor.Bounds.Top - Bounds.Top);
        var top = (_scroll?.Offset.Y ?? 0) - editor.Bounds.Top;
        var bottom = top + (_scroll?.Viewport.Height ?? Bounds.Height);
        int visible = SimaiPresenter.FindRow(rows, 0, top);
        int first = Math.Max(0, visible - 1);
        int last = Math.Min(rows.Length - 1, SimaiPresenter.FindRow(rows, 0, bottom) + 1);
        var start = rows[first].Line.FirstTextSourceIndex;
        var end = rows[last].Line.FirstTextSourceIndex + rows[last].Line.Length;

        IEnumerable<Rect> Parts(int at, int length)
        {
            if (at < 0 || at + length > editor.Text.Length || at > end || at + length < start) yield break;
            for (int i = Math.Max(first, SimaiPresenter.FindRow(rows, at)); i <= last; ++i)
            {
                var row = rows[i];
                var line = row.Line;
                int from = Math.Max(at, line.FirstTextSourceIndex);
                int to = Math.Min(at + length, line.FirstTextSourceIndex + line.Length - line.NewLineLength);
                if (length == 0)
                {
                    var x = line.GetDistanceFromCharacterHit(new CharacterHit(at, 0));
                    yield return new Rect(origin.X + x, origin.Y + row.Top, 0, line.Height);
                    yield break;
                }
                if (from >= at + length) yield break;
                if (to <= from) continue;
                foreach (var part in line.GetTextBounds(from, to - from))
                    yield return part.Rectangle.Translate(new Vector(origin.X, origin.Y + row.Top));
            }
        }
        if (editor.PlayingStart >= 0 || editor.MarkStart >= 0)
            foreach (var r in editor.PlayingStart >= 0 ? Parts(editor.PlayingStart, editor.PlayingLength) :
                Parts(editor.MarkStart, editor.MarkLength))
            {
                context.FillRectangle(Playing, r.Inflate(1));
                context.FillRectangle(Slide, new Rect(r.Left, r.Bottom - 1, r.Width, 1));
            }
        foreach (var span in editor.Warnings)
        {
            if (span.Start > end || span.Start + span.Length < start) continue;
            var color = span.Informational ? Information : span.Caution ? Caution : Risk;
            foreach (var rect in Parts(span.Start, span.Length))
            {
                if (span.Current) context.FillRectangle(span.Informational ? InformationBand : span.Caution ? CautionBand : RiskBand, rect);
                context.FillRectangle(color, new Rect(rect.Left, rect.Bottom - 2, Math.Max(rect.Width, 4), 2));
                context.FillRectangle(color, new Rect(2, rect.Top + 3, 3, Math.Max(1, rect.Height - 6)));
            }
        }
        for (int i = 0; i < editor.Errors.Count; ++i)
        {
            var span = editor.Errors[i].Span;
            if (span.Start > end || span.End < start) continue;
            foreach (var r in Parts(span.Start, span.Length))
            {
                if (i == editor.CurrentError)
                    context.FillRectangle(ErrorBand, new Rect(0, r.Top, Bounds.Width, r.Height));
                context.DrawLine(Underline, new Point(r.Left, r.Bottom - 1), new Point(r.Left + Math.Max(6, r.Width), r.Bottom - 1));
                context.FillRectangle(Error, new Rect(2, r.Top + 3, 3, Math.Max(1, r.Height - 6)));
            }
        }
        int active = rows[SimaiPresenter.FindRow(rows, editor.PlayingStart >= 0 ? editor.PlayingStart : editor.MarkStart >= 0 ? editor.MarkStart : editor.CaretIndex)].Number;
        if (_labels.Count > 256) _labels.Clear();
        for (int i = first; i <= last; ++i)
        {
            var row = rows[i];
            if (!row.First && i != visible) continue;
            bool current = row.Number == active;
            if (!_labels.TryGetValue((row.Number, current), out var text))
                _labels[(row.Number, current)] = text = new FormattedText(row.Number.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface(OperatingSystem.IsMacOS() ? "Menlo" : "Consolas"), 11, current ? Slide : Muted);
            context.DrawText(text, new Point(28 - text.Width, origin.Y + row.Top + (row.Line.Height - text.Height) / 2));
        }
    }
}
