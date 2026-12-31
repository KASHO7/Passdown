using System.Reflection;
using Avalonia.Controls.ApplicationLifetimes;
using Carowinds.Passdown.Application.HistoricalBackfill;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.Updates;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Updates;
using Carowinds.Passdown.Infrastructure.Updates.Installation;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// docs/updater-unsaved-text-protection.md: installing an update never drops text silently, and closing warns first. The real update
/// panel, shell, shutdown handler and editors with made-up data; only the desktop lifetime, the updater process and the stores are stand-ins.
/// </summary>
public sealed class UnsavedTextProtectionTests
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);
    private const string Typed = "Synthetic Person";

    [Fact]
    public Task EverythingSaved_InstallsOnce_AndTakesNoInputMeanwhile() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Associate.ProjectedAttendanceText = "38,500";
        app.Placement.DayEditor!.Breakers[2].Name = Typed;
        bool? enabledMeanwhile = null;
        app.WhenLaunched = () => enabledMeanwhile = app.Main.IsInteractionEnabled;
        Assert.True(app.Main.IsInteractionEnabled);

        await app.RestartAndInstallAsync();

        Assert.Equal((1, 1, 0), (app.Launches, app.Ended, app.SyncStarts));
        Assert.False(enabledMeanwhile);
        Assert.False(app.Main.IsInteractionEnabled); // the app is ending
        Assert.Equal(38500, app.Passdowns.StoredDraft(Day1)!.ProjectedAttendance);
        Assert.Equal(Typed, app.Placements.Days[Day1].Breakers[2]);
    });

    [Theory]
    [InlineData("placement", "Placement")]
    [InlineData("placement location", "Placement")]
    [InlineData("ride time", "Early Ride Time (in Passdown)")]
    [InlineData("message", "Morning Message")]
    [InlineData("roster add", "Admissions Roster (in Settings)")]
    [InlineData("roster list", "Admissions Roster (in Settings)")]
    [InlineData("roster rename", "Admissions Roster (in Settings)")]
    [InlineData("passdown", "Passdown")]
    [InlineData("invalid count", "Passdown")]
    [InlineData("invalid time", "Passdown")]
    [InlineData("note", "Operational Notes")]
    public Task UnsavedText_PostponesTheUpdate_NamesThePlace_AndIsKept(string kind, string place) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync(kind);

        await app.RestartAndInstallAsync();

        Assert.Equal((0, 0, 0), (app.Launches, app.Ended, app.SyncStops));
        Assert.Contains("not saved yet in: " + place + ".", app.Updates.ErrorText, StringComparison.Ordinal);
        Assert.DoesNotContain("already waiting", app.Updates.ErrorText, StringComparison.Ordinal);
        Assert.True(app.Main.IsInteractionEnabled);
        Assert.True(app.Updates.RestartAndInstallCommand.CanExecute(null));
        app.AssertStillTyped(kind);

        await app.SettleAsync(kind);
        await app.RestartAndInstallAsync();
        Assert.Equal((1, 1), (app.Launches, app.Ended));
        Assert.Null(app.Updates.ErrorText);
    });

    [Fact]
    public Task FinalSaveFails_TheAppStaysOpen_SyncGoesOn_AndARetryUsesTheSameUpdater() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenLaunched = () => app.FailPassdown("38,500"); // unsaved after the updater was started

        await app.RestartAndInstallAsync();

        Assert.Equal((1, 0, 1), (app.Launches, app.Ended, app.SyncStarts));
        Assert.Equal((1, 1), (app.PlacementSyncStops, app.PlacementSyncStarts)); // both synchronizations go on
        Assert.Equal("38,500", app.Associate.ProjectedAttendanceText);
        Assert.True(app.Main.IsInteractionEnabled);
        Assert.Contains("not saved yet in: Passdown.", app.Updates.ErrorText, StringComparison.Ordinal);
        Assert.Contains("The updater is already waiting: if you close the app before 10:02 AM ET, the update is installed.", app.Updates.ErrorText, StringComparison.Ordinal);

        // Still not saved: closing warns, and says that the update is installed too.
        app.RequestClose();
        await app.Idle();
        Assert.Equal(0, app.Ended);
        Assert.Contains("discard them and exit. The update that is waiting is then installed.", app.Associate.SaveBlockedMessage, StringComparison.Ordinal);

        app.WhenLaunched = null;
        app.Passdowns.SaveException = null;
        await app.RestartAndInstallAsync();
        Assert.Equal((1, 1), (app.Launches, app.Ended)); // no second updater
        Assert.Equal(38500, app.Passdowns.StoredDraft(Day1)!.ProjectedAttendance);
    });

    /// <summary>Owner's decision of 2026-12-29: Not Now cancels a pending installation, so closing afterwards only closes.</summary>
    [Fact]
    public Task NotNow_CancelsAWaitingInstallation_AndClosingOnlyCloses() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenLaunched = () => app.FailPassdown("38,500");
        await app.RestartAndInstallAsync();
        Assert.True(app.Updates.IsUpdaterWaiting);

        app.Updates.NotNowCommand.Execute(null);

        Assert.False(app.Updates.IsUpdaterWaiting);
        Assert.Null(app.Updates.ErrorText); // it said that closing installs the update
        app.RequestClose();
        await app.Idle();
        Assert.DoesNotContain("then installed", app.Associate.SaveBlockedMessage, StringComparison.Ordinal);
        Assert.Equal((1, 1), (app.Cancels, app.Downloads));
        Assert.Equal(ApplicationUpdatePresentation.InstallationCancelledText, app.Updates.InfoText);
    });

    /// <summary>After Not Now the user may choose to install after all: from the same download, and only when the first updater has ended.</summary>
    [Fact]
    public Task AfterNotNow_ADeliberateSecondTry_StartsOneNewUpdater_FromTheSameDownload() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenLaunched = () => app.FailPassdown("38,500");
        await app.RestartAndInstallAsync();
        app.WhenLaunched = null;
        app.Passdowns.SaveException = null;
        app.Updates.NotNowCommand.Execute(null);

        await app.Updates.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(app.Updates.IsReadyToInstall);
        Assert.Null(app.Updates.InfoText);
        app.Updates.NotNowCommand.Execute(null); // changed their mind once more: nothing is waiting, nothing to cancel twice
        await app.Updates.InstallUpdateCommand.ExecuteAsync(null);
        var retry = app.RestartAndInstallAsync();
        await app.Idle();
        Assert.Equal((1, 0), (app.Launches, app.Ended)); // the first one has not said yet that it ended

        app.Outcome = UpdateInstallStatus.NotInstalled;
        app.WhenLaunched = () => app.Outcome = UpdateInstallStatus.InProgress;
        await retry;
        Assert.Equal((2, 1, 1, 1), (app.Launches, app.Ended, app.Cancels, app.Downloads));
    });

    /// <summary>When the updater can't be told, the app says so instead of claiming that nothing will be installed.</summary>
    [Fact]
    public Task ANotNowThatCannotCancel_SaysSo() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.CanCancel = false;
        app.WhenLaunched = () => app.FailPassdown("38,500");
        await app.RestartAndInstallAsync();

        app.Updates.NotNowCommand.Execute(null);

        Assert.True(app.Updates.IsUpdaterWaiting);
        Assert.Null(app.Updates.InfoText);
        Assert.Equal(ApplicationUpdatePresentation.NotCancelledText, app.Updates.ErrorText);

        app.CanCancel = true;
        await app.Updates.InstallUpdateCommand.ExecuteAsync(null);
        app.Updates.NotNowCommand.Execute(null);
        Assert.False(app.Updates.IsUpdaterWaiting);
        Assert.Null(app.Updates.ErrorText);
    });

    /// <summary>The computer slept: by the clock the updater must have ended, but it hasn't said so. Not Now tells it anyway, and never fails without a word.</summary>
    [Theory]
    [InlineData(170, true)]
    [InlineData(170, false)]
    [InlineData(400, true)]
    [InlineData(400, false)]
    public Task ALateNotNow_StillTellsTheUpdater(int seconds, bool canCancel) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.CanCancel = canCancel;
        app.WhenLaunched = () => app.FailPassdown("38,500");
        await app.RestartAndInstallAsync();
        app.Time.Elapsed = TimeSpan.FromSeconds(seconds);
        Assert.False(app.Updates.IsUpdaterWaiting); // looked at meanwhile, for example when the app was closed once

        app.Updates.NotNowCommand.Execute(null);

        Assert.Equal(1, app.Cancels);
        Assert.Equal(canCancel ? ApplicationUpdatePresentation.InstallationCancelledText : null, app.Updates.InfoText);
        Assert.Equal(canCancel ? null : ApplicationUpdatePresentation.NotCancelledText, app.Updates.ErrorText);
    });

    /// <summary>Restart and Install is in Settings, and Settings can't be opened while a note is written or changed.</summary>
    [Fact]
    public Task WhileANoteIsBeingWritten_AnUpdateCannotBeStarted() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Main.ShowOperationalNotesSectionCommand.Execute(null);
        app.Main.Notes.NewNoteCommand.Execute(null);
        app.Main.Notes.EditorTitle = Typed;

        // RC.19 Stage 2: the buttons ask instead of being off. The page stays, and an update still waits for the note.
        foreach (var command in new System.Windows.Input.ICommand[]
        {
            app.Main.ShowSettingsSectionCommand, app.Main.ShowDashboardSectionCommand, app.Main.ShowAssociateSectionCommand,
            app.Main.ShowHistorySectionCommand, app.Main.ShowOperationsCalendarSectionCommand, app.Main.ShowPlacementSectionCommand,
        })
        {
            command.Execute(null);
            Assert.True(app.Main.Question.IsOpen);
            Assert.Equal(AppSection.OperationalNotes, app.Main.SelectedSection);
            app.Main.Question.KeepEditingCommand.Execute(null);
            await app.Main.Question.Pending;
            Assert.Equal((AppSection.OperationalNotes, Typed, true), (app.Main.SelectedSection, app.Main.Notes.EditorTitle, app.Main.Notes.IsEditing));
        }

        await app.RestartAndInstallAsync();
        Assert.Equal((0, 0), (app.Launches, app.Ended));

        app.Main.Notes.CancelCommand.Execute(null);
        await app.DiscardAsync();
        app.Main.ShowSettingsSectionCommand.Execute(null);
        Assert.Equal(AppSection.Settings, app.Main.SelectedSection);
    });

    [Theory] // RC.19 Stage 2
    [InlineData("placement location")]
    [InlineData("roster list")]
    [InlineData("roster rename")]
    public Task Cancel_AsksAboutTypedNames_AndKeepsOrDropsThem(string kind) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync(kind);
        var cancel = kind switch
        {
            "placement location" => app.Placement.CancelLocationsCommand,
            "roster list" => app.Roster.CancelBulkCommand,
            _ => (System.Windows.Input.ICommand)app.Roster.TeamLeads[0].CancelRenameCommand,
        };

        cancel.Execute(null);
        Assert.Equal((true, kind != "roster list"), (app.Main.Question.IsOpen, app.Main.Question.CanSave));
        app.Main.Question.KeepEditingCommand.Execute(null);
        await app.Main.Question.Pending;
        app.AssertStillTyped(kind);
        Assert.NotEmpty(app.Main.UnsavedPlaces);

        cancel.Execute(null);
        await app.DiscardAsync();
        await app.Idle();
        Assert.Empty(app.Main.UnsavedPlaces);
        Assert.DoesNotContain(app.Roster.TeamLeads, r => r.IsEditing || r.Name == Typed);
        Assert.False(app.Placement.IsEditingLocations);
    });

    [Fact]
    public Task Cancel_ThenSave_StoresTheTypedNames() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync("roster rename");
        app.Roster.TeamLeads[0].CancelRenameCommand.Execute(null);
        app.Main.Question.SaveCommand.Execute(null);
        await app.Main.Question.Pending;
        Assert.Equal((Typed, false), (app.Roster.TeamLeads[0].Name, app.Roster.TeamLeads[0].IsEditing));

        await app.TypeUnsavedAsync("placement location");
        app.Placement.CancelLocationsCommand.Execute(null);
        app.Main.Question.SaveCommand.Execute(null);
        await app.Main.Question.Pending;
        await app.Idle();
        Assert.False(app.Placement.IsEditingLocations);
        await app.Placement.EditLocationsCommand.ExecuteAsync(null);
        Assert.Equal(Typed, app.Placement.LocationEditors[0].Name);
    });

    [Theory]
    [InlineData(165, false, 1)] // it gives up any moment: neither used nor doubled
    [InlineData(165, true, 2)] // it says that it has ended
    [InlineData(205, false, 2)] // it must have ended, whatever it could record
    public Task AnUpdaterThatHasEnded_IsReplaced_ButNeverDoubled(int seconds, bool recorded, int launches) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenLaunched = () => app.FailPassdown("38,500");
        await app.RestartAndInstallAsync();
        app.WhenLaunched = null;
        app.Passdowns.SaveException = null;
        app.Time.Elapsed = TimeSpan.FromSeconds(seconds);
        app.Outcome = recorded ? UpdateInstallStatus.NotInstalled : UpdateInstallStatus.InProgress;

        await app.RestartAndInstallAsync();

        Assert.Equal((launches, launches - 1), (app.Launches, app.Ended));
        if (launches == 1)
        {
            Assert.Equal(ApplicationUpdatePresentation.UpdaterEndingText, app.Updates.ErrorText);
            Assert.True(app.Main.IsInteractionEnabled);
        }
    });

    [Fact]
    public Task ALauncherThatThrows_GivesTheWindowBack() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.LaunchThrows = true;
        await app.RestartAndInstallAsync();
        Assert.Equal(0, app.Ended);
        Assert.True(app.Main.IsInteractionEnabled);
        Assert.True(app.Updates.IsReadyToInstall);
        Assert.NotNull(app.Updates.ErrorText);
    });

    [Theory]
    [InlineData("placement", "Placement")]
    [InlineData("placement location", "Placement")]
    [InlineData("ride time", "AssociatePassdown")]
    [InlineData("message", "MorningMessage")]
    [InlineData("roster add", "Settings")]
    [InlineData("roster rename", "Settings")]
    [InlineData("passdown", "AssociatePassdown")]
    [InlineData("invalid count", "AssociatePassdown")]
    [InlineData("invalid time", "AssociatePassdown")]
    public Task Closing_WarnsWhereTheTextIs_AndClosingAgainDiscardsIt(string kind, string section) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync(kind);
        app.Main.SelectedSection = AppSection.History;
        await app.Idle();

        app.RequestClose();
        await app.Idle();
        Assert.Equal((0, section), (app.Ended, app.Main.SelectedSection.ToString()));
        app.AssertStillTyped(kind);
        var message = app.WarningFor(kind);
        Assert.Contains("again", message, StringComparison.Ordinal);
        Assert.Contains("discard", message, StringComparison.Ordinal);

        app.RequestClose();
        await app.Idle();
        Assert.Equal(1, app.Ended);
    });

    [Theory]
    [InlineData("placement")]
    [InlineData("placement location")]
    [InlineData("message")]
    [InlineData("roster add")]
    [InlineData("roster rename")]
    [InlineData("passdown")]
    [InlineData("invalid count")]
    [InlineData("ride time")]
    public Task TheWarning_GoesWhenNothingIsUnsavedAnyMore(string kind) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync(kind);
        app.RequestClose();
        await app.Idle();
        Assert.Contains("discard", app.WarningFor(kind), StringComparison.Ordinal);
        await app.SettleAsync(kind);
        Assert.True(await app.Main.FlushPendingEditsAsync());
        Assert.DoesNotContain("discard", app.WarningFor(kind) ?? "", StringComparison.Ordinal);
    });

    [Fact]
    public Task TextTypedAndErasedAgain_IsNotUnsaved() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync("ride time");
        app.Associate.EarlyRideTimeEditor.MonthlyErtRidesText = "";
        await app.TypeUnsavedAsync("roster rename");
        app.Roster.TeamLeads[0].EditName = app.Roster.TeamLeads[0].Name;
        await app.Placement.EditLocationsCommand.ExecuteAsync(null);
        Assert.True(await app.Main.FlushPendingEditsAsync());
    });

    [Fact]
    public Task SavingAndRemovingARideTimeOverride_LeavesNothingUnsaved() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var rides = app.Associate.EarlyRideTimeEditor;
        await rides.OpenErtEditorCommand.ExecuteAsync(null);
        rides.ErtUseOverrideForDate = true;
        rides.OverrideRidesText = Typed;
        Assert.False(await app.Main.FlushPendingEditsAsync());
        await rides.SaveOverrideCommand.ExecuteAsync(null);
        Assert.True(rides.IsErtEditorOpen);
        Assert.True(await app.Main.FlushPendingEditsAsync());
        await rides.RemoveOverrideCommand.ExecuteAsync(null);
        Assert.True(rides.IsErtEditorOpen);
        Assert.True(await app.Main.FlushPendingEditsAsync());
    });

    [Fact]
    public Task AnInvalidTimeInAFieldThatIsSwitchedOff_IsNotAnAlarm() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Associate.ManualHoursOverrideEnabled = app.Associate.PrivateBuyoutEnabled = true;
        app.Associate.ManualOpeningTimeText = Typed;
        app.Associate.PrivateBuyoutClosingTimeText = Typed;
        Assert.False(await app.Main.FlushPendingEditsAsync());
        app.Associate.ManualHoursOverrideEnabled = false;
        Assert.False(await app.Main.FlushPendingEditsAsync());
        app.Associate.PrivateBuyoutEnabled = false;
        Assert.True(await app.Main.FlushPendingEditsAsync());
    });

    [Fact]
    public Task Closing_NamesEveryPlace_AndAsksAgainForOtherText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync("placement");
        await app.TypeUnsavedAsync("roster add");
        app.RequestClose();
        await app.Idle();
        Assert.Contains("Also not saved, and discarded as well: Admissions Roster (in Settings).", app.Placement.StatusMessage, StringComparison.Ordinal);

        app.Roster.NewName = "Another Synthetic";
        app.RequestClose();
        await app.Idle();
        Assert.Equal(0, app.Ended); // not the text that was warned about

        await app.SettleAsync("placement");
        await app.SettleAsync("roster add");
        app.RequestClose();
        await app.Idle();
        Assert.Equal(1, app.Ended);
        Assert.Equal(Typed, app.Placements.Days[Day1].Breakers[2]);
    });

    [Fact]
    public Task ClosingWhileTheUpdateIsPrepared_IsOneEnd() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenSyncStops = app.RequestClose; // the title bar still works
        await app.RestartAndInstallAsync();
        await app.Idle();
        Assert.Equal((1, 1), (app.Launches, app.Ended));
    });

    [Fact]
    public Task AWarningThatIsRunningWhenTheUpdateCloses_KeepsTheAppOpenForBoth() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.WhenLaunched = () =>
        {
            app.Messages.Gate = new TaskCompletionSource(); // the close request is still saving when the update wants to close
            app.Messages.Fail = true;
            app.Associate.MorningMessage.OpenAsync().GetAwaiter().GetResult();
            app.Associate.MorningMessage.Reminders = Typed;
            app.RequestClose();
        };
        var update = app.RestartAndInstallAsync();
        await app.Idle();
        Assert.False(update.IsCompleted);
        app.Messages.Gate!.SetResult();
        await update;

        Assert.Equal((1, 0, 0), (app.Launches, app.Ended, app.SyncStops));
        Assert.Contains("not saved yet in: Morning Message", app.Updates.ErrorText, StringComparison.Ordinal);
        Assert.True(app.Main.IsInteractionEnabled);
        app.AssertStillTyped("message");
    });

    [Fact]
    public Task PlacementEntriesThatCouldNotBeSaved_AreStillThereWhenTheScreenIsOpenedAgain() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Main.SelectedSection = AppSection.Placement;
        await app.Main.PendingPlacementTransition;
        await app.TypeUnsavedAsync("placement");
        app.Main.SelectedSection = AppSection.History;
        await app.Main.PendingPlacementTransition;
        app.Main.SelectedSection = AppSection.Placement;
        await app.Main.PendingPlacementTransition;
        app.AssertStillTyped("placement");
        await app.SettleAsync("placement");
        Assert.True(await app.Placement.FlushAsync());
        Assert.Equal(Typed, app.Placements.Days[Day1].Breakers[2]);
    });

    /// <summary>Integration for RC.18: an entry kept for the next start may be closed with, but an update waits for it.</summary>
    [Fact]
    public Task APlacementEntryThatIsKept_PostponesTheUpdate_ButNotClosing() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(new Kept());
        await app.TypeUnsavedAsync("placement");
        await app.RestartAndInstallAsync();
        Assert.Equal((0, 0), (app.Launches, app.Ended));
        Assert.Contains("not saved yet in: Placement.", app.Updates.ErrorText, StringComparison.Ordinal);
        Assert.Equal(Typed, Assert.Single(Assert.Single(app.KeptEntries!.Saved).Fields).Value);

        app.RequestClose();
        await app.Idle();
        Assert.Equal(1, app.Ended);
        Assert.Equal(Typed, Assert.Single(Assert.Single(app.KeptEntries!.Saved).Fields).Value);
    });

    [Fact]
    public Task APlacementEntryThatCannotBeKept_HoldsClosing_LikeAnyOtherText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(new Kept { Fails = true });
        await app.TypeUnsavedAsync("placement");
        app.RequestClose();
        await app.Idle();
        Assert.Equal((0, AppSection.Placement), (app.Ended, app.Main.SelectedSection));
        Assert.Contains("discard", app.Placement.StatusMessage, StringComparison.Ordinal);
        app.RequestClose();
        await app.Idle();
        Assert.Equal(1, app.Ended);
    });

    [Fact]
    public Task EntriesKeptByAnEarlierRun_PostponeTheUpdate_UntilPlacementWasOpened() => UiThreadPump.RunAsync(async () =>
    {
        var kept = new Kept();
        kept.Earlier.Add(new PlacementDayEdit(Day1, [new PlacementFieldEdit(PlacementField.Breaker(2), "", Typed)]));
        var app = await OpenAsync(kept, opensPlacement: false);
        await app.RestartAndInstallAsync();
        Assert.Equal((0, 0), (app.Launches, app.Ended));
        Assert.Contains("not saved yet in: Placement.", app.Updates.ErrorText, StringComparison.Ordinal);

        app.Main.SelectedSection = AppSection.Placement;
        await app.Main.PendingPlacementTransition;
        Assert.Equal(Typed, app.Placements.Days[Day1].Breakers[2]); // saved now
        await app.RestartAndInstallAsync();
        Assert.Equal((1, 1), (app.Launches, app.Ended));
    });

    [Fact]
    public Task EntriesKeptByAnEarlierRun_NeverHoldClosing() => UiThreadPump.RunAsync(async () =>
    {
        var kept = new Kept();
        kept.Earlier.Add(new PlacementDayEdit(Day1, [new PlacementFieldEdit(PlacementField.Breaker(2), "", Typed)]));
        var app = await OpenAsync(kept, opensPlacement: false);
        await app.RestartAndInstallAsync();
        app.RequestClose();
        await app.Idle();
        Assert.Equal(1, app.Ended);
        Assert.Single(kept.Earlier);
    });

    internal sealed class Kept : IPlacementRecoveryStore
    {
        public List<PlacementDayEdit> Earlier { get; } = [];

        public IReadOnlyList<PlacementDayEdit> Saved { get; private set; } = [];

        public bool Fails { get; set; }

        private bool _isTaken;

        /// <summary>As the real one: what was taken over once isn't given a second time.</summary>
        public Task<PlacementRecoveryLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            var result = new PlacementRecoveryLoadResult(_isTaken ? [] : [.. Earlier], 0);
            _isTaken = true;
            return Task.FromResult(result);
        }

        public Task SaveAsync(IReadOnlyList<PlacementDayEdit> edits, CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new IOException("synthetic");
            }

            Saved = edits;
            Earlier.Clear();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public Task ASaveThatIsRunning_IsWaitedFor_AndItsFailureCounts() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Messages.Gate = new TaskCompletionSource();
        await app.Associate.MorningMessage.OpenAsync();
        app.Associate.MorningMessage.Reminders = Typed;
        var running = app.Associate.MorningMessage.FlushAsync();
        var flush = app.Main.FlushPendingEditsAsync();
        Assert.False(flush.IsCompleted);
        app.Messages.Fail = true;
        app.Messages.Gate.SetResult();
        await running;
        Assert.False(await flush);
    });

    [Fact]
    public Task AMorningMessageThatCouldNotBeSaved_ComesBackWhenItIsOpenedAgain() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync("message");
        var message = app.Associate.MorningMessage;
        await message.CloseCommand.ExecuteAsync(null);
        await message.OpenAsync();
        Assert.Equal((true, Typed), (message.IsOpen, message.Reminders));

        app.Messages.Fail = false;
        await message.CloseCommand.ExecuteAsync(null);
        Assert.Equal(Typed, app.Messages.Content.Reminders);
        Assert.False(message.HasUnsavedText);
    });

    [Fact]
    public Task ARenameBeingTyped_SurvivesSomebodyElsesChange() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeUnsavedAsync("roster rename");
        app.Roster.NewName = "Another Synthetic";
        await app.Roster.AddCommand.ExecuteAsync(null);
        app.Roster.SearchText = "Another";
        app.AssertStillTyped("roster rename");
        await app.Roster.TeamLeads.Single(r => r.IsEditing).SaveRenameCommand.ExecuteAsync(null);
        app.Roster.SearchText = string.Empty;
        Assert.Contains(app.Roster.TeamLeads, r => r.Name == Typed);
        Assert.DoesNotContain(app.Roster.TeamLeads, r => r.IsEditing);
        Assert.False(app.Roster.HasUnsavedNames);
    });

    [Fact]
    public void TheWaitingTime_IsTheUpdatersOwn() => Assert.Equal(UpdateInstaller.AppExitTimeout, ApplicationUpdatesViewModel.UpdaterPatience);

    [Fact]
    public void TheWholeWindow_IsOffWhileTheUpdateIsPrepared() =>
        Assert.Contains("x:Name=\"ShellRoot\" IsEnabled=\"{Binding IsInteractionEnabled}\"", File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/MainWindow.axaml")), StringComparison.Ordinal);

    private static async Task<Shell> OpenAsync(Kept? kept = null, bool opensPlacement = true)
    {
        var shell = new Shell { KeptEntries = kept, OpensPlacement = opensPlacement };
        await shell.StartAsync();
        return shell;
    }

    public class StandIn : DispatchProxy
    {
        internal Func<string, object?[]?, object?>? On { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod!.ReturnType;
            return On?.Invoke(targetMethod.Name, args)
                ?? (type == typeof(Task) ? Task.CompletedTask : type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null);
        }
    }

    private static T Fake<T>(Func<string, object?[]?, object?>? on = null)
        where T : class
    {
        var fake = DispatchProxy.Create<T, StandIn>();
        ((StandIn)(object)fake).On = on;
        return fake;
    }

    internal sealed class MessageStore : IMorningMessageStore
    {
        public bool Fail { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public MorningMessageContent Content { get; private set; } = MorningMessageContent.Empty;

        public Task<MorningMessageContent> LoadContentAsync(DateOnly date, CancellationToken cancellationToken = default) => Task.FromResult(Content);

        public Task<MorningMessagePreferences> LoadPreferencesAsync(CancellationToken cancellationToken = default) => Task.FromResult(MorningMessagePreferences.BuiltIn);

        public async Task SaveContentAsync(DateOnly date, MorningMessageContent content, CancellationToken cancellationToken = default)
        {
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            Content = Fail ? throw new IOException("synthetic") : content;
        }

        public Task<(DateOnly OperatingDate, MorningMessageContent Content)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult<(DateOnly OperatingDate, MorningMessageContent Content)?>(null);

        public Task SavePreferencesAsync(MorningMessagePreferences preferences, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Elapsed.Ticks;

        public override DateTimeOffset GetUtcNow() => Now + Elapsed;
    }

    private sealed class Shell
    {
        private Guid _request;
        private event EventHandler<ShutdownRequestedEventArgs>? ShutdownRequested;

        public FakeAssociatePassdownService Passdowns { get; } = new();

        public PlacementViewModelTests.InMemoryPlacementStore Placements { get; } = new();

        public MessageStore Messages { get; } = new();

        public FakeOperationalNotesService Notes { get; } = new();

        public Clock Time { get; } = new();

        public AssociateViewModel Associate { get; private set; } = null!;

        public PlacementViewModel Placement { get; private set; } = null!;

        public MainViewModel Main { get; private set; } = null!;

        public ApplicationUpdatesViewModel Updates => Main.Settings.Updates;

        public AdmissionsRosterSettingsViewModel Roster => Main.Settings.AdmissionsRoster;

        public int Launches { get; private set; }

        public int Downloads { get; private set; }

        public int Cancels { get; private set; }

        public bool CanCancel { get; set; } = true;

        public int Ended { get; private set; }

        public int SyncStops { get; private set; }

        public int SyncStarts { get; private set; }

        public int PlacementSyncStops { get; private set; }

        public int PlacementSyncStarts { get; private set; }

        public Kept? KeptEntries { get; init; }

        public bool OpensPlacement { get; init; }

        public bool LaunchThrows { get; set; }

        public UpdateInstallStatus Outcome { get; set; } = UpdateInstallStatus.InProgress;

        public Action? WhenSyncStops { get; set; }

        public Action? WhenLaunched { get; set; }

        public async Task StartAsync()
        {
            var clock = new FakeClock(Now);
            var rides = new FakeErtConfigurationService();
            Passdowns.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with { EarlyRideTime = rides.Resolve(date) };
            Associate = new AssociateViewModel(Passdowns, clock, ertConfigurationService: rides, autosaveDelay: new ManualDebounceScheduler().Delay, morningMessageStore: Messages);
            await Associate.PendingLoad;
            Placement = new PlacementViewModel(Placements, null, null, null, null, () => Day1, recovery: KeptEntries);
            var version = SemanticVersion.Parse("0.1.0-rc.19");
            var manifest = new UpdateManifest(1, UpdateManifest.CarowindsOperationsProductId, version, UpdateChannel.ReleaseCandidate, "win-x64", Now, "Synthetic", "Synthetic",
                new UpdatePackageDescriptor(UpdateAssetNames.Package(version), 100, new string('a', 64), UpdateAssetNames.ReleaseName(version)), []);
            var offer = new UpdateOffer(new ReleaseCandidate(UpdateAssetNames.Tag(version), version, null, null, false, []), manifest, 100);
            var snapshot = new UpdateAvailabilitySnapshot(UpdateAvailabilityStatus.UpdateAvailable, offer, Now, null, null, false);
            var host = new DesktopUpdateRestartHost();
            var updates = new ApplicationUpdatesViewModel(
                Fake<IApplicationUpdateCoordinator>((name, _) => name == "get_Current" ? snapshot : null),
                Fake<IUpdatePackageStager>((name, _) =>
                {
                    Downloads += name == "StageAsync" ? 1 : 0;
                    return name == "StageAsync" ? Task.FromResult(new StagedUpdate(offer, "/staging")) : null;
                }),
                Fake<IInstallationInspector>((_, _) => new InstallationReadiness(InstallationReadinessKind.Ready, "C:/Apps/Synthetic")),
                Fake<IUpdateInstallLauncher>((name, args) =>
                {
                    if (name == "TryCancel")
                    {
                        Assert.Equal(_request, args![0]);
                        Cancels++;
                        return CanCancel;
                    }

                    Launches++;
                    WhenLaunched?.Invoke();
                    _request = Guid.NewGuid();
                    return LaunchThrows ? throw new InvalidOperationException("synthetic") : new UpdateLaunchResult(UpdateLaunchFailureKind.None, _request);
                }),
                host,
                Fake<IUpdateOutcomeStore>((name, _) => name == "LoadLatest" && _request != default ? new UpdateInstallOutcome(_request, "0.1.0-rc.18", "0.1.0-rc.19", Outcome, null, Now, null) : null),
                dispatcher: new ImmediateUiDispatcher(), installedVersion: "0.1.0-rc.18", time: Time);
            var roster = new AdmissionsRosterState();
            await roster.SaveAsync(AdmissionsRoster.Empty.Add("Stored Synthetic", AdmissionsRosterGroup.TeamLead));
            var sync = new FakePersonalSyncCoordinator();
            Main = new MainViewModel(
                new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
                new OperationsCalendarViewModel(new FakeOperationsCalendarService(), clock), Associate,
                new OperationalNotesViewModel(Notes, clock),
                new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
                new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), sync,
                    updates: updates, admissionsRoster: new AdmissionsRosterSettingsViewModel(roster)),
                null, null, null, Placement);
            await Roster.PendingLoad;
            if (OpensPlacement)
            {
                Main.SelectedSection = AppSection.Placement;
                await Main.PendingPlacementTransition;
            }

            var shutdown = App.AttachShutdownFlush(
                Fake<IClassicDesktopStyleApplicationLifetime>((name, args) =>
                {
                    Ended += name == "Shutdown" ? 1 : 0;
                    if (name == "add_ShutdownRequested")
                    {
                        ShutdownRequested += (EventHandler<ShutdownRequestedEventArgs>)args![0]!;
                    }

                    return null;
                }),
                Main,
                Fake<IPersonalSyncCoordinator>((name, _) =>
                {
                    SyncStops += name == "StopAsync" ? 1 : 0;
                    SyncStarts += name == "Start" ? 1 : 0;
                    return name == "StopAsync" && WhenSyncStops is { } then ? Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(then).GetTask() : null;
                }),
                Fake<IOfficialDataRefreshCoordinator>(), Fake<IHistoricalBackfillService>(), NullLogger.Instance,
                placementSync: Fake<Carowinds.Passdown.Application.Placement.Sync.IPlacementSyncCoordinator>((name, _) =>
                {
                    PlacementSyncStops += name == "StopAsync" ? 1 : 0;
                    PlacementSyncStarts += name == "StartAsync" ? 1 : 0;
                    return null;
                }));
            host.SaveWork = () => App.FlushPendingAutosaveBeforeShutdownAsync(Main, NullLogger.Instance, isForUpdate: true);
            host.Unsaved = () => Main.UnsavedPlaces;
            host.Close = shutdown.CloseForUpdateAsync;
            Main.SelectedSection = AppSection.Settings;
            await Main.PendingPlacementTransition;
            await Updates.InstallUpdateCommand.ExecuteAsync(null);
        }

        public Task RestartAndInstallAsync() => Updates.RestartAndInstallCommand.ExecuteAsync(null);

        public void RequestClose()
        {
            ShutdownRequested!(this, new ShutdownRequestedEventArgs());
        }

        /// <summary>Lets everything that was started run to its end.</summary>
        public async Task Idle()
        {
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(5);
            }
        }

        public void FailPassdown(string attendance)
        {
            Passdowns.SaveException = new IOException("synthetic");
            Associate.ProjectedAttendanceText = attendance;
        }

        public async Task TypeUnsavedAsync(string kind)
        {
            switch (kind)
            {
                case "passdown":
                    FailPassdown("38,500");
                    break;
                case "invalid count":
                    Associate.PreSoldsText = Typed;
                    break;
                case "invalid time":
                    Associate.NorthGateOverrideText = Typed;
                    break;
                case "placement":
                    Placement.DayEditor!.Breakers[2].Name = Typed;
                    Placements.FailSavesWith = new IOException("synthetic");
                    break;
                case "placement location":
                    await Placement.EditLocationsCommand.ExecuteAsync(null);
                    Placement.LocationEditors[0].Name = Typed;
                    break;
                case "ride time":
                    await Associate.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
                    Associate.EarlyRideTimeEditor.MonthlyErtRidesText = Typed;
                    break;
                case "message":
                    Messages.Fail = true;
                    await Associate.MorningMessage.OpenAsync();
                    Associate.MorningMessage.Reminders = Typed;
                    await Associate.MorningMessage.CloseCommand.ExecuteAsync(null);
                    break;
                case "roster add":
                    Roster.NewName = Typed;
                    break;
                case "note":
                    Notes.CreateException = new IOException("synthetic");
                    Main.ShowOperationalNotesSectionCommand.Execute(null);
                    Main.Notes.NewNoteCommand.Execute(null);
                    Main.Notes.EditorTitle = Typed;
                    await Main.Notes.SaveCommand.ExecuteAsync(null);
                    Main.ShowSettingsSectionCommand.Execute(null); // open to it, so that the conflict can be decided there
                    break;
                case "roster list":
                    Roster.OpenBulkCommand.Execute(null);
                    Roster.BulkText = Typed;
                    break;
                case "roster rename":
                    Roster.TeamLeads[0].StartRenameCommand.Execute(null);
                    Roster.TeamLeads[0].EditName = Typed;
                    break;
            }
        }

        public void AssertStillTyped(string kind) => Assert.Equal(kind == "passdown" ? "38,500" : Typed, kind switch
        {
            "passdown" => Associate.ProjectedAttendanceText,
            "invalid count" => Associate.PreSoldsText,
            "invalid time" => Associate.NorthGateOverrideText,
            "placement" => Placement.DayEditor!.Breakers[2].Name,
            "placement location" => Placement.LocationEditors[0].Name,
            "ride time" => Associate.EarlyRideTimeEditor.MonthlyErtRidesText,
            "message" => Associate.MorningMessage.Reminders,
            "roster add" => Roster.NewName,
            "roster list" => Roster.BulkText,
            "note" => Main.Notes.EditorTitle,
            _ => Roster.TeamLeads.Single(r => r.IsEditing).EditName,
        });

        public string? WarningFor(string kind) => kind switch
        {
            "placement" or "placement location" => Placement.StatusMessage,
            "message" => Associate.MorningMessage.StatusMessage,
            "roster add" or "roster rename" => Roster.Message,
            _ => Associate.SaveBlockedMessage,
        };

        /// <summary>Saves the text the ordinary way, or gives it up.</summary>
        public async Task SettleAsync(string kind)
        {
            Passdowns.SaveException = null;
            Placements.FailSavesWith = null;
            Messages.Fail = false;
            Notes.CreateException = null;
            Task done = kind switch
            {
                "placement location" => Placement.SaveLocationsCommand.ExecuteAsync(null),
                "note" => Main.Notes.SaveCommand.ExecuteAsync(null),
                "roster add" => Roster.AddCommand.ExecuteAsync(null),
                "roster rename" => Roster.TeamLeads[0].SaveRenameCommand.ExecuteAsync(null),
                _ => Task.CompletedTask,
            };
            await done;
            if (kind.StartsWith("invalid", StringComparison.Ordinal))
            {
                Associate.PreSoldsText = Associate.NorthGateOverrideText = null;
            }
            else if (kind == "ride time")
            {
                Associate.EarlyRideTimeEditor.CancelErtEditorCommand.Execute(null);
                await DiscardAsync();
            }
            else if (kind == "roster list")
            {
                Roster.CancelBulkCommand.Execute(null);
                await DiscardAsync();
            }
        }

        /// <summary>RC.19 Stage 2: giving text up is always an answer to a question.</summary>
        public Task DiscardAsync()
        {
            Assert.True(Main.Question.IsOpen);
            Main.Question.DiscardCommand.Execute(null);
            return Main.Question.Pending;
        }
    }
}
