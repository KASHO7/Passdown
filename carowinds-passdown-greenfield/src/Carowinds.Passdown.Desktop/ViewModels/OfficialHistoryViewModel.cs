using System.Collections.ObjectModel;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

public enum HistorySection
{
    Passdowns,
    ChangedHours,
    PassPerks,
    Deals,
}

/// <summary>One row of a list of official records. The key keeps the choice when the list is read again.</summary>
public sealed record OfficialHistoryRow(string Key, string TitleText, string DetailText, string? TagText)
{
    /// <summary>Set for a month over the perks listed for it, which opens and closes them.</summary>
    public OfficialHistoryMonth? Month { get; init; }

    public bool IsHeading => Month is not null;

    public bool IsRecord => !IsHeading;

    public string AccessibleText => string.Join(". ", new[] { TitleText, TagText, DetailText }.Where(text => !string.IsNullOrEmpty(text)));
}

/// <summary>Whether a month's perks are shown under it.</summary>
public sealed partial class OfficialHistoryMonth : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial bool IsExpanded { get; set; } = true;

    public string StateText => IsExpanded ? "Expanded" : "Collapsed";
}

/// <summary>What this computer recorded around the date of a finalized Passdown. Not part of that record.</summary>
public sealed record OfficialDayRecords(string HoursText, IReadOnlyList<string> Perks, string? PerksNote, IReadOnlyList<string> Deals, string? DealsNote);

/// <summary>
/// RC.19 Stage 6 (spec §14.5): History's Changed hours, Pass Perks and Deals, from the records Stage 5 and the official checks keep on this computer.
/// Reads only, never checks online, and has nothing to do with the finalized records beside it.
/// </summary>
public sealed partial class OfficialHistoryViewModel(IOfficialHistoryLookup lookup, IClock clock, ILogger<OfficialHistoryViewModel>? logger = null) : ObservableObject
{
    private ParkHoursChangesOverview? _changes;
    private readonly Dictionary<RecordedOfferKind, RecordedOffers> _offers = [];
    private readonly HashSet<string> _closedMonths = [];
    private IReadOnlyList<DateOnly?>? _months;
    private string? _shownKey;
    private bool _isReplacingRows;
    private int _version;
    private int _dayVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPassdowns))]
    [NotifyPropertyChangedFor(nameof(IsChangedHours))]
    [NotifyPropertyChangedFor(nameof(IsPassPerks))]
    [NotifyPropertyChangedFor(nameof(IsDeals))]
    [NotifyPropertyChangedFor(nameof(ListTitle))]
    [NotifyPropertyChangedFor(nameof(SearchHint))]
    [NotifyPropertyChangedFor(nameof(SearchName))]
    public partial HistorySection Section { get; private set; }

    /// <summary>Kept when switching between the three lists.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearch))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<OfficialHistoryRow> Rows { get; private set; } = [];

    /// <summary><see cref="Rows"/> with the month headings between them, without the rows of closed months.</summary>
    [ObservableProperty]
    public partial ObservableCollection<OfficialHistoryRow> ListItems { get; private set; } = [];

    /// <summary>A month can be the current row, for the keyboard; the page then stays on the record shown before.</summary>
    [ObservableProperty]
    public partial OfficialHistoryRow? SelectedRow { get; set; }

    /// <summary>The page of the chosen change; null for perks and deals.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHours))]
    [NotifyCanExecuteChangedFor(nameof(OpenInCalendarCommand))]
    public partial HoursChangePresentation? Hours { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOffer))]
    public partial OfferHistoryPresentation? Offer { get; private set; }

    /// <summary>Since when this computer knows something, or why it can't tell.</summary>
    [ObservableProperty]
    public partial string? CoverageText { get; private set; }

    /// <summary>The answer for one searched date whose hours have no recorded change.</summary>
    [ObservableProperty]
    public partial string? DayAnswerText { get; private set; }

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    /// <summary>For the chosen finalized Passdown; null while none is chosen or when it can't be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDayRecords))]
    public partial OfficialDayRecords? DayRecords { get; private set; }

    public event EventHandler<DateOnly>? OpenCalendarRequested;

    public Task PendingLoad { get; private set; } = Task.CompletedTask;

    public Task PendingDay { get; private set; } = Task.CompletedTask;

    public bool IsPassdowns => Section == HistorySection.Passdowns;

    public bool IsChangedHours => Section == HistorySection.ChangedHours;

    public bool IsPassPerks => Section == HistorySection.PassPerks;

    public bool IsDeals => Section == HistorySection.Deals;

    public bool HasRows => Rows.Count > 0;

    public bool HasSearch => SearchText.Length > 0;

    public bool HasHours => Hours is not null;

    public bool HasOffer => Offer is not null;

    public bool HasDayRecords => DayRecords is not null;

    public string ListTitle => Section switch { HistorySection.ChangedHours => "Changed hours", HistorySection.PassPerks => "Pass Perks", _ => "Deals" };

    public string SearchHint => IsChangedHours ? "Date, month or \u201Cclosed early\u201D" : "Name, price, words or date";

    public string SearchName => $"Search {(IsChangedHours ? "changed hours" : HistoryCoverage.NameOf(Kind))}";

    public string CountText => Rows.Count.ToString(Domain.PresentationCulture.UnitedStates);

    private RecordedOfferKind Kind => Section == HistorySection.PassPerks ? RecordedOfferKind.PassPerks : RecordedOfferKind.Deals;

    private DateOnly Today => ParkHoursChange.EasternDate(clock.UtcNow);

    [RelayCommand]
    private void Show(HistorySection section)
    {
        if (section != Section)
        {
            Section = section;
            Rows = [];
            ListItems = [];
            (_months, _shownKey) = (null, null);
            (SelectedRow, Hours, Offer, CoverageText, DayAnswerText, ErrorText) = (null, null, null, null, null, null);
            Refresh();
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand(CanExecute = nameof(HasHours))]
    private void OpenInCalendar()
    {
        if (Hours is { } hours)
        {
            OpenCalendarRequested?.Invoke(this, hours.Date);
        }
    }

    /// <summary>Reads the shown list again: when History opens and when another list is chosen.</summary>
    public void Refresh()
    {
        if (!IsPassdowns)
        {
            PendingLoad = LoadAsync();
        }
    }

    /// <summary>A search opens every month, so that nothing it finds stays hidden.</summary>
    partial void OnSearchTextChanged(string value)
    {
        foreach (var month in ListItems.Where(row => row.Month is { IsExpanded: false }).ToList())
        {
            ToggleMonth(month);
        }

        _closedMonths.Clear();
        PendingLoad = ApplyAsync(++_version);
    }

    /// <summary>Closes or opens a month in place, so the list keeps its position and the keyboard its row.</summary>
    [RelayCommand]
    private void ToggleMonth(OfficialHistoryRow? row)
    {
        var index = row is null ? -1 : ListItems.IndexOf(row);
        if (index < 0 || row!.Month is not { } month)
        {
            return;
        }

        _isReplacingRows = true;
        var selected = SelectedRow;
        if (month.IsExpanded)
        {
            _closedMonths.Add(row.Key);
            while (index + 1 < ListItems.Count && !ListItems[index + 1].IsHeading)
            {
                ListItems.RemoveAt(index + 1);
            }
        }
        else
        {
            _closedMonths.Remove(row.Key);
            foreach (var item in Rows.Where((_, i) => MonthKey(_months?[i]) == row.Key))
            {
                ListItems.Insert(++index, item);
            }
        }

        month.IsExpanded = !month.IsExpanded;
        SelectedRow = selected is not null && ListItems.Contains(selected) ? selected : row;
        _isReplacingRows = false;
    }

    partial void OnSelectedRowChanged(OfficialHistoryRow? value)
    {
        if (!_isReplacingRows && value is not { IsHeading: true })
        {
            _shownKey = value?.Key;
            ShowSelected();
        }
    }

    private async Task LoadAsync()
    {
        var (version, section) = (++_version, Section);
        try
        {
            if (section == HistorySection.ChangedHours)
            {
                _changes = await lookup.GetChangesAsync().ConfigureAwait(true);
            }
            else
            {
                var kind = Kind;
                _offers[kind] = await lookup.GetOffersAsync(kind).ConfigureAwait(true);
            }

            if (version == _version)
            {
                await ApplyAsync(version).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex, version);
        }
    }

    /// <summary>Filters what was read; only the hours of a searched date are looked up.</summary>
    private async Task ApplyAsync(int version)
    {
        try
        {
            var query = HistoryQuery.Parse(SearchText, Today);
            if (IsChangedHours && _changes is { } overview)
            {
                var found = OfficialHistoryLookup.Find(overview.Changes, query);
                var day = found.Count == 0 && query.Date is { } date ? await lookup.GetHoursAsync(date).ConfigureAwait(true) : null;
                if (version != _version)
                {
                    return;
                }

                DayAnswerText = day is null ? null
                    : $"{day.Date.ToString("dddd, MMMM d, yyyy", Domain.PresentationCulture.UnitedStates)}: {HoursChangePresentation.CoverageText(day, day.Date, Today) ?? "This computer has no record of its hours yet."}";
                CoverageText = HistoryCoverage.Hours(found.Count > 0, overview.RecordingSince, query, overview.HasUnreadable);
                Replace(found.Select(HoursChangePresentation.Build).Select(change => new OfficialHistoryRow(
                    change.Date.ToString("O"), change.DateText, $"{change.OriginalText} at first, {change.RevisedText} at last", change.MarkText)).ToList());
            }
            else if (!IsPassdowns && !IsChangedHours && _offers.TryGetValue(Kind, out var offers))
            {
                var found = OfficialHistoryLookup.Find(offers, query, Kind);
                DayAnswerText = null;
                CoverageText = HistoryCoverage.Offers(found, Kind, query);
                Replace(found.Items.Select(offer => new OfficialHistoryRow(
                    offer.Key, offer.Title,
                    offer.IsFromApplication ? $"Saved from the website {HoursChangePresentation.Day(offer.LastSeenAt)}"
                    : $"Seen {HoursChangePresentation.Day(offer.FirstSeenAt)} to {HoursChangePresentation.Day(offer.LastSeenAt)}" + (offer.WasListedAtLastCheck ? " · still listed" : string.Empty),
                    offer.Earlier.Count > 0 ? "Changed" : null)).ToList(), found.Items.Select(offer => offer.Month).ToList());
            }

            ErrorText = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex, version);
        }
    }

    private void Fail(Exception ex, int version)
    {
        logger?.LogWarning(ex, "Failed to read this computer's official records for History.");
        if (version == _version)
        {
            CoverageText = DayAnswerText = null;
            Replace([]);
            ErrorText = "This computer's saved records couldn't be read. Open the list again to try once more.";
        }
    }

    /// <summary>Keeps the choice while it is among the rows, otherwise shows the first.</summary>
    private void Replace(IReadOnlyList<OfficialHistoryRow> rows, IReadOnlyList<DateOnly?>? months = null)
    {
        _isReplacingRows = true;
        if (!rows.SequenceEqual(Rows))
        {
            (Rows, _months) = (rows, months);
            ListItems = new ObservableCollection<OfficialHistoryRow>(months is null ? rows : WithMonths(rows, months));
        }

        var shown = rows.FirstOrDefault(row => row.Key == _shownKey) ?? rows.FirstOrDefault();
        _shownKey = shown?.Key;
        SelectedRow = shown is null || ListItems.Contains(shown) ? shown : ListItems.First(row => row.Key == MonthKey(_months?[rows.ToList().IndexOf(shown)]));
        _isReplacingRows = false;
        ShowSelected();
    }

    private static string? MonthKey(DateOnly? month) => month is { } first ? $"month:{first:yyyy-MM}" : null;

    private List<OfficialHistoryRow> WithMonths(IReadOnlyList<OfficialHistoryRow> rows, IReadOnlyList<DateOnly?> months)
    {
        var items = new List<OfficialHistoryRow>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (months[i] is { } month && (i == 0 || months[i - 1] != month))
            {
                var count = months.Count(other => other == month);
                items.Add(new OfficialHistoryRow(MonthKey(month)!, month.ToString("MMMM yyyy", Domain.PresentationCulture.UnitedStates), count == 1 ? "1 perk" : $"{count} perks", null)
                {
                    Month = new OfficialHistoryMonth { IsExpanded = !_closedMonths.Contains(MonthKey(month)!) },
                });
            }

            if (MonthKey(months[i]) is not { } key || !_closedMonths.Contains(key))
            {
                items.Add(rows[i]);
            }
        }

        return items;
    }

    private void ShowSelected()
    {
        Hours = IsChangedHours && _shownKey is { } date && _changes?.Changes.FirstOrDefault(change => change.Date.ToString("O") == date) is { } chosen
            ? HoursChangePresentation.Build(chosen)
            : null;
        Offer = !IsChangedHours && _shownKey is { } key && _offers.TryGetValue(Kind, out var all) && all.Items.FirstOrDefault(offer => offer.Key == key) is { } found
            ? OfferHistoryPresentation.Build(found, all)
            : null;
    }

    /// <summary>The records around a finalized Passdown's date.</summary>
    public void ShowDay(DateOnly? date) => PendingDay = ShowDayAsync(date);

    private async Task ShowDayAsync(DateOnly? shown)
    {
        var version = ++_dayVersion;
        DayRecords = null;
        if (shown is not { } date)
        {
            return;
        }

        try
        {
            var hours = await lookup.GetHoursAsync(date).ConfigureAwait(true);
            var query = new HistoryQuery(string.Empty, [], date, date);
            var perks = OfficialHistoryLookup.Find(await lookup.GetOffersAsync(RecordedOfferKind.PassPerks).ConfigureAwait(true), query, RecordedOfferKind.PassPerks);
            var deals = OfficialHistoryLookup.Find(await lookup.GetOffersAsync(RecordedOfferKind.Deals).ConfigureAwait(true), query, RecordedOfferKind.Deals);
            if (version == _dayVersion)
            {
                DayRecords = new OfficialDayRecords(
                    hours.Change is { } change ? $"{HoursChangePresentation.Build(change).Headline}: {HoursChangePresentation.Build(change).OriginalText} at first, {HoursChangePresentation.Hours(change.Revised)} at last."
                        : HoursChangePresentation.CoverageText(hours, date, Today) ?? "This computer has no record of its hours yet.",
                    Names(perks), Note(perks, RecordedOfferKind.PassPerks, query), Names(deals), Note(deals, RecordedOfferKind.Deals, query));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Failed to read the official records around a finalized Passdown's date; they are left out.");
        }
    }

    private static List<string> Names(RecordedOffers offers) => offers.Items.Select(offer => offer.Title).ToList();

    private static string? Note(RecordedOffers offers, RecordedOfferKind kind, HistoryQuery query) => offers.Items.Count > 0 ? null : HistoryCoverage.Offers(offers, kind, query);
}
