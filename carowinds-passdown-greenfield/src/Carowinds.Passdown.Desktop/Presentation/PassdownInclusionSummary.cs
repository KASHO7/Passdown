using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// Phase 42A (UX-01): what the Shows and Season Passes switches under Overview ▸ Include in Passdown will actually put
/// on the Passdown. The counts are read from the document model the PDF itself is built from
/// (<see cref="AssociatePassdownDocumentModelBuilder.Build"/> on the editor's current fields applied to the loaded
/// workspace — the same input the live preview, Print, Save PDF and Create PDF use), so they can never disagree with
/// the PDF: no eligibility rule is repeated here. The wording only explains a zero (switch off, nothing selected, no
/// schedule, …) from the same workspace. Display only; nothing is saved.
/// </summary>
public sealed record PassdownInclusionSummary(
    int PrintedShowCount,
    int ScheduledShowCount,
    int PrintedSeasonPassCount,
    string ShowsSummaryText,
    string ShowsPageText,
    string SeasonPassesSummaryText)
{
    /// <summary>Shown while the selected date's workspace is not loaded yet.</summary>
    public static PassdownInclusionSummary Loading { get; } = new(0, 0, 0, string.Empty, string.Empty, string.Empty);

    public bool IsLoading => ReferenceEquals(this, Loading);

    public bool ShowsWillPrint => PrintedShowCount > 0;

    public bool SeasonPassesWillPrint => PrintedSeasonPassCount > 0;

    public const string ShowsOffText = "Off — Shows won't print.";
    public const string ShowsNoScheduleText = "On, but this date has no show schedule — Shows won't print.";
    public const string ShowsNoneSelectedText = "On, but no shows are selected — Shows won't print. Choose them on the Shows page.";
    public const string ShowsSelectedNotOnScheduleText = "On, but the selected shows aren't on this date's schedule — Shows won't print.";
    public const string SeasonPassesOffText = "Off — Season Pass prices won't print.";
    public const string SeasonPassesNoneText = "On, but no Season Pass prices will print — include them in Products & Pricing.";

    public const string ShowsPageNoScheduleText = "This date has no show schedule, so the Shows section won't print on the Passdown.";
    public const string ShowsPageNoneSelectedText = "No shows are selected, so the Shows section won't print on the Passdown. Select the shows to print below.";
    public const string ShowsPageSelectedNotOnScheduleText = "The selected shows aren't on this date's schedule, so the Shows section won't print on the Passdown.";

    /// <param name="effective">The workspace exactly as the next PDF would be built from it (editor fields applied).</param>
    /// <param name="generatedAt">Any timestamp; only the counts are read.</param>
    /// <param name="showsNotIncludedText">The Shows page's existing "turn it on under Overview" sentence.</param>
    public static PassdownInclusionSummary Build(AssociateWorkspace effective, DateTimeOffset generatedAt, string showsNotIncludedText)
    {
        ArgumentNullException.ThrowIfNull(effective);

        var model = AssociatePassdownDocumentModelBuilder.Build(effective, generatedAt);
        var printedShows = model.Shows.Count;
        var printedPasses = model.ProductCategories
            .Where(category => category.Section == ProductDisplaySection.SeasonPasses)
            .Sum(category => category.Products.Count);

        var shows = effective.Shows;
        var scheduled = shows.Rows.Count(row => row.State is AssociateShowRowState.Current or AssociateShowRowState.TimesChanged);
        var includeShows = shows.IncludeInPassdown;

        string showsSummary;
        string showsPage;
        if (!includeShows)
        {
            showsSummary = ShowsOffText;
            showsPage = showsNotIncludedText;
        }
        else if (printedShows > 0)
        {
            showsSummary = scheduled > 0
                ? $"{printedShows} of {scheduled} {Plural(scheduled, "show", "shows")} will print."
                : $"{printedShows} {Plural(printedShows, "show", "shows")} will print.";
            showsPage = printedShows == 1
                ? "1 selected show will print on the Passdown."
                : $"{printedShows} selected shows will print on the Passdown.";
        }
        else if (shows.Rows.Any(row => row.IsSelected))
        {
            showsSummary = ShowsSelectedNotOnScheduleText;
            showsPage = ShowsPageSelectedNotOnScheduleText;
        }
        else if (scheduled == 0)
        {
            showsSummary = ShowsNoScheduleText;
            showsPage = ShowsPageNoScheduleText;
        }
        else
        {
            showsSummary = ShowsNoneSelectedText;
            showsPage = ShowsPageNoneSelectedText;
        }

        var passesSummary = !effective.Draft.SectionSelection.IncludeSeasonPasses
            ? SeasonPassesOffText
            : printedPasses > 0
                ? $"{printedPasses} Season Pass {Plural(printedPasses, "price", "prices")} will print."
                : SeasonPassesNoneText;

        return new PassdownInclusionSummary(printedShows, scheduled, printedPasses, showsSummary, showsPage, passesSummary);
    }

    private static string Plural(int count, string one, string many) => count == 1 ? one : many;
}
