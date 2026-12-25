using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.PassdownDatabaseLab;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The Early Ride Time panel belongs to one date: nothing it saves or removes ever reaches another date or month, and what
/// waited for its unsaved text is shown afterwards (docs/passdown-text-loss-fix.md). Real services and a real SQLite file; reads
/// are held or failed through <see cref="Gate"/>, and stored results are read back by a second "start" of the application.
/// </summary>
public sealed class EarlyRideTimeDateOwnershipTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateOnly Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);

    private readonly PassdownDatabaseLab _lab = new(Now);

    public void Dispose() => _lab.Dispose();

    private Task<App> StartAsync() => _lab.StartAsync();

    private static async Task GoAsync(App app, DateOnly date)
    {
        app.ViewModel.SelectedDate = date;
        await app.ViewModel.PendingLoad;
    }

    /// <summary>Opens the panel for <paramref name="date"/> and types into both sections.</summary>
    private async Task<App> PanelOnAsync(DateOnly date, bool dayTwoHasOverride = false)
    {
        var app = await StartAsync();
        if (dayTwoHasOverride)
        {
            await app.Ert.SaveOverrideAsync(new ErtDateOverrideDraft(Day2, ErtConfigurationState.Configured, null, ["Synthetic Day Two"], null));
        }

        await GoAsync(app, date);
        var panel = app.ViewModel.EarlyRideTimeEditor;
        await panel.OpenErtEditorCommand.ExecuteAsync(null);
        panel.OverrideRidesText = "Synthetic Day One";
        panel.MonthlyErtRidesText = "Synthetic Month One";
        return app;
    }

    private async Task AssertStoredOverridesAsync(string? dayOne, string? dayTwo)
    {
        var restarted = await StartAsync();
        var one = await restarted.Overrides.GetAsync(Day1);
        var two = await restarted.Overrides.GetAsync(Day2);
        Assert.Equal((dayOne, dayTwo), (one is null ? null : string.Join(",", one.Rides), two is null ? null : string.Join(",", two.Rides)));
        Assert.Empty(await restarted.Conflicts.ListAsync()); // nothing diverged, so nothing may ask to be resolved
    }

    /// <summary>Selects another date, whose load is held, runs the action in the still open panel, then lets the load finish.</summary>
    private static async Task WhileLoadingAsync(App app, DateOnly date, Func<EarlyRideTimeEditorViewModel, Task> action)
    {
        var load = app.Gate.BeforeRead = new();
        app.ViewModel.SelectedDate = date;
        app.Gate.BeforeRead = null; // only this load is held
        Assert.True(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
        await action(app.ViewModel.EarlyRideTimeEditor);
        load.SetResult();
        await app.ViewModel.PendingLoad;
        Assert.Equal(date, app.ViewModel.Workspace!.OperatingDate);
        Assert.False(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SaveOverride_WhileTheNextDateLoads_IsStoredForThePanelsDate(bool nextDateHasItsOwn) => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1, nextDateHasItsOwn);

        await WhileLoadingAsync(app, Day2, panel =>
        {
            Assert.Equal("Use override for Sep 9", panel.UseOverrideForDateLabel); // the panel says which date it changes
            return panel.SaveOverrideCommand.ExecuteAsync(null);
        });

        Assert.Equal(nextDateHasItsOwn ? ["Synthetic Day Two"] : [], app.ViewModel.Workspace!.EarlyRideTime.Rides);
        await AssertStoredOverridesAsync("Synthetic Day One", nextDateHasItsOwn ? "Synthetic Day Two" : null);
    });

    [Fact]
    public Task SaveMonthly_WhileADateOfTheNextMonthLoads_IsStoredForThePanelsMonth() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(new DateOnly(2026, 9, 30));

        await WhileLoadingAsync(app, new DateOnly(2026, 10, 1), panel =>
        {
            Assert.Equal("September 2026", panel.TargetMonthLabel);
            return panel.SaveMonthlyErtCommand.ExecuteAsync(null);
        });

        var restarted = await StartAsync();
        Assert.Equal(["Synthetic Month One"], (await restarted.Monthly.GetAsync(2026, 9))!.Rides);
        Assert.Null(await restarted.Monthly.GetAsync(2026, 10));
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    [Fact]
    public Task RemoveOverride_WhileTheNextDateLoads_RemovesOnlyThePanelsDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1, dayTwoHasOverride: true);
        await app.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null);

        await WhileLoadingAsync(app, Day2, panel => panel.RemoveOverrideCommand.ExecuteAsync(null));

        await AssertStoredOverridesAsync(null, "Synthetic Day Two");
    });

    [Fact]
    public Task ADateChangeDuringTheReadAfterASave_NeverReopensThePanelOnTheNewDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1);
        var (save, read) = await SaveOverrideHeldAtItsReadAsync(app);
        await GoAsync(app, Day2);
        read.SetResult();
        await save;

        Assert.False(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
        await AssertStoredOverridesAsync("Synthetic Day One", null);
    });

    /// <summary>Needs no timing at all: the panel used to stay open on a date that could not be loaded.</summary>
    [Fact]
    public Task ADateThatFailsToLoad_ClosesThePanel_AndReopeningShowsThatDatesOwnValues() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1, dayTwoHasOverride: true);
        app.Gate.FailFor = Day2;
        await GoAsync(app, Day2);
        Assert.NotNull(app.ViewModel.LoadErrorMessage);
        var panel = app.ViewModel.EarlyRideTimeEditor;
        Assert.False(panel.IsErtEditorOpen);

        app.Gate.FailFor = null;
        await panel.OpenErtEditorCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Day Two", panel.OverrideRidesText);
        Assert.Equal("Use override for Sep 10", panel.UseOverrideForDateLabel);
        await AssertStoredOverridesAsync(null, "Synthetic Day Two");
    });

    [Fact]
    public Task RapidDateChanges_WithSavesInBetween_StoreEachPanelForItsOwnDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1);
        await WhileLoadingAsync(app, Day2, panel => panel.SaveOverrideCommand.ExecuteAsync(null));
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        Assert.Null(app.ViewModel.EarlyRideTimeEditor.OverrideRidesText);
        app.ViewModel.EarlyRideTimeEditor.OverrideRidesText = "Synthetic Typed Two";
        await WhileLoadingAsync(app, Day1, panel => panel.SaveOverrideCommand.ExecuteAsync(null));

        Assert.Equal(["Synthetic Day One"], app.ViewModel.Workspace!.EarlyRideTime.Rides);
        await AssertStoredOverridesAsync("Synthetic Day One", "Synthetic Typed Two");
    });

    [Fact]
    public Task ARefusedDateChange_KeepsThePanelsDate_AndItsNextSaveIsNoConflict() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1);
        var load = app.Gate.BeforeRead = new();
        app.ViewModel.SelectedDate = Day2;
        app.Gate.BeforeRead = null; // only this load is held
        await app.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null);
        app.Gate.FailSaves = true;
        app.ViewModel.PreSoldsText = "77"; // cannot be saved, so the change to Day 2 is refused
        load.SetResult();
        await app.ViewModel.PendingLoad;
        Assert.Equal((Day1, "77"), (app.ViewModel.SelectedDate, app.ViewModel.PreSoldsText));
        app.Gate.FailSaves = false;

        app.ViewModel.EarlyRideTimeEditor.OverrideRidesText = "Synthetic Day One, again";
        await app.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null);
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        Assert.Equal(77, (await StoredAsync(app, Day1))!.PreSolds);
        await AssertStoredOverridesAsync("Synthetic Day One, again", null);
    });

    [Fact]
    public Task ARefusedDateChange_ClosesAPanelOpenedForTheRefusedDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await GoAsync(app, Day1);
        var load = app.Gate.BeforeRead = new();
        app.ViewModel.SelectedDate = Day2;
        app.Gate.BeforeRead = null;
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null); // Day 2's panel, Day 2 still loading
        app.Gate.FailSaves = true;
        app.ViewModel.PreSoldsText = "77"; // Day 1's text, which cannot be saved
        load.SetResult();
        await app.ViewModel.PendingLoad;

        Assert.Equal((Day1, "77"), (app.ViewModel.SelectedDate, app.ViewModel.PreSoldsText));
        Assert.False(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
    });

    // ---------------------------------------------------------------- what waited for the panel's unsaved text

    private static Task NewOfficialDataAsync(App app) =>
        app.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, app.ViewModel.SelectedDate));

    /// <summary>Starts Save Override and holds the workspace read that follows the stored save, after it has read.</summary>
    private static async Task<(Task Save, TaskCompletionSource Read)> SaveOverrideHeldAtItsReadAsync(App app)
    {
        var read = app.Gate.AfterRead = new();
        var reached = app.Gate.ReadReached = new();
        var save = app.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null);
        await reached.Task;
        app.Gate.AfterRead = null;
        return (save, read);
    }

    [Fact]
    public Task AnAutosaveFinishingDuringAnEarlyRideTimeSave_KeepsItsText_OnScreenAndStored() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = null; // only the override is unsaved
        await NewOfficialDataAsync(app); // waits for the panel
        app.ViewModel.PreSoldsText = "77";
        var (save, read) = await SaveOverrideHeldAtItsReadAsync(app); // it has read the draft without the 77
        app.Autosave.ElapseLatest();
        await app.ViewModel.PendingAutosave;
        read.SetResult();
        await save;
        await app.ViewModel.PendingOfficialDataReload;

        Assert.Equal("77", app.ViewModel.PreSoldsText);
        app.ViewModel.ProjectedAttendanceText = "1111";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        var restarted = await StartAsync();
        var stored = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((77, 1111), (stored.PreSolds, stored.ProjectedAttendance));
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    [Theory]
    [InlineData("official")]
    [InlineData("sync")]
    public Task TextTypedAndSavedDuringAReload_IsNotReplacedByWhatTheReloadRead(string reload) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        var read = app.Gate.AfterRead = new();
        var reached = app.Gate.ReadReached = new();
        var pending = reload == "official"
            ? NewOfficialDataAsync(app)
            : app.ViewModel.HandleSyncLocalChangesAsync([new SyncEntityKey(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1))]);
        await reached.Task;
        app.Gate.AfterRead = null;
        app.ViewModel.PreSoldsText = "77";
        app.Autosave.ElapseLatest();
        await app.ViewModel.PendingAutosave;
        read.SetResult();
        await pending;

        Assert.Equal("77", app.ViewModel.PreSoldsText);
        app.ViewModel.ProjectedAttendanceText = "1111";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        var restarted = await StartAsync();
        Assert.Equal(77, (await StoredAsync(restarted, Day1))!.PreSolds);
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    [Fact]
    public Task AFailedReadAfterAnEarlyRideTimeSave_IsMadeUpForByTheNextReload() => UiThreadPump.RunAsync(async () =>
    {
        var app = await PanelOnAsync(Day1);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = null;
        app.Gate.FailFor = Day1;
        await app.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null); // stored; neither its read nor the retry works
        await app.ViewModel.PendingOfficialDataReload;
        Assert.Empty(app.ViewModel.Workspace!.EarlyRideTime.Rides);

        app.Gate.FailFor = null;
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await app.ViewModel.PendingOfficialDataReload;

        Assert.Equal(["Synthetic Day One"], app.ViewModel.Workspace!.EarlyRideTime.Rides);
        Assert.Equal("77", app.ViewModel.PreSoldsText);
        await AssertStoredOverridesAsync("Synthetic Day One", null);
    });
}
