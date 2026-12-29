using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D2A: what was typed but couldn't be saved survives closing the app. Each <see cref="Run"/> is one run of the app over
/// the same scratch folder, with its own stores; disposing it ends the run. Synthetic names only.
/// </summary>
public sealed class Phase43D2APendingRecoveryTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly PlacementField Sales = PlacementField.Open("sales");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d2a-recovery-{Guid.NewGuid():N}");

    public Phase43D2APendingRecoveryTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PlacementPath => Path.Combine(_directory, "admissions-placement.json");

    private string[] RecoveryFiles => Directory.GetFiles(_directory, FilePlacementRecoveryStore.FilePattern);

    private sealed class Run(Phase43D1PlacementSafeSavingTests.GatedStore store, FilePlacementRecoveryStore? recovery, PlacementViewModel screen) : IDisposable
    {
        public Phase43D1PlacementSafeSavingTests.GatedStore Store => store;

        public PlacementViewModel Screen => screen;

        public PlacementRowViewModel Row(string location = "sales") => screen.DayEditor!.Rows.Single(r => r.LocationId == location);

        public void Dispose() => recovery?.Dispose();
    }

    private async Task<Run> StartAsync(string? recoveryDirectory = null, AdmissionsRoster? roster = null)
    {
        var store = new Phase43D1PlacementSafeSavingTests.GatedStore(new FilePlacementStore(PlacementPath));
        var recovery = new FilePlacementRecoveryStore(recoveryDirectory ?? _directory);
        var rosterPath = Path.Combine(_directory, "admissions-roster.json");
        if (roster is not null)
        {
            var rosterStore = new FileAdmissionsRosterStore(rosterPath);
            await rosterStore.ApplyEditAsync(AdmissionsRosterEdit.Between((await rosterStore.LoadAsync()).Roster, roster));
        }

        var screen = new PlacementViewModel(
            store, null, null, null,
            month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"))),
            () => Today,
            delay: (_, token) => Task.Delay(Timeout.Infinite, token),
            renderPng: _ => [1],
            roster: new AdmissionsRosterState(new FileAdmissionsRosterStore(rosterPath)),
            recovery: recovery);
        await screen.ActivateAsync();
        return new Run(store, recovery, screen);
    }

    private async Task SaveElsewhereAsync(PlacementField field, string expected, string value, DateOnly? date = null) =>
        Assert.Empty((await new FilePlacementStore(PlacementPath).ApplyEditAsync(new PlacementDayEdit(date ?? Today, [new PlacementFieldEdit(field, expected, value)]))).Conflicts);

    private async Task<string> StoredAsync(PlacementField field, DateOnly? date = null) =>
        (await new FilePlacementStore(PlacementPath).LoadDayAsync(date ?? Today)).Value(field);

    /// <summary>A run in which saving fails: the entry is typed, the app is closed.</summary>
    private async Task CloseWithFailedSaveAsync(Action<Run> type)
    {
        using var run = await StartAsync();
        run.Store.FailSavesWith = new IOException("disk full");
        type(run);
        Assert.True(await run.Screen.FlushForCloseAsync()); // kept, so closing needn't be held back
        Assert.Single(RecoveryFiles);
    }

    [Fact]
    public Task FailedSave_IsSavedAtTheNextStart_AndSaidSo() => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithFailedSaveAsync(r => r.Row().Open = "Synthetic Rivera");
        Assert.Equal("", await StoredAsync(Sales));

        using var next = await StartAsync();
        Assert.Equal("Synthetic Rivera", await StoredAsync(Sales));
        Assert.Equal("Synthetic Rivera", next.Row().Open);
        Assert.Contains("saved now", next.Screen.StatusMessage, StringComparison.Ordinal);
        Assert.False(next.Screen.StatusIsError);
        Assert.Empty(RecoveryFiles);
    });

    [Fact]
    public Task Clearing_SurvivesARestart() => UiThreadPump.RunAsync(async () =>
    {
        await SaveElsewhereAsync(Sales, "", "Synthetic Kim");
        await CloseWithFailedSaveAsync(r => r.Row().Open = "");
        using var next = await StartAsync();
        Assert.Equal("", await StoredAsync(Sales));
    });

    [Fact]
    public Task SeveralEntries_AllSurvive() => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithFailedSaveAsync(r =>
        {
            r.Row().Open = "Synthetic Rivera";
            r.Row("training").Close = "Synthetic Kim";
            r.Screen.DayEditor!.Breakers[2].Name = "Synthetic Evans";
        });
        using var next = await StartAsync();
        Assert.Equal("Synthetic Rivera", await StoredAsync(Sales));
        Assert.Equal("Synthetic Kim", await StoredAsync(PlacementField.Close("training")));
        Assert.Equal("Synthetic Evans", await StoredAsync(PlacementField.Breaker(2)));
    });

    [Fact]
    public Task NewerSavedValue_IsNotReplaced_ItBecomesAChoice() => UiThreadPump.RunAsync(async () =>
    {
        await SaveElsewhereAsync(Sales, "", "Synthetic Kim");
        await CloseWithFailedSaveAsync(r => r.Row().Open = "Synthetic Rivera");
        await SaveElsewhereAsync(Sales, "Synthetic Kim", "Synthetic Vance");

        using var next = await StartAsync();
        Assert.True(next.Screen.HasSaveConflict);
        Assert.Equal("Synthetic Rivera", next.Row().Open);
        Assert.Contains("Synthetic Vance", next.Screen.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Synthetic Vance", await StoredAsync(Sales));
        Assert.Single(RecoveryFiles);
    });

    private async Task CloseWithConflictAsync(DateOnly? date = null)
    {
        using var run = await StartAsync();
        while (run.Screen.Date < date)
        {
            await run.Screen.NextCommand.ExecuteAsync(null);
        }

        await SaveElsewhereAsync(Sales, "", "Synthetic Vance", date);
        run.Row().Open = "Synthetic Rivera";
        Assert.True(await run.Screen.FlushForCloseAsync());
        Assert.True(run.Screen.HasSaveConflict);
    }

    [Theory]
    [InlineData(true, "Synthetic Rivera")]
    [InlineData(false, "Synthetic Vance")]
    public Task Conflict_SurvivesRepeatedRestarts_AndIsThenSettled(bool keepMine, string expected) => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithConflictAsync();
        for (var i = 0; i < 3; i++)
        {
            using var again = await StartAsync();
            Assert.True(again.Screen.HasSaveConflict);
            Assert.Equal("Synthetic Rivera", again.Row().Open);
            Assert.Equal("Synthetic Vance", await StoredAsync(Sales));
            Assert.True(await again.Screen.FlushForCloseAsync());
        }

        using (var next = await StartAsync())
        {
            await (keepMine ? next.Screen.KeepMyEntryCommand : next.Screen.UseSavedValueCommand).ExecuteAsync(null);
            Assert.False(next.Screen.HasSaveConflict);
            Assert.Equal(expected, next.Row().Open);
            Assert.Equal(expected, await StoredAsync(Sales));
            Assert.Empty(RecoveryFiles);
        }

        using var last = await StartAsync();
        Assert.Null(last.Screen.StatusMessage);
    });

    [Fact]
    public Task Conflict_ChangedAgainBeforeItIsSettled_IsDetected() => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithConflictAsync();
        using var next = await StartAsync();
        await SaveElsewhereAsync(Sales, "Synthetic Vance", "Synthetic Lopez");

        await next.Screen.KeepMyEntryCommand.ExecuteAsync(null);
        Assert.True(next.Screen.HasSaveConflict);
        Assert.Contains("Synthetic Lopez", next.Screen.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Synthetic Lopez", await StoredAsync(Sales));
    });

    [Fact]
    public Task EndedAfterTheSaveButBeforeTheCleanup_IsNotSavedAgain() => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithFailedSaveAsync(r => r.Row().Open = "Synthetic Rivera");
        await SaveElsewhereAsync(Sales, "", "Synthetic Rivera"); // the save went through; the file of unsaved entries is still there
        var written = File.GetLastWriteTimeUtc(PlacementPath);
        var text = await File.ReadAllTextAsync(PlacementPath);

        using var next = await StartAsync();
        Assert.False(next.Screen.HasSaveConflict);
        Assert.Equal(text, await File.ReadAllTextAsync(PlacementPath));
        Assert.Equal(written, File.GetLastWriteTimeUtc(PlacementPath));
        Assert.Empty(RecoveryFiles);
    });

    [Fact]
    public Task AfterItWasSaved_ALaterChangeIsNeverUndoneByARestart() => UiThreadPump.RunAsync(async () =>
    {
        await CloseWithFailedSaveAsync(r => r.Row().Open = "Synthetic Rivera");
        (await StartAsync()).Dispose();
        await SaveElsewhereAsync(Sales, "Synthetic Rivera", "Synthetic Kim");
        (await StartAsync()).Dispose();
        Assert.Equal("Synthetic Kim", await StoredAsync(Sales));
    });

    [Fact]
    public Task ConflictsOnTwoDates_AreShownOneAfterTheOther() => UiThreadPump.RunAsync(async () =>
    {
        var later = Today.AddDays(20);
        await CloseWithConflictAsync(later);
        using (var second = new FilePlacementRecoveryStore(_directory))
        {
            await second.SaveAsync([new PlacementDayEdit(Today.AddDays(3), [new PlacementFieldEdit(Sales, "Synthetic Old", "Synthetic Evans")])]);
        }

        using var next = await StartAsync();
        var first = next.Screen.Date;
        Assert.True(next.Screen.HasSaveConflict);
        await next.Screen.UseSavedValueCommand.ExecuteAsync(null);

        Assert.True(next.Screen.HasSaveConflict);
        Assert.Equal(new[] { Today.AddDays(3), later }, new[] { first, next.Screen.Date }.Order());
        Assert.Single(RecoveryFiles); // the one left

        await next.Screen.UseSavedValueCommand.ExecuteAsync(null);
        Assert.False(next.Screen.HasSaveConflict);
        Assert.Empty(RecoveryFiles);
    });

    [Fact]
    public Task EntryNotAllowed_IsKeptButNeverSaved() => UiThreadPump.RunAsync(async () =>
    {
        var roster = AdmissionsRoster.Empty.Add("Synthetic Lead", AdmissionsRosterGroup.TeamLead).Add("Synthetic Super", AdmissionsRosterGroup.SupervisorAndAbove);
        var admissionsOne = PlacementField.Open("admissions-one");
        using (var run = await StartAsync(roster: roster))
        {
            run.Row("admissions-one").Open = "Synthetic Lead";
            Assert.False(await run.Screen.FlushAsync());
            Assert.True(await run.Screen.FlushForCloseAsync());
        }

        using var next = await StartAsync();
        Assert.Equal("Synthetic Lead", next.Row("admissions-one").Open);
        Assert.True(next.Screen.StatusIsError);
        Assert.Equal("", await StoredAsync(admissionsOne));

        next.Row("admissions-one").Open = "Synthetic Super";
        Assert.True(await next.Screen.FlushForCloseAsync());
        Assert.Equal("Synthetic Super", await StoredAsync(admissionsOne));
        Assert.Empty(RecoveryFiles);
    });

    [Fact]
    public Task LocationNoLongerKnown_IsStillShown() => UiThreadPump.RunAsync(async () =>
    {
        using (var earlier = new FilePlacementRecoveryStore(_directory))
        {
            await earlier.SaveAsync([new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open("custom-gone"), "Synthetic Old", "Synthetic Evans")])]);
        }

        using var next = await StartAsync();
        Assert.True(next.Screen.HasSaveConflict);
        Assert.Equal("Synthetic Evans", next.Row("custom-gone").Open);
    });

    [Fact]
    public Task DamagedFile_IsReported_AndWorkGoesOn() => UiThreadPump.RunAsync(async () =>
    {
        var path = Path.Combine(_directory, "placement-unsaved-damaged.json");
        await File.WriteAllTextAsync(path, "{ \"Version\": 1, \"Entr");
        using var run = await StartAsync();
        Assert.Contains("couldn't be read", run.Screen.StatusMessage, StringComparison.Ordinal);
        run.Row().Open = "Synthetic Rivera";
        Assert.True(await run.Screen.FlushForCloseAsync());
        Assert.Equal("Synthetic Rivera", await StoredAsync(Sales));
        Assert.True(File.Exists(path));
    });

    [Fact]
    public Task OrdinarySaving_WritesNoRecoveryFile() => UiThreadPump.RunAsync(async () =>
    {
        using var run = await StartAsync();
        foreach (var name in new[] { "Synthetic Rivera", "Synthetic Kim", "" })
        {
            run.Row().Open = name;
            Assert.True(await run.Screen.FlushAsync());
            Assert.Empty(RecoveryFiles);
        }
    });

    [Fact]
    public Task NeitherSavedNorKept_HoldsClosingWithAWarning() => UiThreadPump.RunAsync(async () =>
    {
        var blocked = Path.Combine(_directory, "not-a-folder");
        await File.WriteAllTextAsync(blocked, "");
        using var run = await StartAsync(Path.Combine(blocked, "below"));
        var main = PlacementViewModelTests.CreateMain(run.Screen);
        main.ShowPlacementSectionCommand.Execute(null);
        await main.PendingPlacementTransition;

        run.Store.FailSavesWith = new IOException("disk full");
        run.Row().Open = "Synthetic Rivera";
        Assert.False(await main.FlushPendingEditsAsync());
        main.ShowCloseBlockedBySaveFailure();
        await main.PendingPlacementTransition;

        Assert.True(main.IsPlacementSectionSelected);
        Assert.Contains("couldn't be kept for next time either. Closing the app again discards it", run.Screen.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Synthetic Rivera", run.Row().Open);

        run.Store.FailSavesWith = null;
        Assert.True(await main.FlushPendingEditsAsync());
        Assert.Equal("Synthetic Rivera", await StoredAsync(Sales));
    });
}
