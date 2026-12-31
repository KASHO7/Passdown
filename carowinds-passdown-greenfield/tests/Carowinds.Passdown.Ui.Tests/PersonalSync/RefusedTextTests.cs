using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests.PersonalSync;

/// <summary>
/// Text whose save was refused is never dropped without a word (docs/personal-sync-conflict-preservation.md): it stays in its editor, the message
/// says where to decide, and changing the date or closing asks first. Two closes in a row always end the app.
/// </summary>
public sealed class RefusedTextTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);
    private static readonly string OverrideId = SyncEntityIdentity.ForErtDateOverride(Day1);

    private readonly PassdownDatabaseLab _lab = new(Now);

    public void Dispose() => _lab.Dispose();

    [Fact]
    public Task ARefusedNote_StaysInItsEditor_AndClosingAsksOncePerText() => UiThreadPump.RunAsync(async () =>
    {
        var note = new OperationalNote(Guid.NewGuid(), "Wording one", null, default, default, Day1, null, OperationalNoteStatus.Active, Now, Now, null);
        var service = new FakeOperationalNotesService { UpdateException = new UndecidedConflictException() };
        service.Seed(note);
        var notes = new OperationalNotesViewModel(service, new FakeClock(Now));
        await notes.PendingLoad;
        var main = Shell((await _lab.StartAsync()).ViewModel, notes);
        notes.SelectedNote = notes.Notes[0];
        notes.EditCommand.Execute(null);
        notes.EditorTitle = "Wording two";
        main.SelectedSection = AppSection.OperationalNotes;
        Assert.False(await main.FlushPendingEditsAsync()); // RC.19 Stage 2: typed and never saved counts too
        main.ShowSettingsSectionCommand.Execute(null);
        Assert.Equal((AppSection.OperationalNotes, true), (main.SelectedSection, main.Question.IsOpen));
        main.Question.KeepEditingCommand.Execute(null);
        await main.Question.Pending;

        await notes.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Review Conflicts", notes.EditorValidationMessage, StringComparison.Ordinal);
        Assert.Equal((OperationalNoteEditorMode.Edit, "Wording two"), (notes.EditorMode, notes.EditorTitle));

        // The conflict can be decided in Settings without giving the text up; any other section asks.
        main.ShowDashboardSectionCommand.Execute(null);
        Assert.Equal((AppSection.OperationalNotes, true), (main.SelectedSection, main.Question.IsOpen));
        main.Question.KeepEditingCommand.Execute(null);
        await main.Question.Pending;
        main.ShowSettingsSectionCommand.Execute(null);
        Assert.False(main.Question.IsOpen);
        await notes.HandleSyncLocalChangesAsync([new SyncEntityKey(SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(note.Id))]);
        Assert.Equal((AppSection.Settings, "Wording two", true), (main.SelectedSection, notes.EditorTitle, notes.IsEditing));

        Assert.False(await main.FlushPendingEditsAsync());
        Assert.True(main.HoldCloseForUnsavedText());
        Assert.Equal((AppSection.OperationalNotes, OperationalNotesViewModel.CloseBlockedMessage), (main.SelectedSection, notes.EditorValidationMessage));
        Assert.False(main.HoldCloseForUnsavedText());
        notes.EditorTitle = "Wording three";
        Assert.True(main.HoldCloseForUnsavedText()); // not the text that was warned about

        service.UpdateException = null;
        await notes.SaveCommand.ExecuteAsync(null);
        Assert.True(await main.FlushPendingEditsAsync());
        Assert.Equal("Wording three", Assert.Single(await service.ListAsync()).Title);
    });

    [Fact]
    public Task ARefusedEarlyRideTime_StaysInItsPanel_AndHoldsTheDateAndClosing() => UiThreadPump.RunAsync(async () =>
    {
        var app = await _lab.StartAsync();
        var main = Shell(app.ViewModel, new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(Now)));
        await app.Ert.SaveOverrideAsync(Day("Stored One"));
        await GoAsync(app, Day1.AddDays(1));
        await GoAsync(app, Day1);
        var panel = app.ViewModel.EarlyRideTimeEditor;
        await panel.OpenErtEditorCommand.ExecuteAsync(null);
        panel.OverrideRidesText = "Typed";
        await app.Ert.SaveOverrideAsync(Day("Stored Two")); // the stored version is another one now, and the place for it is taken
        await app.Conflicts.UpsertAsync(new SyncConflictRecord(SyncEntityType.ErtDateOverride, OverrideId, Guid.NewGuid(), 1, Now, false, 1, "{}", "waiting", Now, null, null, null));

        await panel.SaveOverrideCommand.ExecuteAsync(null);
        Assert.Contains("Review Conflicts", panel.OverrideSaveError, StringComparison.Ordinal);
        Assert.Equal("Typed", panel.OverrideRidesText);
        Assert.Equal(["Stored Two"], (await app.Overrides.GetAsync(Day1))!.Rides);
        Assert.Equal("waiting", Assert.Single(await app.Conflicts.ListAsync()).RemoteContentHash);

        await GoAsync(app, Day1.AddDays(1));
        Assert.Equal((Day1, AssociateViewModel.DateSwitchBlockedByErtMessage), (app.ViewModel.SelectedDate, app.ViewModel.SaveBlockedMessage));
        Assert.True(panel.IsErtEditorOpen);
        Assert.Equal("Typed", panel.OverrideRidesText);

        Assert.False(await main.FlushPendingEditsAsync());
        Assert.True(main.HoldCloseForUnsavedText());
        Assert.Equal((AppSection.AssociatePassdown, AssociateViewModel.CloseBlockedByErtMessage), (main.SelectedSection, app.ViewModel.SaveBlockedMessage));
        Assert.False(main.HoldCloseForUnsavedText());

        await app.Conflicts.DeleteAsync(SyncEntityType.ErtDateOverride, OverrideId); // decided
        await app.ViewModel.HandleSyncLocalChangesAsync([new SyncEntityKey(SyncEntityType.ErtDateOverride, OverrideId)]);
        Assert.Equal((true, "Typed", true), (panel.IsErtEditorOpen, panel.OverrideRidesText, panel.HoldsRefusedText));
        await panel.SaveOverrideCommand.ExecuteAsync(null);
        Assert.Null(panel.OverrideSaveError);
        Assert.Null(app.ViewModel.SaveBlockedMessage);
        Assert.Equal(["Typed"], (await app.Overrides.GetAsync(Day1))!.Rides);
        Assert.Contains("Stored Two", Assert.Single(await app.Conflicts.ListAsync()).RemotePayloadJson, StringComparison.Ordinal);
        Assert.True(await main.FlushPendingEditsAsync());
    });

    [Fact]
    public Task ClosingTheEarlyRideTimePanel_LetsTheDateChange() => UiThreadPump.RunAsync(async () =>
    {
        var app = await _lab.StartAsync();
        await GoAsync(app, Day1);
        var panel = app.ViewModel.EarlyRideTimeEditor;
        await panel.OpenErtEditorCommand.ExecuteAsync(null);
        panel.MonthlyErtRidesText = "Typed";
        _lab.Sql("CREATE TRIGGER t BEFORE INSERT ON sync_entity_state BEGIN SELECT RAISE(ABORT,'synthetic'); END;");
        await panel.SaveMonthlyErtCommand.ExecuteAsync(null);
        Assert.NotNull(panel.MonthlyErtSaveError);
        Assert.Null(await app.Monthly.GetAsync(2026, 9));
        await GoAsync(app, Day1.AddDays(1));
        Assert.Equal(Day1, app.ViewModel.SelectedDate);

        panel.CancelErtEditorCommand.Execute(null);
        await GoAsync(app, Day1.AddDays(1));
        Assert.Equal(Day1.AddDays(1), app.ViewModel.SelectedDate);
    });

    /// <summary>A decision is about the version that was on screen.</summary>
    [Fact]
    public Task AConflictThatChangedWhileItWasOpen_IsShownAgainInsteadOfDecided() => UiThreadPump.RunAsync(async () =>
    {
        var detail = new DraftConflictDetail(Day1, AssociateDraftPayload.CreateDefault(), AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = 1 }, false, false, Guid.NewGuid(), Now, false);
        SyncConflictSummary Summary(DateTimeOffset detected) => new(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1), "Sep 9 Draft", false, false, detail.RemoteDeviceId, 1, Now, detected, false);
        var conflicts = new FakePersonalSyncConflictResolutionService { NextConflicts = [Summary(Now)], NextDraftDetail = detail };
        var settings = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), conflicts, new FakePersonalSyncCoordinator());
        await settings.OpenConflictCommand.ExecuteAsync(conflicts.NextConflicts[0]);
        conflicts.NextConflicts = [Summary(Now.AddMinutes(1))];

        await settings.KeepLocalCommand.ExecuteAsync(null);
        Assert.Null(conflicts.LastResolutionKind);
        Assert.Contains("Nothing was decided", settings.ConflictActionMessage, StringComparison.Ordinal);

        // The item was saved again on this computer: the shown version is no longer the one that would be replaced.
        conflicts.NextDraftDetail = detail with { Local = detail.Local! with { ProjectedAttendance = 2 } };
        await settings.UseRemoteCommand.ExecuteAsync(null);
        Assert.Null(conflicts.LastResolutionKind);
        Assert.Contains(settings.SelectedConflictDetail!.Fields, row => row.LocalValue == "2");

        await settings.KeepLocalCommand.ExecuteAsync(null);
        Assert.Equal("KeepLocal", conflicts.LastResolutionKind);
    });

    /// <summary>The refusal sends the user to "Review Conflicts", so it has to be there without a restart.</summary>
    [Fact]
    public Task OpeningSettings_ShowsConflictsFoundSinceTheStart() => UiThreadPump.RunAsync(async () =>
    {
        var conflicts = new FakePersonalSyncConflictResolutionService();
        var main = Shell((await _lab.StartAsync()).ViewModel, new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(Now)), conflicts);
        await main.Settings.PendingLoad;
        Assert.False(main.Settings.HasConflicts);
        conflicts.NextConflicts = [new(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1), "Sep 9 Draft", false, false, Guid.NewGuid(), 1, Now, Now, false)];

        main.ShowSettingsSectionCommand.Execute(null);
        await main.Settings.PendingConflictRefresh;
        Assert.True(main.Settings.HasConflicts);

        var shown = main.Settings.Conflicts;
        conflicts.NextConflicts = [.. conflicts.NextConflicts];
        main.Settings.ShowCurrentConflicts();
        await main.Settings.PendingConflictRefresh;
        Assert.Same(shown, main.Settings.Conflicts); // the same conflicts keep their rows, and with them the focus
    });

    /// <summary>The system returns from no file operation: closing and updating wait for the one limit only.</summary>
    [Fact]
    public async Task ASyncPassThatIsStuck_DelaysTheEndByTheLimitOnly()
    {
        using var stuck = new ManualResetEventSlim();
        var coordinator = new PersonalSyncCoordinator(new StuckSync(stuck), new FakePersonalSyncConflictResolutionService(), new FakeClock(Now));
        var pass = Task.Run(coordinator.Start); // its first pass doesn't come back
        while (!coordinator.CurrentStatus.IsSyncRunning)
        {
            await Task.Delay(5);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Desktop.App.StopPersonalSyncAsync(coordinator, NullLogger.Instance);
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 6);
        stuck.Set();
        await pass;
    }

    private sealed class StuckSync(ManualResetEventSlim gate) : IPersonalSyncService
    {
        public Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default)
        {
            gate.Wait(TimeSpan.FromSeconds(20), CancellationToken.None);
            return Task.FromResult(PersonalSyncResult.Disabled());
        }
    }

    private static ErtDateOverrideDraft Day(string ride) => new(Day1, ErtConfigurationState.Configured, null, [ride], null);

    private static async Task GoAsync(PassdownDatabaseLab.App app, DateOnly date)
    {
        app.ViewModel.SelectedDate = date;
        await app.ViewModel.PendingLoad;
    }

    private static MainViewModel Shell(AssociateViewModel associate, OperationalNotesViewModel notes, FakePersonalSyncConflictResolutionService? conflicts = null) => new(
        new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
        new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(Now)), associate, notes,
        new PassdownHistoryViewModel(new FakePassdownHistoryService { Summaries = [new FinalizedPassdownSummary(Day1, Now, FinalizationOrigin.Scheduled, true, 100)] }, new FakeFinalizedPassdownPdfRetrievalService()),
        new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), conflicts ?? new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator()));
}
