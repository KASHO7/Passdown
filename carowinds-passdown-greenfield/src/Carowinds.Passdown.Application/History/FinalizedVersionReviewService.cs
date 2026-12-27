using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Application.History;

/// <summary>One kept version, compared with this computer's record of its date.</summary>
public sealed record FinalizedVersionReview(FinalizedVersionReviewRow Row, FinalizedVersionDifference Difference)
{
    /// <summary>
    /// The group of a version. First: a record number that another date's record already has is always a conflict, whatever the texts say and also
    /// without a record of the version's own date, because such a version can never join History. Then: without a record of its date it waits.
    /// Otherwise <see cref="FinalizedVersionComparison"/> decides.
    /// </summary>
    /// <param name="compared">Null when this computer has no record of the date.</param>
    public static FinalizedVersionReview Of(FinalizedVersionReviewRow row, FinalizedVersionDifference? compared)
    {
        ArgumentNullException.ThrowIfNull(row);
        var difference = compared ?? new FinalizedVersionDifference(FinalizedVersionRelation.Waiting, [], IsComparable: true);
        return new FinalizedVersionReview(row, row.RecordNumberUsedOn is null ? difference : difference with { Relation = FinalizedVersionRelation.Different });
    }

    /// <summary>Sent by this computer itself, before its database was lost or replaced by an older copy.</summary>
    public bool IsFromThisComputer { get; init; }

    public long VersionId => Row.Summary.VersionId;

    public DateOnly PassdownDate => Row.Summary.Identity.PassdownDate;

    public bool IsWaiting => Difference.Relation == FinalizedVersionRelation.Waiting;

    public bool IsReviewed => Difference.Relation == FinalizedVersionRelation.Different && Row.ReviewedAtUtc is not null;

    /// <summary>The only versions that are counted.</summary>
    public bool IsToReview => Difference.Relation == FinalizedVersionRelation.Different && Row.ReviewedAtUtc is null;
}

/// <summary>All kept versions that aren't this computer's own record, newest date first.</summary>
public sealed record FinalizedVersionOverview(IReadOnlyList<FinalizedVersionReview> Versions)
{
    public int ToReviewCount { get; } = Versions.Count(version => version.IsToReview);

    public int DatesToReviewCount { get; } = Versions.Where(version => version.IsToReview).Select(version => version.PassdownDate).Distinct().Count();
}

/// <summary>
/// The kept finalized versions for History and Settings: which there are, which need a look, their text and PDF, and the "Reviewed" mark. The
/// mark stays on this computer and changes nothing else.
/// </summary>
public interface IFinalizedVersionReviewService
{
    /// <summary>Read from the database each time, never from a sync result. Throws when it can't be read; that is not "nothing to review".</summary>
    Task<FinalizedVersionOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>The text of one version. Its summary says that there is a PDF only if the stored one is the declared one. Null when there is no such version.</summary>
    Task<PassdownHistoryDetail?> GetAsync(long versionId, CancellationToken cancellationToken = default);

    /// <summary>The original PDF of exactly this version, checked again; null when it isn't there.</summary>
    Task<FinalizedPassdownPdfRetrievalResult?> GetPdfAsync(long versionId, CancellationToken cancellationToken = default);

    /// <summary>Throws when it couldn't be stored.</summary>
    Task SetReviewedAsync(long versionId, bool reviewed, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IFinalizedVersionReviewService"/>
public sealed class FinalizedVersionReviewService(IFinalizedVersionReviewRepository reviews, IFinalizedPassdownVersionRepository versions, IClock clock, IDeviceIdProvider? deviceIdProvider = null) : IFinalizedVersionReviewService
{
    // Neither text ever changes, so a comparison holds as long as the date has the same record. Only the calculation under the lock uses it.
    private readonly Dictionary<(long VersionId, Guid PrimaryId, string PrimaryHash), FinalizedVersionDifference> _compared = [];
    private readonly SemaphoreSlim _lock = new(1, 1);

    private static readonly FinalizedVersionDifference NotCompared = new(FinalizedVersionRelation.Different, [], IsComparable: false);

    // SQLite works on the calling thread, which is the one of the screen.
    public Task<FinalizedVersionOverview> GetOverviewAsync(CancellationToken cancellationToken = default) => Task.Run(() => ReadOverviewAsync(cancellationToken), cancellationToken);

    private async Task<FinalizedVersionOverview> ReadOverviewAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rows = (await reviews.ListForReviewAsync(cancellationToken).ConfigureAwait(false)).Where(row => !row.Summary.IsPrimaryRecord).ToList();
            var open = rows.Where(row => Key(row) is { } key && !_compared.ContainsKey(key)).ToDictionary(row => row.Summary.VersionId);
            if (open.Count > 0)
            {
                foreach (var texts in await reviews.ReadTextsAsync(open.Keys, cancellationToken).ConfigureAwait(false))
                {
                    var row = open[texts.VersionId];
                    _compared[Key(row)!.Value] = FinalizedVersionComparison.Compare(row, texts);
                }
            }

            var thisComputer = deviceIdProvider?.GetOrCreateDeviceId();
            return new FinalizedVersionOverview(rows.ConvertAll(row => FinalizedVersionReview.Of(
                row, Key(row) is { } key ? _compared.GetValueOrDefault(key, NotCompared) : null) with
                {
                    IsFromThisComputer = thisComputer is not null && row.Summary.PublishedByDeviceId == thisComputer,
                }));
        }
        finally
        {
            _lock.Release();
        }
    }

    private static (long, Guid, string)? Key(FinalizedVersionReviewRow row) =>
        row is { PrimaryRecordId: { } id, PrimaryContentHash: { } hash } ? (row.Summary.VersionId, id, hash) : null;

    public Task<PassdownHistoryDetail?> GetAsync(long versionId, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (await versions.GetAsync(versionId, cancellationToken).ConfigureAwait(false) is not { } version)
        {
            return null;
        }

        var identity = version.Summary.Identity;
        var summary = new FinalizedPassdownSummary(
            identity.PassdownDate, identity.FinalizedAtUtc, identity.Origin, version.PdfBytes is not null, version.PdfBytes is null ? null : identity.PdfSizeBytes);
        if (identity.SnapshotSchemaVersion > FinalizedPassdownSnapshot.CurrentSchemaVersion)
        {
            return new PassdownHistoryDetail(summary, null, "This finalized passdown was created by a newer version of the app.");
        }

        try
        {
            var payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(version.PayloadJson);
            return new PassdownHistoryDetail(summary, FinalizedPassdownSnapshotSerializer.Deserialize(payload.SnapshotJson), null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return new PassdownHistoryDetail(summary, null, "This finalized passdown's stored data could not be read.");
        }
    }, cancellationToken);

    public Task<FinalizedPassdownPdfRetrievalResult?> GetPdfAsync(long versionId, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (await versions.GetAsync(versionId, cancellationToken).ConfigureAwait(false) is not { PdfBytes: { } pdf, Summary.Identity: var identity })
        {
            return null;
        }

        // Its own name, so that a saved copy can't be taken for, or replace, the one of the record in History.
        var fileName = string.Create(CultureInfo.InvariantCulture, $"Carowinds-Operations-{identity.PassdownDate:yyyy-MM-dd}-version-{versionId}.pdf");
        return new FinalizedPassdownPdfRetrievalResult(pdf, fileName, identity.PdfSha256, identity.PdfSizeBytes);
    }, cancellationToken);

    public Task SetReviewedAsync(long versionId, bool reviewed, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (!await reviews.SetReviewedAsync(versionId, reviewed ? clock.UtcNow : null, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The finalized version to mark is not there.");
        }
    }, cancellationToken);
}
