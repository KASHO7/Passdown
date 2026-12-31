using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Application.HoursHistory;

public enum HoursChangeKind
{
    /// <summary>The published hours changed in another way, or it can't be told when they were shortened.</summary>
    Revised,

    /// <summary>The published closing moved earlier while the operating day had already begun.</summary>
    EarlierClosing,

    Extended,

    ClosedAllDay,
}

public enum HoursChangeCertainty
{
    /// <summary>The official schedule changed. That says nothing about when the park actually closed.</summary>
    Recorded,

    /// <summary>The shorter hours are well supported; that it was an unplanned early closing is not confirmed.</summary>
    Suspected,

    /// <summary>The actual early closing is confirmed independently of the schedule.</summary>
    Confirmed,
}

/// <summary>A date's official hours changed after they were first seen.</summary>
/// <param name="Minutes">How much earlier the closing moved, or how much longer the day became; 0 when not applicable.</param>
/// <param name="Versions">Every version, oldest first. For evidence found afterwards: the original and the final one.</param>
public sealed record ParkHoursChange(DateOnly Date, HoursChangeKind Kind, HoursChangeCertainty Certainty, int Minutes, IReadOnlyList<ParkHoursSeen> Versions)
{
    /// <summary>Established later from saved official files, not observed by this computer when it happened: the time of the change is unknown.</summary>
    public bool IsFoundAfterwards { get; init; }

    public PublishedHours Original => Versions[0].Hours;

    public PublishedHours Revised => Versions[^1].Hours;

    /// <summary>Null when fewer than two versions were seen.</summary>
    public static ParkHoursChange? From(ParkHoursRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Seen.Count < 2)
        {
            return null;
        }

        var (kind, minutes) = Classify(record.Date, record.Seen);
        return new ParkHoursChange(record.Date, kind, HoursChangeCertainty.Recorded, minutes, record.Seen);
    }

    /// <summary>
    /// Owner decision 4 of 2026-12-30: an earlier closing counts as one only when the longer hours were still seen on the day itself and the shorter
    /// ones after that. Shortened before the day, or the application was closed in between: an ordinary revision.
    /// </summary>
    private static (HoursChangeKind Kind, int Minutes) Classify(DateOnly date, IReadOnlyList<ParkHoursSeen> seen)
    {
        var first = seen[0].Hours;
        var final = seen[^1].Hours;
        if (final.IsClosed)
        {
            return first.IsClosed ? (HoursChangeKind.Revised, 0) : (HoursChangeKind.ClosedAllDay, 0);
        }

        for (var i = 1; i < seen.Count; i++)
        {
            var before = seen[i - 1];
            if (!before.Hours.IsClosed
                && !seen[i].Hours.IsClosed
                && seen[i].Hours.ClosesAtMinute < before.Hours.ClosesAtMinute
                && final.ClosesAtMinute < before.Hours.ClosesAtMinute
                && before.LastSeenAt is { } lastSeen
                && EasternDate(lastSeen) >= date)
            {
                return (HoursChangeKind.EarlierClosing, before.Hours.ClosesAtMinute - final.ClosesAtMinute);
            }
        }

        var longer = first.IsClosed ? 0 : (final.ClosesAtMinute - final.OpensAtMinute) - (first.ClosesAtMinute - first.OpensAtMinute);
        return longer > 0 && final.ClosesAtMinute >= first.ClosesAtMinute && final.OpensAtMinute <= first.OpensAtMinute
            ? (HoursChangeKind.Extended, longer)
            : (HoursChangeKind.Revised, 0);
    }

    public static DateOnly EasternDate(DateTimeOffset instant) => DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(instant).DateTime);
}

/// <summary>
/// The three changes established before recording began (docs/rc19-stage5-changed-hours.md): official month files saved on 2026-10-17 compared with the
/// official single-date files read on 2026-12-29 UTC. Part of the application, not written into any computer's records.
/// </summary>
public static class KnownParkHoursChanges
{
    /// <summary>The day the original schedules were saved; the time of day is not known.</summary>
    public static readonly DateOnly OriginalsSavedOn = new(2026, 10, 17);

    private static readonly DateTimeOffset Saved = new(2026, 10, 17, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Compared = new(2026, 12, 29, 17, 8, 0, TimeSpan.Zero);

    public static IReadOnlyList<ParkHoursChange> All { get; } =
    [
        Change(new(2026, 11, 22), HoursChangeKind.EarlierClosing, HoursChangeCertainty.Suspected, 300, Hours(11, 18), Hours(11, 13), Compared),
        Change(new(2026, 12, 23), HoursChangeKind.ClosedAllDay, HoursChangeCertainty.Recorded, 0, Hours(12, 20), PublishedHours.Closed, Compared),
        Change(new(2026, 12, 27), HoursChangeKind.EarlierClosing, HoursChangeCertainty.Confirmed, 360, Hours(12, 20), Hours(12, 14), new(2026, 12, 29, 3, 58, 0, TimeSpan.Zero)),
    ];

    private static PublishedHours Hours(int opens, int closes) => new(new TimeOnly(opens, 0), new TimeOnly(closes, 0));

    private static ParkHoursChange Change(DateOnly date, HoursChangeKind kind, HoursChangeCertainty certainty, int minutes, PublishedHours original, PublishedHours final, DateTimeOffset readAt) =>
        new(date, kind, certainty, minutes, [new ParkHoursSeen(original, Saved, null), new ParkHoursSeen(final, readAt, readAt)]) { IsFoundAfterwards = true };
}
