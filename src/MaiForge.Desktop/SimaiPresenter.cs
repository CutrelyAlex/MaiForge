// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using System.Text.RegularExpressions;
using MaiForge.Simai;

namespace MaiForge.Desktop;

internal readonly record struct WarningSpan(int Start, int Length, bool Caution, bool Current, bool Informational = false);

/// <summary>Keep Avalonia's own composition, cursor, selection and wrapping, adding Simai colour spans.</summary>
internal sealed partial class SimaiPresenter : TextPresenter
{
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

    public void Reveal(int at)
    {
        if (this.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        double y = TextLayout.HitTestTextPosition(at).Top + Bounds.Top;
        scroll.Offset = new Vector(0, Math.Max(0, y - scroll.Viewport.Height * .35));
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
        var bounds = TextLayout.HitTestTextRange(start, length).FirstOrDefault();
        var y = bounds.Top + Bounds.Top;
        if (y < scroll.Offset.Y + 18 || y + bounds.Height > scroll.Offset.Y + scroll.Viewport.Height - 18)
            scroll.Offset = new Vector(0, Math.Max(0, y - scroll.Viewport.Height * .35));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == CaretIndexProperty || change.Property == BoundsProperty)
            if (this.GetVisualParent() is Grid panel && panel.Children.Count == 2)
                panel.Children[1].InvalidateVisual();
    }

    protected override TextLayout CreateTextLayout()
    {
        var original = base.CreateTextLayout();
        if (!string.IsNullOrEmpty(PreeditText) || string.IsNullOrEmpty(Text) || Text.Length > 90000) return original;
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
    public override void Render(DrawingContext context)
    {
        if (this.GetVisualParent() is not Grid panel || panel.Children[0] is not SimaiPresenter editor) return;
        var Text = editor.Text;
        if (string.IsNullOrEmpty(Text)) return;
        var CaretIndex = editor.PlayingStart >= 0 ? editor.PlayingStart : editor.CaretIndex;
        if (editor.PlayingStart >= 0 && editor.PlayingStart + editor.PlayingLength <= Text.Length)
            foreach (var part in editor.TextLayout.HitTestTextRange(editor.PlayingStart, editor.PlayingLength))
            {
                var r = part.Translate(new Vector(editor.Bounds.Left - Bounds.Left, editor.Bounds.Top - Bounds.Top));
                context.FillRectangle(Playing, r.Inflate(1));
                context.FillRectangle(Slide, new Rect(r.Left, r.Bottom - 1, r.Width, 1));
            }
        var TextLayout = editor.TextLayout;
        var origin = new Vector(editor.Bounds.Left - Bounds.Left, editor.Bounds.Top - Bounds.Top);
        foreach (var span in editor.Warnings)
        {
            if (span.Start < 0 || span.Start + span.Length > Text.Length) continue;
            var color = span.Informational ? Information : span.Caution ? Caution : Risk;
            foreach (var part in TextLayout.HitTestTextRange(span.Start, span.Length))
            {
                var rect = part.Translate(origin);
                if (span.Current) context.FillRectangle(span.Informational ? InformationBand : span.Caution ? CautionBand : RiskBand, rect);
                context.FillRectangle(color, new Rect(rect.Left, rect.Bottom - 2, Math.Max(rect.Width, 4), 2));
                context.FillRectangle(color, new Rect(2, rect.Top + 3, 3, Math.Max(1, rect.Height - 6)));
            }
        }
        for (int i = 0; i < editor.Errors.Count; i++)
        {
            var span = editor.Errors[i].Span;
            if (span.End > Text.Length) continue;
            var r = TextLayout.HitTestTextPosition(span.Start).Translate(origin);
            if (i == editor.CurrentError)
                context.FillRectangle(ErrorBand, new Rect(0, r.Top, Bounds.Width, r.Height));
            double width = span.Length == 0 ? 6 : Math.Max(6, r.Width);
            context.DrawLine(Underline, new Point(r.Left, r.Bottom - 1), new Point(r.Left + width, r.Bottom - 1));
            context.FillRectangle(Error, new Rect(2, r.Top + 3, 3, Math.Max(1, r.Height - 6)));
        }
        int row = 1;
        double y = 0;
        bool startOfLine = true;
        int logicalStart = 0;
        foreach (var line in TextLayout.TextLines)
        {
            if (startOfLine)
            {
                int end = Text.AsSpan(logicalStart).IndexOfAny('\r', '\n');
                bool current = CaretIndex >= logicalStart && (end < 0 || CaretIndex <= logicalStart + end);
                var text = new FormattedText(row.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(OperatingSystem.IsMacOS() ? "Menlo" : "Consolas"), 11, current ? Slide : Muted);
                context.DrawText(text, new Point(28 - text.Width, y + (line.Height - text.Height) / 2));
                row++;
            }
            startOfLine = line.NewLineLength > 0;
            if (startOfLine) logicalStart = Math.Min(Text.Length, line.FirstTextSourceIndex + line.Length);
            y += line.Height;
        }
    }
}
