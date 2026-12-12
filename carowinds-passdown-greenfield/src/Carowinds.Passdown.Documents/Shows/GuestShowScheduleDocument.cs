using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Shows;

namespace Carowinds.Passdown.Documents.Shows;

/// <summary>Phase 41A: one show on the guest printout — its name, its venue when the official feed gives one, and every published start time.</summary>
/// <param name="Times">"1:00 PM" each, distinct, in operating-day order (late-night times after the evening ones).</param>
public sealed record GuestShowRow(string Name, string? Venue, IReadOnlyList<string> Times);

/// <summary>
/// Phase 41A: everything the guest Shows printout prints — strings only, built from the verified official
/// schedule for one date. Carries no show ids, selection, draft, staffing, pricing, weather or note data, so
/// nothing internal can reach the paper.
/// </summary>
/// <param name="DateText">"Saturday, December 12, 2026" — the operating date in full.</param>
/// <param name="SourceNote">The small schedule-change note under the list (official source, when it was checked in Eastern time, subject to change).</param>
public sealed record GuestShowScheduleDocumentModel(DateOnly Date, string DateText, IReadOnlyList<GuestShowRow> Shows, string SourceNote)
{
    public const string Title = "Carowinds Show Schedule";
}

/// <summary>Phase 41A: whether the selected date has a schedule that may be printed for guests, and why not when it has none.</summary>
public enum GuestShowScheduleAvailability
{
    /// <summary>Verified official performances exist for the date.</summary>
    Available,

    /// <summary>Verified: no shows are scheduled.</summary>
    NoShows,

    /// <summary>The park is officially closed.</summary>
    ParkClosed,

    /// <summary>The official schedule has no show times for the date yet.</summary>
    NotPublished,

    /// <summary>Not checked, could not be checked, or not recorded for a past date — nothing verified to print.</summary>
    NotAvailable,
}

/// <summary>
/// Phase 41A: the outcome of preparing a guest printout. A <see cref="Document"/> exists only for
/// <see cref="GuestShowScheduleAvailability.Available"/>; every other state carries an honest
/// <see cref="Message"/> instead of a misleading empty schedule. <see cref="Caution"/> is in-app guidance only
/// (never printed): verified data kept after a failed later check, or a past date.
/// </summary>
public sealed record GuestShowSchedulePlan(
    DateOnly Date,
    string DateText,
    GuestShowScheduleAvailability Availability,
    GuestShowScheduleDocumentModel? Document,
    string? Message,
    string? Caution)
{
    public bool CanPrint => Document is not null;
}

/// <summary>
/// Phase 41A (docs/phase41a-guest-shows-printing.md): turns the one authoritative
/// <see cref="ShowScheduleView"/> for a date (the same classification the Shows page, Dashboard and Calendar
/// read) into the guest printout. Pure: no I/O, no network, no clock other than the one passed in.
/// <para>
/// Presentation choice: one row per show with all of its times (the official feed publishes shows with
/// their performances), ordered by each show's first performance in operating-day order, then by name — so a
/// guest finds a show and every time it plays on one line, and the page still reads roughly in the order
/// of the day. The official selection of shows for the internal Passdown plays no part: guests get the
/// complete verified schedule for the date.
/// </para>
/// </summary>
public static class GuestShowScheduleBuilder
{
    public static GuestShowSchedulePlan Build(ShowScheduleView view, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(view);

        var dateText = FullDate(view.Date);
        var today = DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(nowUtc).DateTime);

        switch (view.State)
        {
            case ShowScheduleState.Scheduled:
                break;
            case ShowScheduleState.NoShows:
                return Unavailable(GuestShowScheduleAvailability.NoShows, $"No shows are scheduled for {dateText}, so there is no show schedule to print.");
            case ShowScheduleState.ParkClosed:
                return Unavailable(GuestShowScheduleAvailability.ParkClosed, $"The park is closed on {dateText}. There is no show schedule to print.");
            case ShowScheduleState.NotPublished:
                return Unavailable(GuestShowScheduleAvailability.NotPublished, $"The official show schedule for {dateText} is not published yet. There is nothing to print until Carowinds publishes it.");
            case ShowScheduleState.NotChecked:
                return Unavailable(GuestShowScheduleAvailability.NotAvailable, $"The show schedule for {dateText} hasn't been checked yet. Use Check Online in Passdown when connected, then try again.");
            case ShowScheduleState.CouldNotCheck:
                return Unavailable(GuestShowScheduleAvailability.NotAvailable, $"The show schedule for {dateText} couldn't be checked, and no verified schedule is saved on this computer. Use Check Online when connected, then try again.");
            default:
                return Unavailable(GuestShowScheduleAvailability.NotAvailable, "No show schedule was recorded for this past date, so there is nothing to print.");
        }

        var rows = BuildRows(view.Shows);
        if (rows.Count == 0)
        {
            // A Scheduled view always carries performances; guard anyway rather than print an empty page.
            return Unavailable(GuestShowScheduleAvailability.NoShows, $"No shows are scheduled for {dateText}, so there is no show schedule to print.");
        }

        string? caution = null;
        if (view.LastCheckFailed)
        {
            caution = view.LastVerifiedAt is { } verified
                ? $"The latest online check failed. This printout uses the official schedule last verified {CheckedText(verified)}."
                : "The latest online check failed. This printout uses the official schedule last verified on this computer.";
        }
        else if (view.Date < today)
        {
            caution = "This is a past date. The printout shows the schedule recorded for it.";
        }

        var document = new GuestShowScheduleDocumentModel(view.Date, dateText, rows, SourceNote(view.LastVerifiedAt));
        return new GuestShowSchedulePlan(view.Date, dateText, GuestShowScheduleAvailability.Available, document, null, caution);

        GuestShowSchedulePlan Unavailable(GuestShowScheduleAvailability availability, string message) =>
            new(view.Date, dateText, availability, null, message, null);
    }

    /// <summary>"Saturday, December 12, 2026".</summary>
    public static string FullDate(DateOnly date) => date.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates);

    /// <summary>The suggested Save PDF file name, e.g. <c>Carowinds-Show-Schedule-2026-12-12.pdf</c>.</summary>
    public static string SuggestedFileName(DateOnly date) =>
        date.ToString("'Carowinds-Show-Schedule-'yyyy-MM-dd'.pdf'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The print job name, e.g. <c>Carowinds Show Schedule 2026-12-12</c>.</summary>
    public static string PrintDocumentName(DateOnly date) =>
        date.ToString("'Carowinds Show Schedule 'yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static List<GuestShowRow> BuildRows(IReadOnlyList<Application.Retrieval.ScheduledShow> shows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return shows
            .Where(show => seen.Add(string.IsNullOrWhiteSpace(show.ShowId) ? $"name:{ShowIdentity.NormalizeText(show.Name)}|{ShowIdentity.NormalizeText(show.Venue)}" : show.ShowId))
            .Select(show => (Name: ShowIdentity.CleanDisplayText(show.Name), Venue: ShowIdentity.CleanDisplayText(show.Venue), Times: ShowTimes.Normalize(show.Times)))
            .Where(show => show.Name is not null && show.Times.Count > 0) // a show without a published time is not a performance
            .OrderBy(show => ShowTimes.OperatingDayOffset(show.Times[0]))
            .ThenBy(show => show.Name, StringComparer.OrdinalIgnoreCase)
            .Select(show => new GuestShowRow(show.Name!, show.Venue, show.Times.Select(ShowTimes.Format).ToList()))
            .ToList();
    }

    private static string SourceNote(DateTimeOffset? verifiedAt) =>
        verifiedAt is { } verified
            ? $"Show times are from the official Carowinds schedule as checked {CheckedText(verified)}. Performances and times are subject to change."
            : "Show times are from the official Carowinds schedule. Performances and times are subject to change.";

    /// <summary>"December 11, 2026 at 6:05 AM ET" — Eastern wall-clock time for the instant, DST included.</summary>
    private static string CheckedText(DateTimeOffset instant)
    {
        var eastern = EasternTimeZone.ConvertFromUtc(instant);
        return $"{eastern.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates)} at {eastern.ToString("h:mm tt", PresentationCulture.UnitedStates)} ET";
    }
}
