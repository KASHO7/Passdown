using System.Globalization;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Domain.Retrieval;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.Storage.Repositories;

/// <summary>
/// RC.19 Stage 5: one <c>official_reference_documents</c> row per date ("park-hours.seen/2026-12-27"), no schema of its own. Rows are written only by
/// <see cref="ObserveAsync"/>, inside the transaction that replaces the hours, so original hours and their replacement are saved together or not at all.
/// </summary>
public sealed class SqliteParkHoursHistoryRepository(SqliteConnectionFactory connectionFactory) : IParkHoursHistoryRepository
{
    private const string Prefix = "park-hours.seen/";
    private const string DateFormat = "yyyy-MM-dd";

    private static string IdOf(DateOnly date) => Prefix + date.ToString(DateFormat, CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<StoredParkHoursRecord>> GetRangeAsync(DateOnly start, DateOnly endInclusive, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, success_payload_json FROM official_reference_documents WHERE source_id >= $first AND source_id <= $last ORDER BY source_id;";
        command.Parameters.AddWithValue("$first", IdOf(start));
        command.Parameters.AddWithValue("$last", IdOf(endInclusive));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<StoredParkHoursRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Documents kept aside have a longer id and are not a date's record.
            if (DateOnly.TryParseExact(reader.GetString(0)[Prefix.Length..], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                result.Add(new StoredParkHoursRecord(date, ParkHoursRecord.TryRead(date, SqliteConvert.ReadNullableString(reader, 1))));
            }
        }

        return result;
    }

    /// <summary>
    /// Records an official answer that is about to replace the stored hours: first what is stored now, then the new hours. Writes only when a version
    /// is new. A record that can't be read is kept under another id before a new one begins.
    /// </summary>
    internal static async Task ObserveAsync(
        SqliteConnection connection, SqliteTransaction transaction, DateOnly date, PublishedHours? stored, DateTimeOffset? storedCheckedAt,
        PublishedHours? answer, SourceEvidence evidence, CancellationToken cancellationToken)
    {
        if (answer is null && stored is null)
        {
            return;
        }

        string? json;
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT success_payload_json FROM official_reference_documents WHERE source_id = $id;";
            read.Parameters.AddWithValue("$id", IdOf(date));
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            json = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? SqliteConvert.ReadNullableString(reader, 0) ?? string.Empty : null;
        }

        var before = ParkHoursRecord.TryRead(date, json);
        if (json is not null && before is null)
        {
            using var keep = connection.CreateCommand();
            keep.Transaction = transaction;
            keep.CommandText = "UPDATE official_reference_documents SET source_id = $aside WHERE source_id = $id;";
            keep.Parameters.AddWithValue("$aside", $"{IdOf(date)}/unreadable/{Guid.NewGuid():N}");
            keep.Parameters.AddWithValue("$id", IdOf(date));
            await keep.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var record = before ?? ParkHoursRecord.Begin(date, evidence.TimeChecked) with { HasUnreadablePast = json is not null };
        if (storedCheckedAt is { } checkedAt)
        {
            record = record.With(stored, checkedAt, ignoreOlder: true);
        }

        record = record.With(answer, evidence.TimeChecked);
        if (record.Seen.Count == (before?.Seen.Count ?? 0))
        {
            return;
        }

        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText =
            """
            INSERT INTO official_reference_documents (
                source_id, success_checked_at_utc, success_source_url, success_detail, success_payload_json,
                last_attempt_status, last_attempt_checked_at_utc, last_attempt_detail, last_attempt_technical_detail, last_attempt_source_url
            ) VALUES ($id, $checkedAt, $url, $detail, $payload, $status, $checkedAt, $detail, NULL, $url)
            ON CONFLICT(source_id) DO UPDATE SET
                success_checked_at_utc = excluded.success_checked_at_utc,
                success_source_url = excluded.success_source_url,
                success_detail = excluded.success_detail,
                success_payload_json = excluded.success_payload_json,
                last_attempt_status = excluded.last_attempt_status,
                last_attempt_checked_at_utc = excluded.last_attempt_checked_at_utc,
                last_attempt_detail = excluded.last_attempt_detail,
                last_attempt_source_url = excluded.last_attempt_source_url;
            """;
        write.Parameters.AddWithValue("$id", IdOf(date));
        write.Parameters.AddWithValue("$checkedAt", SqliteConvert.ToText(evidence.TimeChecked));
        write.Parameters.AddWithValue("$url", evidence.SourceUrl.ToString());
        write.Parameters.AddWithValue("$detail", "Published park hours as seen by this computer.");
        write.Parameters.AddWithValue("$payload", record.ToJson());
        write.Parameters.AddWithValue("$status", evidence.Status.ToString());
        await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
