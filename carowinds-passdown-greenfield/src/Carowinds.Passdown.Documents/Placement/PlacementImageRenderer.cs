using System.Globalization;
using System.Runtime.CompilerServices;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Documents.DailyFeatureMath;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>Phase 40E: how roomy the picture is, chosen from the number of rows (spec §24A.6).</summary>
public enum PlacementPictureDensity
{
    /// <summary>1–4 rows.</summary>
    Spacious,

    /// <summary>5–7 rows.</summary>
    Comfortable,

    /// <summary>8–11 rows.</summary>
    Compact,

    /// <summary>12 or more rows.</summary>
    HighCapacity,
}

/// <summary>
/// Phase 40E (spec §24A.6): the measured layout of one placement picture — page width, column widths and type sizes.
/// Computed from the actual text with the embedded Lato metrics (no UI, no I/O beyond the embedded font), so the preview,
/// Copy Picture and the Morning Message all get the same picture.
/// </summary>
public sealed record PlacementPictureLayout(
    PlacementPictureDensity Density,
    float PageWidth,
    float Margin,
    float LocationColumnWidth,
    float NameColumnWidth,
    float TitleSize,
    float LocationSize,
    float NumberSize,
    float NameSize,
    float BreakerNameSize,
    float RowPadding,
    bool NumberInline);

/// <summary>
/// Phase 40E (spec §24A.6, owner-approved warm redesign 2026-12-11; supersedes the Phase 40C panel board): renders the
/// placement as a warm editorial notice (PNG) for posting in Teams, through the same QuestPDF engine and embedded Lato
/// font as the PDFs (no second rendering stack, no UI, no I/O). Warm off-white page whatever the application theme; two
/// small accents over "Carowinds · Admissions", the title and the date, with the park hours on the right; one continuous
/// list — Location | Opening | Closing under one set of headings, a soft colour accent per location, hairline separators;
/// a tinted Breaker section with every breaker as an equal name (no AM / PM labels). The density, type sizes and column
/// widths follow the measured content; names wrap and rows grow, so nothing is clipped, truncated or shrunk below a
/// readable size, and there is no limit on the number of locations. No gradients, shadows, icons or banners.
/// </summary>
public static class PlacementImageRenderer
{
    public const int RasterDpi = 192; // 192 / 72 ≈ 2.67 px per point: about 2,000–2,500 px wide

    public const float MaxPageWidth = 960f;

    private const float MinNameColumn = 118f;

    private const float MaxLocationColumn = 300f;
    private const float AccentWidth = 5f;
    private const float AccentGap = 14f;
    private const float CellPadding = 14f;

    private const string Background = "#FFFDF8";
    private const string Ink = "#253C43";
    private const string InkSecondary = "#626C6D";
    private const string InkMuted = "#687568";
    private const string InkFaint = "#A9AEA6";
    private const string Separator = "#E2E1D9";
    private const string Rule = "#CFCDC4";
    private const string Gold = "#D39832";
    private const string Green = "#769A89";
    private const string BreakerFill = "#E9EDDF";
    private const string BreakerInk = "#344B3C";
    private const string OpeningInk = "#536E58";
    private const string ClosingInk = "#536775";

    private static readonly Lazy<(TrueTypeFont Regular, TrueTypeFont SemiBold, TrueTypeFont Bold)?> Fonts = new(LoadFonts);

    static PlacementImageRenderer()
    {
        // The PDF generator's static constructor sets the QuestPDF licence and registers the embedded fonts once.
        RuntimeHelpers.RunClassConstructor(typeof(AssociatePassdownPdfGenerator).TypeHandle);
    }

    /// <summary>The density for <paramref name="rowCount"/> rows.</summary>
    public static PlacementPictureDensity DensityFor(int rowCount) => rowCount switch
    {
        <= 4 => PlacementPictureDensity.Spacious,
        <= 7 => PlacementPictureDensity.Comfortable,
        <= 11 => PlacementPictureDensity.Compact,
        _ => PlacementPictureDensity.HighCapacity,
    };

    /// <summary>Measures <paramref name="table"/> and chooses its page width, column widths and type sizes.</summary>
    public static PlacementPictureLayout LayoutFor(PlacementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var density = DensityFor(table.Rows.Count);

        // Sizes ease from roomy to compact as rows are added: scale = 4 / rows (1 up to four rows). Each size is
        // min + range × scale, so a row's height falls more slowly than the row count grows — the picture only ever gets
        // taller with another location, and names never drop below 15 pt.
        var scale = 4f / Math.Max(4, table.Rows.Count);
        float Ease(float min, float max) => min + ((max - min) * scale);
        var title = Ease(24f, 32f);
        var location = Ease(13.5f, 18f);
        var number = Ease(10f, 11f);
        var name = Ease(15f, 23f);
        var breaker = Ease(14.5f, 21f);
        var padding = Ease(4f, 14f);
        var margin = Ease(26f, 34f);
        var inline = density is PlacementPictureDensity.Compact or PlacementPictureDensity.HighCapacity;
        var minWidth = 760f + (40f * (1 - scale));

        var locationText = table.Rows.Select(r => inline
                ? Measure(r.DisplayName, location, semiBold: true) + (r.Number is { } n ? 6 + Measure(n, number) : 0)
                : Math.Max(Measure(r.DisplayName, location, semiBold: true), r.Number is { } n2 ? Measure(n2, number) : 0))
            .DefaultIfEmpty(0)
            .Max();
        var locationColumn = Math.Max(locationText, Measure("Location", 11)) + AccentWidth + AccentGap + CellPadding;

        // A very long location name wraps rather than taking width from the people's names.
        locationColumn = Math.Min(locationColumn, MaxLocationColumn);
        var nameText = table.Rows.SelectMany(r => r.OpenLines.Concat(r.CloseLines))
            .Select(line => Measure(line, name, semiBold: !PlacementTable.IsClosedWord(line)))
            .DefaultIfEmpty(0)
            .Max();
        var nameColumn = Math.Max(MinNameColumn, Math.Max(nameText, Measure("Opening", 13, semiBold: true)) + 2 * CellPadding);

        var headerLeft = Math.Max(Measure(table.Title, title, bold: true), Measure(PlacementTable.Kicker, 11));
        var headerRight = Math.Max(Measure(table.CompactHoursLine, 19, semiBold: true), table.DetailLine is { } detail ? Measure(detail, 11) : 0);
        var header = 2 * margin + headerLeft + 40 + headerRight;
        var content = 2 * margin + locationColumn + 2 * nameColumn;
        var page = Math.Min(MaxPageWidth, Math.Max(minWidth, Math.Max(content, header)));

        var available = page - 2 * margin;
        if (locationColumn + 2 * nameColumn > available)
        {
            // Too wide: names wrap first (never below a readable column), then the location column.
            nameColumn = Math.Max(MinNameColumn, (available - locationColumn) / 2);
            locationColumn = Math.Max(available - 2 * nameColumn, available * 0.3f);
            nameColumn = (available - locationColumn) / 2;
        }
        else
        {
            // Room to spare: give it to the columns (more to the names) instead of leaving a margin.
            var extra = available - (locationColumn + 2 * nameColumn);
            locationColumn += extra * 0.4f;
            nameColumn += extra * 0.3f;
        }

        return new PlacementPictureLayout(density, page, margin, locationColumn, nameColumn, title, location, number, name, breaker, padding, inline);
    }

    /// <summary>The PNG bytes of <paramref name="table"/>. Throws when the table is empty (nothing to show).</summary>
    public static byte[] RenderPng(PlacementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.IsEmpty)
        {
            throw new InvalidOperationException("There is no placement to render.");
        }

        var layout = LayoutFor(table);
        var document = Document.Create(container => container.Page(page =>
        {
            page.ContinuousSize(layout.PageWidth, Unit.Point);
            page.Margin(0);
            page.PageColor(Background);
            page.DefaultTextStyle(style => style.FontSize(11).FontColor(Ink).LineHeight(1.12f));
            page.Content().PaddingHorizontal(layout.Margin).PaddingTop(layout.Margin * 0.85f).PaddingBottom(layout.Margin).Column(column =>
            {
                column.Item().Element(c => Header(c, table, layout));
                column.Item().PaddingTop(layout.Density == PlacementPictureDensity.Spacious ? 18 : 14).LineHorizontal(1).LineColor(Rule);
                if (table.Rows.Count > 0)
                {
                    column.Item().Element(c => Headings(c, layout));
                    foreach (var row in table.Rows)
                    {
                        column.Item().Element(c => AssignmentRow(c, row, layout));
                    }
                }

                if (table.BreakerNames.Count > 0)
                {
                    column.Item().PaddingTop(table.Rows.Count > 0 ? 16 : 18).Element(c => BreakerSection(c, table, layout));
                }
            });
        }));

        return document.GenerateImages(new ImageGenerationSettings
        {
            ImageFormat = ImageFormat.Png,
            RasterDpi = RasterDpi,
        }).First();
    }

    private static void Header(IContainer container, PlacementTable table, PlacementPictureLayout layout)
    {
        container.Row(row =>
        {
            row.RelativeItem().Column(left =>
            {
                left.Item().PaddingBottom(9).Row(accents =>
                {
                    accents.AutoItem().Width(34).Height(3.5f).Background(Gold);
                    accents.AutoItem().PaddingLeft(5).Width(16).Height(3.5f).Background(Green);
                });
                left.Item().Text(PlacementTable.Kicker).FontSize(11).LetterSpacing(0.04f).FontColor(InkSecondary);
                left.Item().PaddingTop(2).Text(table.Title).FontSize(layout.TitleSize).Bold().FontColor(Ink).LineHeight(1.05f);
            });

            row.ConstantItem(24);
            row.AutoItem().AlignBottom().PaddingBottom(2).Column(right =>
            {
                if (table.HasHours)
                {
                    right.Item().AlignRight().Text("Park hours").FontSize(10.5f).FontColor(InkSecondary);
                }

                right.Item().AlignRight().Text(table.CompactHoursLine).FontSize(19).SemiBold().FontColor(Ink);
                if (table.DetailLine is { } detail)
                {
                    right.Item().AlignRight().Text(detail).FontSize(11).FontColor(InkSecondary);
                }
            });
        });
    }

    private static void Headings(IContainer container, PlacementPictureLayout layout)
    {
        container.PaddingTop(10).PaddingBottom(4).Row(row =>
        {
            row.ConstantItem(layout.LocationColumnWidth).PaddingLeft(AccentWidth + AccentGap).AlignBottom()
                .Text("Location").FontSize(11).FontColor(InkMuted);
            row.ConstantItem(layout.NameColumnWidth).AlignCenter().AlignBottom().Text("Opening").FontSize(13).SemiBold().FontColor(OpeningInk);
            row.ConstantItem(layout.NameColumnWidth).AlignCenter().AlignBottom().Text("Closing").FontSize(13).SemiBold().FontColor(ClosingInk);
        });
    }

    private static void AssignmentRow(IContainer container, PlacementTableRow row, PlacementPictureLayout layout)
    {
        container.BorderBottom(0.75f).BorderColor(Separator).Row(line =>
        {
            line.ConstantItem(layout.LocationColumnWidth).Row(location =>
            {
                location.ConstantItem(AccentWidth).PaddingVertical(Math.Max(3, layout.RowPadding * 0.45f)).CornerRadius(2).Background(Tint(row.ColorHex, 0.62));
                location.ConstantItem(AccentGap);
                location.RelativeItem().AlignMiddle().PaddingVertical(layout.RowPadding).PaddingRight(CellPadding).Column(text =>
                {
                    text.Item().Text(name =>
                    {
                        name.Span(row.DisplayName).FontSize(layout.LocationSize).SemiBold().FontColor(Ink);
                        if (layout.NumberInline && row.Number is { } number)
                        {
                            name.Span("  " + number).FontSize(layout.NumberSize).FontColor(InkSecondary);
                        }
                    });

                    if (!layout.NumberInline && row.Number is { } below)
                    {
                        text.Item().PaddingTop(1).Text(below).FontSize(layout.NumberSize).FontColor(InkSecondary);
                    }
                });
            });

            line.ConstantItem(layout.NameColumnWidth).Element(c => Names(c, row.OpenLines, layout));
            line.ConstantItem(layout.NameColumnWidth).Element(c => Names(c, row.CloseLines, layout));
        });
    }

    private static void Names(IContainer container, IReadOnlyList<string> lines, PlacementPictureLayout layout)
    {
        container.AlignMiddle().PaddingVertical(layout.RowPadding).PaddingHorizontal(CellPadding * 0.6f).Column(column =>
        {
            if (lines.Count == 0)
            {
                column.Item().AlignCenter().Text("—").FontSize(layout.NameSize * 0.85f).FontColor(InkFaint);
                return;
            }

            foreach (var line in lines)
            {
                var text = column.Item().AlignCenter().Text(line).FontSize(layout.NameSize);
                if (PlacementTable.IsClosedWord(line))
                {
                    text.FontColor(InkSecondary); // a status, not a person: plain weight, quieter colour
                }
                else
                {
                    text.SemiBold().FontColor(Ink);
                }
            }
        });
    }

    private static void BreakerSection(IContainer container, PlacementTable table, PlacementPictureLayout layout)
    {
        var vertical = layout.Density switch
        {
            PlacementPictureDensity.Spacious => 16f,
            PlacementPictureDensity.Comfortable => 13f,
            _ => 10f,
        };

        container.Background(BreakerFill).CornerRadius(4).PaddingVertical(vertical).PaddingHorizontal(AccentWidth + AccentGap).Row(row =>
        {
            row.ConstantItem(Math.Max(90, layout.LocationColumnWidth - AccentWidth - AccentGap)).AlignMiddle()
                .Text("Breaker").FontSize(layout.LocationSize).SemiBold().FontColor(BreakerInk);
            row.RelativeItem().AlignMiddle().Inlined(names =>
            {
                names.Spacing(6);
                names.HorizontalSpacing(layout.BreakerNameSize * 2f);
                foreach (var name in table.BreakerNames)
                {
                    names.Item().Text(name).FontSize(layout.BreakerNameSize).SemiBold().FontColor(BreakerInk);
                }
            });
        });
    }

    /// <summary>
    /// The advance width of <paramref name="text"/> in points with the embedded Lato face (kerning ignored, so slightly
    /// generous). Falls back to an average glyph width when the fonts cannot be read.
    /// </summary>
    internal static float Measure(string text, float size, bool semiBold = false, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        if (Fonts.Value is not { } fonts)
        {
            return text.Length * size * 0.56f;
        }

        var font = bold ? fonts.Bold : semiBold ? fonts.SemiBold : fonts.Regular;
        double units = 0; // em
        foreach (var rune in text.EnumerateRunes())
        {
            units += font.TryGetGlyph(rune.Value, out var glyph) ? font.GetMetrics(glyph).Advance : 0.56; // advances are in ems
        }

        return (float)(units * size);
    }

    private static (TrueTypeFont, TrueTypeFont, TrueTypeFont)? LoadFonts()
    {
        try
        {
            return (
                new TrueTypeFont(MathFontSet.ReadEmbeddedFont("LatoFont.Lato-Regular.ttf"), "Lato"),
                new TrueTypeFont(MathFontSet.ReadEmbeddedFont("LatoFont.Lato-SemiBold.ttf"), "Lato SemiBold"),
                new TrueTypeFont(MathFontSet.ReadEmbeddedFont("LatoFont.Lato-Bold.ttf"), "Lato Bold"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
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
