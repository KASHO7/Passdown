using Carowinds.Passdown.Documents.Associate;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Carowinds.Passdown.Documents.Shows;

/// <summary>Phase 41A: one generated guest Shows printout.</summary>
public sealed record GuestShowSchedulePdf(byte[] Bytes, DateOnly Date, int PageCount);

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
/// Layout: the title and full date on page one (a compact "continued" heading on later pages), then one row
/// per show — name (wrapping, never clipped) with its venue beneath, and every start time in a right-hand
/// column that wraps between times, never inside one. The column labels repeat on every page, a row is never
/// split across pages, and the source / schedule-change note follows the last row. Page numbers appear only
/// when the printout has more than one page.
/// </para>
/// </summary>
public sealed partial class GuestShowSchedulePdfGenerator : IGuestShowSchedulePdfGenerator
{
    private const float NameColumnWeight = 0.82f;
    private const float TimesColumnWeight = 1.18f;
    private const float ColumnGap = 20f;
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

        // "Compress before paginating" (the Passdown's Phase 17F practice): a schedule that spills past one page at
        // the standard spacing is tried once with the compact profile (spacing and type a step smaller, same
        // content and order), kept only when it genuinely saves a page. A one-page schedule is never re-rendered.
        var density = Density.Standard;
        var bytes = Render(model, density, withPageNumbers: false);
        var pageCount = CountPages(bytes);
        if (pageCount > 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compactBytes = Render(model, Density.Compact, withPageNumbers: false);
            var compactPages = CountPages(compactBytes);
            if (compactPages < pageCount)
            {
                (density, bytes, pageCount) = (Density.Compact, compactBytes, compactPages);
            }
        }

        // A footer shown only "when there is more than one page" (ShowIf on TotalPages) made QuestPDF emit blank
        // duplicate pages for long schedules, so the page count is measured first: a one-page printout is final,
        // and a longer one is rendered once more with "Page N of M" on every page. The footer only takes space, so
        // the final render can never drop back to one page; its own measured count is the one reported.
        if (pageCount > 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bytes = Render(model, density, withPageNumbers: true);
            pageCount = CountPages(bytes);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new GuestShowSchedulePdf(bytes, model.Date, pageCount);
    }

    private static byte[] Render(GuestShowScheduleDocumentModel model, Density density, bool withPageNumbers) =>
        Document.Create(container => container.Page(page => Compose(page, model, density, withPageNumbers)))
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

    /// <summary>Type sizes and spacing for one render. Compact stays comfortably readable at arm's length (no text below 9 pt; names 12.5 pt, times 12 pt).</summary>
    private sealed record Density(float TitleSize, float DateSize, float NameSize, float VenueSize, float TimeSize, float RowPadding, float TimeLineGap)
    {
        public static Density Standard { get; } = new(26, 16, 14, 11, 13.5f, 9, 4);

        public static Density Compact { get; } = new(22, 14, 12.5f, 10, 12, 5, 2);
    }

    private static void Compose(PageDescriptor page, GuestShowScheduleDocumentModel model, Density density, bool withPageNumbers)
    {
        page.Size(PageSizes.Letter);
        page.Margin(54); // 0.75 in
        page.PageColor(Colors.White);
        page.DefaultTextStyle(style => style.FontSize(12).FontColor(Ink).LineHeight(1.2f));

        page.Header().Column(header =>
        {
            header.Item().ShowOnce().Column(first =>
            {
                first.Item().Text(GuestShowScheduleDocumentModel.Title).FontSize(density.TitleSize).Bold();
                first.Item().PaddingTop(4).Text(model.DateText).FontSize(density.DateSize).SemiBold();
                first.Item().PaddingTop(14).LineHorizontal(1.5f).LineColor(Ink);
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
        });

        page.Content().PaddingTop(16).Column(content =>
        {
            content.Item().Table(table =>
            {
                table.ColumnsDefinition(columns => columns.RelativeColumn());

                table.Header(head => head.Cell().PaddingBottom(6).BorderBottom(0.75f).BorderColor(Rule).Row(row =>
                {
                    row.RelativeItem(NameColumnWeight).Text("SHOW").FontSize(9.5f).Bold().LetterSpacing(0.08f).FontColor(Muted);
                    row.ConstantItem(ColumnGap);
                    row.RelativeItem(TimesColumnWeight).Text("SHOWTIMES").FontSize(9.5f).Bold().LetterSpacing(0.08f).FontColor(Muted);
                }));

                foreach (var show in model.Shows)
                {
                    // One cell per show: a row is moved whole to the next page rather than split.
                    table.Cell().PreventPageBreak().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(density.RowPadding).Row(row =>
                    {
                        row.RelativeItem(NameColumnWeight).Column(name =>
                        {
                            name.Item().Text(show.Name).FontSize(density.NameSize).Bold();
                            if (show.Venue is { } venue)
                            {
                                name.Item().PaddingTop(2).Text(venue).FontSize(density.VenueSize).FontColor(Muted);
                            }
                        });
                        row.ConstantItem(ColumnGap);
                        row.RelativeItem(TimesColumnWeight).Inlined(times =>
                        {
                            times.HorizontalSpacing(14);
                            times.VerticalSpacing(density.TimeLineGap);
                            foreach (var time in show.Times)
                            {
                                // A no-break space keeps "1:00" and "PM" together when the list wraps.
                                times.Item().Text(time.Replace(' ', '\u00A0')).FontSize(density.TimeSize).SemiBold();
                            }
                        });
                    });
                }
            });

            content.Item().PaddingTop(18).PreventPageBreak().Text(model.SourceNote).FontSize(9.5f).FontColor(Muted).Italic();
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
}
