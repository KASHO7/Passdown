using System.Globalization;
using System.Runtime.CompilerServices;
using Carowinds.Passdown.Documents.Associate;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>
/// Phase 40C (spec §24A.6): renders the placement as a wide assignment board (PNG) for posting in Teams, through the same
/// QuestPDF engine and embedded Lato font as the PDFs (no second rendering stack, no UI, no I/O). Always a white page,
/// whatever the application theme: a compact navy header with the date and effective hours (private buyout, manual hours
/// and changed Avenue / North Gate openings only when they apply); one softly tinted panel per location with Open and
/// Close side by side, names larger than labels; closed locations as a compact labelled list; a full-width Breaker /
/// Float footer. Two columns of panels (three for a large placement); the height grows with the content, so nothing is
/// clipped, truncated or shrunk. No gradients, shadows or icons.
/// </summary>
public static class PlacementImageRenderer
{
    /// <summary>Page width for two columns of panels. A small placement comes out at roughly 2.2–2.5 : 1.</summary>
    public const float TwoColumnWidthPoints = 640f;

    /// <summary>Page width for three columns of panels.</summary>
    public const float ThreeColumnWidthPoints = 900f;

    public const int RasterDpi = 192; // 2× for crisp text on high-DPI screens and in Teams

    private const float Gap = 6f;

    private const string Navy = "#17324D";
    private const string NavySubtle = "#C3D2E3";
    private const string Ink = "#1B1F24";
    private const string InkMuted = "#5A626C";
    private const string InkFaint = "#8A929B";
    private const string ClosedFill = "#F2F3F5";
    private const string ClosedBorder = "#E1E4E8";

    static PlacementImageRenderer()
    {
        // The PDF generator's static constructor sets the QuestPDF licence and registers the embedded fonts once.
        RuntimeHelpers.RunClassConstructor(typeof(AssociatePassdownPdfGenerator).TypeHandle);
    }

    /// <summary>The page width the board uses for <paramref name="table"/>.</summary>
    public static float WidthPointsFor(PlacementTable table) =>
        table.ColumnCount == 3 ? ThreeColumnWidthPoints : TwoColumnWidthPoints;

    /// <summary>The PNG bytes of <paramref name="table"/>. Throws when the table is empty (nothing to show).</summary>
    public static byte[] RenderPng(PlacementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.IsEmpty)
        {
            throw new InvalidOperationException("There is no placement to render.");
        }

        var document = Document.Create(container => container.Page(page =>
        {
            page.ContinuousSize(WidthPointsFor(table), Unit.Point);
            page.Margin(0);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(style => style.FontSize(10).FontColor(Ink).LineHeight(1.15f));
            page.Content().Padding(10).Column(column =>
            {
                column.Spacing(Gap);
                column.Item().Element(c => Header(c, table));
                if (table.Rows.Count > 0)
                {
                    column.Item().Element(c => Board(c, table));
                }

                if (table.ClosedLocations.Count > 0)
                {
                    column.Item().Element(c => ClosedList(c, table));
                }

                if (table.Breakers.Count > 0)
                {
                    column.Item().Element(c => BreakerFooter(c, table));
                }
            });
        }));

        return document.GenerateImages(new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = RasterDpi,
        }).First();
    }

    private static void Header(IContainer container, PlacementTable table)
    {
        container.Background(Navy).CornerRadius(3).PaddingVertical(8).PaddingHorizontal(12).Row(row =>
        {
            row.RelativeItem().Column(left =>
            {
                left.Item().Text(PlacementTable.Title).FontSize(13).Bold().FontColor(Colors.White);
                left.Item().Text(table.DateText).FontSize(9.5f).FontColor(NavySubtle);
            });

            row.ConstantItem(12);
            row.AutoItem().AlignRight().AlignMiddle().Column(right =>
            {
                right.Item().AlignRight().Text(text =>
                {
                    if (table.Park.IsOperating && table.HoursText is not null)
                    {
                        text.Span("Park hours  ").FontSize(8.5f).FontColor(NavySubtle);
                    }

                    text.Span(table.HoursLine).FontSize(11.5f).SemiBold().FontColor(Colors.White);
                });

                if (table.DetailLine is { } detail)
                {
                    right.Item().AlignRight().Text(detail).FontSize(9).FontColor(NavySubtle);
                }
            });
        });
    }

    private static void Board(IContainer container, PlacementTable table)
    {
        var columns = table.ColumnCount;
        container.Table(grid =>
        {
            grid.ColumnsDefinition(definition =>
            {
                for (var i = 0; i < columns; i++)
                {
                    definition.RelativeColumn();
                }
            });

            var lastRowStart = (table.Rows.Count - 1) / columns * columns;
            for (var i = 0; i < table.Rows.Count; i++)
            {
                var row = table.Rows[i];
                var isLastInRow = i % columns == columns - 1;
                grid.Cell()
                    .PaddingRight(isLastInRow ? 0 : Gap / 2)
                    .PaddingLeft(i % columns == 0 ? 0 : Gap / 2)
                    .PaddingBottom(i >= lastRowStart ? 0 : Gap)
                    .Element(c => Panel(c, row));
            }
        });
    }

    private static void Panel(IContainer container, PlacementTableRow row)
    {
        // The colour bar is a strip of the panel (not a border), so panel edges line up with the header.
        container.Row(strip =>
        {
            strip.ConstantItem(4).Background(row.ColorHex);
            strip.RelativeItem().Background(Tint(row.ColorHex, 0.20)).PaddingVertical(7).PaddingLeft(9).PaddingRight(10).Element(c => PanelContent(c, row));
        });
    }

    private static void PanelContent(IContainer container, PlacementTableRow row)
    {
        container.Column(panel =>
            {
                panel.Spacing(4);
                panel.Item().Text(text =>
                {
                    text.Span(row.DisplayName).FontSize(10).SemiBold().FontColor(Ink);
                    if (row.Number is { } number)
                    {
                        text.Span("  " + number).FontSize(8.5f).FontColor(InkMuted);
                    }
                });

                panel.Item().Row(shifts =>
                {
                    shifts.Spacing(10);
                    shifts.RelativeItem().Element(c => Shift(c, "OPEN", row.Open));
                    shifts.RelativeItem().Element(c => Shift(c, "CLOSE", row.Close));
                });
            });
    }

    private static void Shift(IContainer container, string label, string names)
    {
        container.Column(shift =>
        {
            shift.Item().Text(label).FontSize(7).SemiBold().LetterSpacing(0.06f).FontColor(InkMuted);
            if (names.Length == 0)
            {
                shift.Item().Text("—").FontSize(12).FontColor(InkFaint);
            }
            else
            {
                shift.Item().Text(names).FontSize(12).SemiBold().FontColor(Ink);
            }
        });
    }

    private static void ClosedList(IContainer container, PlacementTable table)
    {
        container.Background(ClosedFill).Border(0.75f).BorderColor(ClosedBorder).PaddingVertical(5).PaddingHorizontal(10).Row(row =>
        {
            row.AutoItem().AlignMiddle().PaddingRight(10).Text("Closed").FontSize(8.5f).SemiBold().FontColor(InkMuted);
            row.RelativeItem().Inlined(inline =>
            {
                inline.Spacing(4);
                inline.HorizontalSpacing(14);
                foreach (var closed in table.ClosedLocations)
                {
                    inline.Item().Row(chip =>
                    {
                        chip.AutoItem().AlignMiddle().Width(7).Height(7).Background(closed.ColorHex);
                        chip.AutoItem().PaddingLeft(5).Text(text =>
                        {
                            text.Span(closed.DisplayName).FontSize(9.5f).FontColor(Ink);
                            if (closed.Number is { } number)
                            {
                                text.Span(" " + number).FontSize(8).FontColor(InkMuted);
                            }
                        });
                    });
                }
            });
        });
    }

    private static void BreakerFooter(IContainer container, PlacementTable table)
    {
        container.Row(strip =>
        {
            strip.ConstantItem(4).Background(PlacementTableBuilder.BreakerColor);
            strip.RelativeItem().Background(Tint(PlacementTableBuilder.BreakerColor, 0.35)).PaddingVertical(6).PaddingLeft(9).PaddingRight(10).Row(row =>
            {
                row.AutoItem().AlignMiddle().PaddingRight(14).Text("Breaker / Float").FontSize(10).SemiBold();
                row.RelativeItem().AlignMiddle().Inlined(inline =>
                {
                    inline.Spacing(3);
                    inline.HorizontalSpacing(18);
                    foreach (var breaker in table.Breakers)
                    {
                        inline.Item().Text(text =>
                        {
                            text.Span(breaker.Slot + "  ").FontSize(7.5f).SemiBold().LetterSpacing(0.04f).FontColor(InkMuted);
                            text.Span(breaker.Name).FontSize(11).SemiBold().FontColor(Ink);
                        });
                    }
                });
            });
        });
    }

    /// <summary>The colour mixed with white: <paramref name="strength"/> 0 is white, 1 is the colour.</summary>
    internal static string Tint(string hex, double strength)
    {
        var value = hex.TrimStart('#');
        int Channel(int index) => int.Parse(value.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int Mix(int channel) => (int)Math.Round(255 - ((255 - channel) * strength));
        return $"#{Mix(Channel(0)):X2}{Mix(Channel(2)):X2}{Mix(Channel(4)):X2}";
    }
}
