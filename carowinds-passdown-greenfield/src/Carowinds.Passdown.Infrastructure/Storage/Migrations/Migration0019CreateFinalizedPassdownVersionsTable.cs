using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.PersonalSync;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.Storage.Migrations;

/// <summary>
/// Creates <c>finalized_passdown_versions</c>: finalized versions of other computers, with their PDFs (docs/finalized-history-preservation.md).
/// Copies the texts already waiting in <c>sync_conflicts</c>, which stay there too, as versions whose PDF is missing: it was never stored, and
/// none is made up. No existing row is changed. Forward-only: an older build refuses a version-19 database.
/// <para><c>reviewed_at_utc</c> is not used yet; it is here so that marking a version as reviewed needs no further upgrade.</para>
/// </summary>
public sealed class Migration0019CreateFinalizedPassdownVersionsTable : IMigration
{
    public int Version => 19;

    public string Description => "Create finalized_passdown_versions table";

    public void Apply(SqliteConnection connection)
    {
        using (var create = connection.CreateCommand())
        {
            create.CommandText =
                """
                CREATE TABLE finalized_passdown_versions (
                    version_id INTEGER PRIMARY KEY,
                    record_id TEXT NOT NULL,
                    passdown_date TEXT NOT NULL,
                    finalized_at_utc TEXT NOT NULL,
                    origin TEXT NOT NULL,
                    snapshot_schema_version INTEGER NOT NULL,
                    content_hash TEXT NOT NULL,
                    pdf_sha256 TEXT NOT NULL,
                    pdf_size_bytes INTEGER NOT NULL,
                    payload_schema_version INTEGER NOT NULL,
                    payload_json TEXT NOT NULL,
                    published_by_device_id TEXT NULL,
                    first_seen_at_utc TEXT NOT NULL,
                    pdf_state TEXT NOT NULL,
                    pdf_kept_at_utc TEXT NULL,
                    reviewed_at_utc TEXT NULL,
                    pdf_bytes BLOB NULL,
                    UNIQUE (record_id, passdown_date, finalized_at_utc, origin, snapshot_schema_version, content_hash, pdf_sha256, pdf_size_bytes),
                    CHECK (
                        (pdf_state = 'Kept' AND pdf_bytes IS NOT NULL AND length(pdf_bytes) = pdf_size_bytes AND pdf_kept_at_utc IS NOT NULL)
                        OR (pdf_state IN ('Missing', 'Unverified') AND pdf_bytes IS NULL AND pdf_kept_at_utc IS NULL))
                );
                """;
            create.ExecuteNonQuery();
        }

        foreach (var (entityId, deviceId, payloadVersion, payloadJson, contentHash, detectedAt) in WaitingTexts(connection))
        {
            if (Read(entityId, payloadJson, contentHash) is not { } payload)
            {
                continue; // Not a usable record. It stays where it is; the upgrade must not fail because of it.
            }

            using var insert = connection.CreateCommand();
            insert.CommandText =
                """
                INSERT INTO finalized_passdown_versions (
                    record_id, passdown_date, finalized_at_utc, origin, snapshot_schema_version, content_hash, pdf_sha256, pdf_size_bytes,
                    payload_schema_version, payload_json, published_by_device_id, first_seen_at_utc, pdf_state)
                VALUES ($id, $date, $finalizedAt, $origin, $snapshotVersion, $contentHash, $pdfSha256, $pdfSize, $payloadVersion, $payloadJson, $device, $seenAt, 'Missing');
                """;
            insert.Parameters.AddWithValue("$id", payload.Id.ToString());
            insert.Parameters.AddWithValue("$date", SqliteConvert.ToText(payload.PassdownDate));
            insert.Parameters.AddWithValue("$finalizedAt", SqliteConvert.ToText(payload.FinalizedAtUtc));
            insert.Parameters.AddWithValue("$origin", payload.Origin.ToString());
            insert.Parameters.AddWithValue("$snapshotVersion", payload.SnapshotSchemaVersion);
            insert.Parameters.AddWithValue("$contentHash", payload.ContentHash);
            insert.Parameters.AddWithValue("$pdfSha256", payload.PdfSha256.ToLowerInvariant());
            insert.Parameters.AddWithValue("$pdfSize", payload.PdfSizeBytes);
            insert.Parameters.AddWithValue("$payloadVersion", payloadVersion);
            insert.Parameters.AddWithValue("$payloadJson", payloadJson);
            insert.Parameters.AddWithValue("$device", Guid.TryParse(deviceId, out var device) && device != Guid.Empty ? device.ToString() : DBNull.Value);
            insert.Parameters.AddWithValue("$seenAt", detectedAt);
            insert.ExecuteNonQuery();
        }
    }

    private static List<(string EntityId, string DeviceId, int PayloadVersion, string PayloadJson, string ContentHash, string DetectedAt)> WaitingTexts(SqliteConnection connection)
    {
        using var select = connection.CreateCommand();
        select.CommandText =
            """
            SELECT entity_id, remote_device_id, COALESCE(remote_payload_schema_version, 1), remote_payload_json, remote_content_hash, detected_at_utc
            FROM sync_conflicts
            WHERE entity_type = 'FinalizedPassdown' AND remote_is_deleted = 0 AND remote_payload_json IS NOT NULL AND remote_content_hash IS NOT NULL
            ORDER BY detected_at_utc;
            """;
        using var reader = select.ExecuteReader();
        var rows = new List<(string, string, int, string, string, string)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>The checks of a received file that decide what it is: its number, form and checksum; null if one fails.</summary>
    private static FinalizedPassdownSyncPayload? Read(string entityId, string payloadJson, string contentHash)
    {
        try
        {
            var payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(payloadJson);
            return SyncPayloadValidator.IsValidFinalizedPassdown(payload)
                && string.Equals(SyncEntityIdentity.ForFinalizedPassdown(payload.Id), entityId, StringComparison.Ordinal)
                && string.Equals(payload.ContentHash, contentHash, StringComparison.Ordinal)
                && string.Equals(FinalizedPassdownSnapshotSerializer.ComputeContentHash(payload.SnapshotJson), contentHash, StringComparison.Ordinal)
                ? payload
                : null;
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
        {
            return null;
        }
    }
}
