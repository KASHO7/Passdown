using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 44B2: how often, as one small bar for each week (or longer unit). A bar without a date is a thin line. Decoration
/// beside its numbers: the line's own accessible name says the counts.
/// </summary>
public sealed class PlacementFrequencyBars : Control
{
    public static readonly StyledProperty<IReadOnlyList<int>?> ValuesProperty = AvaloniaProperty.Register<PlacementFrequencyBars, IReadOnlyList<int>?>(nameof(Values));
    public static readonly StyledProperty<int> MostProperty = AvaloniaProperty.Register<PlacementFrequencyBars, int>(nameof(Most), 1);
    public static readonly StyledProperty<IBrush?> BarBrushProperty = AvaloniaProperty.Register<PlacementFrequencyBars, IBrush?>(nameof(BarBrush));
    public static readonly StyledProperty<IBrush?> BaseBrushProperty = AvaloniaProperty.Register<PlacementFrequencyBars, IBrush?>(nameof(BaseBrush));

    static PlacementFrequencyBars() => AffectsRender<PlacementFrequencyBars>(ValuesProperty, MostProperty, BarBrushProperty, BaseBrushProperty);

    public IReadOnlyList<int>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }

    /// <summary>The value of a full-height bar, the same for every line on screen.</summary>
    public int Most { get => GetValue(MostProperty); set => SetValue(MostProperty, value); }

    public IBrush? BarBrush { get => GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }

    public IBrush? BaseBrush { get => GetValue(BaseBrushProperty); set => SetValue(BaseBrushProperty, value); }

    /// <summary>Where a bar starts and how wide it is; the labels above use the same.</summary>
    internal static (double Step, double Bar) Sizes(double width, int count)
    {
        var step = Math.Min(16, width / Math.Max(1, count));
        return (step, Math.Max(1, step - (step > 8 ? 3 : 1)));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Values is not { Count: > 0 } values)
        {
            return;
        }

        var (step, bar) = Sizes(Bounds.Width, values.Count);
        var height = Bounds.Height;
        for (var i = 0; i < values.Count; i++)
        {
            var isEmpty = values[i] == 0;
            var tall = isEmpty ? 2 : 4 + ((height - 4) * Math.Min(1, values[i] / (double)Math.Max(1, Most)));
            context.DrawRectangle(isEmpty ? BaseBrush : BarBrush, null, new Rect(i * step, height - tall, bar, tall));
        }
    }
}

/// <summary>The months or years above the bars. A label that would touch the one before it is left out.</summary>
public sealed class PlacementFrequencyAxis : Control
{
    public static readonly StyledProperty<IReadOnlyList<string>?> LabelsProperty = AvaloniaProperty.Register<PlacementFrequencyAxis, IReadOnlyList<string>?>(nameof(Labels));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<PlacementFrequencyAxis>();

    static PlacementFrequencyAxis() => AffectsRender<PlacementFrequencyAxis>(LabelsProperty, ForegroundProperty);

    public IReadOnlyList<string>? Labels { get => GetValue(LabelsProperty); set => SetValue(LabelsProperty, value); }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Labels is not { Count: > 0 } labels)
        {
            return;
        }

        var (step, _) = PlacementFrequencyBars.Sizes(Bounds.Width, labels.Count);
        var typeface = new Typeface(TextElement.GetFontFamily(this));
        var free = 0d;
        for (var i = 0; i < labels.Count; i++)
        {
            if (labels[i].Length == 0 || i * step < free)
            {
                continue;
            }

            var text = new FormattedText(labels[i], CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, Foreground);
            if ((i * step) + text.Width > Bounds.Width)
            {
                break;
            }

            context.DrawText(text, new Point(i * step, (Bounds.Height - text.Height) / 2));
            free = (i * step) + text.Width + 4;
        }
    }
}

/// <summary>Filled: recent. Ring: longer ago. Dash: none saved. The shapes differ, so colour is never the only sign.</summary>
public sealed class PlacementRecencyMark : Control
{
    public static readonly StyledProperty<PlacementRecency> RecencyProperty = AvaloniaProperty.Register<PlacementRecencyMark, PlacementRecency>(nameof(Recency));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<PlacementRecencyMark, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<PlacementRecencyMark, IBrush?>(nameof(Line));

    static PlacementRecencyMark() => AffectsRender<PlacementRecencyMark>(RecencyProperty, FillProperty, LineProperty);

    public PlacementRecency Recency { get => GetValue(RecencyProperty); set => SetValue(RecencyProperty, value); }

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        switch (Recency)
        {
            case PlacementRecency.Recent:
                context.DrawEllipse(Fill, null, center, 4.5, 4.5);
                break;
            case PlacementRecency.Older:
                context.DrawEllipse(null, new Pen(Line, 1.5), center, 3.75, 3.75);
                break;
            default:
                context.DrawLine(new Pen(Line, 1.5), center.WithX(center.X - 4), center.WithX(center.X + 4));
                break;
        }
    }
}

/// <summary>Three parts of one bar: recent (full), longer ago (light), none saved (outline). Beside their numbers.</summary>
public sealed class PlacementShareBar : Control
{
    public static readonly StyledProperty<IReadOnlyList<int>?> PartsProperty = AvaloniaProperty.Register<PlacementShareBar, IReadOnlyList<int>?>(nameof(Parts));
    public static readonly StyledProperty<int> MostProperty = AvaloniaProperty.Register<PlacementShareBar, int>(nameof(Most), 1);
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<PlacementShareBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<PlacementShareBar, IBrush?>(nameof(Line));

    static PlacementShareBar() => AffectsRender<PlacementShareBar>(PartsProperty, MostProperty, FillProperty, LineProperty);

    public IReadOnlyList<int>? Parts { get => GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public int Most { get => GetValue(MostProperty); set => SetValue(MostProperty, value); }

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Parts is not { Count: 3 } parts || Most <= 0)
        {
            return;
        }

        var x = 0d;
        for (var i = 0; i < 3; i++)
        {
            var width = Bounds.Width * parts[i] / Most;
            if (width <= 2)
            {
                continue;
            }

            var box = new Rect(x, 0, width - 2, Bounds.Height);
            if (i == 2)
            {
                context.DrawRectangle(null, new Pen(Line), box.Deflate(0.5), 2, 2);
            }
            else
            {
                using (context.PushOpacity(i == 0 ? 1 : 0.38))
                {
                    context.DrawRectangle(Fill, null, box, 2, 2);
                }
            }

            x += width;
        }
    }
}
