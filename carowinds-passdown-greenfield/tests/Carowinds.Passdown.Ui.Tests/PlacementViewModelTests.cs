using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>Phase 40 (spec §24A): the Admissions Placement editor. Synthetic names only.</summary>
public sealed class PlacementViewModelTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);

    internal sealed class InMemoryPlacementStore : IPlacementStore
    {
        public Dictionary<DateOnly, PlacementDay> Days { get; } = [];

        public IReadOnlyList<PlacementLocation> Locations { get; set; } = PlacementDefaults.Locations;

        public List<DateOnly> SavedDates { get; } = [];

        public Exception? FailSavesWith { get; set; }

        public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Locations);

        public Task SaveLocationsAsync(IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default)
        {
            Locations = locations;
            return Task.CompletedTask;
        }

        public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult(Days.GetValueOrDefault(date) ?? PlacementDay.Empty);

        public Task SaveDayAsync(DateOnly date, PlacementDay day, CancellationToken cancellationToken = default)
        {
            if (FailSavesWith is { } failure)
            {
                throw failure;
            }

            SavedDates.Add(date);
            if (day.IsEmpty)
            {
                Days.Remove(date);
            }
            else
            {
                Days[date] = day;
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DateOnly>> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, CancellationToken cancellationToken = default)
        {
            var saved = new List<DateOnly>();
            foreach (var (date, day) in days.OrderBy(p => p.Key))
            {
                if (!day.IsEmpty && !Days.ContainsKey(date))
                {
                    Days[date] = day;
                    saved.Add(date);
                }
            }

            return Task.FromResult<IReadOnlyList<DateOnly>>(saved);
        }

        public Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementDay>>(Days.Where(p => p.Key >= from && p.Key <= to).ToDictionary(p => p.Key, p => p.Value));

        public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            var found = Days.Where(p => p.Key < date).OrderByDescending(p => p.Key).Select(p => ((DateOnly, PlacementDay)?)(p.Key, p.Value)).FirstOrDefault();
            return Task.FromResult(found);
        }

        public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["A. Alpha", "B. Bravo"]);
    }

    private sealed class FakeCopier : IPlacementImageCopier
    {
        public bool IsSupported { get; set; } = true;

        public List<byte[]> Copies { get; } = [];

        public Task CopyAsync(byte[] png)
        {
            Copies.Add(png);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReader(PlacementWorkbookReadResult result) : IPlacementWorkbookReader
    {
        public List<string?> Sheets { get; } = [];

        public Task<PlacementWorkbookReadResult> ReadAsync(string path, string? sheetName, IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default)
        {
            Sheets.Add(sheetName);
            return Task.FromResult(result);
        }
    }

    private sealed class FakePicker(string? path) : IPlacementWorkbookPicker
    {
        public Task<string?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult(path);
    }

    private sealed record Harness(PlacementViewModel Placement, InMemoryPlacementStore Store, FakeCopier Copier, ManualDebounceScheduler Scheduler, List<PlacementTable> Rendered);

    private static Harness Create(IPlacementWorkbookReader? reader = null, IPlacementWorkbookPicker? picker = null)
    {
        var store = new InMemoryPlacementStore();
        var copier = new FakeCopier();
        var scheduler = new ManualDebounceScheduler();
        var rendered = new List<PlacementTable>();
        var placement = new PlacementViewModel(
            store, copier, reader, picker,
            date => Task.FromResult(date.DayOfWeek == DayOfWeek.Monday
                ? new PlacementHours(null, IsClosed: true, IsKnown: true)
                : new PlacementHours("12:00 PM – 8:00 PM", IsClosed: false, IsKnown: true)),
            () => Today,
            delay: scheduler.Delay,
            renderPng: table =>
            {
                rendered.Add(table);
                return [1, 2, 3];
            });
        return new Harness(placement, store, copier, scheduler, rendered);
    }

    private static PlacementDay Sample(string name = "A. Alpha") =>
        new([new PlacementAssignment("admissions-one", name, "B. Bravo", false)], ["", "", "", ""]);

    private static PlacementRowViewModel Row(Harness h, string id) => h.Placement.Rows.Single(r => r.LocationId == id);

    [Fact]
    public async Task Open_ShowsTheDate_Hours_AndVisibleLocations()
    {
        var h = Create();
        h.Store.Days[Today] = Sample();

        await h.Placement.OpenAsync(Today);
        await h.Placement.PendingPreview;

        Assert.True(h.Placement.IsOpen);
        Assert.Equal("Thursday, December 10, 2026", h.Placement.DateText);
        Assert.Equal("Today", h.Placement.DateBadgeText);
        Assert.Equal("Park hours 12:00 PM – 8:00 PM", h.Placement.HoursText);
        Assert.Equal(PlacementDefaults.Locations.Count, h.Placement.Rows.Count);
        Assert.Equal("A. Alpha", Row(h, "admissions-one").Open);
        Assert.Equal(4, h.Placement.Breakers.Count);
        Assert.Equal(["A. Alpha", "B. Bravo"], h.Placement.KnownNames);
        Assert.True(h.Placement.HasPreview);
    }

    [Fact]
    public async Task FutureDates_AreEditable_AndSavedOnTheirOwnDate()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        await h.Placement.NextDayCommand.ExecuteAsync(null);
        await h.Placement.NextDayCommand.ExecuteAsync(null);
        Row(h, "admissions-one").Open = "C. Charlie";
        await h.Placement.CloseCommand.ExecuteAsync(null);

        Assert.Equal("Planned ahead", h.Placement.DateBadgeText);
        Assert.Equal("C. Charlie", h.Store.Days[Today.AddDays(2)].For("admissions-one")!.Open);
        Assert.False(h.Store.Days.ContainsKey(Today));
    }

    [Fact]
    public async Task MovingDates_FlushesTheEditedDateFirst()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);
        Row(h, "admissions-one").Open = "A. Alpha";

        await h.Placement.PreviousDayCommand.ExecuteAsync(null);

        Assert.Equal("A. Alpha", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Equal(Today.AddDays(-1), h.Placement.Date);
        Assert.Equal("Yesterday", h.Placement.DateBadgeText);
        Assert.Equal(string.Empty, Row(h, "admissions-one").Open);
    }

    [Fact]
    public async Task Edits_SaveAfterTheDebounce()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        h.Placement.Breakers[2].Name = "F. Float";
        Assert.Empty(h.Store.SavedDates);
        h.Scheduler.ElapseLatest(); // preview
        h.Scheduler.ElapseLatest(); // save
        await h.Placement.PendingSave;

        Assert.Equal(["", "", "F. Float", ""], h.Store.Days[Today].Breakers);
    }

    [Fact]
    public async Task ClosedDay_IsSaid_AndClosedLocationsSaveAsClosed()
    {
        var h = Create();
        var monday = new DateOnly(2026, 12, 14);
        await h.Placement.OpenAsync(monday);

        Row(h, "waterpark-gate").IsClosed = true;
        await h.Placement.CloseCommand.ExecuteAsync(null);

        Assert.True(h.Placement.IsParkClosed);
        Assert.Equal("Park closed", h.Placement.HoursText);
        Assert.True(h.Store.Days[monday].For("waterpark-gate")!.IsClosed);
    }

    [Fact]
    public async Task Duplicate_OnOneShift_IsFlagged_ButNotAcrossShifts()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        Row(h, "admissions-one").Open = "A. Alpha";
        Row(h, "access-control").Close = "A. Alpha";
        Assert.False(h.Placement.HasDuplicateWarning);

        Row(h, "guest-services").Open = "B. Bravo/a. alpha";

        Assert.True(Row(h, "admissions-one").OpenIsDuplicate);
        Assert.True(Row(h, "guest-services").OpenIsDuplicate);
        Assert.False(Row(h, "access-control").CloseIsDuplicate);
        Assert.Contains("A. Alpha", h.Placement.DuplicateWarning, StringComparison.OrdinalIgnoreCase);

        Row(h, "guest-services").IsClosed = true;
        Assert.False(h.Placement.HasDuplicateWarning);
    }

    [Fact]
    public async Task CopyFromPrevious_UsesTheMostRecentEarlierDate()
    {
        var h = Create();
        h.Store.Days[Today.AddDays(-3)] = Sample("Old");
        h.Store.Days[Today.AddDays(-1)] = Sample("Recent");
        await h.Placement.OpenAsync(Today);

        await h.Placement.CopyFromPreviousCommand.ExecuteAsync(null);
        await h.Placement.CloseCommand.ExecuteAsync(null);

        Assert.Equal("Recent", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Contains("Wednesday, December 9", h.Placement.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyFromPrevious_WithNothingEarlier_ChangesNothing()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        await h.Placement.CopyFromPreviousCommand.ExecuteAsync(null);

        Assert.Empty(h.Store.Days);
        Assert.Equal("No earlier date has a placement to copy.", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task CopyWeek_FillsOnlyEmptyDatesOfNextWeek()
    {
        var h = Create();
        var monday = new DateOnly(2026, 12, 7);
        h.Store.Days[monday] = Sample("Mon");
        h.Store.Days[monday.AddDays(3)] = Sample("Thu");
        h.Store.Days[monday.AddDays(10)] = Sample("Already planned"); // next Thursday
        await h.Placement.OpenAsync(Today);

        await h.Placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);

        Assert.Equal("Mon", h.Store.Days[monday.AddDays(7)].For("admissions-one")!.Open);
        Assert.Equal("Already planned", h.Store.Days[monday.AddDays(10)].For("admissions-one")!.Open);
        Assert.Equal("Copied 1 date into the week of December 14. 1 date already had a placement and was left as it was.", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task CopyImage_RendersTheCurrentEntries_AndUsesTheCopier()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);
        Row(h, "admissions-one").Open = "A. Alpha";
        Row(h, "waterpark-gate").IsClosed = true;

        await h.Placement.CopyImageCommand.ExecuteAsync(null);

        Assert.Single(h.Copier.Copies);
        var table = h.Rendered[^1];
        Assert.Equal(["Admissions One"], table.Rows.Select(r => r.Location));
        Assert.Equal("12:00 PM – 8:00 PM", table.HoursText);
        Assert.Equal("Placement picture copied. Paste it into Teams.", h.Placement.StatusMessage);
        Assert.True(h.Store.Days.ContainsKey(Today)); // flushed before copying
    }

    [Fact]
    public async Task CopyImage_WithNothingPlaced_OrOffWindows_SaysSo()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        await h.Placement.CopyImageCommand.ExecuteAsync(null);
        Assert.Empty(h.Copier.Copies);
        Assert.False(h.Placement.StatusIsError);

        h.Copier.IsSupported = false;
        Row(h, "admissions-one").Open = "A. Alpha";
        await h.Placement.CopyImageCommand.ExecuteAsync(null);
        Assert.Empty(h.Copier.Copies);
        Assert.True(h.Placement.StatusIsError);
    }

    [Fact]
    public async Task SaveFailure_KeepsTheEntries_AndSaysSo()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);
        h.Store.FailSavesWith = new InvalidDataException("unreadable");
        Row(h, "admissions-one").Open = "A. Alpha";

        await h.Placement.CloseCommand.ExecuteAsync(null);

        Assert.True(h.Placement.StatusIsError);
        Assert.Equal("A. Alpha", Row(h, "admissions-one").Open);
    }

    [Fact]
    public async Task HiddenLocation_ShowsOnlyWhenTheDateHasNamesForIt()
    {
        var h = Create();
        h.Store.Locations = PlacementDefaults.Locations.Select(l => l.Id == "training" ? l with { IsHidden = true } : l).ToArray();
        h.Store.Days[Today.AddDays(-1)] = new PlacementDay([new PlacementAssignment("training", "T. Tango", "", false)], []);
        await h.Placement.OpenAsync(Today);

        Assert.DoesNotContain(h.Placement.Rows, r => r.LocationId == "training");
        await h.Placement.PreviousDayCommand.ExecuteAsync(null);
        Assert.True(Row(h, "training").IsHiddenLocation);
    }

    [Fact]
    public async Task EditLocations_RenamesReordersHidesAndAdds()
    {
        var h = Create();
        await h.Placement.OpenAsync(Today);

        await h.Placement.EditLocationsCommand.ExecuteAsync(null);
        Assert.True(h.Placement.IsEditingLocations);
        Assert.False(h.Placement.IsEditingPlacement);
        h.Placement.LocationEditors[0].Name = "Admissions 1";
        h.Placement.LocationEditors[1].IsHidden = true;
        h.Placement.MoveLocationDownCommand.Execute(h.Placement.LocationEditors[0]);
        h.Placement.AddLocationCommand.Execute(null);
        h.Placement.LocationEditors[^1].Name = "Scarowinds";
        h.Placement.LocationEditors[2].Name = "   ";
        await h.Placement.SaveLocationsCommand.ExecuteAsync(null);

        Assert.False(h.Placement.IsEditingLocations);
        Assert.Equal("access-control", h.Store.Locations[0].Id);
        Assert.True(h.Store.Locations[0].IsHidden);
        Assert.Equal("Admissions 1", h.Store.Locations[1].Name);
        Assert.Equal("Guest Services (1230)", h.Store.Locations[2].Name); // blank restores the name
        Assert.Equal(new PlacementLocation("custom-1", "Scarowinds"), h.Store.Locations[^1]);
        Assert.DoesNotContain(h.Placement.Rows, r => r.LocationId == "access-control");
        Assert.Equal("Scarowinds", h.Placement.Rows[^1].Location);
    }

    [Fact]
    public async Task Import_Previews_ThenFillsOnlyEmptyDates()
    {
        var days = new Dictionary<DateOnly, PlacementDay> { [Today] = Sample("Imported"), [Today.AddDays(1)] = Sample("Imported") };
        var reader = new FakeReader(new PlacementWorkbookReadResult("2026", days, ["Festival of Music"], ["2026", "2025"]));
        var h = Create(reader, new FakePicker("/synthetic/book.xlsx"));
        h.Store.Days[Today] = Sample("Mine");
        await h.Placement.OpenAsync(Today);

        await h.Placement.ImportCommand.ExecuteAsync(null);

        Assert.True(h.Placement.IsImporting);
        Assert.True(h.Placement.CanConfirmImport);
        Assert.Contains("Found 2 dates in sheet 2026", h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Contains("1 date already has a placement here", h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Contains("Festival of Music", h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Equal("Mine", h.Store.Days[Today].For("admissions-one")!.Open); // nothing saved before confirming

        await h.Placement.ConfirmImportCommand.ExecuteAsync(null);

        Assert.False(h.Placement.IsImporting);
        Assert.Equal("Mine", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Equal("Imported", h.Store.Days[Today.AddDays(1)].For("admissions-one")!.Open);
        Assert.Equal("Imported 1 date from sheet 2026. 1 date already had a placement here and was kept.", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task Import_Cancelled_ChangesNothing()
    {
        var h = Create(new FakeReader(new PlacementWorkbookReadResult("2026", new Dictionary<DateOnly, PlacementDay>(), [], ["2026"])), new FakePicker(null));
        await h.Placement.OpenAsync(Today);

        await h.Placement.ImportCommand.ExecuteAsync(null);

        Assert.False(h.Placement.IsImporting);
        Assert.Empty(h.Store.Days);
    }

    [Fact]
    public async Task AssociatePlacement_OpensOnTheOpenDate_AndNeverChangesItOrTheDraft()
    {
        var service = new FakeAssociatePassdownService();
        var store = new InMemoryPlacementStore();
        var associate = new AssociateViewModel(service, new FakeClock(FixedNow), placementStore: store);
        await associate.PendingLoad;
        var saves = service.SaveCalls.Count;
        var checks = service.CheckOnlineCalls.Count;
        var date = associate.SelectedDate;

        Assert.True(associate.HasPlacement);
        await associate.OpenPlacementCommand.ExecuteAsync(null);
        var placement = associate.Placement!;
        Assert.Equal(date, placement.Date);
        await placement.NextDayCommand.ExecuteAsync(null);
        placement.Rows[0].Open = "A. Alpha";
        await placement.CloseCommand.ExecuteAsync(null);

        Assert.Equal(date, associate.SelectedDate);
        Assert.Equal(saves, service.SaveCalls.Count);
        Assert.Equal(checks, service.CheckOnlineCalls.Count);
        Assert.True(store.Days.ContainsKey(date.AddDays(1)));
    }

    [Fact]
    public async Task Associate_WithoutAPlacementStore_HasNoPlacement()
    {
        var associate = new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(FixedNow));
        await associate.PendingLoad;

        Assert.False(associate.HasPlacement);
        Assert.Null(associate.Placement);
        Assert.False(associate.OpenPlacementCommand.CanExecute(null));
        Assert.False(associate.MorningMessage.CanIncludePlacement);
    }

    [Fact]
    public async Task MorningMessage_IncludesThePlacementTable_UnlessSwitchedOff()
    {
        var service = new FakeAssociatePassdownService();
        var store = new InMemoryPlacementStore();
        var associate = new AssociateViewModel(service, new FakeClock(FixedNow), placementStore: store);
        await associate.PendingLoad;
        store.Days[associate.SelectedDate] = Sample();

        await associate.OpenMorningMessageCommand.ExecuteAsync(null);

        Assert.True(associate.MorningMessage.CanIncludePlacement);
        Assert.Contains("DAP/Placement\r\nAdmissions One: Open A. Alpha · Close B. Bravo", associate.MorningMessage.PreviewText, StringComparison.Ordinal);
        associate.MorningMessage.IncludePlacement = false;
        Assert.DoesNotContain("Admissions One:", associate.MorningMessage.PreviewText, StringComparison.Ordinal);
    }
}
