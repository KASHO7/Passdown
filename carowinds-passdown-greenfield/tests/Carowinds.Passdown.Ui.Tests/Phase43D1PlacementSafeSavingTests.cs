using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Placement;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D1 (approved Phase 43C design, hazard H1): an edit to one Placement field never overwrites another field because
/// the screen holds an older copy of the day. Two sections (editors) share the real file store on a scratch file. Edits save
/// only on a flush, so every interleaving is exact. The whole test runs inside the dispatcher pump because the file I/O is real. Synthetic names only.
/// </summary>
public sealed class Phase43D1PlacementSafeSavingTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private const string Guest = "guest-services";
    private const string Sales = "sales";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d1-{Guid.NewGuid():N}");

    public Phase43D1PlacementSafeSavingTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FilePath => Path.Combine(_directory, "admissions-placement.json");

    private static async Task<PlacementViewModel> OpenAsync(IPlacementStore store, IPlacementImageCopier? copier = null, Func<PlacementTable, byte[]>? renderPng = null,
        AdmissionsRoster? roster = null)
    {
        var placement = new PlacementViewModel(
            store, copier, null, null,
            month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"))),
            () => Today,
            delay: (_, token) => Task.Delay(Timeout.Infinite, token),
            renderPng: renderPng ?? (_ => [1]),
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(null),
            roster: roster is null ? null : new AdmissionsRosterState(new Phase40DPlacementRosterTests.MemoryRoster(roster)));
        await placement.ActivateAsync();
        return placement;
    }

    private static PlacementRowViewModel Row(PlacementViewModel placement, string id) => placement.DayEditor is { } day
        ? day.Rows.Single(r => r.LocationId == id)
        : placement.WeekDays.Single(d => d.Date == Today).Rows.Single(r => r.LocationId == id);

    private static PlacementBreakerViewModel Breaker(PlacementViewModel placement, int slot) =>
        (placement.DayEditor ?? placement.WeekDays.Single(d => d.Date == Today)).Breakers[slot];

    /// <summary>Makes one named edit on a section's screen.</summary>
    private static void Edit(PlacementViewModel placement, string field, string value)
    {
        switch (field)
        {
            case "guest-open": Row(placement, Guest).Open = value; break;
            case "guest-close": Row(placement, Guest).Close = value; break;
            case "guest-closed": Row(placement, Guest).IsClosed = value.Length > 0; break;
            case "sales-open": Row(placement, Sales).Open = value; break;
            case "sales-closed": Row(placement, Sales).IsClosed = value.Length > 0; break;
            case "breaker-0": Breaker(placement, 0).Name = value; break;
            case "breaker-3": Breaker(placement, 3).Name = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    private static string Read(PlacementDay day, string field) => field switch
    {
        "guest-open" => day.For(Guest)?.Open ?? "",
        "guest-close" => day.For(Guest)?.Close ?? "",
        "guest-closed" => day.For(Guest)?.IsClosed == true ? "closed" : "",
        "sales-open" => day.For(Sales)?.Open ?? "",
        "sales-closed" => day.For(Sales)?.IsClosed == true ? "closed" : "",
        "breaker-0" => day.Breakers[0],
        "breaker-3" => day.Breakers[3],
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    private static PlacementDay Seed() => new(
        [new PlacementAssignment(Guest, "Synthetic Rivera", "Synthetic Lopez", false), new PlacementAssignment(Sales, "Synthetic Kim", "", false)],
        ["Synthetic Evans", "", "", "Synthetic Hayes"]);

    private async Task SeedAsync(DateOnly date, PlacementDay day) =>
        await new FilePlacementStore(FilePath).SaveDaysIfEmptyAsync(new Dictionary<DateOnly, PlacementDay> { [date] = day });

    private Task<PlacementDay> StoredAsync(DateOnly? date = null) => new FilePlacementStore(FilePath).LoadDayAsync(date ?? Today);

    /// <summary>The stale-screen case for each pair of fields: both edits stay, and nothing else on the date changes.</summary>
    [Theory]
    [InlineData("guest-open", "Synthetic Patel", "guest-close", "Synthetic Vance", false)]
    [InlineData("guest-open", "Synthetic Patel", "sales-open", "Synthetic Vance", false)]
    [InlineData("guest-open", "Synthetic Patel", "breaker-0", "Synthetic Vance", false)]
    [InlineData("breaker-0", "Synthetic Patel", "breaker-3", "Synthetic Vance", false)]
    [InlineData("guest-open", "Synthetic Patel", "sales-closed", "closed", false)]
    [InlineData("guest-closed", "closed", "guest-close", "Synthetic Vance", false)]
    [InlineData("guest-open", "", "sales-open", "Synthetic Vance", false)]
    [InlineData("breaker-0", "", "breaker-3", "Synthetic Vance", false)]
    [InlineData("guest-open", "Synthetic Patel", "guest-close", "Synthetic Vance", true)]
    [InlineData("guest-open", "", "breaker-3", "Synthetic Vance", true)]
    public Task StaleScreen_UnrelatedEdit_KeepsBothChanges(string first, string firstValue, string second, string secondValue, bool secondInWeek) => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);
        if (secondInWeek)
        {
            await b.ShowWeekCommand.ExecuteAsync(null);
        }

        Edit(a, first, firstValue);
        Assert.True(await a.FlushAsync());
        Edit(b, second, secondValue); // b still holds the day as it was before a's save
        Assert.True(await b.FlushAsync());

        var stored = await StoredAsync();
        Assert.Equal(firstValue, Read(stored, first));
        Assert.Equal(secondValue, Read(stored, second));
        foreach (var field in new[] { "guest-open", "guest-close", "guest-closed", "sales-open", "sales-closed", "breaker-0", "breaker-3" }.Except([first, second]))
        {
            Assert.Equal(Read(Seed(), field), Read(stored, field));
        }
    });

    /// <summary>Both screens start from the same name; the second, stale change to it is not saved over the first and is not lost.</summary>
    [Theory]
    [InlineData("guest-open", "Synthetic Patel", "Synthetic Vance")]
    [InlineData("guest-open", "", "Synthetic Vance")]
    [InlineData("breaker-0", "Synthetic Patel", "")]
    public Task SameField_StaleEdit_NeverReplacesTheNewerValueSilently(string field, string newer, string stale) => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);

        Edit(a, field, newer);
        Assert.True(await a.FlushAsync());
        Edit(b, field, stale);

        Assert.False(await b.FlushAsync());
        Assert.Equal(newer, Read(await StoredAsync(), field));
        Assert.Equal(stale, Read(b.DayEditor!.CurrentDay(), field)); // the attempted entry is still on screen
        Assert.True(b.StatusIsError);
    });

    /// <summary>A name saved at a location this screen does not list (or added by another build) survives an edit elsewhere.</summary>
    [Fact]
    public Task LocationTheScreenDoesNotShow_KeepsItsNames() => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, new PlacementDay([new PlacementAssignment("custom-9", "Synthetic Rivera", "", false)], []));
        var a = await OpenAsync(new FilePlacementStore(FilePath));
        Edit(a, "sales-open", "Synthetic Kim");
        Assert.True(await a.FlushAsync());
        Assert.Equal("Synthetic Rivera", (await StoredAsync()).For("custom-9")?.Open);
    });

    /// <summary>Changing the date waits for a save that is still being written, so a failure keeps the entry on its own date.</summary>
    [Fact]
    public Task DateChange_WaitsForTheSaveInProgress_AndAFailureKeepsTheEntryOnItsDate() => UiThreadPump.RunAsync(async () =>
    {
        var store = new GatedStore(new FilePlacementStore(FilePath));
        var a = await OpenAsync(store);
        Edit(a, "guest-open", "Synthetic Patel");
        var gate = store.HoldSaves();
        var saving = a.FlushAsync();
        var moving = a.NextCommand.ExecuteAsync(null);
        Assert.Equal(Today, a.Date);
        gate.SetException(new IOException("synthetic"));
        Assert.False(await saving);
        await moving;

        // The second attempt (the date change's own) succeeded with the same entry, on the right date.
        Assert.Equal("Synthetic Patel", (await StoredAsync()).For(Guest)?.Open);
        Assert.True((await StoredAsync(Today.AddDays(1))).IsEmpty);
        Assert.Equal(Today.AddDays(1), a.Date);
        Assert.False(a.DayEditor!.IsDirty);
    });

    /// <summary>Typing on the old date while the next one is still being read is saved, not thrown away by the refill.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TypingWhileTheNextViewLoads_IsSavedOnItsOwnDate(bool toWeek) => UiThreadPump.RunAsync(async () =>
    {
        var store = new GatedStore(new FilePlacementStore(FilePath));
        var a = await OpenAsync(store);
        var gate = store.HoldLoads();
        var moving = (toWeek ? a.ShowWeekCommand : a.NextCommand).ExecuteAsync(null);
        Edit(a, "guest-open", "Synthetic Patel");
        gate.SetResult();
        await moving;
        await a.PendingLoad;

        Assert.Equal("Synthetic Patel", (await StoredAsync()).For(Guest)?.Open);
        Assert.Equal(toWeek ? PlacementViewMode.Week : PlacementViewMode.Day, a.Mode);
        if (toWeek)
        {
            Assert.Equal("Synthetic Patel", Row(a, Guest).Open);
        }
        else
        {
            Assert.Equal(Today.AddDays(1), a.DayEditor!.Date);
            Assert.Equal("", Row(a, Guest).Open);
        }
    });

    /// <summary>The same, but the save fails: the move is given up and the old date stays with the entry, ready to retry.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TypingWhileTheNextViewLoads_WhenItCannotBeSaved_StaysOnTheOldDate(bool toWeek) => UiThreadPump.RunAsync(async () =>
    {
        var store = new GatedStore(new FilePlacementStore(FilePath));
        var a = await OpenAsync(store);
        var gate = store.HoldLoads();
        var moving = (toWeek ? a.ShowWeekCommand : a.NextCommand).ExecuteAsync(null);
        Edit(a, "guest-open", "Synthetic Patel");
        store.FailSavesWith = new IOException("synthetic");
        gate.SetResult();
        await moving;

        Assert.Equal((PlacementViewMode.Day, Today), (a.Mode, a.Date));
        Assert.Equal(Today, a.DayEditor!.Date);
        Assert.Equal("Synthetic Patel", Row(a, Guest).Open);
        Assert.True(a.StatusIsError);
        store.FailSavesWith = null;
        await a.NextCommand.ExecuteAsync(null);
        Assert.Equal(Today.AddDays(1), a.DayEditor!.Date);
        Assert.Equal("Synthetic Patel", (await StoredAsync()).For(Guest)?.Open);
    });

    /// <summary>Leaving the section while saving fails, then coming back: the entry is still there, and is saved once saving works.</summary>
    [Fact]
    public Task FailedSaveOnLeaving_IsStillThereOnReturn_AndIsRetried() => UiThreadPump.RunAsync(async () =>
    {
        var store = new GatedStore(new FilePlacementStore(FilePath));
        var a = await OpenAsync(store);
        Edit(a, "guest-open", "Synthetic Patel");
        store.FailSavesWith = new IOException("synthetic");
        Assert.False(await a.DeactivateAsync());

        await a.ActivateAsync(); // still failing
        Assert.Equal("Synthetic Patel", Row(a, Guest).Open);
        Assert.True(a.StatusIsError);

        store.FailSavesWith = null;
        await a.ActivateAsync();
        Assert.Equal("Synthetic Patel", Row(a, Guest).Open);
        Assert.Equal("Synthetic Patel", (await StoredAsync()).For(Guest)?.Open);
        Assert.False(a.StatusIsError);
    });

    /// <summary>Copy Picture after a failed save says the placement isn't saved instead of only "copied".</summary>
    [Fact]
    public Task CopyPicture_WhenSavingFails_SaysSo() => UiThreadPump.RunAsync(async () =>
    {
        var store = new GatedStore(new FilePlacementStore(FilePath));
        var copier = new PlacementViewModelTests.FakeCopier();
        var a = await OpenAsync(store, copier);
        Edit(a, "guest-open", "Synthetic Patel");
        store.FailSavesWith = new IOException("synthetic");
        await a.CopyImageCommand.ExecuteAsync(null);
        Assert.Single(copier.Copies);
        Assert.True(a.StatusIsError);
        Assert.Contains("Couldn't save", a.StatusMessage);
    });

    /// <summary>After its own save, a screen shows what changed elsewhere in fields it did not touch, and the counts follow.</summary>
    [Fact]
    public Task AfterSaving_UntouchedFieldsFollowTheFile_AndARepeatedSaveWritesNothing() => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);
        Edit(a, "guest-open", "Synthetic Kim");
        Edit(a, "breaker-3", "");
        Assert.True(await a.FlushAsync());
        Edit(b, "guest-close", "Synthetic Vance");
        Assert.True(await b.FlushAsync());

        Assert.Equal("Synthetic Kim", Row(b, Guest).Open);
        Assert.Equal("", Breaker(b, 3).Name);
        Assert.False(b.DayEditor!.IsDirty);
        Assert.True(Row(b, Guest).OpenIsDuplicate); // also opening Sales
        Assert.Contains("Synthetic Kim", b.DuplicateWarning);

        // Nothing typed since: the other screen's later change isn't undone by leaving.
        Edit(a, "guest-close", "Synthetic Foster");
        Assert.False(await a.FlushAsync()); // a still had the close it read at the start
        Assert.True(await b.DeactivateAsync());
        Assert.Equal("Synthetic Vance", (await StoredAsync()).For(Guest)!.Close);
    });

    /// <summary>The two choices after a conflict. An unrelated change typed with it is saved either way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Conflict_KeepMyEntryOrUseSavedValue(bool keep) => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);
        Edit(a, "guest-open", "Synthetic Patel");
        Assert.True(await a.FlushAsync());
        Edit(b, "guest-open", "Synthetic Vance");
        Edit(b, "sales-open", "Synthetic Brooks");

        await b.NextCommand.ExecuteAsync(null);
        Assert.Equal(Today, b.Date); // the undecided entry keeps the date on screen
        Assert.True(b.HasSaveConflict);
        Assert.Equal("Guest Services (1230) Open on Thu 10 was changed to Synthetic Patel after you opened it. Your entry, Synthetic Vance, isn't saved yet.", b.StatusMessage);
        Assert.Equal("Synthetic Brooks", (await StoredAsync()).For(Sales)!.Open);
        Assert.False(await b.DeactivateAsync());
        await b.ActivateAsync();
        Assert.Equal("Synthetic Vance", Row(b, Guest).Open); // leaving and returning doesn't drop it

        await (keep ? b.KeepMyEntryCommand : b.UseSavedValueCommand).ExecuteAsync(null);
        var expected = keep ? "Synthetic Vance" : "Synthetic Patel";
        Assert.Equal(expected, Row(b, Guest).Open);
        Assert.Equal(expected, (await StoredAsync()).For(Guest)!.Open);
        Assert.Equal("Synthetic Brooks", (await StoredAsync()).For(Sales)!.Open);
        Assert.False(b.HasSaveConflict);
        Assert.Null(b.StatusMessage);
        Assert.True(await b.FlushAsync());
    });

    /// <summary>After a clear is saved, a new name can be entered in the same field.</summary>
    [Fact]
    public Task ClearedField_TakesANewName() => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var a = await OpenAsync(new FilePlacementStore(FilePath));
        foreach (var value in new[] { "", "Synthetic Patel", "" })
        {
            Edit(a, "guest-open", value);
            Assert.True(await a.FlushAsync());
            Assert.Equal(value, Read(await StoredAsync(), "guest-open"));
            Assert.Equal("Synthetic Lopez", Read(await StoredAsync(), "guest-close"));
        }
    });

    /// <summary>Copy from previous date is one change: it replaces the whole date, or (when the date moved on) nothing until the user decides.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public Task CopyFromPreviousDate_IsAllOrNothing(bool? keepAfterConflict) => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today.AddDays(-1), new PlacementDay([new PlacementAssignment(Guest, "Synthetic Brooks", "", false)], ["", "Synthetic Foster", "", ""]));
        await SeedAsync(Today, new PlacementDay([.. Seed().Assignments, new PlacementAssignment("custom-9", "Synthetic Unlisted", "", false)], Seed().Breakers));
        var before = await StoredAsync();
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);
        await b.CopyFromPreviousCommand.ExecuteAsync(null);
        if (keepAfterConflict is null)
        {
            Assert.True(await b.FlushAsync());
        }
        else
        {
            Edit(a, "sales-open", "Synthetic Patel");
            Assert.True(await a.FlushAsync());
            before = await StoredAsync();
            Assert.False(await b.FlushAsync());
            Assert.True((await StoredAsync()).SameAs(before)); // not half of it
            await (keepAfterConflict.Value ? b.KeepMyEntryCommand : b.UseSavedValueCommand).ExecuteAsync(null);
        }

        var stored = await StoredAsync();
        if (keepAfterConflict == false)
        {
            Assert.True(stored.SameAs(before));
        }
        else
        {
            Assert.Equal(new PlacementAssignment(Guest, "Synthetic Brooks", "", false), Assert.Single(stored.Assignments));
            Assert.Equal(["", "Synthetic Foster", "", ""], stored.Breakers);
        }

        Assert.Equal(Read(stored, "sales-open"), Row(b, Sales).Open);
        Assert.True(await b.FlushAsync());
    });

    /// <summary>Closing a staffed location and reopening it changes only the Closed choice, also from a stale screen.</summary>
    [Fact]
    public Task ClosingAndReopening_FromAStaleScreen_KeepsNamesAndOtherChanges() => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store);
        Edit(a, "guest-open", "Synthetic Patel");
        Assert.True(await a.FlushAsync());
        await b.CloseForDateCommand.ExecuteAsync(Row(b, Guest));
        Assert.True(await b.FlushAsync());
        Assert.Equal(new PlacementAssignment(Guest, "Synthetic Patel", "Synthetic Lopez", true), (await StoredAsync()).For(Guest));
        await b.FollowRuleForDateCommand.ExecuteAsync(Row(b, Guest));
        Assert.True(await b.FlushAsync());
        Assert.Equal(new PlacementAssignment(Guest, "Synthetic Patel", "Synthetic Lopez", false), (await StoredAsync()).For(Guest));
    });

    /// <summary>An Admissions One entry that isn't allowed is still held back, while the rest of the stale screen's changes are saved.</summary>
    [Fact]
    public Task AdmissionsOneRule_HoldsOnlyItsOwnField() => UiThreadPump.RunAsync(async () =>
    {
        var roster = AdmissionsRoster.Empty.Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead);
        var store = new FilePlacementStore(FilePath);
        var a = await OpenAsync(store, roster: roster);
        var b = await OpenAsync(store, roster: roster);
        Row(a, PlacementEligibility.AdmissionsOneId).Open = "Synthetic Rivera";
        Assert.True(await a.FlushAsync());
        Row(b, PlacementEligibility.AdmissionsOneId).Close = "Synthetic Kim";
        Edit(b, "sales-open", "Synthetic Kim");
        Assert.False(await b.FlushAsync());
        Assert.False(b.HasSaveConflict);
        Assert.True(Row(b, PlacementEligibility.AdmissionsOneId).CloseShowsError);
        var stored = await StoredAsync();
        Assert.Equal(new PlacementAssignment(PlacementEligibility.AdmissionsOneId, "Synthetic Rivera", "", false), stored.For(PlacementEligibility.AdmissionsOneId));
        Assert.Equal("Synthetic Kim", stored.For(Sales)!.Open);
    });

    /// <summary>Placement's own Copy Picture, with the real picture renderer, uses the saved date including a change made elsewhere; Overview and the roster panel agree.</summary>
    [Fact]
    public Task CopyPicture_Overview_AndRosterPanel_UseTheMergedDate() => UiThreadPump.RunAsync(async () =>
    {
        await SeedAsync(Today, Seed());
        var store = new FilePlacementStore(FilePath);
        var copier = new PlacementViewModelTests.FakeCopier();
        PlacementTable? drawn = null;
        var roster = AdmissionsRoster.Empty.Add("Synthetic Patel", AdmissionsRosterGroup.TeamLead).Add("Synthetic Vance", AdmissionsRosterGroup.TeamLead).Add("Synthetic Nobody", AdmissionsRosterGroup.TeamLead);
        var a = await OpenAsync(store);
        var b = await OpenAsync(store, copier, table => { drawn = table; return PlacementImageRenderer.RenderPng(table); }, roster);
        Edit(a, "guest-open", "Synthetic Patel");
        Assert.True(await a.FlushAsync());
        Edit(b, "breaker-0", "Synthetic Vance");
        await b.CopyImageCommand.ExecuteAsync(null);

        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], Assert.Single(copier.Copies).Take(4));
        Assert.Contains("Synthetic Patel", drawn!.Rows.SelectMany(r => r.OpenLines));
        Assert.DoesNotContain("Synthetic Rivera", drawn.Rows.SelectMany(r => r.OpenLines));
        Assert.Contains("Synthetic Vance", drawn.Breakers.Select(x => x.Name));
        Assert.Equal("Placement picture copied. Paste it into Teams.", b.StatusMessage);

        var status = PlacementRosterStatus.For(roster, b.DayEditor!.CurrentDay(), id => id);
        Assert.Equal("2 of 3 roster members placed", status.Summary);
        Assert.Equal("Synthetic Nobody", Assert.Single(status.TeamLeads, m => !m.IsPlaced).Member.DisplayName);
        await b.ShowOverviewCommand.ExecuteAsync(null);
        b.Overview.SearchText = "Synthetic Patel";
        Assert.Equal(Today, Assert.Single(b.Overview.Entries).Date);
        b.Overview.SearchText = "Synthetic Rivera";
        Assert.Empty(b.Overview.Entries);
    });

    /// <summary>The real store with a hold or a failure in front of reads and saves.</summary>
    internal sealed class GatedStore(IPlacementStore inner) : IPlacementStore
    {
        private TaskCompletionSource? _save;
        private TaskCompletionSource? _load;

        public Exception? FailSavesWith { get; set; }

        public int Saves { get; private set; }

        /// <summary>Holds the next save only.</summary>
        public TaskCompletionSource HoldSaves() => _save = new TaskCompletionSource();

        /// <summary>Holds the next day or range read only.</summary>
        public TaskCompletionSource HoldLoads() => _load = new TaskCompletionSource();

        private async Task SavingAsync()
        {
            Saves++;
            if (Interlocked.Exchange(ref _save, null) is { } hold)
            {
                await hold.Task;
            }

            if (FailSavesWith is { } failure)
            {
                throw failure;
            }
        }

        private async Task LoadingAsync()
        {
            if (Interlocked.Exchange(ref _load, null) is { } hold)
            {
                await hold.Task;
            }
        }

        public async Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
        {
            await SavingAsync();
            return await inner.ApplyEditAsync(edit, cancellationToken);
        }

        public async Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            await LoadingAsync();
            return await inner.LoadDayAsync(date, cancellationToken);
        }

        public async Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        {
            await LoadingAsync();
            return await inner.LoadRangeAsync(from, to, cancellationToken);
        }

        public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) => inner.LoadLocationsAsync(cancellationToken);

        public Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default) => inner.CheckAsync(cancellationToken);

        public Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default) => inner.ApplyLocationsEditAsync(edit, cancellationToken);

        public Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default) => inner.SaveDaysIfEmptyAsync(days, checkedFrom, cancellationToken);

        public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) => inner.LoadMostRecentBeforeAsync(date, cancellationToken);

        public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default) => inner.LoadKnownNamesAsync(cancellationToken);
    }
}
