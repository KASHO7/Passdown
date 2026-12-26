using Carowinds.Passdown.Application.Finalization;

namespace Carowinds.Passdown.Application.Persistence;

/// <summary>What this computer has of the PDF of another finalized version.</summary>
public enum FinalizedVersionPdfState
{
    /// <summary>Not in the folder, or not readable when it was last looked at.</summary>
    Missing,

    /// <summary>Something was in its place, but not the PDF the version declares: damaged or another one, which can't be told apart.</summary>
    Unverified,

    /// <summary>The declared PDF, checked and stored here. Never changes again.</summary>
    Kept,
}

/// <summary>
/// Everything a finalized version declares about itself. Two versions are the same only if all of it is the same; an id, a date, a file name or
/// the text alone never decides it. The checksum is kept in lower case, so that one version has one identity.
/// </summary>
public sealed record FinalizedVersionIdentity(
    Guid RecordId,
    DateOnly PassdownDate,
    DateTimeOffset FinalizedAtUtc,
    FinalizationOrigin Origin,
    int SnapshotSchemaVersion,
    string ContentHash,
    string PdfSha256,
    long PdfSizeBytes)
{
    public string PdfSha256 { get; init; } = PdfSha256.ToLowerInvariant();
}

/// <param name="IsPrimaryRecord">The version is this computer's own record of the date. Happens when its text came first and the record was taken over once its PDF was there.</param>
/// <param name="PublishedByDeviceId">The computer named in the file when the version was first seen; null when unknown.</param>
public sealed record FinalizedVersionSummary(
    long VersionId, FinalizedVersionIdentity Identity, FinalizedVersionPdfState PdfState, Guid? PublishedByDeviceId, DateTimeOffset FirstSeenAtUtc, bool IsPrimaryRecord);

/// <param name="PayloadJson">The record as received, its text included.</param>
/// <param name="PdfBytes">Null unless <see cref="FinalizedVersionPdfState.Kept"/>, and also when the stored bytes no longer match the declared checksum.</param>
public sealed record FinalizedVersion(FinalizedVersionSummary Summary, int PayloadSchemaVersion, string PayloadJson, byte[]? PdfBytes);

/// <param name="PdfBytes">Exactly with <see cref="FinalizedVersionPdfState.Kept"/>.</param>
public sealed record FinalizedVersionToKeep(
    FinalizedVersionIdentity Identity, int PayloadSchemaVersion, string PayloadJson, Guid? PublishedByDeviceId, DateTimeOffset SeenAtUtc, FinalizedVersionPdfState PdfState, byte[]? PdfBytes);

/// <summary>
/// Finalized versions that are not this computer's record of their date, with their PDFs (docs/finalized-history-preservation.md). Nothing is ever
/// removed, and nothing here decides what is sent: that stays with <see cref="ISyncConflictRepository"/> and the sync state.
/// </summary>
public interface IFinalizedPassdownVersionRepository
{
    /// <summary>All versions, without texts and PDFs.</summary>
    Task<IReadOnlyList<FinalizedVersionSummary>> ListAsync(CancellationToken cancellationToken = default);

    Task<FinalizedVersion?> GetAsync(long versionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the version, or completes the one with the same identity: a PDF that wasn't there, an unknown computer. A stored PDF, the text and
    /// everything else stay as they are. Throws <see cref="ArgumentException"/> for a PDF that isn't the declared one.
    /// </summary>
    Task KeepAsync(FinalizedVersionToKeep version, IUnitOfWork? unitOfWork = null, CancellationToken cancellationToken = default);
}
