namespace Carowinds.Passdown.Application.Persistence;

/// <summary>A kept finalized version as the review needs it: no text and no PDF.</summary>
/// <param name="ReviewedAtUtc">When it was marked as reviewed on this computer; null while it isn't.</param>
/// <param name="PdfKeptAtUtc">When its PDF was stored; later than <see cref="FinalizedVersionSummary.FirstSeenAtUtc"/> if the PDF came after the text.</param>
/// <param name="PrimaryRecordId">This computer's record of the same date; null when it has none.</param>
/// <param name="RecordNumberUsedOn">The other date whose record on this computer has the same record number; null when the number is free or is that of this date's record.</param>
/// <param name="DiffersOnlyInOrigin">It is this computer's record of the date in everything but Scheduled, Recovery or Manual.</param>
public sealed record FinalizedVersionReviewRow(
    FinalizedVersionSummary Summary, DateTimeOffset? ReviewedAtUtc, DateTimeOffset? PdfKeptAtUtc, Guid? PrimaryRecordId, string? PrimaryContentHash,
    DateOnly? RecordNumberUsedOn = null, bool DiffersOnlyInOrigin = false);

/// <summary>The text of a kept version beside the text of this computer's record of the date.</summary>
public sealed record FinalizedVersionTexts(long VersionId, string PayloadJson, int PrimarySnapshotSchemaVersion, string PrimarySnapshotJson, string PrimaryContentHash);

/// <summary>What Stage 2 reads and writes of the kept versions. It never touches a text, a PDF, a record of this computer or the sync state.</summary>
public interface IFinalizedVersionReviewRepository
{
    /// <summary>All kept versions, newest date first.</summary>
    Task<IReadOnlyList<FinalizedVersionReviewRow>> ListForReviewAsync(CancellationToken cancellationToken = default);

    /// <summary>The texts to compare, for those of the versions whose date has a record on this computer.</summary>
    Task<IReadOnlyList<FinalizedVersionTexts>> ReadTextsAsync(IReadOnlyCollection<long> versionIds, CancellationToken cancellationToken = default);

    /// <summary>Marks one version as reviewed, or with null takes the mark back. False when there is no such version.</summary>
    Task<bool> SetReviewedAsync(long versionId, DateTimeOffset? reviewedAtUtc, CancellationToken cancellationToken = default);
}
