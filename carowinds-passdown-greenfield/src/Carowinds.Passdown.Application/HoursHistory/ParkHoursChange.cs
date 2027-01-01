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

/// <summary>Where the first hours of a change come from.</summary>
public enum FirstHoursSource
{
    /// <summary>This computer saw them itself.</summary>
    Observed,

    /// <summary>The official schedule saved on <see cref="KnownParkHoursChanges.OriginalsSavedOn"/>.</summary>
    SavedSchedule,

    /// <summary>Admissions' own record of early closings (owner, 2026-12-31).</summary>
    AdmissionsRecord,

    /// <summary>The day's events, which the official file kept at their planned times.</summary>
    EventTimes,

    /// <summary>The planned hours as the owner stated them; no saved official schedule has them.</summary>
    Owner,
}

/// <summary>A date's official hours changed after they were first seen.</summary>
/// <param name="Minutes">How much earlier the closing moved, or how much longer the day became; 0 when not applicable.</param>
/// <param name="Versions">Every version, oldest first. For evidence found afterwards: the original and the final one.</param>
public sealed record ParkHoursChange(DateOnly Date, HoursChangeKind Kind, HoursChangeCertainty Certainty, int Minutes, IReadOnlyList<ParkHoursSeen> Versions)
{
    public FirstHoursSource FirstHours { get; init; }

    /// <summary>The closing the official website last showed, where the park closed at another time (owner). Null when they agree.</summary>
    public TimeOnly? PublishedCloses { get; init; }

    /// <summary>Established later, not observed by this computer when it happened: the time of the change is unknown.</summary>
    public bool IsFoundAfterwards => FirstHours != FirstHoursSource.Observed;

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
/// Changes established outside this computer's own recording (docs/rc19-stage5-changed-hours.md and docs/rc19-stage9-final.md): the final hours are those
/// of the official single-date files, except where <see cref="ParkHoursChange.PublishedCloses"/> says otherwise; each early closing or closure is confirmed by the owner. Part of the application, not written into any computer's records.
/// </summary>
public static class KnownParkHoursChanges
{
    /// <summary>The day the original schedules were saved; the time of day is not known.</summary>
    public static readonly DateOnly OriginalsSavedOn = new(2026, 10, 17);

    private static readonly DateTimeOffset Saved = new(2026, 10, 17, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Compared = new(2026, 12, 29, 17, 8, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReadLater = new(2026, 12, 31, 20, 0, 0, TimeSpan.Zero);

    /// <summary>Oldest first.</summary>
    public static IReadOnlyList<ParkHoursChange> All { get; } =
    [
        ClosedEarly(new(2026, 4, 5), Hours(10, 20), new(16, 0), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 7, 13), Hours(10, 21), new(19, 0), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 7, 23), Hours(10, 20), new(14, 0), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 8, 2), Hours(10, 21), new(19, 0), FirstHoursSource.AdmissionsRecord) with { PublishedCloses = new(19, 30) },
        ClosedEarly(new(2026, 8, 4), Hours(10, 20), new(18, 30), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 8, 6), Hours(10, 20), new(18, 0), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 8, 21), Hours(10, 21), new(16, 30), FirstHoursSource.AdmissionsRecord),
        ClosedEarly(new(2026, 10, 10), Hours(11, 0), new(15, 0), FirstHoursSource.EventTimes),
        ClosedEarly(new(2026, 11, 22), Hours(11, 18), new(13, 0), FirstHoursSource.SavedSchedule, Compared),
        ClosedAllDay(new(2026, 12, 23), Hours(12, 20), FirstHoursSource.SavedSchedule, Compared),
        ClosedAllDay(new(2026, 12, 24), Hours(12, 20), FirstHoursSource.Owner, ReadLater), // the saved schedule already said closed
        ClosedEarly(new(2026, 12, 27), Hours(12, 20), new(14, 0), FirstHoursSource.SavedSchedule, new(2026, 12, 29, 3, 58, 0, TimeSpan.Zero)),
    ];

    private static PublishedHours Hours(int opens, int closes) => new(new TimeOnly(opens, 0), new TimeOnly(closes, 0));

    private static ParkHoursChange ClosedEarly(DateOnly date, PublishedHours first, TimeOnly closes, FirstHoursSource source, DateTimeOffset? readAt = null)
    {
        var final = new PublishedHours(first.Opens, closes);
        return Change(date, HoursChangeKind.EarlierClosing, first.ClosesAtMinute - final.ClosesAtMinute, first, final, source, readAt ?? ReadLater);
    }

    private static ParkHoursChange ClosedAllDay(DateOnly date, PublishedHours first, FirstHoursSource source, DateTimeOffset readAt) =>
        Change(date, HoursChangeKind.ClosedAllDay, 0, first, PublishedHours.Closed, source, readAt);

    private static ParkHoursChange Change(DateOnly date, HoursChangeKind kind, int minutes, PublishedHours first, PublishedHours final, FirstHoursSource source, DateTimeOffset readAt) =>
        new(date, kind, HoursChangeCertainty.Confirmed, minutes, [new ParkHoursSeen(first, Saved, null), new ParkHoursSeen(final, readAt, readAt)]) { FirstHours = source };
}
