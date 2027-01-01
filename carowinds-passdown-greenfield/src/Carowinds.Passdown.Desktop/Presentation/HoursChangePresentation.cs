using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>One earlier version of a date's hours between the first and the last.</summary>
public sealed record HoursVersionRow(string HoursText, string SeenText);

/// <summary>
/// RC.19 Stage 5: words for a change of a date's official hours, the same in the month, the panel, the lookup and on the Dashboard. A shortened
/// published schedule is worded as such; "closed early" is said only where the early closing itself is confirmed or suspected.
/// </summary>
public sealed record HoursChangePresentation(
    DateOnly Date, string DateText, string MarkText, string ShortMarkText, string Headline, string OriginalText, string RevisedText,
    string OriginalSeenText, string ChangeSeenText, IReadOnlyList<HoursVersionRow> Between, string CertaintyLabel, string CertaintyText)
{
    public bool HasBetween => Between.Count > 0;

    public string AccessibleText => $"{Headline}. First hours {OriginalText}. Final hours {RevisedText}. {CertaintyLabel}";

    public static HoursChangePresentation Build(ParkHoursChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var (mark, shortMark, headline) = Words(change);
        return new HoursChangePresentation(
            change.Date,
            change.Date.ToString("ddd, MMM d, yyyy", PresentationCulture.UnitedStates),
            mark, shortMark, headline,
            Hours(change.Original), Hours(change.Revised),
            change.FirstHours switch
            {
                FirstHoursSource.SavedSchedule => $"Official schedule saved {KnownParkHoursChanges.OriginalsSavedOn.ToString("MMM d, yyyy", PresentationCulture.UnitedStates)}",
                FirstHoursSource.AdmissionsRecord => "From Admissions' record of early closings",
                FirstHoursSource.EventTimes => "From the day's official event times",
                FirstHoursSource.Owner => "Planned hours, from Admissions",
                _ => Seen(change.Versions[0]),
            },
            change.IsFoundAfterwards ? "Not recorded" : EasternTimestampFormat.DateYearAndTime(change.Versions[^1].FirstSeenAt),
            change.Versions.Skip(1).SkipLast(1).Select(version => new HoursVersionRow(Hours(version.Hours), Seen(version))).ToList(),
            (change.Certainty, change.Kind) switch
            {
                (HoursChangeCertainty.Confirmed, HoursChangeKind.ClosedAllDay) => "Closure confirmed",
                (HoursChangeCertainty.Confirmed, _) => "Early closing confirmed",
                (HoursChangeCertainty.Suspected, _) => "Suspected",
                _ => "Published schedule",
            },
            (change.Certainty, change.Kind) switch
            {
                (HoursChangeCertainty.Confirmed, HoursChangeKind.ClosedAllDay) => "Closure confirmed: the park was planned to be open and stayed closed.",
                (HoursChangeCertainty.Confirmed, _) when change.PublishedCloses is { } published =>
                    $"Early closing confirmed. The park closed at {Time(change.Revised.Closes!.Value)}; the website last showed {Time(published)}.",
                (HoursChangeCertainty.Confirmed, _) => "Early closing confirmed. The hours are the published ones.",
                (HoursChangeCertainty.Suspected, _) => "Suspected early closing, not confirmed. The hours are the published ones.",
                (_, HoursChangeKind.ClosedAllDay) => "Published as closed all day.",
                (_, HoursChangeKind.EarlierClosing) => "This is the published schedule. When the park actually closed isn't recorded.",
                _ => "This is the published schedule.",
            });
    }

    /// <summary>The Dashboard's line about the day before.</summary>
    public static string YesterdayText(ParkHoursChange change)
    {
        var presentation = Build(change);
        var what = (change.Kind, change.Certainty) switch
        {
            (HoursChangeKind.ClosedAllDay, _) => "Yesterday was changed to closed all day",
            (_, HoursChangeCertainty.Confirmed) => $"Yesterday closed {LongDuration(change.Minutes)} early",
            (_, HoursChangeCertainty.Suspected) => $"Yesterday may have closed {LongDuration(change.Minutes)} early (not confirmed)",
            _ => $"Yesterday's published closing was moved {LongDuration(change.Minutes)} earlier",
        };
        return change.Kind == HoursChangeKind.ClosedAllDay
            ? $"{what}. {(change.FirstHours == FirstHoursSource.Owner ? "Planned" : "First published")}: {presentation.OriginalText}."
            : $"{what}: {presentation.RevisedText} instead of {presentation.OriginalText}.";
    }

    /// <summary>The panel's line when no change is known; null for a coming date without a record, where nothing is to be said yet.</summary>
    public static string? CoverageText(ParkHoursDayHistory? history, DateOnly date, DateOnly today) => history switch
    {
        null => "Recorded hour changes couldn't be read.",
        { State: ParkHoursHistoryState.NoChangeRecorded, Since: { } since } => $"No change recorded on this computer since {Day(since)}.",
        { State: ParkHoursHistoryState.FirstSeenAfterwards } => "First seen on this computer after the day, so earlier changes aren't known.",
        { State: ParkHoursHistoryState.Unreadable } => "This computer's record of earlier hours can't be read. It was kept.",
        { State: ParkHoursHistoryState.NotRecorded } when date <= today => "This computer has no record of whether these hours changed.",
        _ => null,
    };

    public static string Hours(PublishedHours hours) => hours.IsClosed ? "Closed" : $"{Time(hours.Opens!.Value)} – {Time(hours.Closes!.Value)}";

    private static (string Mark, string Short, string Headline) Words(ParkHoursChange change) => (change.Kind, change.Certainty) switch
    {
        (HoursChangeKind.ClosedAllDay, _) => ("Closed all day", "Closed all day", "Changed to closed all day"),
        (HoursChangeKind.EarlierClosing, HoursChangeCertainty.Confirmed) => ($"Closed {Duration(change.Minutes)} early", $"{ShortDuration(change.Minutes)} early", $"Closed {LongDuration(change.Minutes)} early"),
        (HoursChangeKind.EarlierClosing, HoursChangeCertainty.Suspected) => ($"Closed {Duration(change.Minutes)} early?", $"{ShortDuration(change.Minutes)} early?", $"May have closed {LongDuration(change.Minutes)} early"),
        (HoursChangeKind.EarlierClosing, _) => ($"Closing moved {Duration(change.Minutes)} earlier", $"{ShortDuration(change.Minutes)} earlier", $"Published closing moved {LongDuration(change.Minutes)} earlier"),
        (HoursChangeKind.Extended, _) => ($"{Duration(change.Minutes)} longer", $"{ShortDuration(change.Minutes)} longer", $"Published hours extended by {LongDuration(change.Minutes)}"),
        _ => ("Hours changed", "Changed", "Published hours changed"),
    };

    private static string Seen(ParkHoursSeen version) => version.LastSeenAt is { } last && last > version.FirstSeenAt
        ? $"Seen {EasternTimestampFormat.DateYearAndTime(version.FirstSeenAt)} to {EasternTimestampFormat.DateYearAndTime(last)}"
        : $"Seen {EasternTimestampFormat.DateYearAndTime(version.FirstSeenAt)}";

    /// <summary>The Eastern day of an instant, without a time.</summary>
    public static string Day(DateTimeOffset instant) => ParkHoursChange.EasternDate(instant).ToString("MMM d, yyyy", PresentationCulture.UnitedStates);

    private static string Time(TimeOnly time) => time.ToString(time.Minute == 0 ? "h tt" : "h:mm tt", PresentationCulture.UnitedStates);

    private static string Duration(int minutes) => (minutes / 60, minutes % 60) switch
    {
        (0, var m) => $"{m}\u00A0min",
        (var h, 0) => $"{h}\u00A0h",
        var (h, m) => $"{h}\u00A0h {m}\u00A0min",
    };

    /// <summary>"1.5 h" for a narrow day; whole hours without decimals.</summary>
    private static string ShortDuration(int minutes) => minutes < 60 ? $"{minutes}\u00A0min" : (minutes / 60m).ToString("0.##", PresentationCulture.UnitedStates) + "\u00A0h";

    private static string LongDuration(int minutes) => (minutes / 60, minutes % 60) switch
    {
        (0, var m) => $"{m} minutes",
        (1, 0) => "1 hour",
        (var h, 0) => $"{h} hours",
        var (h, m) => $"{h} h {m} min",
    };
}
