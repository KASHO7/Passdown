using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// Friendly display text for one finalized-passdown row in the History list (spec Phase 9D Part B) —
/// "August 25, 2026" / "Finalized Aug 26, 2026 at 6:02 AM" / "Scheduled" / "PDF available". Built once
/// from <see cref="FinalizedPassdownSummary"/> metadata only — never from the frozen snapshot, so
/// rendering the list never has to deserialize every row (spec Part L). <see cref="FinalizedText"/>
/// uses Eastern wall-clock time, matching the app's existing "today" convention (spec §6.5/§6.6) and
/// the 6:00 AM Eastern finalization cutoff itself.
/// </summary>
public sealed record PassdownHistorySummaryPresentation(
    DateOnly PassdownDate,
    string PassdownDateText,
    string FinalizedText,
    string OriginText,
    bool HasFrozenPdf,
    string PdfAvailabilityText)
{
    /// <summary>Phase 22E: the list row's title with its weekday — "Friday, October 16, 2026" — so a date is easy to find by day.</summary>
    public string ListTitleText { get; init; } = PassdownDateText;

    /// <summary>Phase 22E: the list row's metadata line — "Finalized Oct 17, 6:02 AM · Scheduled" (the finalized year only when it differs from the passdown's).</summary>
    public string ListDetailText { get; init; } = FinalizedText;

    /// <summary>Phase 22E: the compact PDF tag at the row's right edge — "PDF" when the exact frozen PDF is stored, "No PDF" otherwise (with <see cref="PdfAvailabilityText"/> as its full wording).</summary>
    public string PdfTagText => HasFrozenPdf ? "PDF" : HasRecord ? "No PDF" : PdfAvailabilityText == NotVerified ? NotVerified : "No PDF yet";

    private const string NotVerified = "PDF not verified";

    /// <summary>False for a date this computer has no record of, which stands here only for other computers' versions.</summary>
    public bool HasRecord { get; init; } = true;

    /// <summary>There is no record of the date, but a version that can still become it.</summary>
    public bool IsWaiting { get; init; }

    /// <summary>What can be chosen for this date, the record in History first. One entry means there is no other version.</summary>
    public IReadOnlyList<FinalizedVersionPresentation> Versions { get; init; } = [];

    public int ToReviewCount { get; init; }

    public bool HasOtherVersions => Versions.Any(version => !version.IsRecordInHistory);

    /// <summary>"1 other version · " before <see cref="ToReviewText"/>, or the whole line: "2 other versions · Reviewed".</summary>
    public string? OtherVersionsText { get; init; }

    /// <summary>"To review" or "2 to review".</summary>
    public string? ToReviewText => ToReviewCount switch { 0 => null, 1 when Versions.Count(version => !version.IsRecordInHistory) == 1 => "To review", var count => $"{count} to review" };

    /// <summary>
    /// Phase 35F: the metadata the History search box matches — the date in its long, short and numeric forms, the
    /// finalized line, the origin and PDF availability. Built from the summary only: searching never opens a snapshot.
    /// </summary>
    public string SearchKey { get; init; } = string.Empty;

    /// <summary>"Friday, October 16, 2026, finalized Oct 17, 6:02 AM ET, Scheduled, PDF available" for screen readers.</summary>
    public string AccessibleSummary => $"{ListTitleText}, {char.ToLowerInvariant(ListDetailText[0])}{ListDetailText[1..].Replace(" · ", ", ", StringComparison.Ordinal)}, {PdfAvailabilityText}"
        + (OtherVersionsText is null ? string.Empty : $", {OtherVersionsText.Replace(" · ", ", ", StringComparison.Ordinal)}{ToReviewText}");

    public static PassdownHistorySummaryPresentation Build(FinalizedPassdownSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return new PassdownHistorySummaryPresentation(
            summary.PassdownDate,
            summary.PassdownDate.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates),
            $"Finalized {EasternTimestampFormat.DateYearAndTime(summary.FinalizedAtUtc)}",
            summary.Origin.ToString(),
            summary.HasFrozenPdf,
            summary.HasFrozenPdf ? "PDF available" : "Exact historical PDF unavailable")
        {
            ListTitleText = summary.PassdownDate.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates),
            ListDetailText = FinalizedLine(summary.PassdownDate, summary.FinalizedAtUtc, summary.Origin),
            SearchKey = string.Join('\n',
                summary.PassdownDate.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates),
                summary.PassdownDate.ToString("MMM d, yyyy", PresentationCulture.UnitedStates),
                summary.PassdownDate.ToString("M/d/yyyy", PresentationCulture.UnitedStates),
                summary.PassdownDate.ToString("yyyy-MM-dd", PresentationCulture.UnitedStates),
                $"Finalized {EasternTimestampFormat.DateYearAndTime(summary.FinalizedAtUtc)}",
                summary.Origin.ToString(),
                summary.HasFrozenPdf ? "PDF available" : "Exact historical PDF unavailable"),
        };
    }

    /// <summary>"Finalized Oct 17, 6:02 AM ET · Scheduled" (the finalized year only when it differs from the passdown's).</summary>
    internal static string FinalizedLine(DateOnly passdownDate, DateTimeOffset finalizedAtUtc, FinalizationOrigin origin)
    {
        var format = EasternTimeZone.ConvertFromUtc(finalizedAtUtc).Year == passdownDate.Year ? "MMM d, h:mm tt" : "MMM d, yyyy, h:mm tt";
        return $"Finalized {EasternTimestampFormat.Format(finalizedAtUtc, format)} · {origin}";
    }

    /// <summary>The rows of the list: every record, with the other versions of its date, and every date that only other computers' versions stand for.</summary>
    public static IReadOnlyList<PassdownHistorySummaryPresentation> BuildAll(IReadOnlyList<FinalizedPassdownSummary> records, FinalizedVersionOverview? overview)
    {
        ArgumentNullException.ThrowIfNull(records);
        var others = (overview?.Versions ?? []).ToLookup(version => version.PassdownDate);
        var dates = records.Select(record => record.PassdownDate).ToHashSet();
        return records.Select(record => Build(record).With(others[record.PassdownDate]))
            .Concat(others.Where(versions => !dates.Contains(versions.Key)).Select(BuildWaiting))
            .OrderByDescending(item => item.PassdownDate).ToList();
    }

    private static PassdownHistorySummaryPresentation BuildWaiting(IGrouping<DateOnly, FinalizedVersionReview> versions)
    {
        var date = versions.Key.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates);
        var title = versions.Key.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates);
        // A version whose record number is taken can't become the record, so it says nothing about the waiting ones.
        var waiting = versions.Where(version => version.IsWaiting).ToList();
        var shown = waiting.Count > 0 ? waiting : versions.ToList();
        var hasPdf = shown.Any(version => version.Row.Summary.PdfState == FinalizedVersionPdfState.Kept); // not usual: the record would have been taken over
        var pdf = hasPdf ? "PDF available" : shown.All(version => version.Row.Summary.PdfState == FinalizedVersionPdfState.Unverified) ? NotVerified : "PDF not received yet";
        var status = waiting.Count == 0 ? "Not in History · Record number already used"
            : hasPdf ? "Not in History yet" : pdf == NotVerified ? $"Not in History yet · {NotVerified}" : "Not in History yet · Waiting for its PDF";
        var item = new PassdownHistorySummaryPresentation(versions.Key, date, waiting.Count == 0 ? "Not in History" : "Not in History yet", string.Empty, hasPdf, pdf)
        {
            HasRecord = false,
            IsWaiting = waiting.Count > 0,
            ListTitleText = title,
            ListDetailText = status,
            SearchKey = string.Join('\n', title, versions.Key.ToString("MMM d, yyyy", PresentationCulture.UnitedStates), versions.Key.ToString("M/d/yyyy", PresentationCulture.UnitedStates),
                versions.Key.ToString("yyyy-MM-dd", PresentationCulture.UnitedStates), status, waiting.Count > 0 ? "Waiting" : string.Empty),
        };
        return item.With(versions);
    }

    private PassdownHistorySummaryPresentation With(IEnumerable<FinalizedVersionReview> reviews)
    {
        var others = reviews.Select(FinalizedVersionPresentation.ForVersion).ToList();
        IReadOnlyList<FinalizedVersionPresentation> versions = !HasRecord ? others : [FinalizedVersionPresentation.ForRecord(this), .. others];
        if (others.Count == 0)
        {
            return this with { Versions = versions };
        }

        var toReview = others.Count(version => version.IsToReview);
        var states = others.Select(version => version.StateText).Distinct().ToList();
        return this with
        {
            Versions = versions,
            ToReviewCount = toReview,
            OtherVersionsText = IsWaiting && others.Count == 1 ? null : (!HasRecord ? others.Count == 1 ? "1 version" : $"{others.Count} versions" : others.Count == 1 ? "1 other version" : $"{others.Count} other versions")
                + (toReview > 0 ? " · " : states is [{ } state] ? $" · {state}" : string.Empty),
            SearchKey = string.Join('\n', [SearchKey, "Other version", .. states.OfType<string>(), .. others.Select(version => version.TitleText), .. others.Select(version => version.PdfStatusText), .. others.Where(version => version.Review!.Row.RecordNumberUsedOn is not null).Select(version => version.DifferenceText!)]),
        };
    }
}
