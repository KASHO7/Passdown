using System.Security.Cryptography;
using System.Text;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>Kept finalized versions in memory, compared by the real comparison. It answers on the calling thread, which real-window tests need.</summary>
internal sealed class FakeFinalizedVersionReviewService : IFinalizedVersionReviewService
{
    private static readonly DateTimeOffset Seen = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);

    private readonly List<(FinalizedVersionReviewRow Row, FinalizedPassdownSnapshot Text, string Payload)> _versions = [];

    /// <summary>This computer's records: what a version is compared with. A date that isn't here waits.</summary>
    public Dictionary<DateOnly, FinalizedPassdownSnapshot> Own { get; } = [];

    public int OverviewCalls { get; private set; }

    public List<long> PdfCalls { get; } = [];

    public Exception? OverviewException { get; set; }

    public Exception? MarkException { get; set; }

    /// <summary>With <see cref="MarkException"/>: the mark was stored although the call failed.</summary>
    public bool StoresDespiteException { get; set; }

    public Func<long, Task>? GetGate { get; set; }

    public Func<Task>? PdfGate { get; set; }

    /// <summary>Versions whose stored PDF is not the declared one, which only shows when it is read.</summary>
    public HashSet<long> DamagedPdfs { get; } = [];

    public long Add(FinalizedPassdownSnapshot text, FinalizedVersionPdfState pdf = FinalizedVersionPdfState.Kept, Guid? computer = null, FinalizationOrigin origin = FinalizationOrigin.Scheduled,
        DateTimeOffset? finalizedAtUtc = null, DateTimeOffset? pdfArrivedUtc = null, DateTimeOffset? reviewedAtUtc = null, DateOnly? numberUsedOn = null, bool onlyOrigin = false)
    {
        var id = _versions.Count + 1L;
        var json = FinalizedPassdownSnapshotSerializer.Serialize(text);
        var record = new FinalizedPassdown(
            Guid.NewGuid(), text.PassdownDate, finalizedAtUtc ?? Seen, text.SchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json), origin,
            Pdf(id), Convert.ToHexStringLower(SHA256.HashData(Pdf(id))), Pdf(id).LongLength);
        var payload = FinalizedPassdownSyncPayload.FromDomain(record);
        _versions.Add((new FinalizedVersionReviewRow(
            new FinalizedVersionSummary(id, payload.ToIdentity(), pdf, computer, Seen, IsPrimaryRecord: false), reviewedAtUtc,
            pdf == FinalizedVersionPdfState.Kept ? pdfArrivedUtc ?? Seen : null, null, null, numberUsedOn, onlyOrigin), text, FinalizedPassdownSyncPayloadSerializer.Serialize(payload)));
        return id;
    }

    public void PdfArrives(long versionId, DateTimeOffset at) =>
        Change(versionId, row => row with { PdfKeptAtUtc = at, Summary = row.Summary with { PdfState = FinalizedVersionPdfState.Kept } });

    public static byte[] Pdf(long versionId) => Encoding.UTF8.GetBytes($"%PDF-1.4 synthetic version {versionId}");

    public bool IsMarked(long versionId) => _versions.Single(version => version.Row.Summary.VersionId == versionId).Row.ReviewedAtUtc is not null;

    public Func<Task>? OverviewGate { get; set; }

    public async Task<FinalizedVersionOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        OverviewCalls++;
        if (OverviewGate is not null)
        {
            await OverviewGate();
        }

        return OverviewException is null
            ? new FinalizedVersionOverview(_versions.OrderByDescending(version => version.Text.PassdownDate).Select(Review).ToList())
            : throw OverviewException;
    }

    private FinalizedVersionReview Review((FinalizedVersionReviewRow Row, FinalizedPassdownSnapshot Text, string Payload) version)
    {
        if (!Own.TryGetValue(version.Text.PassdownDate, out var own))
        {
            return FinalizedVersionReview.Of(version.Row, null);
        }

        var json = FinalizedPassdownSnapshotSerializer.Serialize(own);
        var row = version.Row with { PrimaryRecordId = Guid.Empty, PrimaryContentHash = "own" }; // the date has a record
        return FinalizedVersionReview.Of(row, FinalizedVersionComparison.Compare(
            row, new FinalizedVersionTexts(version.Row.Summary.VersionId, version.Payload, own.SchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json))));
    }

    public async Task<PassdownHistoryDetail?> GetAsync(long versionId, CancellationToken cancellationToken = default)
    {
        if (GetGate is not null)
        {
            await GetGate(versionId);
        }

        var (row, text, _) = _versions.Single(version => version.Row.Summary.VersionId == versionId);
        var identity = row.Summary.Identity;
        var hasPdf = row.Summary.PdfState == FinalizedVersionPdfState.Kept && !DamagedPdfs.Contains(versionId);
        return new PassdownHistoryDetail(
            new FinalizedPassdownSummary(identity.PassdownDate, identity.FinalizedAtUtc, identity.Origin, hasPdf, hasPdf ? identity.PdfSizeBytes : null), text, null);
    }

    public async Task<FinalizedPassdownPdfRetrievalResult?> GetPdfAsync(long versionId, CancellationToken cancellationToken = default)
    {
        PdfCalls.Add(versionId);
        if (PdfGate is not null)
        {
            await PdfGate();
        }

        var identity = _versions.Single(version => version.Row.Summary.VersionId == versionId).Row.Summary.Identity;
        return DamagedPdfs.Contains(versionId) ? null : new FinalizedPassdownPdfRetrievalResult(Pdf(versionId), $"version-{versionId}.pdf", identity.PdfSha256, identity.PdfSizeBytes);
    }

    public Task SetReviewedAsync(long versionId, bool reviewed, CancellationToken cancellationToken = default)
    {
        if (MarkException is null || StoresDespiteException)
        {
            Change(versionId, row => row with { ReviewedAtUtc = reviewed ? Seen.AddHours(1) : null });
        }

        return MarkException is null ? Task.CompletedTask : Task.FromException(MarkException);
    }

    private void Change(long versionId, Func<FinalizedVersionReviewRow, FinalizedVersionReviewRow> change)
    {
        var index = _versions.FindIndex(version => version.Row.Summary.VersionId == versionId);
        _versions[index] = _versions[index] with { Row = change(_versions[index].Row) };
    }
}
