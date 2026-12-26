using System.Security.Cryptography;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.Storage.Repositories;

/// <summary><see cref="IFinalizedPassdownVersionRepository"/> and <see cref="IFinalizedVersionReviewRepository"/> over <c>finalized_passdown_versions</c>.</summary>
public sealed class SqliteFinalizedPassdownVersionRepository(SqliteConnectionFactory connectionFactory) : IFinalizedPassdownVersionRepository, IFinalizedVersionReviewRepository
{
    // The last column compares with the computer's own record of the same id in everything the identity has.
    private const string SummaryColumns =
        """
        v.version_id, v.record_id, v.passdown_date, v.finalized_at_utc, v.origin, v.snapshot_schema_version, v.content_hash, v.pdf_sha256, v.pdf_size_bytes,
        v.pdf_state, v.published_by_device_id, v.first_seen_at_utc,
        EXISTS (SELECT 1 FROM finalized_passdowns p
                WHERE p.id = v.record_id AND p.passdown_date = v.passdown_date AND p.finalized_at_utc = v.finalized_at_utc AND p.origin = v.origin
                  AND p.snapshot_schema_version = v.snapshot_schema_version AND p.content_hash = v.content_hash
                  AND lower(p.pdf_sha256) = v.pdf_sha256 AND p.pdf_size_bytes = v.pdf_size_bytes)
        """;

    public async Task<IReadOnlyList<FinalizedVersionSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SummaryColumns} FROM finalized_passdown_versions v ORDER BY v.passdown_date DESC, v.version_id;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var versions = new List<FinalizedVersionSummary>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(MapSummary(reader));
        }

        return versions;
    }

    public async Task<FinalizedVersion?> GetAsync(long versionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SummaryColumns}, v.payload_schema_version, v.payload_json, v.pdf_bytes FROM finalized_passdown_versions v WHERE v.version_id = $id;";
        command.Parameters.AddWithValue("$id", versionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var summary = MapSummary(reader);
        var pdf = reader.IsDBNull(15) ? null : reader.GetFieldValue<byte[]>(15);
        return new FinalizedVersion(summary, reader.GetInt32(13), reader.GetString(14), pdf is not null && IsDeclaredPdf(summary.Identity, pdf) ? pdf : null);
    }

    public async Task KeepAsync(FinalizedVersionToKeep version, IUnitOfWork? unitOfWork = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.PdfState == FinalizedVersionPdfState.Kept ? version.PdfBytes is null || !IsDeclaredPdf(version.Identity, version.PdfBytes) : version.PdfBytes is not null)
        {
            throw new ArgumentException("The PDF is not the one this finalized version declares.", nameof(version));
        }

        if (unitOfWork is SqliteUnitOfWork shared)
        {
            using var sharedCommand = shared.Connection.CreateCommand();
            sharedCommand.Transaction = shared.Transaction;
            Configure(sharedCommand, version);
            await sharedCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        Configure(command, version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FinalizedVersionReviewRow>> ListForReviewAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT {SummaryColumns}, v.reviewed_at_utc, v.pdf_kept_at_utc, own.id, own.content_hash,
                (SELECT p.passdown_date FROM finalized_passdowns p WHERE p.id = v.record_id AND p.passdown_date <> v.passdown_date),
                COALESCE(own.id = v.record_id AND own.finalized_at_utc = v.finalized_at_utc AND own.origin <> v.origin AND own.snapshot_schema_version = v.snapshot_schema_version
                    AND own.content_hash = v.content_hash AND lower(own.pdf_sha256) = v.pdf_sha256 AND own.pdf_size_bytes = v.pdf_size_bytes, 0)
            FROM finalized_passdown_versions v LEFT JOIN finalized_passdowns own ON own.passdown_date = v.passdown_date
            ORDER BY v.passdown_date DESC, v.finalized_at_utc, v.version_id;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<FinalizedVersionReviewRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new FinalizedVersionReviewRow(
                MapSummary(reader),
                reader.IsDBNull(13) ? null : SqliteConvert.ReadDateTimeOffset(reader, 13),
                reader.IsDBNull(14) ? null : SqliteConvert.ReadDateTimeOffset(reader, 14),
                reader.IsDBNull(15) ? null : Guid.Parse(reader.GetString(15)),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                reader.IsDBNull(17) ? null : SqliteConvert.ReadDateOnly(reader, 17),
                reader.GetInt64(18) != 0));
        }

        return rows;
    }

    public async Task<IReadOnlyList<FinalizedVersionTexts>> ReadTextsAsync(IReadOnlyCollection<long> versionIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(versionIds);
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT v.version_id, v.payload_json, own.snapshot_schema_version, own.snapshot_json, own.content_hash
            FROM finalized_passdown_versions v JOIN finalized_passdowns own ON own.passdown_date = v.passdown_date
            WHERE v.version_id IN (SELECT value FROM json_each($ids));
            """;
        command.Parameters.AddWithValue("$ids", System.Text.Json.JsonSerializer.Serialize(versionIds));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var texts = new List<FinalizedVersionTexts>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            texts.Add(new FinalizedVersionTexts(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4)));
        }

        return texts;
    }

    public async Task<bool> SetReviewedAsync(long versionId, DateTimeOffset? reviewedAtUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE finalized_passdown_versions SET reviewed_at_utc = $at WHERE version_id = $id;";
        command.Parameters.AddWithValue("$id", versionId);
        command.Parameters.AddWithValue("$at", reviewedAtUtc is { } at ? SqliteConvert.ToText(at) : DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static bool IsDeclaredPdf(FinalizedVersionIdentity identity, byte[] pdf) =>
        pdf.LongLength == identity.PdfSizeBytes && string.Equals(Convert.ToHexStringLower(SHA256.HashData(pdf)), identity.PdfSha256, StringComparison.Ordinal);

    private static void Configure(SqliteCommand command, FinalizedVersionToKeep version)
    {
        command.CommandText =
            """
            INSERT INTO finalized_passdown_versions (
                record_id, passdown_date, finalized_at_utc, origin, snapshot_schema_version, content_hash, pdf_sha256, pdf_size_bytes,
                payload_schema_version, payload_json, published_by_device_id, first_seen_at_utc, pdf_state, pdf_kept_at_utc, pdf_bytes)
            VALUES ($id, $date, $finalizedAt, $origin, $snapshotVersion, $contentHash, $pdfSha256, $pdfSize, $payloadVersion, $payloadJson, $device, $seenAt, $state, $keptAt, $pdf)
            ON CONFLICT (record_id, passdown_date, finalized_at_utc, origin, snapshot_schema_version, content_hash, pdf_sha256, pdf_size_bytes) DO UPDATE SET
                published_by_device_id = COALESCE(published_by_device_id, excluded.published_by_device_id),
                pdf_state = CASE WHEN pdf_state = 'Kept' THEN pdf_state ELSE excluded.pdf_state END,
                pdf_kept_at_utc = CASE WHEN pdf_state = 'Kept' THEN pdf_kept_at_utc ELSE excluded.pdf_kept_at_utc END,
                pdf_bytes = CASE WHEN pdf_state = 'Kept' THEN pdf_bytes ELSE excluded.pdf_bytes END
            WHERE (pdf_state <> 'Kept' AND pdf_state <> excluded.pdf_state) OR (published_by_device_id IS NULL AND excluded.published_by_device_id IS NOT NULL);
            """;
        var identity = version.Identity;
        command.Parameters.AddWithValue("$id", identity.RecordId.ToString());
        command.Parameters.AddWithValue("$date", SqliteConvert.ToText(identity.PassdownDate));
        command.Parameters.AddWithValue("$finalizedAt", SqliteConvert.ToText(identity.FinalizedAtUtc));
        command.Parameters.AddWithValue("$origin", identity.Origin.ToString());
        command.Parameters.AddWithValue("$snapshotVersion", identity.SnapshotSchemaVersion);
        command.Parameters.AddWithValue("$contentHash", identity.ContentHash);
        command.Parameters.AddWithValue("$pdfSha256", identity.PdfSha256);
        command.Parameters.AddWithValue("$pdfSize", identity.PdfSizeBytes);
        command.Parameters.AddWithValue("$payloadVersion", version.PayloadSchemaVersion);
        command.Parameters.AddWithValue("$payloadJson", version.PayloadJson);
        command.Parameters.AddWithValue("$device", version.PublishedByDeviceId is { } device && device != Guid.Empty ? device.ToString() : DBNull.Value);
        command.Parameters.AddWithValue("$seenAt", SqliteConvert.ToText(version.SeenAtUtc));
        command.Parameters.AddWithValue("$state", version.PdfState.ToString());
        command.Parameters.AddWithValue("$keptAt", version.PdfBytes is null ? DBNull.Value : SqliteConvert.ToText(version.SeenAtUtc));
        command.Parameters.AddWithValue("$pdf", (object?)version.PdfBytes ?? DBNull.Value);
    }

    private static FinalizedVersionSummary MapSummary(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        new FinalizedVersionIdentity(
            Guid.Parse(reader.GetString(1)), SqliteConvert.ReadDateOnly(reader, 2), SqliteConvert.ReadDateTimeOffset(reader, 3), Enum.Parse<FinalizationOrigin>(reader.GetString(4)),
            reader.GetInt32(5), reader.GetString(6), reader.GetString(7), reader.GetInt64(8)),
        Enum.Parse<FinalizedVersionPdfState>(reader.GetString(9)),
        reader.IsDBNull(10) ? null : Guid.Parse(reader.GetString(10)),
        SqliteConvert.ReadDateTimeOffset(reader, 11),
        reader.GetInt64(12) != 0);
}
