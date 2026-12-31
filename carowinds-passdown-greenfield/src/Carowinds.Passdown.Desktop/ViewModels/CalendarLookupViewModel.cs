using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>One found hours change; choosing it opens its date in the month.</summary>
public sealed partial class CalendarLookupChangeRow(HoursChangePresentation change, Action<DateOnly> open)
{
    public HoursChangePresentation Change { get; } = change;

    public string AutomationName => $"{Change.DateText}. {Change.AccessibleText}. Open this date";

    [RelayCommand]
    private void Open() => open(Change.Date);
}

/// <summary>A found perk or deal: its name, when this computer first and last saw it.</summary>
public sealed record CalendarLookupOfferRow(string Title, string SeenText);

/// <summary>
/// RC.19 Stage 5 (spec §9.4): the Calendar's search box and its results, from this computer's saved records only. Results take the month's place; a date
/// is answered in one line above it. Nothing found and nothing recorded are different answers.
/// </summary>
public sealed partial class CalendarLookupViewModel(IOfficialHistoryLookup lookup, Func<DateOnly> today, Action<DateOnly> openDate) : ObservableObject
{
    private int _version;

    [ObservableProperty]
    public partial string QueryText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults))]
    [NotifyPropertyChangedFor(nameof(HasDateAnswer))]
    [NotifyPropertyChangedFor(nameof(DateAnswerText))]
    [NotifyPropertyChangedFor(nameof(Changes))]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    [NotifyPropertyChangedFor(nameof(HoursNoteText))]
    [NotifyPropertyChangedFor(nameof(Perks))]
    [NotifyPropertyChangedFor(nameof(HasPerks))]
    [NotifyPropertyChangedFor(nameof(PerksNoteText))]
    [NotifyPropertyChangedFor(nameof(Deals))]
    [NotifyPropertyChangedFor(nameof(HasDeals))]
    [NotifyPropertyChangedFor(nameof(DealsNoteText))]
    [NotifyPropertyChangedFor(nameof(HeadingText))]
    private partial HistoryLookupResult? Result { get; set; }

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    public Task PendingSearch { get; private set; } = Task.CompletedTask;

    /// <summary>The results are shown in place of the month.</summary>
    public bool HasResults => Result is { Date: null };

    public bool HasDateAnswer => Result?.Date is not null;

    public string HeadingText => Result is null ? string.Empty : $"Results for “{Result.Query}”";

    public string? DateAnswerText => Result?.Date is not { } day
        ? null
        : day.Date.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates) + ": "
            + (day.Change is { } change
                ? $"{HoursChangePresentation.Build(change).Headline}. {HoursChangePresentation.Hours(change.Original)} at first, {HoursChangePresentation.Hours(change.Revised)} at last."
                : HoursChangePresentation.CoverageText(day, day.Date, today()) ?? "This computer has no record of its hours yet.");

    public IReadOnlyList<CalendarLookupChangeRow> Changes => Result?.Changes.Select(change => new CalendarLookupChangeRow(HoursChangePresentation.Build(change), Open)).ToList() ?? [];

    public bool HasChanges => Result?.Changes.Count > 0;

    /// <summary>Under or in place of the list of changes: since when this computer knows, and that earlier ones aren't known.</summary>
    public string? HoursNoteText => Result is not { AsksForHours: true } result
        ? null
        : (HasChanges ? string.Empty : "No such change is recorded. ")
            + (result.HoursRecordedSince is { } since
                ? $"This computer has recorded hour changes since {Day(since)}. Other changes before that aren't known."
                : "This computer hasn't recorded any hours yet, so other changes aren't known.");

    public IReadOnlyList<CalendarLookupOfferRow> Perks => Rows(Result?.Perks);

    public bool HasPerks => Perks.Count > 0;

    public string? PerksNoteText => OfferNote(Result?.Perks, "Pass Perks");

    public IReadOnlyList<CalendarLookupOfferRow> Deals => Rows(Result?.Deals);

    public bool HasDeals => Deals.Count > 0;

    public string? DealsNoteText => OfferNote(Result?.Deals, "deals");

    partial void OnQueryTextChanged(string value) => PendingSearch = SearchAsync(value);

    [RelayCommand]
    private void Clear() => QueryText = string.Empty;

    [RelayCommand]
    private void OpenAnsweredDate()
    {
        if (Result?.Date is { } day)
        {
            Open(day.Date);
        }
    }

    private void Open(DateOnly date)
    {
        QueryText = string.Empty;
        openDate(date);
    }

    private async Task SearchAsync(string? text)
    {
        var version = ++_version;
        if (text is null || text.Trim().Length < 2)
        {
            (Result, ErrorText) = (null, null);
            return;
        }

        try
        {
            var result = await lookup.SearchAsync(text).ConfigureAwait(true);
            if (version == _version)
            {
                (Result, ErrorText) = (result, null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (version == _version)
            {
                (Result, ErrorText) = (null, "This computer's saved records couldn't be read. Try the search again.");
            }
        }
    }

    internal static IReadOnlyList<CalendarLookupOfferRow> Rows(RecordedOffers? offers) => offers?.Items.Select(offer => new CalendarLookupOfferRow(
        offer.Title,
        $"First seen {Day(offer.FirstSeenAt)} · " + (offer.WasListedAtLastCheck ? "listed at the last check" : $"last seen {Day(offer.LastSeenAt)}"))).ToList() ?? [];

    private string? OfferNote(RecordedOffers? offers, string kind) => Result is not { Date: null, AsksForOffers: true } result || offers is null || (result.AsksForHours && offers.Items.Count == 0)
        ? null
        : offers.RecordedSince is not { } since
            ? $"This computer has no saved {kind} yet, so it can't tell."
            : offers.Items.Count == 0
                ? $"No match among the {kind} seen since {Day(since)}. Earlier ones aren't known."
                : $"This computer has seen {kind} since {Day(since)}. Earlier ones aren't known.";

    private static string Day(DateTimeOffset instant) => HoursChangePresentation.Day(instant);
}
