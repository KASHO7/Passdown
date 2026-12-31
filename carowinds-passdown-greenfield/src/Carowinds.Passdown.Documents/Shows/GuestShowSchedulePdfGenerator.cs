using Carowinds.Passdown.Documents.Associate;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Carowinds.Passdown.Documents.Shows;

/// <summary>Phase 41A: one generated guest Shows printout.</summary>
/// <param name="TextSize">RC.19 Stage 8: the size of show names and times, in points.</param>
/// <param name="Columns">RC.19 Stage 8: 1, or 2 when the list runs down two columns.</param>
public sealed record GuestShowSchedulePdf(byte[] Bytes, DateOnly Date, int PageCount, float TextSize = 0, int Columns = 1);

/// <summary>Phase 41A: generates the guest Shows printout. A seam so the Desktop view model is testable without QuestPDF.</summary>
public interface IGuestShowSchedulePdfGenerator
{
    GuestShowSchedulePdf Generate(GuestShowScheduleDocumentModel model, CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 41A (docs/phase41a-guest-shows-printing.md): the guest-facing Shows handout — US Letter portrait,
/// black on white (no colour carries meaning), the embedded Lato faces every Passdown PDF uses, and the same
/// QuestPDF engine, fonts and PDFium preview/print path as the Associate Passdown. It is a separate document,
/// not a Passdown template: the Associate Passdown templates, their pagination and finalized History PDFs are
/// untouched. No database, network, filesystem or UI access; the same model always gives the same layout.
/// <para>
/// Size (RC.19 Stage 8, spec §12.1): one page with the largest text that fits. One column (name and venue left, times
/// right) is preferred; two columns (times under the name) are used when they allow clearly larger text. Text is never
/// smaller than <see cref="SmallestTextSize"/>: a schedule that doesn't fit then takes the fewest pages that hold it, again
/// with the largest text for that number. Every choice is a real render whose pages were counted, so nothing is estimated.
/// </para>
/// <para>
/// Layout: the title and full date on page one (a compact "continued" heading on later pages), then one row per show.
/// Names wrap and are never clipped; times wrap between times, never inside one. The labels repeat on every page, a row
/// is never split across pages or columns, and the source / schedule-change note follows the last row. Page numbers
/// appear only when the printout has more than one page.
/// </para>
/// </summary>
public sealed partial class GuestShowSchedulePdfGenerator : IGuestShowSchedulePdfGenerator
{
    /// <summary>Show names and times are never printed smaller than this (points). Venues are never below 10, the note 9.5.</summary>
    public const float SmallestTextSize = 12f;

    /// <summary>A short schedule isn't blown up beyond this; two columns have room for less.</summary>
    internal const float LargestTextSize = 20f;
    private const float LargestTwoColumnTextSize = 16.5f;
    private const float Step = 0.25f;

    /// <summary>One list is easier to read than two, so two columns have to be worth it.</summary>
    private const float TwoColumnGain = 1f;

    private const float NameColumnWeight = 0.82f;
    private const float TimesColumnWeight = 1.18f;
    private const float ColumnGap = 20f;
    private const float TwoColumnGap = 28f;
    private const string Ink = "#000000";
    private const string Muted = "#3A3A3A";
    private const string Rule = "#9E9E9E";

    static GuestShowSchedulePdfGenerator()
    {
        // The Passdown generator's one-time setup (QuestPDF licence, embedded Lato and math fonts) — shared, never duplicated.
        AssociatePassdownPdfGenerator.EnsureInitialized();
    }

    public GuestShowSchedulePdf Generate(GuestShowScheduleDocumentModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Shows.Count == 0)
        {
            throw new ArgumentException("A guest show schedule needs at least one show; an empty schedule is never printed.", nameof(model));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var smallest = Best(model, new Layout(SmallestTextSize, 1), new Layout(SmallestTextSize, 2), cancellationToken);
        // One page if it can be, else the fewest pages that hold everything at the smallest size.
        var pages = smallest.Pages;
        var single = Largest(model, 1, LargestTextSize, pages, cancellationToken);
        var pair = single is { Layout.TextSize: > LargestTwoColumnTextSize - TwoColumnGain } ? null : Largest(model, 2, LargestTwoColumnTextSize, pages, cancellationToken);
        var chosen = single is null ? pair ?? smallest
            : pair is not null && pair.Layout.TextSize >= single.Layout.TextSize + TwoColumnGain ? pair : single;

        // A footer shown only "when there is more than one page" (ShowIf on TotalPages) made QuestPDF emit blank
        // duplicate pages for long schedules, so the page count is measured first. Rendered is measured with the numbers
        // a longer printout carries, so the chosen render is the final one.
        cancellationToken.ThrowIfCancellationRequested();
        return new GuestShowSchedulePdf(chosen.Bytes, model.Date, chosen.Pages, chosen.Layout.TextSize, chosen.Layout.Columns);
    }

    private sealed record Rendered(Layout Layout, byte[] Bytes, int Pages);

    private static Rendered Best(GuestShowScheduleDocumentModel model, Layout one, Layout two, CancellationToken cancellationToken)
    {
        var first = Measure(model, one, 1, cancellationToken);
        if (first.Pages == 1)
        {
            return first;
        }

        var second = Measure(model, two, 1, cancellationToken);
        return second.Pages < first.Pages ? second : first;
    }

    /// <summary>The largest text with which the schedule takes at most <paramref name="pages"/> pages, or null when even the smallest takes more.</summary>
    private static Rendered? Largest(GuestShowScheduleDocumentModel model, int columns, float largest, int pages, CancellationToken cancellationToken)
    {
        Rendered? best = null;
        var (low, high) = (0, (int)((largest - SmallestTextSize) / Step));
        for (var tried = high; low <= high; tried = (low + high + 1) / 2) // the largest first: a short schedule is done at once
        {
            var candidate = Measure(model, new Layout(SmallestTextSize + (tried * Step), columns), pages, cancellationToken);
            if (candidate.Pages <= pages)
            {
                (best, low) = (candidate, tried + 1);
            }
            else
            {
                high = tried - 1;
            }
        }

        return best;
    }

    /// <summary>Renders without page numbers for one page, with them when more are expected or turn out to be needed.</summary>
    private static Rendered Measure(GuestShowScheduleDocumentModel model, Layout layout, int expectedPages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = Render(model, layout, withPageNumbers: expectedPages > 1);
        var pages = CountPages(bytes);
        if (pages > 1 && expectedPages == 1)
        {
            bytes = Render(model, layout, withPageNumbers: true);
            pages = CountPages(bytes);
        }
        else if (pages == 1 && expectedPages > 1)
        {
            bytes = Render(model, layout, withPageNumbers: false);
        }

        return new Rendered(layout, bytes, pages);
    }

    private static byte[] Render(GuestShowScheduleDocumentModel model, Layout layout, bool withPageNumbers) =>
        Document.Create(container => container.Page(page => Compose(page, model, layout, withPageNumbers)))
            .WithMetadata(new DocumentMetadata
            {
                Title = $"{GuestShowScheduleDocumentModel.Title} — {model.DateText}",
                Author = "Carowinds",
                Subject = "Show schedule",
                Creator = "Carowinds Operations",
                Producer = "Carowinds Operations",
            })
            .GeneratePdf();

    /// <summary>
    /// The number of page objects (<c>/Type /Page</c>, not the <c>/Pages</c> tree nodes) in our own QuestPDF output.
    /// Counting leaves rather than reading one <c>/Count</c> stays right when the writer splits the page tree.
    /// </summary>
    internal static int CountPages(byte[] pdfBytes) =>
        Math.Max(1, PageObjectPattern().Matches(System.Text.Encoding.Latin1.GetString(pdfBytes)).Count);

    [System.Text.RegularExpressions.GeneratedRegex(@"/Type\s*/Page(?![s\w])")]
    private static partial System.Text.RegularExpressions.Regex PageObjectPattern();

    /// <summary>Everything that depends on the size of names and times, for one render.</summary>
    private sealed record Layout(float TextSize, int Columns)
    {
        public float TitleSize => Math.Clamp(TextSize * 1.75f, 22, 28);

        public float DateSize => Math.Clamp(TextSize * 1.15f, 14, 18);

        public float VenueSize => Math.Max(10, TextSize * 0.78f);

        public float RowPadding => TextSize * 0.45f;

        public float TimeLineGap => TextSize * 0.15f;

        public float TimeGap => TextSize;
    }

    private static void Compose(PageDescriptor page, GuestShowScheduleDocumentModel model, Layout layout, bool withPageNumbers)
    {
        page.Size(PageSizes.Letter);
        page.MarginHorizontal(46);
        page.MarginVertical(42); // inside what office printers can reach
        page.PageColor(Colors.White);
        page.DefaultTextStyle(style => style.FontSize(12).FontColor(Ink).LineHeight(1.2f));

        page.Header().Column(header =>
        {
            header.Item().ShowOnce().Column(first =>
            {
                first.Item().Text(GuestShowScheduleDocumentModel.Title).FontSize(layout.TitleSize).Bold();
                first.Item().PaddingTop(4).Text(model.DateText).FontSize(layout.DateSize).SemiBold();
                first.Item().PaddingTop(10).LineHorizontal(1.5f).LineColor(Ink);
            });
            header.Item().SkipOnce().Column(later =>
            {
                later.Item().Text(text =>
                {
                    text.Span(GuestShowScheduleDocumentModel.Title).FontSize(13).Bold();
                    text.Span($"  ·  {model.DateText} (continued)").FontSize(11).FontColor(Muted);
                });
                later.Item().PaddingTop(8).LineHorizontal(1f).LineColor(Ink);
            });
            if (layout.Columns > 1)
            {
                Label(header.Item().PaddingTop(12), "SHOWS AND SHOWTIMES");
            }
        });

        page.Content().PaddingTop(layout.Columns > 1 ? 2 : 12).Column(content =>
        {
            if (layout.Columns == 1)
            {
                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns => columns.RelativeColumn());

                    table.Header(head => head.Cell().PaddingBottom(4).BorderBottom(0.75f).BorderColor(Rule).Row(row =>
                    {
                        Label(row.RelativeItem(NameColumnWeight), "SHOW");
                        row.ConstantItem(ColumnGap);
                        Label(row.RelativeItem(TimesColumnWeight), "SHOWTIMES");
                    }));

                    foreach (var show in model.Shows)
                    {
                        // One cell per show: a row is moved whole to the next page rather than split.
                        ShowRow(table.Cell(), layout).Row(row =>
                        {
                            row.RelativeItem(NameColumnWeight).Column(name => NameAndVenue(name, show, layout));
                            row.ConstantItem(ColumnGap);
                            Times(row.RelativeItem(TimesColumnWeight), show, layout);
                        });
                    }
                });
            }
            else
            {
                content.Item().MultiColumn(columns =>
                {
                    columns.Columns(2);
                    columns.Spacing(TwoColumnGap);
                    columns.BalanceHeight();
                    columns.Content().Column(list =>
                    {
                        foreach (var show in model.Shows)
                        {
                            ShowRow(list.Item(), layout).Column(row =>
                            {
                                NameAndVenue(row, show, layout);
                                Times(row.Item().PaddingTop(2), show, layout);
                            });
                        }
                    });
                });
            }

            content.Item().PaddingTop(12).PreventPageBreak().Text(model.SourceNote).FontSize(9.5f).FontColor(Muted).Italic();
        });

        if (!withPageNumbers)
        {
            return;
        }

        page.Footer().AlignRight().Text(text =>
        {
            text.DefaultTextStyle(style => style.FontSize(9).FontColor(Muted));
            text.Span("Page ");
            text.CurrentPageNumber();
            text.Span(" of ");
            text.TotalPages();
        });
    }
    private static void Label(IContainer container, string text) =>
        container.Text(text).FontSize(9.5f).Bold().LetterSpacing(0.08f).FontColor(Muted);

    private static IContainer ShowRow(IContainer container, Layout layout) =>
        container.PreventPageBreak().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(layout.RowPadding);

    private static void NameAndVenue(ColumnDescriptor column, GuestShowRow show, Layout layout)
    {
        column.Item().Text(show.Name).FontSize(layout.TextSize).Bold();
        if (show.Venue is { } venue)
        {
            column.Item().PaddingTop(1).Text(venue).FontSize(layout.VenueSize).FontColor(Muted);
        }
    }

    private static void Times(IContainer container, GuestShowRow show, Layout layout) => container.Inlined(times =>
    {
        times.HorizontalSpacing(layout.TimeGap);
        times.VerticalSpacing(layout.TimeLineGap);
        foreach (var time in show.Times)
        {
            // A no-break space keeps "1:00" and "PM" together when the list wraps.
            times.Item().Text(time.Replace(' ', '\u00A0')).FontSize(layout.TextSize).SemiBold();
        }
    });
}
