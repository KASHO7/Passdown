using System.Security.Cryptography;
using System.Text.Json;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// Finalized records never change, so a file pair with this record's id in the sync folder is either the same record or somebody else's.
/// Only a missing file, or one that already is this record or its PDF, may be written.
/// </summary>
internal static class HistoryFileProtection
{
    /// <summary>The record file of a finalized record of this computer. The same record always gives the same file.</summary>
    public static SyncEnvelope CreateEnvelope(FinalizedPassdown record, FinalizedPassdownSyncPayload payload, Guid deviceId) => new()
    {
        SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
        EntityType = SyncEntityType.FinalizedPassdown,
        EntityId = SyncEntityIdentity.ForFinalizedPassdown(record.Id),
        DeviceId = deviceId,
        Revision = 1,
        ModifiedUtc = record.FinalizedAtUtc,
        IsDeleted = false,
        PayloadSchemaVersion = FinalizedPassdownSyncPayload.CurrentSchemaVersion,
        Payload = JsonSerializer.SerializeToElement(payload, FinalizedPassdownSyncPayloadSerializer.Options),
        ContentHash = record.ContentHash,
    };

    public static async Task<bool> MayWriteAsync(string jsonPath, string pdfPath, FinalizedPassdownSyncPayload own, CancellationToken cancellationToken)
    {
        var file = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
            jsonPath, SyncEnvelopeSerializer.Options, envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion, cancellationToken).ConfigureAwait(false);
        if (file.Status == SyncFileReadStatus.Success)
        {
            // Also beside our own record only a missing PDF is written: another one may exist nowhere else.
            return IsSameRecord(file.Value!, own) && await IsMissingOrOursAsync(pdfPath, own, cancellationToken).ConfigureAwait(false);
        }

        // A PDF alone: the other half may still be on its way.
        return file.Status == SyncFileReadStatus.Missing && await IsMissingOrOursAsync(pdfPath, own, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsSameRecord(SyncEnvelope envelope, FinalizedPassdownSyncPayload own)
    {
        try
        {
            return envelope.EntityType == SyncEntityType.FinalizedPassdown && !envelope.IsDeleted
                && FinalizedPassdownSyncPayloadSerializer.Deserialize(envelope.Payload) is { } theirs
                && SyncPayloadValidator.IsValidFinalizedPassdown(theirs)
                && theirs.ToIdentity() == own.ToIdentity() // also the time it was made: otherwise it is a version of its own
                && string.Equals(envelope.ContentHash, own.ContentHash, StringComparison.Ordinal)
                && string.Equals(theirs.SnapshotJson, own.SnapshotJson, StringComparison.Ordinal);
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex) || ex is JsonException)
        {
            return false;
        }
    }

    private static async Task<bool> IsMissingOrOursAsync(string pdfPath, FinalizedPassdownSyncPayload own, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(pdfPath))
            {
                return true;
            }

            await using var stream = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length == own.PdfSizeBytes
                && string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)), own.PdfSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
