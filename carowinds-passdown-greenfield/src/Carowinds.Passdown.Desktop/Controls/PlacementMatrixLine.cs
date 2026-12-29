using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 44B2: one line of the matrix, drawn as a single control: the headings (no <see cref="Row"/>), a group heading or a
/// person. The name stays in place and the cells move under it by <see cref="Offset"/>, the same for every line. With one
/// control a line and only the lines in view realized by the list, the size of the roster doesn't matter for drawing.
/// </summary>
public sealed class PlacementMatrixLine : Control
{
    /// <summary>Room for the name, which never scrolls away.</summary>
    public const double NameWidth = 152;

    public const double RowHeight = 25;

    public static readonly StyledProperty<PlacementMatrixRow?> RowProperty = AvaloniaProperty.Register<PlacementMatrixLine, PlacementMatrixRow?>(nameof(Row));
    public static readonly StyledProperty<IReadOnlyList<PlacementMatrixColumn>?> ColumnsProperty = AvaloniaProperty.Register<PlacementMatrixLine, IReadOnlyList<PlacementMatrixColumn>?>(nameof(Columns));
    public static readonly StyledProperty<bool> IsHeaderProperty = AvaloniaProperty.Register<PlacementMatrixLine, bool>(nameof(IsHeader));
    public static readonly StyledProperty<double> ColumnWidthProperty = AvaloniaProperty.Register<PlacementMatrixLine, double>(nameof(ColumnWidth), PlacementMatrixColumn.Width);
    public static readonly StyledProperty<double> OffsetProperty = AvaloniaProperty.Register<PlacementMatrixLine, double>(nameof(Offset));

    /// <summary>The selected cell's column on the selected line; -1 on every other.</summary>
    public static readonly StyledProperty<int> SelectedColumnProperty = AvaloniaProperty.Register<PlacementMatrixLine, int>(nameof(SelectedColumn), -1);
    public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<PlacementMatrixLine, bool>(nameof(IsSelected));
    public static readonly StyledProperty<IBrush?> BackgroundProperty = AvaloniaProperty.Register<PlacementMatrixLine, IBrush?>(nameof(Background));
    public static readonly StyledProperty<IBrush?> TextProperty = AvaloniaProperty.Register<PlacementMatrixLine, IBrush?>(nameof(Text));
    public static readonly StyledProperty<IBrush?> SecondaryProperty = AvaloniaProperty.Register<PlacementMatrixLine, IBrush?>(nameof(Secondary));
    public static readonly StyledProperty<IBrush?> RecentProperty = AvaloniaProperty.Register<PlacementMatrixLine, IBrush?>(nameof(Recent));
    public static readonly StyledProperty<IBrush?> DividerProperty = AvaloniaProperty.Register<PlacementMatrixLine, IBrush?>(nameof(Divider));

    static PlacementMatrixLine()
    {
        AffectsRender<PlacementMatrixLine>(RowProperty, ColumnsProperty, IsHeaderProperty, ColumnWidthProperty, OffsetProperty, SelectedColumnProperty, IsSelectedProperty, BackgroundProperty, TextProperty, SecondaryProperty, RecentProperty, DividerProperty);
        ClipToBoundsProperty.OverrideDefaultValue<PlacementMatrixLine>(true);
    }

    public PlacementMatrixRow? Row { get => GetValue(RowProperty); set => SetValue(RowProperty, value); }

    public IReadOnlyList<PlacementMatrixColumn>? Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

    public bool IsHeader { get => GetValue(IsHeaderProperty); set => SetValue(IsHeaderProperty, value); }

    public double ColumnWidth { get => GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }

    public double Offset { get => GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }

    public int SelectedColumn { get => GetValue(SelectedColumnProperty); set => SetValue(SelectedColumnProperty, value); }

    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    public IBrush? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public IBrush? Secondary { get => GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }

    public IBrush? Recent { get => GetValue(RecentProperty); set => SetValue(RecentProperty, value); }

    public IBrush? Divider { get => GetValue(DividerProperty); set => SetValue(DividerProperty, value); }

    /// <summary>The column under a point of this line, or -1 over the name or beside the cells.</summary>
    public int ColumnAt(double x)
    {
        var column = x < NameWidth ? -1 : (int)((x - NameWidth + Offset) / ColumnWidth);
        return column < (Columns?.Count ?? 0) ? column : -1;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var (width, height) = (Bounds.Width, Bounds.Height);
        context.DrawRectangle(Background, null, new Rect(Bounds.Size));
        if (Columns is not { } columns)
        {
            return;
        }

        var typeface = new Typeface(TextElement.GetFontFamily(this));
        var bold = new Typeface(typeface.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var line = new Pen(Divider);
        if (Row is { IsHeading: true } heading)
        {
            var title = Make(heading.Name, bold, 12, Secondary, width - 20);
            context.DrawText(title, new Point(12, (height - title.Height) / 2));
            return;
        }

        using (context.PushClip(new Rect(NameWidth, 0, Math.Max(0, width - NameWidth), height)))
        {
            var first = Math.Max(0, (int)(Offset / ColumnWidth));
            for (var i = first; i < columns.Count; i++)
            {
                var box = new Rect(NameWidth + (i * ColumnWidth) - Offset, 0, ColumnWidth, height);
                if (box.X >= width)
                {
                    break;
                }

                if (IsHeader)
                {
                    DrawHeading(context, columns[i], box, bold);
                }
                else if (Row?.Cells.ElementAtOrDefault(i) is { } cell)
                {
                    DrawCell(context, cell, box, typeface, bold);
                }

                context.DrawLine(line, box.TopLeft + new Point(0.5, 0), box.BottomLeft + new Point(0.5, 0));
                if (!IsHeader && IsSelected && i == SelectedColumn)
                {
                    context.DrawRectangle(null, new Pen(Text, 2), box.Deflate(1.5));
                }
            }
        }

        var name = Make(IsHeader ? "Dates, last placed" : Row?.Name ?? string.Empty, IsHeader || IsSelected ? bold : typeface, IsHeader ? 12 : 14, IsHeader ? Secondary : Text, NameWidth - 18);
        context.DrawText(name, new Point(12, IsHeader ? height - name.Height - 7 : (height - name.Height) / 2));
        if (Offset > 0)
        {
            context.DrawLine(new Pen(Secondary), new Point(NameWidth - 0.5, 0), new Point(NameWidth - 0.5, height));
        }

        context.DrawLine(line, new Point(0, height - 0.5), new Point(width, height - 0.5));
    }

    private void DrawHeading(DrawingContext context, PlacementMatrixColumn column, Rect box, Typeface bold)
    {
        var text = Make(column.ShortName, bold, 11.5, Secondary, box.Width - 4, lines: 3);
        var top = box.Height - text.Height - 7;
        context.DrawText(text, new Point(box.X + 2, top));
        if (column.Brush is { } brush)
        {
            context.DrawRectangle(brush, null, new Rect(box.X + 7, Math.Max(2, top - 7), box.Width - 14, 3));
        }
    }

    private void DrawCell(DrawingContext context, PlacementMatrixCell cell, Rect box, Typeface typeface, Typeface bold)
    {
        if (cell.CountText is null)
        {
            if (cell.IsPossible)
            {
                var dash = Make("–", typeface, 13, Secondary, box.Width);
                context.DrawText(dash, new Point(box.Center.X - (dash.Width / 2), (box.Height - dash.Height) / 2));
            }

            return;
        }

        if (cell.IsRecent)
        {
            context.DrawRectangle(Recent, null, box);
        }

        var count = Make(cell.CountText, bold, 13.5, Text, box.Width);
        var date = Make(cell.DateText!, typeface, 11.5, Text, box.Width);
        var x = box.Center.X - ((count.Width + 4 + date.Width) / 2);
        context.DrawText(count, new Point(x, (box.Height - count.Height) / 2));
        context.DrawText(date, new Point(x + count.Width + 4, (box.Height - count.Height) / 2 + (count.Baseline - date.Baseline)));
    }

    /// <summary>Laid-out texts by what makes them: the same few counts and dates fill most cells, and scrolling draws them all again.</summary>
    [ThreadStatic]
    private static Dictionary<(string Text, Typeface Typeface, double Size, IBrush? Brush, double Width, int Lines), FormattedText>? _made;

    private static FormattedText Make(string text, Typeface typeface, double size, IBrush? brush, double width, int lines = 1)
    {
        var made = _made ??= [];
        var key = (text, typeface, size, brush, width, lines);
        if (made.TryGetValue(key, out var known))
        {
            return known;
        }

        if (made.Count >= 2000)
        {
            made.Clear(); // other widths, themes or periods; never grows with use
        }

        return made[key] = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush)
        {
            MaxTextWidth = Math.Max(1, width),
            MaxLineCount = lines,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = lines > 1 ? TextAlignment.Center : TextAlignment.Left,
        };
    }
}
