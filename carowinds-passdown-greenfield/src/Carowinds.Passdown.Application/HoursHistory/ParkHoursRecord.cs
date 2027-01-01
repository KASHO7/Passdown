using System.Text.Json;
using System.Text.Json.Serialization;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>Officially published main-gate hours of one date, or its published closure (both times null).</summary>
public readonly record struct PublishedHours(TimeOnly? Opens, TimeOnly? Closes)
{
    public static PublishedHours Closed { get; } = new(null, null);

    [JsonIgnore]
    public bool IsClosed => Opens is null || Closes is null;

    /// <summary>Minutes after the operating day's midnight. A closing at or before the opening is after the next midnight.</summary>
    [JsonIgnore]
    public int ClosesAtMinute => IsClosed ? 0 : MinuteOf(Closes!.Value) + (Closes <= Opens ? 24 * 60 : 0);

    [JsonIgnore]
    public int OpensAtMinute => IsClosed ? 0 : MinuteOf(Opens!.Value);

    /// <summary>
    /// The hours a stored official answer carries. Null for everything that says nothing about the hours: a failed check, "not published",
    /// an empty or unreadable value. Such answers never make or end a recorded change.
    /// </summary>
    public static PublishedHours? From(RetrievalStatus status, string? payloadJson)
    {
        if (status == RetrievalStatus.Closed)
        {
            return Closed;
        }

        if (status != RetrievalStatus.Verified || string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ParkHoursPayload>(payloadJson) is { } payload && payload.OpeningTime != payload.ClosingTime
                ? new PublishedHours(payload.OpeningTime, payload.ClosingTime)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int MinuteOf(TimeOnly time) => (time.Hour * 60) + time.Minute;
}

/// <summary>One version of a date's published hours: when this computer first and last saw it. The last time is unknown (null) until it is known.</summary>
public sealed record ParkHoursSeen(PublishedHours Hours, DateTimeOffset FirstSeenAt, DateTimeOffset? LastSeenAt);

/// <summary>
/// RC.19 Stage 5 (spec §9.4): every version of one date's official main-gate hours this computer has seen, oldest first. Kept for good, one
/// document per date in the existing official reference documents. The first version is never replaced; the same hours seen again add nothing, so a
/// repeated check can't create a change that never was.
/// </summary>
/// <param name="RecordingSince">When this computer began to record this date.</param>
public sealed record ParkHoursRecord(DateOnly Date, DateTimeOffset RecordingSince, IReadOnlyList<ParkHoursSeen> Seen)
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>An earlier record of this date couldn't be read. It was kept aside; what it said is not known here.</summary>
    public bool HasUnreadablePast { get; init; }

    public static ParkHoursRecord Begin(DateOnly date, DateTimeOffset at) => new(date, at, []);

    /// <summary>Takes in one official answer. An answer older than the last recorded version is ignored when <paramref name="ignoreOlder"/> is set.</summary>
    public ParkHoursRecord With(PublishedHours? answer, DateTimeOffset seenAt, bool ignoreOlder = false)
    {
        if (answer is not { } hours)
        {
            return this;
        }

        if (Seen.Count == 0)
        {
            return this with { Seen = [new ParkHoursSeen(hours, seenAt, seenAt)] };
        }

        var last = Seen[^1];
        if (last.Hours == hours)
        {
            return last.LastSeenAt >= seenAt ? this : this with { Seen = [.. Seen.SkipLast(1), last with { LastSeenAt = seenAt }] };
        }

        return ignoreOlder && seenAt <= last.FirstSeenAt
            ? this
            : this with { Seen = [.. Seen, new ParkHoursSeen(hours, seenAt, seenAt)] };
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Null when it is damaged, for another date or from a newer version. The caller keeps such a document; it is never overwritten.</summary>
    public static ParkHoursRecord? TryRead(DateOnly date, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ParkHoursRecord>(json) is { Version: CurrentVersion, Seen.Count: > 0 } record && record.Date == date ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What the store holds for one date: the readable record, or that there is one that can't be read.</summary>
public sealed record StoredParkHoursRecord(DateOnly Date, ParkHoursRecord? Record);

/// <summary>Reads the recorded versions. They are written only together with the hours themselves (<c>IDatedResultRepository.RecordSuccessAsync</c>).</summary>
public interface IParkHoursHistoryRepository
{
    Task<IReadOnlyList<StoredParkHoursRecord>> GetRangeAsync(DateOnly start, DateOnly endInclusive, CancellationToken cancellationToken = default);
}
