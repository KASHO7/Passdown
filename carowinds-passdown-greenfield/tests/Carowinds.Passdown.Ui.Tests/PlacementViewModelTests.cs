using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>Phase 40 (spec §24A): the Admissions Placement section (Day, Week, Overview) and its picture in the Morning Message. Synthetic names only.</summary>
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

        public PlacementFileStatus Status { get; set; } = PlacementFileStatus.Valid;

        public Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);

        public Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(Locations);
            Locations = result.Locations;
            return Task.FromResult(result);
        }

        public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult(Days.GetValueOrDefault(date) ?? PlacementDay.Empty);

        public Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
        {
            if (FailSavesWith is { } failure)
            {
                throw failure;
            }

            SavedDates.Add(edit.Date);
            var result = edit.ApplyTo(Days.GetValueOrDefault(edit.Date) ?? PlacementDay.Empty);
            if (result.Day.IsEmpty)
            {
                Days.Remove(edit.Date);
            }
            else
            {
                Days[edit.Date] = result.Day;
            }

            return Task.FromResult(result);
        }

        public Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default)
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

            return Task.FromResult(new PlacementDaysSaved(saved, []));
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

    /// <summary>Phase 40C: the display preference in memory (these tests show the picture preview).</summary>
    internal sealed class MemoryDisplayStore(bool previewVisible) : IPlacementDisplayPreferenceStore
    {
        public PlacementDisplayPreferences Current { get; private set; } = new(previewVisible);

        public Task<PlacementDisplayPreferences> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(PlacementDisplayPreferences preferences, CancellationToken cancellationToken = default)
        {
            Current = preferences;
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeCopier : IPlacementImageCopier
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

    internal sealed class FakeFormattedWriter : IFormattedClipboardWriter
    {
        public bool IsSupported => true;

        public List<(string Html, string Plain)> Writes { get; } = [];

        public void Write(string htmlFragment, string plainText) => Writes.Add((htmlFragment, plainText));
    }

    private sealed record Harness(PlacementViewModel Placement, InMemoryPlacementStore Store, FakeCopier Copier, ManualDebounceScheduler Scheduler, List<PlacementTable> Rendered)
    {
        public List<DateOnly> HoursMonths { get; } = [];
    }

    private static readonly int VisibleCount = PlacementDefaults.Locations.Count(l => !l.IsHidden);

    /// <summary>Mondays closed; other days 12–8; Today (Thursday) also carries gate times.</summary>
    private static PlacementParkDay HoursFor(DateOnly date) => date.DayOfWeek == DayOfWeek.Monday
        ? new PlacementParkDay(OperationsCalendarOperatingState.Closed)
        : new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM",
            AvenueText: date == Today ? "11:15 AM" : null, NorthGateText: date == Today ? "11:30 AM" : null);

    private static Harness Create(IPlacementWorkbookReader? reader = null, IPlacementWorkbookPicker? picker = null)
    {
        var store = new InMemoryPlacementStore();
        var copier = new FakeCopier();
        var scheduler = new ManualDebounceScheduler();
        var rendered = new List<PlacementTable>();
        Harness? harness = null;
        var placement = new PlacementViewModel(
            store, copier, reader, picker,
            month =>
            {
                harness!.HoursMonths.Add(month);
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = HoursFor(d);
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: scheduler.Delay,
            renderPng: table =>
            {
                rendered.Add(table);
                return [1, 2, 3];
            },
            displayStore: new MemoryDisplayStore(previewVisible: true));
        harness = new Harness(placement, store, copier, scheduler, rendered);
        return harness;
    }

    private static async Task<Harness> ActivatedAsync(IPlacementWorkbookReader? reader = null, IPlacementWorkbookPicker? picker = null, Action<InMemoryPlacementStore>? seed = null)
    {
        var h = Create(reader, picker);
        seed?.Invoke(h.Store);
        await h.Placement.ActivateAsync();
        // Phase 40C: Day is the default view; these tests start from the week (Activate_OpensDayView covers the default).
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);
        // Phase 40C: the fake hours close every Monday; these tests index all seven columns, so closed days are shown.
        h.Placement.ToggleClosedDaysCommand.Execute(null);
        return h;
    }

    private static PlacementDay Sample(string name = "A. Alpha") =>
        new([new PlacementAssignment("admissions-one", name, "B. Bravo", false)], ["", "", "", ""]);

    private static readonly DateOnly WeekMonday = new(2026, 12, 7);

    private static PlacementWeekRowViewModel WeekRow(Harness h, string id) =>
        h.Placement.WeekRows.Single(r => r.Cells[0].LocationId == id);

    private static PlacementRowViewModel DayRow(Harness h, string id) => h.Placement.DayEditor!.Rows.Single(r => r.LocationId == id);

    private static async Task DayViewAsync(Harness h, DateOnly date)
    {
        await h.Placement.OpenDayCommand.ExecuteAsync(h.Placement.WeekDays.Single(d => d.Date == date));
        await h.Placement.PendingPreview;
    }

    // ----- Day is the default view (Phase 40C); Week -----

    [Fact]
    public async Task Activate_OpensDayView_OnToday()
    {
        var h = Create();
        h.Store.Days[Today] = Sample();
        await h.Placement.ActivateAsync();

        Assert.True(h.Placement.IsDayEditing);
        Assert.Equal(Today, h.Placement.DayEditor!.Date);
        Assert.Equal("A. Alpha", DayRow(h, "admissions-one").Open);
    }

    [Fact]
    public async Task ShowWeek_OpensTheCurrentWeek_WithHoursPerDay()
    {
        var h = await ActivatedAsync(seed: s => s.Days[Today] = Sample());

        Assert.True(h.Placement.IsWeekMode);
        Assert.True(h.Placement.IsWeekEditing);
        Assert.Equal(WeekMonday, h.Placement.WeekStart);
        Assert.Equal("Dec 7 – 13, 2026", h.Placement.PeriodText);
        Assert.Equal("This week", h.Placement.TodayLabel);
        Assert.False(h.Placement.HasPeriodBadge); // it would only repeat "This week"
        Assert.Equal(Enumerable.Range(0, 7).Select(i => WeekMonday.AddDays(i)), h.Placement.WeekDays.Select(d => d.Date));
        Assert.Equal("Park closed", h.Placement.WeekDays[0].HoursShortText);
        Assert.Equal("12:00 PM – 8:00 PM", h.Placement.WeekDays[3].HoursShortText);
        Assert.True(h.Placement.WeekDays[3].IsToday);
        Assert.Equal(VisibleCount, h.Placement.WeekRows.Count);
        Assert.All(h.Placement.WeekRows, r => Assert.Equal(7, r.Cells.Count));
        Assert.Equal(4, h.Placement.WeekBreakerRows.Count);
        Assert.Equal("A. Alpha", WeekRow(h, "admissions-one").Cells[3].Open);
        Assert.Equal(["A. Alpha", "B. Bravo"], h.Placement.KnownNames);
    }

    [Fact]
    public async Task WeekEdits_SaveOnTheirOwnDates_AfterThePause()
    {
        var h = await ActivatedAsync();

        WeekRow(h, "admissions-one").Cells[5].Open = "C. Charlie";
        h.Placement.WeekBreakerRows[2].Cells[1].Name = "F. Float";
        Assert.Empty(h.Store.SavedDates);
        h.Scheduler.ElapseLatest();
        await h.Placement.PendingSave;

        Assert.Equal([WeekMonday.AddDays(1), WeekMonday.AddDays(5)], h.Store.SavedDates.Order());
        Assert.Equal("C. Charlie", h.Store.Days[WeekMonday.AddDays(5)].For("admissions-one")!.Open);
        Assert.Equal(["", "", "F. Float", ""], h.Store.Days[WeekMonday.AddDays(1)].Breakers);
    }

    [Fact]
    public async Task WeekSummary_CountsOperatingAndClosedDates_NotLocations_AndTypingLeavesIt()
    {
        var h = await ActivatedAsync();

        // Phase 40D polish (supersedes the 40C location counts): the fake hours close Mondays, so 6 + 1, whether or not
        // closed days are hidden; names and per-date Closed ticks don't change it, and nothing is "to fill".
        Assert.Equal("6 operating days · 1 closed day", h.Placement.WeekSummaryText);
        var row = WeekRow(h, "admissions-one");
        row.Cells[1].Open = "A. Alpha";
        row.Cells[2].IsClosed = true;
        Assert.Equal("6 operating days · 1 closed day", h.Placement.WeekSummaryText);
        h.Placement.ToggleClosedDaysCommand.Execute(null);
        Assert.Equal("6 operating days · 1 closed day", h.Placement.WeekSummaryText);
        Assert.DoesNotContain("fill", h.Placement.WeekSummaryText!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("assigned", h.Placement.WeekSummaryText!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WeekGrid_HiddenLocation_ShowsOnlyWhenAShownDateHasNamesOrASavedClosure()
    {
        var h = await ActivatedAsync(seed: s =>
        {
            s.Locations = s.Locations.Select(l => l.Id is "sales" or "training" or "lost-and-found" ? l with { IsHidden = true } : l).ToArray();
            // Monday (park closed, nothing placed) holds only a saved Closed tick for Sales; Tuesday has a name for Training.
            s.Days[WeekMonday] = new PlacementDay([new PlacementAssignment("sales", "", "", true)], []);
            s.Days[WeekMonday.AddDays(1)] = new PlacementDay([new PlacementAssignment("training", "T. Tango", "", false)], []);
        });
        bool Shows(string id) => h.Placement.WeekRows.Any(r => r.Cells[0].LocationId == id);

        // Closed days shown: Monday is a column, so its saved closure keeps Sales; Lost & Found has nothing and stays out.
        Assert.True(Shows("sales"));
        Assert.True(Shows("training"));
        Assert.False(Shows("lost-and-found"));
        Assert.All(h.Placement.WeekRows, r => Assert.Equal(h.Placement.WeekDays.Count, r.Cells.Count));

        h.Placement.ToggleClosedDaysCommand.Execute(null); // Monday hidden: Sales has nothing on a shown date
        Assert.Equal(6, h.Placement.WeekColumnCount);
        Assert.False(Shows("sales"));
        Assert.True(Shows("training"));
        Assert.All(h.Placement.WeekRows, r => Assert.Equal(6, r.Cells.Count));
        Assert.All(h.Placement.WeekRows, r => Assert.Equal(r.Cells[0].LocationId, r.Cells[5].LocationId));

        h.Placement.ToggleClosedDaysCommand.Execute(null); // and back: the record was only out of view
        Assert.True(Shows("sales"));
        Assert.True(WeekRow(h, "sales").Cells[0].IsClosed);
        Assert.True(WeekRow(h, "sales").IsHiddenLocation);
        Assert.Equal("T. Tango", WeekRow(h, "training").Cells[1].Open);
    }

    [Fact]
    public async Task WeekDuplicate_IsFlaggedPerDate_NotAcrossDates()
    {
        var h = await ActivatedAsync();

        WeekRow(h, "admissions-one").Cells[3].Open = "A. Alpha";
        WeekRow(h, "guest-services").Cells[4].Open = "A. Alpha";
        Assert.False(h.Placement.HasDuplicateWarning);

        WeekRow(h, "access-control").Cells[3].Open = "B. Bravo/a. alpha";

        Assert.True(WeekRow(h, "admissions-one").Cells[3].OpenIsDuplicate);
        Assert.False(WeekRow(h, "guest-services").Cells[4].OpenIsDuplicate);
        Assert.StartsWith("Placed in two locations on the same shift — Thu 10:", h.Placement.DuplicateWarning, StringComparison.Ordinal);
        Assert.Contains("A. Alpha", h.Placement.DuplicateWarning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NextWeek_FlushesFirst_AndSaysWhereItIs()
    {
        var h = await ActivatedAsync();
        WeekRow(h, "admissions-one").Cells[2].Open = "A. Alpha";

        await h.Placement.NextCommand.ExecuteAsync(null);

        Assert.Equal("A. Alpha", h.Store.Days[WeekMonday.AddDays(2)].For("admissions-one")!.Open);
        Assert.Equal(WeekMonday.AddDays(7), h.Placement.WeekStart);
        Assert.Equal("Next week", h.Placement.PeriodBadgeText);
        Assert.True(h.Placement.HasPeriodBadge);
        Assert.Equal(string.Empty, WeekRow(h, "admissions-one").Cells[2].Open);

        await h.Placement.TodayCommand.ExecuteAsync(null);
        Assert.Equal(WeekMonday, h.Placement.WeekStart);
    }

    [Fact]
    public async Task HiddenLocation_ShowsOnlyForAWeekWithNamesForIt_AndIsNeverUnfilled()
    {
        var h = await ActivatedAsync(seed: s =>
        {
            s.Locations = PlacementDefaults.Locations.Select(l => l.Id == "training" ? l with { IsHidden = true } : l).ToArray();
            s.Days[WeekMonday.AddDays(-5)] = new PlacementDay([new PlacementAssignment("training", "T. Tango", "", false)], []);
        });

        Assert.DoesNotContain(h.Placement.WeekRows, r => r.Cells[0].LocationId == "training");
        await h.Placement.PreviousCommand.ExecuteAsync(null);

        var row = WeekRow(h, "training");
        Assert.True(row.IsHiddenLocation);
        Assert.All(row.Cells, c => Assert.False(c.IsUnfilled));
    }

    [Fact]
    public async Task CopyWeek_FillsOnlyEmptyDatesOfNextWeek()
    {
        var h = await ActivatedAsync(seed: s =>
        {
            s.Days[WeekMonday] = Sample("Mon"); // next Monday the park is closed (Phase 40C: skipped)
            s.Days[WeekMonday.AddDays(1)] = Sample("Tue");
            s.Days[WeekMonday.AddDays(3)] = Sample("Thu");
            s.Days[WeekMonday.AddDays(10)] = Sample("Already planned"); // next Thursday
        });

        await h.Placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);

        Assert.False(h.Store.Days.ContainsKey(WeekMonday.AddDays(7)));
        Assert.Equal("Tue", h.Store.Days[WeekMonday.AddDays(8)].For("admissions-one")!.Open);
        Assert.Equal("Already planned", h.Store.Days[WeekMonday.AddDays(10)].For("admissions-one")!.Open);
        Assert.Equal("Copied 1 date into the week of December 14. 1 date already had a placement (kept). Skipped Mon 14 (park closed).", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task SaveFailure_KeepsTheEntries_AndStaysOnTheWeek()
    {
        var h = await ActivatedAsync();
        h.Store.FailSavesWith = new InvalidDataException("unreadable");
        WeekRow(h, "admissions-one").Cells[3].Open = "A. Alpha";

        await h.Placement.NextCommand.ExecuteAsync(null);

        Assert.True(h.Placement.StatusIsError);
        Assert.Equal(WeekMonday, h.Placement.WeekStart);
        Assert.Equal("A. Alpha", WeekRow(h, "admissions-one").Cells[3].Open);
        Assert.False(await h.Placement.FlushAsync());

        h.Store.FailSavesWith = null;
        Assert.True(await h.Placement.FlushAsync());
        Assert.Equal("A. Alpha", h.Store.Days[Today].For("admissions-one")!.Open);
    }

    // ----- Day -----

    [Fact]
    public async Task OpenDay_ShowsTheDate_Hours_Gates_AndPreview()
    {
        var h = await ActivatedAsync(seed: s => s.Days[Today] = Sample());

        await DayViewAsync(h, Today);

        Assert.True(h.Placement.IsDayEditing);
        Assert.Equal(Today, h.Placement.Date);
        Assert.Equal("Thursday, December 10, 2026", h.Placement.PeriodText);
        Assert.Equal("Park hours 12:00 PM – 8:00 PM", h.Placement.HoursText);
        Assert.Equal("Avenue 11:15 AM · North Gate 11:30 AM", h.Placement.GateText);
        Assert.Equal(VisibleCount, h.Placement.DayEditor!.Rows.Count);
        Assert.Equal("A. Alpha", DayRow(h, "admissions-one").Open);
        Assert.True(h.Placement.HasPreview);
        Assert.Empty(h.Placement.WeekRows);
    }

    [Fact]
    public async Task ClosedDay_IsSaid_AndClosedLocationsSaveAsClosed()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, WeekMonday);

        DayRow(h, "waterpark-gate").IsClosed = true;
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);

        Assert.True(h.Store.Days[WeekMonday].For("waterpark-gate")!.IsClosed);
        Assert.True(WeekRow(h, "waterpark-gate").Cells[0].IsClosed);
        await DayViewAsync(h, WeekMonday);
        Assert.True(h.Placement.IsParkClosed);
        Assert.Equal("Park closed", h.Placement.HoursText);
    }

    [Fact]
    public async Task DayEdits_ShowInTheWeek_AfterSwitchingBack()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);

        DayRow(h, "admissions-one").Open = "D. Delta";
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);

        Assert.Equal("D. Delta", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Equal("D. Delta", WeekRow(h, "admissions-one").Cells[3].Open);
    }

    [Fact]
    public async Task DayEdits_SaveAfterTheDebounce_AndRedrawThePreview()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);

        h.Placement.DayEditor!.Breakers[2].Name = "F. Float";
        Assert.Empty(h.Store.SavedDates);
        h.Scheduler.ElapseLatest(); // save (scheduled last)
        await h.Placement.PendingSave;
        h.Scheduler.ElapseLatest(); // preview
        await h.Placement.PendingPreview;

        Assert.Equal(["", "", "F. Float", ""], h.Store.Days[Today].Breakers);
        Assert.Contains(h.Rendered, t => t.Breakers.Any(b => b.Name == "F. Float"));
    }

    [Fact]
    public async Task DayPreviousNext_MoveOneDay_AndBadgeSaysWhere()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);
        Assert.Equal("Today", h.Placement.PeriodBadgeText);
        Assert.False(h.Placement.HasPeriodBadge);

        await h.Placement.NextCommand.ExecuteAsync(null);
        Assert.Equal("Tomorrow", h.Placement.PeriodBadgeText);
        await h.Placement.NextCommand.ExecuteAsync(null);
        Assert.Equal("Planned ahead", h.Placement.PeriodBadgeText);
        Assert.Equal(Today.AddDays(2), h.Placement.Date);
    }

    [Fact]
    public async Task CopyFromPrevious_UsesTheMostRecentEarlierDate()
    {
        var h = await ActivatedAsync(seed: s =>
        {
            s.Days[Today.AddDays(-3)] = Sample("Old");
            s.Days[Today.AddDays(-1)] = Sample("Recent");
        });
        await DayViewAsync(h, Today);

        await h.Placement.CopyFromPreviousCommand.ExecuteAsync(null);
        await h.Placement.FlushAsync();

        Assert.Equal("Recent", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Contains("Wednesday, December 9", h.Placement.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyFromPrevious_WithNothingEarlier_ChangesNothing()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);

        await h.Placement.CopyFromPreviousCommand.ExecuteAsync(null);

        Assert.Empty(h.Store.Days);
        Assert.Equal("No earlier date has a placement to copy.", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task CopyImage_ListsAssignedAndDateClosedLocations_AndUsesTheCopier()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);
        DayRow(h, "admissions-one").Open = "A. Alpha";
        DayRow(h, "waterpark-gate").IsClosed = true;

        await h.Placement.CopyImageCommand.ExecuteAsync(null);

        Assert.Single(h.Copier.Copies);
        var table = h.Rendered[^1];
        // Phase 40E (spec §24A.6): one list of the locations with names and the ones closed for this date, in location order;
        // empty and automatically closed locations left out; no separate closed list.
        Assert.Equal(["admissions-one", "waterpark-gate"], table.Rows.Select(r => r.LocationId));
        Assert.Equal("A. Alpha", table.Rows[0].Open);
        Assert.True(table.Rows[1].IsClosedForDate);
        Assert.Equal(("Closed", "Closed"), (table.Rows[1].Open, table.Rows[1].Close));
        Assert.Equal("12:00 PM – 8:00 PM", table.HoursText);
        Assert.Equal("Placement picture copied. Paste it into Teams.", h.Placement.StatusMessage);
        Assert.True(h.Store.Days.ContainsKey(Today)); // flushed before copying
    }

    [Fact]
    public async Task ClosedTypedInADayField_IsNotCountedAsAssigned()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);
        var row = DayRow(h, "toll-plaza");

        row.Open = "Closed";

        Assert.False(row.HasPeople);
        Assert.False(row.IsConflict);
        Assert.Equal("Closed (typed in the field)", row.StatusText);
        Assert.NotEqual(PlacementDayFilter.Assigned, row.Category);
        row.Close = "Closed / C. Gamma";
        Assert.True(row.HasPeople);
        Assert.Equal(PlacementDayFilter.Assigned, row.Category);
    }

    [Fact]
    public async Task CopyImage_WithNothingPlaced_OrOffWindows_SaysSo()
    {
        var h = await ActivatedAsync();
        await DayViewAsync(h, Today);

        await h.Placement.CopyImageCommand.ExecuteAsync(null);
        Assert.Empty(h.Copier.Copies);
        Assert.False(h.Placement.StatusIsError);

        h.Copier.IsSupported = false;
        DayRow(h, "admissions-one").Open = "A. Alpha";
        await h.Placement.CopyImageCommand.ExecuteAsync(null);
        Assert.Empty(h.Copier.Copies);
        Assert.True(h.Placement.StatusIsError);
    }

    // ----- Overview (see Phase40COverviewTests) -----

    // ----- Section lifecycle -----

    [Fact]
    public async Task Section_KeepsItsViewAndDate_AndRereadsTheStore_OnReturn()
    {
        var h = await ActivatedAsync();
        await h.Placement.ShowOverviewCommand.ExecuteAsync(null);
        await h.Placement.NextCommand.ExecuteAsync(null);
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);
        Assert.True(await h.Placement.DeactivateAsync());

        h.Store.Days[new DateOnly(2026, 12, 29)] = Sample("Synced"); // e.g. arrived from another computer
        await h.Placement.ActivateAsync();

        Assert.True(h.Placement.IsWeekMode);
        Assert.Equal(new DateOnly(2026, 12, 28), h.Placement.WeekStart); // the week of January 1, where Overview left off
        Assert.Equal("Synced", WeekRow(h, "admissions-one").Cells[1].Open);
    }

    [Fact]
    public async Task MainWindow_PlacementSection_ActivatesOnShow_AndSavesOnLeave()
    {
        var h = Create();
        var main = CreateMain(h.Placement);

        Assert.True(main.HasPlacement);
        Assert.True(main.ShowPlacementSectionCommand.CanExecute(null));
        main.ShowPlacementSectionCommand.Execute(null);
        await main.PendingPlacementTransition;
        Assert.True(main.IsPlacementSectionSelected);
        Assert.True(h.Placement.IsDayMode);
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);
        h.Placement.ToggleClosedDaysCommand.Execute(null); // all seven columns (Monday is closed in these fakes)

        WeekRow(h, "admissions-one").Cells[3].Open = "A. Alpha";
        main.ShowAssociateSectionCommand.Execute(null);
        await main.PendingPlacementTransition;

        Assert.Equal("A. Alpha", h.Store.Days[Today].For("admissions-one")!.Open);
    }

    [Fact]
    public async Task MainWindow_ShutdownFlush_SavesTypedPlacement()
    {
        var h = Create();
        var main = CreateMain(h.Placement);
        main.ShowPlacementSectionCommand.Execute(null);
        await main.PendingPlacementTransition;
        await h.Placement.ShowWeekCommand.ExecuteAsync(null);
        h.Placement.ToggleClosedDaysCommand.Execute(null);
        WeekRow(h, "admissions-one").Cells[4].Open = "E. Echo";

        Assert.True(await main.FlushPendingEditsAsync());

        Assert.Equal("E. Echo", h.Store.Days[Today.AddDays(1)].For("admissions-one")!.Open);
    }

    [Fact]
    public void MainWindow_WithoutPlacement_HidesTheSection()
    {
        var main = CreateMain(null);

        Assert.False(main.HasPlacement);
        Assert.False(main.ShowPlacementSectionCommand.CanExecute(null));
    }

    internal static MainViewModel CreateMain(PlacementViewModel? placement)
    {
        var clock = new FakeClock(FixedNow);
        var settings = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator());
        return new MainViewModel(
            new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
            new OperationsCalendarViewModel(new FakeOperationsCalendarService(), clock),
            new AssociateViewModel(new FakeAssociatePassdownService(), clock),
            new OperationalNotesViewModel(new FakeOperationalNotesService(), clock),
            new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
            settings,
            priceHistory: null,
            whatsNew: null,
            placement: placement);
    }

    // ----- Edit locations and import -----

    [Fact]
    public async Task EditLocations_RenamesReordersHidesAndAdds()
    {
        var h = await ActivatedAsync();

        await h.Placement.EditLocationsCommand.ExecuteAsync(null);
        Assert.True(h.Placement.IsEditingLocations);
        Assert.False(h.Placement.IsEditingPlacement);
        Assert.False(h.Placement.IsWeekEditing);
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
        Assert.Equal("Scarowinds", h.Store.Locations[^1].Name);
        Assert.Matches("^custom-[0-9a-f]{32}$", h.Store.Locations[^1].Id); // Phase 43D2A: unique across computers
        Assert.DoesNotContain(h.Placement.WeekRows, r => r.Cells[0].LocationId == "access-control");
        Assert.Equal("Scarowinds", h.Placement.WeekRows[^1].Location);
    }

    [Fact]
    public async Task Import_Previews_ThenFillsOnlyEmptyDates()
    {
        var days = new Dictionary<DateOnly, PlacementDay> { [Today] = Sample("Imported"), [Today.AddDays(1)] = Sample("Imported") };
        var reader = new FakeReader(new PlacementWorkbookReadResult("2026", days, ["Festival of Music"], ["2026", "2025"])
        {
            Locations = [new("admissions-one", "Admissions One", "D", "E", 2, 0)],
            SkippedColumns = [new("F", "Festival of Music", 2)],
            RowsWithoutDate = [9],
        });
        var h = await ActivatedAsync(reader, new FakePicker("/synthetic/book.xlsx"), s => s.Days[Today] = Sample("Mine"));

        await h.Placement.ImportCommand.ExecuteAsync(null);

        Assert.True(h.Placement.IsImporting);
        Assert.True(h.Placement.CanConfirmImport);
        Assert.Contains("Found 2 dates in sheet 2026", h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Contains("1 date already has a placement here", h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Contains(Today.ToString("MMM d", System.Globalization.CultureInfo.GetCultureInfo("en-US")), h.Placement.ImportSummary, StringComparison.Ordinal);
        Assert.Equal(["Column F, under “Festival of Music”: text on 2 dates", "Row 9: it has names but no date in column A"], h.Placement.ImportNotes);
        Assert.Equal(new PlacementImportRow("Admissions One", "Column D: 2 dates", "Column E: no names", true), h.Placement.ImportRows[0]);
        Assert.Equal("Not found in this sheet", h.Placement.ImportRows[1].Opening); // every other location is named as missing
        Assert.Equal(h.Store.Locations.Count(l => !l.IsHidden) + 1, h.Placement.ImportRows.Count);
        Assert.Equal("Mine", h.Store.Days[Today].For("admissions-one")!.Open); // nothing saved before confirming

        await h.Placement.ConfirmImportCommand.ExecuteAsync(null);

        Assert.False(h.Placement.IsImporting);
        Assert.Equal("Mine", h.Store.Days[Today].For("admissions-one")!.Open);
        Assert.Equal("Imported", h.Store.Days[Today.AddDays(1)].For("admissions-one")!.Open);
        Assert.Equal("Imported", WeekRow(h, "admissions-one").Cells[4].Open);
        Assert.Equal("Imported 1 date from sheet 2026. 1 date already had a placement here and was kept.", h.Placement.StatusMessage);
    }

    [Fact]
    public async Task Import_Cancelled_ChangesNothing()
    {
        var h = await ActivatedAsync(new FakeReader(new PlacementWorkbookReadResult("2026", new Dictionary<DateOnly, PlacementDay>(), [], ["2026"])), new FakePicker(null));

        await h.Placement.ImportCommand.ExecuteAsync(null);

        Assert.False(h.Placement.IsImporting);
        Assert.Empty(h.Store.Days);
    }

    // ----- Morning Message: the placement picture (spec §24.4 item 3, §24A.6) -----

    private static async Task<(AssociateViewModel Associate, FakeFormattedWriter Writer, InMemoryPlacementStore Store)> AssociateAsync()
    {
        var store = new InMemoryPlacementStore();
        var writer = new FakeFormattedWriter();
        var associate = new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(FixedNow), placementStore: store, formattedClipboardWriter: writer);
        await associate.PendingLoad;
        return (associate, writer, store);
    }

    [Fact]
    public async Task MorningMessage_CopyFormatted_CarriesThePicture_PlainTextDoesNot()
    {
        var (associate, writer, store) = await AssociateAsync();
        store.Days[associate.SelectedDate] = Sample();

        await UiThreadPump.RunAsync(() => associate.OpenMorningMessageCommand.ExecuteAsync(null)); // real render off the UI thread: see UiThreadPump
        var message = associate.MorningMessage;

        Assert.True(message.CanIncludePlacement);
        Assert.True(message.ShowPlacementPicture);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, message.PlacementPicturePng![..4]);
        Assert.DoesNotContain("Admissions One", message.PreviewText, StringComparison.Ordinal);
        Assert.Contains(message.Notices, n => n.Contains("Copy Formatted only", StringComparison.Ordinal));

        await UiThreadPump.RunAsync(() => message.CopyFormattedCommand.ExecuteAsync(null));
        var (html, plain) = Assert.Single(writer.Writes);
        Assert.Contains("<img src=\"data:image/png;base64,", html, StringComparison.Ordinal);
        Assert.DoesNotContain("base64", plain, StringComparison.Ordinal);

        message.IncludePlacement = false;
        Assert.False(message.ShowPlacementPicture);
    }

    [Fact]
    public async Task MorningMessage_NoPlacement_NoPicture_AndCopyPictureSaysSo()
    {
        var (associate, _, _) = await AssociateAsync();

        await associate.OpenMorningMessageCommand.ExecuteAsync(null);
        await associate.MorningMessage.CopyPictureCommand.ExecuteAsync(null);

        Assert.False(associate.MorningMessage.ShowPlacementPicture);
        Assert.Equal("This date has no placement picture yet.", associate.MorningMessage.StatusMessage);
    }

    [Fact]
    public async Task MorningMessage_CopyPicture_OffWindows_SaysSo_AndNeverTouchesTheDraft()
    {
        var service = new FakeAssociatePassdownService();
        var store = new InMemoryPlacementStore();
        var associate = new AssociateViewModel(service, new FakeClock(FixedNow), placementStore: store);
        await associate.PendingLoad;
        store.Days[associate.SelectedDate] = Sample();
        var saves = service.SaveCalls.Count;
        var checks = service.CheckOnlineCalls.Count;

        await UiThreadPump.RunAsync(() => associate.OpenMorningMessageCommand.ExecuteAsync(null)); // real render off the UI thread: see UiThreadPump
        await UiThreadPump.RunAsync(() => associate.MorningMessage.CopyPictureCommand.ExecuteAsync(null));

        Assert.True(associate.MorningMessage.StatusIsError);
        Assert.Equal("Copying the placement picture works on Windows.", associate.MorningMessage.StatusMessage);
        Assert.Equal(saves, service.SaveCalls.Count);
        Assert.Equal(checks, service.CheckOnlineCalls.Count);
    }

    [Fact]
    public async Task Associate_WithoutAPlacementStore_LeavesThePictureOut()
    {
        var associate = new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(FixedNow));
        await associate.PendingLoad;

        Assert.False(associate.MorningMessage.CanIncludePlacement);
    }
}
