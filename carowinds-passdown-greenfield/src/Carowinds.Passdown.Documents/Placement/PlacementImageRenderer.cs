using System.Globalization;
using System.Runtime.CompilerServices;
using Carowinds.Passdown.Documents.Associate;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>
/// Phase 40 (spec §24A.6): renders the placement table as a PNG for pasting into Teams, through the same QuestPDF engine
/// and embedded Lato font as the PDFs (no second rendering stack, no UI, no I/O). It keeps the workbook's look — a dark
/// title bar and one colour per location — in the application's style: the brand navy title bar with the date and park
/// hours, a colour stripe and soft tint per location, quiet dividers and Breaker / Float in its green. Every listed
/// location appears (closed ones greyed and marked Closed, unfilled ones with a dash) so the sheet never looks incomplete.
/// </summary>
public static class PlacementImageRenderer
{
    public const float WidthPoints = 520f;
    public const int RasterDpi = 192; // 2× for crisp text on high-DPI screens and in Teams

    private const string Navy = "#17324D";
    private const string NavySubtle = "#C9D6E5";
    private const string Ink = "#1B1F24";
    private const string InkMuted = "#4A525C";
    private const string Divider = "#E4E7EB";
    private const string HeaderFill = "#EEF0F3";
    private const string ClosedFill = "#F4F5F7";

    static PlacementImageRenderer()
    {
        // The PDF generator's static constructor sets the QuestPDF licence and registers the embedded fonts once.
        RuntimeHelpers.RunClassConstructor(typeof(AssociatePassdownPdfGenerator).TypeHandle);
    }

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
            page.ContinuousSize(WidthPoints, Unit.Point);
            page.Margin(0);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(style => style.FontSize(10.5f).FontColor(Ink));
            page.Content().Padding(12).Column(column =>
            {
                column.Item().Element(c => TitleBar(c, table));
                column.Item().Element(c => Grid(c, table));
            });
        }));

        return document.GenerateImages(new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = RasterDpi,
        }).First();
    }

    private static void TitleBar(IContainer container, PlacementTable table)
    {
        container.Background(Navy).PaddingVertical(9).PaddingHorizontal(12).Row(row =>
        {
            row.RelativeItem().Column(left =>
            {
                left.Item().Text(PlacementTable.Title).FontSize(14).Bold().FontColor(Colors.White);
                left.Item().Text(table.DateText).FontSize(10).FontColor(NavySubtle);
            });

            if (table.HoursText is { } hours)
            {
                row.AutoItem().AlignBottom().AlignRight().Text(text =>
                {
                    text.Span("Park hours  ").FontSize(9).FontColor(NavySubtle);
                    text.Span(hours).FontSize(10.5f).SemiBold().FontColor(Colors.White);
                });
            }
        });
    }

    private static void Grid(IContainer container, PlacementTable table)
    {
        container.BorderLeft(1).BorderRight(1).BorderBottom(1).BorderColor(Divider).Table(grid =>
        {
            grid.ColumnsDefinition(columns =>
            {
                columns.ConstantColumn(5);
                columns.RelativeColumn(2.1f);
                columns.RelativeColumn(1.5f);
                columns.RelativeColumn(1.5f);
            });

            grid.Header(header =>
            {
                header.Cell().Background(HeaderFill);
                header.Cell().Element(HeaderCell).Text("Location");
                header.Cell().Element(HeaderCell).Text("Open");
                header.Cell().Element(HeaderCell).Text("Close");
            });

            foreach (var row in table.Rows)
            {
                if (row.IsClosed)
                {
                    // Closed that day: the location stays listed (the sheet looks complete) but reads quietly.
                    grid.Cell().Background(Tint(row.ColorHex, 0.45));
                    grid.Cell().Element(c => BodyCell(c, ClosedFill)).Text(row.Location).FontColor(InkMuted);
                    grid.Cell().ColumnSpan(2).Element(c => BodyCell(c, ClosedFill)).Text("Closed").Italic().FontColor(InkMuted);
                    continue;
                }

                var tint = Tint(row.ColorHex, row.HasNames ? 0.22 : 0.10);
                grid.Cell().Background(row.ColorHex);
                grid.Cell().Element(c => BodyCell(c, tint)).Text(row.Location).Bold();
                grid.Cell().Element(c => BodyCell(c, tint)).Element(c => NameText(c, row.Open));
                grid.Cell().Element(c => BodyCell(c, tint)).Element(c => NameText(c, row.Close));
            }

            {
                var tint = Tint(PlacementTableBuilder.BreakerColor, 0.30);
                grid.Cell().BorderTop(3).BorderColor(Colors.White).Background(PlacementTableBuilder.BreakerColor);
                grid.Cell().BorderTop(2).BorderColor(Colors.White).Element(c => BodyCell(c, tint)).Text("Breaker / Float").Bold();
                grid.Cell().ColumnSpan(2).BorderTop(2).BorderColor(Colors.White).Element(c => BodyCell(c, tint)).Text(text =>
                {
                    if (table.Breakers.Count == 0)
                    {
                        text.Span("—").FontColor(InkMuted);
                    }

                    for (var i = 0; i < table.Breakers.Count; i++)
                    {
                        var breaker = table.Breakers[i];
                        text.Span(breaker.Slot + "  ").FontSize(9).FontColor(InkMuted);
                        text.Span(breaker.Name);
                        if (i < table.Breakers.Count - 1)
                        {
                            text.Span("     ");
                        }
                    }
                });
            }
        });
    }

    private static IContainer HeaderCell(IContainer container) =>
        container.Background(HeaderFill).PaddingVertical(5).PaddingHorizontal(9)
            .DefaultTextStyle(style => style.FontSize(9).SemiBold().FontColor(InkMuted));

    private static IContainer BodyCell(IContainer container, string background) =>
        container.Background(background).BorderTop(1).BorderColor(Colors.White).PaddingVertical(6).PaddingHorizontal(9);

    private static void NameText(IContainer container, string name)
    {
        if (name.Length == 0)
        {
            container.Text("—").FontColor(InkMuted);
        }
        else
        {
            container.Text(name);
        }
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
