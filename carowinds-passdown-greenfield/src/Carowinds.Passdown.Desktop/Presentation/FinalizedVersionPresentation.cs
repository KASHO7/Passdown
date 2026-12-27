using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// One entry of "Versions of this date" in History, and the texts of the page below it while it is chosen: the record in History
/// (<see cref="Review"/> is null) or a version another computer sent.
/// </summary>
public sealed record FinalizedVersionPresentation(FinalizedVersionReview? Review)
{
    public required string TitleText { get; init; }

    /// <summary>The whole number of the sending computer; the title has only its beginning.</summary>
    public string? ComputerText { get; init; }

    /// <summary>"Finalized Oct 17, 6:05 AM ET · Scheduled".</summary>
    public required string FinalizedText { get; init; }

    /// <summary>What differs, or why nothing can be said about it; null for the record in History and a version that waits.</summary>
    public string? DifferenceText { get; init; }

    /// <summary>"To review", "Reviewed" or "Same content".</summary>
    public string? StateText { get; init; }

    public required bool HasPdf { get; init; }

    public required string PdfTagText { get; init; }

    public required string PdfStatusText { get; init; }

    public string? PdfArrivedText { get; init; }

    public required string EyebrowText { get; init; }

    /// <summary>"Finalized Oct 17, 2026 at 6:05 AM ET · Scheduled · Kept as it arrived".</summary>
    public required string HeaderText { get; init; }

    public required string OriginText { get; init; }

    public string? StateChipText { get; init; }

    public required string NoticeTitle { get; init; }

    public required string NoticeText { get; init; }

    public bool IsRecordInHistory => Review is null;

    public bool IsToReview => Review?.IsToReview == true;

    public bool IsReviewed => Review?.IsReviewed == true;

    public string AccessibleSummary => string.Join(", ", new[] { TitleText, FinalizedText, StateText, DifferenceText, PdfStatusText, PdfArrivedText }.Where(text => text is not null));

    public static FinalizedVersionPresentation ForRecord(PassdownHistorySummaryPresentation item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new FinalizedVersionPresentation((FinalizedVersionReview?)null)
        {
            TitleText = "Record in History",
            FinalizedText = item.ListDetailText,
            HasPdf = item.HasFrozenPdf,
            PdfTagText = item.PdfTagText,
            PdfStatusText = item.PdfAvailabilityText,
            EyebrowText = "FINALIZED ASSOCIATE PASSDOWN",
            HeaderText = $"{item.FinalizedText} · {item.OriginText} · Original saved record",
            OriginText = item.OriginText,
            NoticeTitle = "Read-only historical snapshot.",
            NoticeText = " This page shows what was preserved when the Passdown was finalized. It is never updated with today's prices, shows or notes.",
        };
    }

    public static FinalizedVersionPresentation ForVersion(FinalizedVersionReview review)
    {
        ArgumentNullException.ThrowIfNull(review);
        var summary = review.Row.Summary;
        var identity = summary.Identity;
        var computer = summary.PublishedByDeviceId?.ToString();
        var name = computer is null ? "Computer not known" : review.IsFromThisComputer ? "From this computer, earlier" : $"From computer {computer[..8]}";
        var state = review.IsToReview ? "To review" : review.IsReviewed ? "Reviewed" : review.IsWaiting ? null : "Same content";
        var hasPdf = summary.PdfState == FinalizedVersionPdfState.Kept;
        var usedOn = review.Row.RecordNumberUsedOn?.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates);
        return new FinalizedVersionPresentation(review)
        {
            TitleText = name,
            ComputerText = computer is null ? null : $"Computer {computer}",
            FinalizedText = PassdownHistorySummaryPresentation.FinalizedLine(identity.PassdownDate, identity.FinalizedAtUtc, identity.Origin),
            DifferenceText = Difference(review),
            StateText = state,
            HasPdf = hasPdf,
            PdfTagText = summary.PdfState switch
            {
                FinalizedVersionPdfState.Kept => "PDF",
                FinalizedVersionPdfState.Unverified => "PDF not verified",
                _ => "No PDF yet",
            },
            PdfStatusText = summary.PdfState switch
            {
                FinalizedVersionPdfState.Kept => "PDF available",
                FinalizedVersionPdfState.Unverified => "PDF not verified",
                _ => "PDF not received yet",
            },
            PdfArrivedText = hasPdf && review.Row.PdfKeptAtUtc is { } kept && kept > summary.FirstSeenAtUtc ? $"PDF arrived later, {EasternTimestampFormat.DateAndTime(kept)}" : null,
            EyebrowText = review.IsWaiting ? "NOT IN HISTORY YET" : review.Row.PrimaryRecordId is null && usedOn is not null ? "NOT IN HISTORY" : "OTHER VERSION OF THIS PASSDOWN",
            HeaderText = $"Finalized {EasternTimestampFormat.DateYearAndTime(identity.FinalizedAtUtc)} · {identity.Origin} · {name}",
            OriginText = identity.Origin.ToString(),
            StateChipText = review.IsReviewed ? $"Reviewed {EasternTimeZone.ConvertFromUtc(review.Row.ReviewedAtUtc!.Value).ToString("MMM d", PresentationCulture.UnitedStates)}" : state,
            NoticeTitle = usedOn is not null ? $"Its record number already belongs to the record of {usedOn}." : review.IsWaiting ? "This computer has no record of this date yet." : "Another version, kept as it arrived.",
            NoticeText = (review.IsWaiting && hasPdf
                    ? " The text and its original PDF are kept here as they arrived."
                    : review.IsWaiting
                    ? " The text has arrived, its original PDF hasn't. The record joins History by itself once its PDF arrives and matches."
                    : (usedOn is null
                        ? " It doesn't replace the record in History."
                        : " One number should stand for one record, so this version can't join History. Nothing was replaced; it is kept here as it arrived.") + (review.IsToReview ? " Marking it as reviewed only takes it out of the count on this computer." : string.Empty))
                + (summary.PdfState == FinalizedVersionPdfState.Unverified
                    ? " The PDF file in the sync folder isn't the one this version was finalized with, so it can't be opened here. No substitute is made."
                    : string.Empty),
        };
    }

    private static string? Difference(FinalizedVersionReview review) => review.Row.RecordNumberUsedOn is { } usedOn
        ? $"Same record number as {usedOn.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates)}" + (review.Row.PrimaryRecordId is null
            ? string.Empty
            : $" · {(review.Difference is { IsComparable: true, Sections.Count: 0 } ? "Same text as the record of this date" : TextDifference(review))}")
        : TextDifference(review);

    private static string? TextDifference(FinalizedVersionReview review) => review.Difference switch
    {
        { Relation: FinalizedVersionRelation.Waiting } => null,
        { Relation: FinalizedVersionRelation.SameContent } when review.Row.DiffersOnlyInOrigin => "Same text, record number and PDF. Only Scheduled or Recovery differs.",
        { Relation: FinalizedVersionRelation.SameContent } => "Same text. Only the creation time, Scheduled or Recovery, and the PDF's style can differ.",
        { IsComparable: false } => "The texts can't be compared.",
        { Sections.Count: 0 } => "Same text and record number, but other record or PDF data.",
        { Sections: var sections } => $"Different in: {string.Join(", ", sections.Select(Name))}",
    };

    private static string Name(FinalizedPassdownSection section) => section switch
    {
        FinalizedPassdownSection.ParkHours => "Park hours",
        FinalizedPassdownSection.Attendance => "Attendance",
        FinalizedPassdownSection.EarlyRideTime => "Early Ride Time",
        FinalizedPassdownSection.DailyFeature => "Daily feature",
        FinalizedPassdownSection.Products => "Products",
        FinalizedPassdownSection.PriceNote => "Price check note",
        FinalizedPassdownSection.Shows => "Shows",
        FinalizedPassdownSection.OperationalNotes => "Operational notes",
        _ => "Other details",
    };
}

/// <summary>The count of finalized versions to review, for History and Settings: versions, with the number of dates beside it.</summary>
public sealed record FinalizedReviewCountPresentation(string Text, string DetailText, bool NeedsAttention)
{
    /// <summary>Never shown as "nothing to review": the number isn't known.</summary>
    public static FinalizedReviewCountPresentation Unknown { get; } = new(
        "Other versions could not be read", "It is not known right now whether versions wait for a review. This is tried again when you open this page.", NeedsAttention: true);

    /// <summary>Null when no version of another computer is kept.</summary>
    public static FinalizedReviewCountPresentation? Build(FinalizedVersionOverview overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (overview.Versions.Count == 0)
        {
            return null;
        }

        var kept = overview.Versions.Count - overview.ToReviewCount;
        if (overview.ToReviewCount == 0)
        {
            return new FinalizedReviewCountPresentation("No versions to review", $"{Versions(kept)} kept in History.", NeedsAttention: false);
        }

        var dates = overview.DatesToReviewCount == 1 ? "on 1 date" : $"on {overview.DatesToReviewCount} dates";
        return new FinalizedReviewCountPresentation(
            $"{Versions(overview.ToReviewCount)} to review", kept == 0 ? dates : $"{dates} · {kept} more kept", NeedsAttention: true);
    }

    private static string Versions(int count) => count == 1 ? "1 other version" : $"{count} other versions";
}
