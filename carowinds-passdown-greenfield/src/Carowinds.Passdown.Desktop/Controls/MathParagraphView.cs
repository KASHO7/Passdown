using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Carowinds.Passdown.Documents.DailyFeatureMath;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 21D: draws a Daily Feature laid out by the shared <see cref="MathParagraphRenderer"/> — the
/// same vector outlines the PDFs print — at the control's own width, in the inherited theme
/// foreground (so it follows light/dark mode). Purely presentational: no data access, no network.
/// </summary>
public sealed class MathParagraphView : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MathParagraphView, string?>(nameof(Text));

    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<MathParagraphView, double>(nameof(FontSize), 14);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MathParagraphView>();

    /// <summary>
    /// Phase 42A (UX-02): the most lines drawn; 0 (the default, used by the Associate preview) draws every line. When the
    /// layout has more lines than this, the rest are left out and an ellipsis follows the last line drawn — the
    /// Dashboard's compact Daily Feature summary, which as plain text was already two lines with an ellipsis.
    /// </summary>
    public static readonly StyledProperty<int> MaxLinesProperty =
        AvaloniaProperty.Register<MathParagraphView, int>(nameof(MaxLines));

    private const string Ellipsis = "…";

    private MathRenderedParagraph? _paragraph;
    private int _drawnLineLimit;
    private IReadOnlyList<(double Top, Geometry Fill, IReadOnlyList<Geometry> Strokes, MathRenderedLine Line)> _geometry = [];

    static MathParagraphView()
    {
        AffectsMeasure<MathParagraphView>(TextProperty, FontSizeProperty, MaxLinesProperty);
        AffectsRender<MathParagraphView>(ForegroundProperty);
    }

    public int MaxLines
    {
        get => GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>True when <see cref="MaxLines"/> left lines out (an ellipsis is drawn).</summary>
    public bool IsTrimmed { get; private set; }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The current layout (test seam); null when there is nothing to draw.</summary>
    public MathRenderedParagraph? Paragraph => _paragraph;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 560;
        var text = Text;
        var renderer = MathParagraphRenderer.Shared;
        if (string.IsNullOrEmpty(text) || renderer is null)
        {
            SetParagraph(null);
            return default;
        }

        // With a line limit the lines are laid out an ellipsis narrower, so one always fits after the last line drawn.
        var maxLines = Math.Max(0, MaxLines);
        var layoutWidth = maxLines > 0 ? Math.Max(20, width - EllipsisText(Brushes.Black).Width - 2) : width;
        var paragraph = renderer.Render(text, layoutWidth, new MathParagraphStyle(FontSize, 1.35, ItalicProse: false));
        if (!ReferenceEquals(paragraph, _paragraph) || maxLines != _drawnLineLimit)
        {
            SetParagraph(paragraph, maxLines);
        }

        return paragraph is null ? default : new Size(width, _geometry.Sum(g => g.Line.Height));
    }

    private void SetParagraph(MathRenderedParagraph? paragraph, int maxLines = 0)
    {
        _paragraph = paragraph;
        _drawnLineLimit = maxLines;
        var lines = paragraph?.Lines ?? [];
        IsTrimmed = maxLines > 0 && lines.Count > maxLines;
        var geometry = new List<(double, Geometry, IReadOnlyList<Geometry>, MathRenderedLine)>();
        var top = 0.0;
        foreach (var line in IsTrimmed ? lines.Take(maxLines) : lines)
        {
            geometry.Add((top, BuildFill(line.Fill), line.Strokes.Select(BuildStroke).ToList(), line));
            top += line.Height;
        }

        _geometry = geometry;
        InvalidateVisual();
    }

    private FormattedText EllipsisText(IBrush brush) =>
        new(Ellipsis, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, FontSize, brush);

    public override void Render(DrawingContext context)
    {
        var brush = Foreground ?? Brushes.Black;
        foreach (var (top, fill, strokes, line) in _geometry)
        {
            using (context.PushTransform(Matrix.CreateTranslation(0, top)))
            {
                context.DrawGeometry(brush, null, fill);
                for (var i = 0; i < strokes.Count; i++)
                {
                    var pen = new Pen(brush, line.Strokes[i].Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    context.DrawGeometry(null, pen, strokes[i]);
                }
            }
        }

        if (IsTrimmed && _geometry.Count > 0)
        {
            // After the last glyph drawn (the line's own width is the layout width, not its content).
            var (top, fill, strokes, line) = _geometry[^1];
            var right = strokes.Select(stroke => stroke.Bounds.Right).Append(fill.Bounds.Right).Max();
            var ellipsis = EllipsisText(brush);
            context.DrawText(ellipsis, new Point(Math.Max(0, right) + 1, top + line.Baseline - ellipsis.Baseline));
        }
    }

    private static Geometry BuildFill(IReadOnlyList<PathCommand> commands)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.SetFillRule(FillRule.NonZero);
        var open = false;
        foreach (var c in commands)
        {
            switch (c.Verb)
            {
                case PathVerb.MoveTo:
                    if (open)
                    {
                        ctx.EndFigure(true);
                    }

                    ctx.BeginFigure(new Point(c.X, c.Y), isFilled: true);
                    open = true;
                    break;
                case PathVerb.LineTo:
                    ctx.LineTo(new Point(c.X, c.Y));
                    break;
                case PathVerb.QuadTo:
                    ctx.QuadraticBezierTo(new Point(c.X1, c.Y1), new Point(c.X, c.Y));
                    break;
                case PathVerb.Close:
                    if (open)
                    {
                        ctx.EndFigure(true);
                        open = false;
                    }

                    break;
            }
        }

        if (open)
        {
            ctx.EndFigure(true);
        }

        return geometry;
    }

    private static Geometry BuildStroke(MathStroke stroke)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        for (var i = 0; i < stroke.Points.Count; i++)
        {
            var point = new Point(stroke.Points[i].X, stroke.Points[i].Y);
            if (i == 0)
            {
                ctx.BeginFigure(point, isFilled: false);
            }
            else
            {
                ctx.LineTo(point);
            }
        }

        if (stroke.Points.Count > 0)
        {
            ctx.EndFigure(false);
        }

        return geometry;
    }
}
