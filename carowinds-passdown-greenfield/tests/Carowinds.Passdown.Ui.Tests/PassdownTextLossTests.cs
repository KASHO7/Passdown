using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Domain.Hours;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// An operation that finishes late (Check Online, an Early Ride Time save, a date load) never replaces text typed
/// meanwhile, and never puts one date's Passdown under another date (docs/passdown-text-loss-fix.md). Everything is held
/// and released through gates; nothing waits on a clock. <see cref="UiThreadPump"/> lets each test also run alone. <see cref="PassdownTextLossPersistenceTests"/> repeats the
/// reported defects on the real service and a real database.
/// </summary>
public class PassdownTextLossTests
{
    private static readonly DateOnly Day1 = new(2026, 8, 21);
    private static readonly DateOnly Day2 = Day1.AddDays(1);
    private static readonly DateOnly Day3 = Day1.AddDays(2);
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);

    private sealed class Lab
    {
        public FakeAssociatePassdownService Service { get; } = new() { OfficialHours = (new TimeOnly(11, 0), new TimeOnly(20, 0)) };
        public FakeErtConfigurationService Ert { get; } = new();
        public ManualDebounceScheduler Scheduler { get; } = new();
        public ContentEchoPdfExportService Export { get; } = new();
        public FakePdfSaveFilePicker Picker { get; } = new();
        public FakeClipboardService Clipboard { get; } = new();
        public required AssociateViewModel ViewModel { get; init; }

        public static async Task<Lab> OpenAsync(Action<Lab>? arrange = null)
        {
            var seed = new Lab { ViewModel = null! };
            arrange?.Invoke(seed);
            var viewModel = new AssociateViewModel(
                seed.Service, new FakeClock(FixedNow), autosaveDelay: seed.Scheduler.Delay, ertConfigurationService: seed.Ert,
                pdfExportService: seed.Export, pdfSavePicker: seed.Picker, clipboardService: seed.Clipboard);
            await viewModel.PendingLoad;
            Assert.Equal(Day1, viewModel.SelectedDate);
            return new Lab(seed) { ViewModel = viewModel };
        }

        public Lab()
        {
        }

        private Lab(Lab other) =>
            (Service, Ert, Scheduler, Export, Picker, Clipboard) = (other.Service, other.Ert, other.Scheduler, other.Export, other.Picker, other.Clipboard);

        /// <summary>Starts Check Online and holds it "in flight" until <see cref="FinishCheckAsync"/>.</summary>
        public Task StartCheck()
        {
            Service.CheckOnlineGate = new TaskCompletionSource<bool>();
            var check = ViewModel.CheckOnlineCommand.ExecuteAsync(null);
            Assert.True(ViewModel.IsCheckingOnline);
            return check;
        }

        public async Task FinishCheckAsync(Task check)
        {
            Service.CheckOnlineGate!.SetResult(true);
            await check;
            await ViewModel.PendingOfficialDataReload;
            Assert.False(ViewModel.IsCheckingOnline);
        }

        public async Task SelectAsync(DateOnly date)
        {
            ViewModel.SelectedDate = date;
            await ViewModel.PendingLoad;
        }

        public async Task AutosaveAsync()
        {
            Scheduler.ElapseLatest();
            await ViewModel.PendingAutosave;
        }

        /// <summary>The header, the loaded Passdown and the last save all belong to <paramref name="date"/>.</summary>
        public void AssertShowing(DateOnly date)
        {
            Assert.Equal(date, ViewModel.SelectedDate);
            Assert.Equal(date, ViewModel.Workspace!.OperatingDate);
            Assert.False(ViewModel.IsLoadingDate);
        }
    }

    private static AssociateDraftPayload Draft(int? attendance = null, int? preSolds = null, string? feature = null) =>
        AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = attendance, PreSolds = preSolds, DailyFeatureText = feature };

    private static AssociateParkHoursView CheckedHours(TimeOnly closing) => new(
        ParkHoursCalculator.Calculate(false, new TimeOnly(11, 0), closing, false, null, null, false, null, null),
        AssociateVerificationInfo.NotCheckedYet, false, new TimeOnly(11, 0), closing);

    // ---------------------------------------------------------------- Check Online, then another date

    [Fact]
    public Task CheckOnlineFinishingAfterADateChange_LeavesTheNewDateOnScreen_AndSavesToTheNewDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l =>
        {
            l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111));
            l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222));
        });
        var check = lab.StartCheck();
        await lab.SelectAsync(Day2);

        await lab.FinishCheckAsync(check);

        lab.AssertShowing(Day2);
        Assert.Equal("2,222", lab.ViewModel.ProjectedAttendanceText);
        lab.ViewModel.PreSoldsText = "77";
        await lab.AutosaveAsync();
        Assert.Equal(Day2, Assert.Single(lab.Service.SaveCalls).OperatingDate);
        Assert.Equal((2222, 77), (lab.Service.StoredDraft(Day2)!.ProjectedAttendance, lab.Service.StoredDraft(Day2)!.PreSolds));
        Assert.Equal((1111, null), (lab.Service.StoredDraft(Day1)!.ProjectedAttendance, lab.Service.StoredDraft(Day1)!.PreSolds));
    });

    [Fact]
    public Task CheckOnlineFinishingAfterADateChange_WithAFreshEditOnTheNewDate_NeverSavesTheOldDatesContentThere() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l =>
        {
            l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111, feature: "Synthetic day one"));
            l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222, feature: "Synthetic day two"));
        });
        var check = lab.StartCheck();
        await lab.SelectAsync(Day2);
        lab.ViewModel.PreSoldsText = "77"; // still waiting for its autosave when the old check lands

        await lab.FinishCheckAsync(check);
        await lab.AutosaveAsync();

        var stored = lab.Service.StoredDraft(Day2)!;
        Assert.Equal((2222, 77, "Synthetic day two"), (stored.ProjectedAttendance, stored.PreSolds, stored.DailyFeatureText));
        Assert.DoesNotContain(lab.Service.SaveCalls, call => call.OperatingDate == Day1);
    });

    [Fact]
    public Task RapidDateChangesDuringCheckOnline_EndOnTheLastDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l =>
        {
            l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111));
            l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222));
            l.Service.SimulateSyncImport(Day3, Draft(attendance: 3333));
        });
        var check = lab.StartCheck();
        lab.ViewModel.NextDayCommand.Execute(null);
        lab.ViewModel.NextDayCommand.Execute(null);
        lab.ViewModel.PreviousDayCommand.Execute(null);
        lab.ViewModel.NextDayCommand.Execute(null);
        await lab.ViewModel.PendingLoad;

        await lab.FinishCheckAsync(check);

        lab.AssertShowing(Day3);
        Assert.Equal("3,333", lab.ViewModel.ProjectedAttendanceText);
        Assert.Empty(lab.Service.SaveCalls);
    });

    [Fact]
    public Task LeavingAndReturningDuringCheckOnline_KeepsWhatWasTypedAndSavedMeanwhile() => UiThreadPump.RunAsync(async () =>
    {
        var composedBeforeTheEdit = FakeAssociatePassdownService.DefaultWorkspace(Day1) with { Draft = Draft(attendance: 1111) };
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111)));
        lab.Service.CheckOnlineResultFactory = date => new AssociateOnlineCheckResult(composedBeforeTheEdit, FakeAssociatePassdownService.SuccessSummary(date));
        var check = lab.StartCheck();
        await lab.SelectAsync(Day2);
        await lab.SelectAsync(Day1);
        lab.ViewModel.PreSoldsText = "77";
        await lab.AutosaveAsync(); // saved, so nothing is pending when the older result arrives

        await lab.FinishCheckAsync(check);

        lab.AssertShowing(Day1);
        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
    });

    [Fact]
    public Task ASupersededCheck_ThenAnotherCheckOnTheNewDate_EachStaysWithItsOwnDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222)));
        var first = lab.StartCheck();
        await lab.SelectAsync(Day2);
        Assert.False(lab.ViewModel.CheckOnlineCommand.CanExecute(null)); // one check at a time, as before
        await lab.FinishCheckAsync(first);
        Assert.Null(lab.ViewModel.RefreshResultMessage); // the first check was not about the date on screen

        lab.Service.OfficialParkHoursAfterCheckFactory = _ => CheckedHours(new TimeOnly(22, 0));
        var second = lab.StartCheck();
        await lab.FinishCheckAsync(second);

        Assert.Equal([Day1, Day2], lab.Service.CheckOnlineCalls);
        lab.AssertShowing(Day2);
        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
        Assert.Equal("2,222", lab.ViewModel.ProjectedAttendanceText);
        Assert.NotNull(lab.ViewModel.RefreshResultMessage);
    });

    [Fact]
    public Task PdfAndCopy_AfterADateChangeDuringCheckOnline_UseTheNewDateAndItsContent() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l =>
        {
            l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111));
            l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222));
        });
        var check = lab.StartCheck();
        await lab.SelectAsync(Day2);
        await lab.FinishCheckAsync(check);
        lab.ViewModel.PreSoldsText = "77";

        await lab.ViewModel.CopyForTeamsCommand.ExecuteAsync(AssociateTeamsCopyKind.OperationsSummary);
        await lab.ViewModel.CreatePdfCommand.ExecuteAsync(null);

        var copied = Assert.Single(lab.Clipboard.Texts);
        Assert.Contains("2,222", copied);
        Assert.Contains("77", copied);
        Assert.DoesNotContain("1,111", copied);
        var pdf = lab.Export.Calls[^1].Workspace;
        Assert.Equal((Day2, 2222, 77), (pdf.OperatingDate, pdf.Draft.ProjectedAttendance, pdf.Draft.PreSolds));
        Assert.Equal("Carowinds-Operations-2026-08-22.pdf", Assert.Single(lab.Picker.Calls).SuggestedFileName);
    });

    [Fact]
    public Task PdfAndCopy_WhileTheNewDateIsStillLoading_NeverUseThePreviousDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111)));
        lab.ViewModel.PreSoldsText = "5";
        var save = new TaskCompletionSource<bool>();
        lab.Service.SaveGates.Enqueue(save);
        lab.ViewModel.SelectedDate = Day2; // Day 1's edit is still being saved; Day 2 is not loaded yet

        await lab.ViewModel.CopyForTeamsCommand.ExecuteAsync(AssociateTeamsCopyKind.OperationsSummary);
        var pdf = lab.ViewModel.CreatePdfCommand.ExecuteAsync(null);
        save.SetResult(true);
        await pdf;
        await lab.ViewModel.PendingLoad;

        Assert.Empty(lab.Clipboard.Texts);
        Assert.DoesNotContain(lab.Picker.Calls, call => call.SuggestedFileName.Contains("2026-08-21", StringComparison.Ordinal));
        lab.AssertShowing(Day2);
        Assert.Equal(5, lab.Service.StoredDraft(Day1)!.PreSolds);
    });

    // ---------------------------------------------------------------- typing during Check Online

    [Fact]
    public Task TypingDuringCheckOnline_KeepsAndSavesTheText_AndStillShowsTheNewOfficialData() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111)));
        var check = lab.StartCheck();
        lab.ViewModel.PreSoldsText = "77";
        lab.ViewModel.OperationalNotesText = "Synthetic note";
        lab.Service.OfficialHours = (new TimeOnly(11, 0), new TimeOnly(22, 0)); // what the check found

        await lab.FinishCheckAsync(check);

        Assert.Equal(("1,111", "77", "Synthetic note"), (lab.ViewModel.ProjectedAttendanceText, lab.ViewModel.PreSoldsText, lab.ViewModel.OperationalNotesText));
        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
        var stored = lab.Service.StoredDraft(Day1)!;
        Assert.Equal((1111, 77), (stored.ProjectedAttendance, stored.PreSolds));
        Assert.Equal(["Synthetic note"], stored.OperationalNotes);
        Assert.Empty(lab.Service.EditorConflicts);
        Assert.Equal(AssociateAutosaveState.Saved, lab.ViewModel.AutosaveState);
    });

    [Fact]
    public Task TypingWhileTheTypedTextIsBeingReloaded_IsKeptToo() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        var check = lab.StartCheck();
        lab.ViewModel.PreSoldsText = "77";
        var load = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        lab.Service.CheckOnlineGate!.SetResult(true);
        lab.ViewModel.DailyFeatureText = "Synthetic feature"; // typed during the very last step
        lab.Service.LoadGate = null;
        load.SetResult(true);
        await check;

        Assert.Equal(("77", "Synthetic feature"), (lab.ViewModel.PreSoldsText, lab.ViewModel.DailyFeatureText));
        Assert.Equal((77, "Synthetic feature"), (lab.Service.StoredDraft(Day1)!.PreSolds, lab.Service.StoredDraft(Day1)!.DailyFeatureText));
    });

    [Fact]
    public Task AnUnfinishedNumberOrTime_TypedDuringCheckOnline_StaysWithItsMessage() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111)));
        var check = lab.StartCheck();
        lab.ViewModel.ProjectedAttendanceText = "12x";
        lab.ViewModel.NorthGateOverrideText = "half past";

        await lab.FinishCheckAsync(check);

        Assert.Equal(("12x", "half past"), (lab.ViewModel.ProjectedAttendanceText, lab.ViewModel.NorthGateOverrideText));
        Assert.NotNull(lab.ViewModel.ProjectedAttendanceError);
        Assert.NotNull(lab.ViewModel.NorthGateOverrideError);
        await lab.SelectAsync(Day2); // another date starts clean
        Assert.True(string.IsNullOrEmpty(lab.ViewModel.ProjectedAttendanceText));
        Assert.Null(lab.ViewModel.ProjectedAttendanceError);
        Assert.Null(lab.ViewModel.NorthGateOverrideError);
        Assert.Equal(1111, lab.Service.StoredDraft(Day1)!.ProjectedAttendance);
    });

    [Fact]
    public Task EarlyRideTimeText_TypedDuringCheckOnline_StaysInItsOpenPanel() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        var editor = lab.ViewModel.EarlyRideTimeEditor;
        await editor.OpenErtEditorCommand.ExecuteAsync(null);
        var check = lab.StartCheck();
        editor.MonthlyErtRidesText = "Synthetic Ride";

        await lab.FinishCheckAsync(check);

        Assert.True(editor.IsErtEditorOpen);
        Assert.True(editor.IsDirty);
        Assert.Equal("Synthetic Ride", editor.MonthlyErtRidesText);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFailedOrCancelledCheck_KeepsTypedText(bool cancelled) => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        lab.Service.CheckOnlineResultFactory = date => cancelled
            ? new AssociateOnlineCheckResult(FakeAssociatePassdownService.DefaultWorkspace(date),
                new RefreshSummary(RefreshJobType.UserForced, FixedNow, FixedNow, 1, 0, 0, Cancelled: 1, Results: []))
            : throw new InvalidOperationException("Synthetic failure");
        var check = lab.StartCheck();
        lab.ViewModel.PreSoldsText = "77";

        await lab.FinishCheckAsync(check);
        await lab.AutosaveAsync();

        Assert.True(lab.ViewModel.RefreshHadFailures);
        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
    });

    [Fact]
    public Task WhenTypedTextCannotBeSaved_TheFinishedCheckLeavesItOnScreen_AndRetrySaveKeepsBoth() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        var check = lab.StartCheck();
        lab.ViewModel.PreSoldsText = "77";
        lab.Service.OfficialHours = (new TimeOnly(11, 0), new TimeOnly(22, 0));
        lab.Service.SaveException = new IOException("Synthetic disk problem");

        await lab.FinishCheckAsync(check);

        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(AssociateAutosaveState.SaveFailed, lab.ViewModel.AutosaveState);

        lab.Service.SaveException = null;
        await lab.ViewModel.RetrySaveCommand.ExecuteAsync(null);
        await lab.ViewModel.PendingOfficialDataReload;

        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing); // the checked data followed the save
    });

    // ---------------------------------------------------------------- Early Ride Time

    [Theory]
    [InlineData("monthly")]
    [InlineData("override")]
    [InlineData("remove")]
    public Task SavingEarlyRideTime_KeepsAJustTypedEdit_AndItsAutosaveStoresIt(string action) => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Ert.SeedOverride(new ErtDateOverride(Day1, ErtConfigurationState.Configured, null, ["Synthetic Coaster"], null, FixedNow)));
        lab.Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
        {
            Draft = lab.Service.StoredDraft(date) ?? AssociateDraftPayload.CreateDefault(),
            EarlyRideTime = lab.Ert.Resolve(date),
        };
        lab.ViewModel.PreSoldsText = "77";

        await RunErtActionAsync(lab, action);

        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Empty(lab.Service.SaveCalls); // Early Ride Time is not part of the draft and still never saves it
        string[] expectedRides = action switch { "override" => ["Synthetic Wheel"], "monthly" => ["Synthetic Coaster"], _ => [] };
        Assert.Equal(expectedRides, lab.ViewModel.Workspace!.EarlyRideTime.Rides);
        await lab.AutosaveAsync();
        Assert.Equal((Day1, 77), (Assert.Single(lab.Service.SaveCalls).OperatingDate, lab.Service.StoredDraft(Day1)!.PreSolds));
        Assert.Equal(expectedRides, lab.ViewModel.Workspace!.EarlyRideTime.Rides); // the autosave does not undo it
    });

    [Fact]
    public Task SavingEarlyRideTime_AfterAFailedAutosave_KeepsEveryUnsavedEditAndTheWarning() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        lab.Service.SaveException = new IOException("Synthetic disk problem");
        lab.ViewModel.PreSoldsText = "77";
        await lab.AutosaveAsync();
        Assert.Equal(AssociateAutosaveState.SaveFailed, lab.ViewModel.AutosaveState);

        await RunErtActionAsync(lab, "monthly");

        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(AssociateAutosaveState.SaveFailed, lab.ViewModel.AutosaveState);
        lab.Service.SaveException = null;
        await lab.ViewModel.RetrySaveCommand.ExecuteAsync(null);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
    });

    [Fact]
    public Task TypingWhileAnEarlyRideTimeSaveIsFinishing_IsKept() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        await lab.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        lab.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        var load = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        var save = lab.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);
        lab.ViewModel.PreSoldsText = "77";
        load.SetResult(true);
        await save;
        await lab.AutosaveAsync();

        Assert.Equal("77", lab.ViewModel.PreSoldsText);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
    });

    [Fact]
    public Task ADateChangeWhileAnEarlyRideTimeSaveIsFinishing_KeepsTheNewDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222)));
        await lab.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        var load = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        var save = lab.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);
        lab.Service.LoadGate = null;
        await lab.SelectAsync(Day2);
        load.SetResult(true);
        await save;

        lab.AssertShowing(Day2);
        Assert.Equal("2,222", lab.ViewModel.ProjectedAttendanceText);
    });

    [Fact]
    public Task NewerOfficialData_ThatWaitedForTheEarlyRideTimeText_IsShownOnceThatIsSaved() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        await lab.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        lab.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        lab.Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with { ParkHours = CheckedHours(new TimeOnly(22, 0)) };
        await lab.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day1));
        Assert.NotEqual(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing); // waits for the unsaved text

        await lab.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);

        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
        Assert.True(lab.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
        Assert.Equal("Synthetic Ride", lab.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText);
        Assert.Empty(lab.Service.SaveCalls);
    });

    [Fact]
    public Task NewerOfficialData_ThatArrivesDuringTheReadAfterAnEarlyRideTimeSave_IsShownToo() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        await lab.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        lab.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        lab.Service.WorkspaceFactory = date =>
        {
            var readBefore = FakeAssociatePassdownService.DefaultWorkspace(date);
            lab.Service.WorkspaceFactory = later => FakeAssociatePassdownService.DefaultWorkspace(later) with { ParkHours = CheckedHours(new TimeOnly(22, 0)) };
            _ = lab.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, date)); // waits: the panel is not clean yet
            return readBefore;
        };

        await lab.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);

        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
        Assert.True(lab.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
    });

    [Theory]
    [InlineData("close")]
    [InlineData("save")]
    public Task PdfAndCopy_UseOfficialDataThatWaitedForThePanel(string action) => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day1, Draft(preSolds: 77)));
        var editor = lab.ViewModel.EarlyRideTimeEditor;
        await editor.OpenErtEditorCommand.ExecuteAsync(null);
        editor.MonthlyErtRidesText = "Synthetic Ride";
        lab.Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
        {
            Draft = lab.Service.StoredDraft(date)!, ParkHours = CheckedHours(new TimeOnly(22, 0)), EarlyRideTime = lab.Ert.Resolve(date),
        };
        await lab.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day1));

        await (action == "close" ? RunAsync(() => editor.CancelErtEditorCommand.Execute(null)) : editor.SaveMonthlyErtCommand.ExecuteAsync(null));
        await lab.ViewModel.PendingOfficialDataReload;
        await lab.ViewModel.CopyForTeamsCommand.ExecuteAsync(AssociateTeamsCopyKind.OperationsSummary);
        await lab.ViewModel.CreatePdfCommand.ExecuteAsync(null);

        var pdf = lab.Export.Calls[^1].Workspace;
        Assert.Equal((Day1, new TimeOnly(22, 0), 77), (pdf.OperatingDate, pdf.ParkHours.OfficialClosing, pdf.Draft.PreSolds));
        Assert.Equal(action == "close" ? [] : ["Synthetic Ride"], pdf.EarlyRideTime.Rides);
        Assert.Contains("10:00", lab.Clipboard.Texts[^1]);
        Assert.Contains("77", lab.Clipboard.Texts[^1]);

        static Task RunAsync(Action act)
        {
            act();
            return Task.CompletedTask;
        }
    });

    [Fact]
    public Task TwoOverlappingEarlyRideTimeReads_ShowTheLaterSave() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        var editor = lab.ViewModel.EarlyRideTimeEditor;
        await editor.OpenErtEditorCommand.ExecuteAsync(null);
        AssociateWorkspace WithRide(string ride) => FakeAssociatePassdownService.DefaultWorkspace(Day1) with
        {
            EarlyRideTime = EffectiveErt.NotConfigured with { Kind = EffectiveErtKind.Configured, Rides = [ride] },
        };
        lab.Service.WorkspaceFactory = _ => WithRide("Synthetic Older");
        var first = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        var older = editor.SaveMonthlyErtCommand.ExecuteAsync(null);
        lab.Service.LoadGate = null;
        lab.Service.WorkspaceFactory = _ => WithRide("Synthetic Newer");
        await editor.SaveOverrideCommand.ExecuteAsync(null);
        lab.Service.WorkspaceFactory = _ => WithRide("Synthetic Older"); // what the first read had seen
        first.SetResult(true);
        await older;

        Assert.Equal(["Synthetic Newer"], lab.ViewModel.Workspace!.EarlyRideTime.Rides);
    });

    [Fact]
    public Task AFailedCheck_ThatFinishesUnderAnotherDate_ShowsNoMessageThere_AndReadsWhatItStored() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        lab.Service.CheckOnlineResultFactory = _ => throw new InvalidOperationException("Synthetic failure");
        var check = lab.StartCheck();
        await lab.SelectAsync(Day2);
        lab.Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with { ParkHours = CheckedHours(new TimeOnly(22, 0)) };

        await lab.FinishCheckAsync(check);

        lab.AssertShowing(Day2);
        Assert.Null(lab.ViewModel.RefreshResultMessage);
        Assert.False(lab.ViewModel.RefreshHadFailures);
        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
    });

    [Fact]
    public Task WhenOnlyShowingACheckResultFails_TheNewerDataIsReadAgain() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        lab.Service.CheckOnlineResultFactory = date => new AssociateOnlineCheckResult(
            FakeAssociatePassdownService.DefaultWorkspace(date), new RefreshSummary(RefreshJobType.UserForced, FixedNow, FixedNow, 1, 1, 0, Cancelled: 0, Results: []));
        var check = lab.StartCheck();
        lab.ViewModel.PreSoldsText = "77"; // so the finished check reads the stored Passdown instead of its own result
        var reads = 0;
        lab.Service.WorkspaceFactory = date => ++reads == 1
            ? throw new IOException("Synthetic read failure")
            : FakeAssociatePassdownService.DefaultWorkspace(date) with { Draft = lab.Service.StoredDraft(date)!, ParkHours = CheckedHours(new TimeOnly(22, 0)) };

        await lab.FinishCheckAsync(check);
        await lab.ViewModel.PendingOfficialDataReload;

        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
        Assert.Equal("77", lab.ViewModel.PreSoldsText);
    });

    [Theory]
    [InlineData("date change")]
    [InlineData("new defaults")]
    public Task OfficialOrEarlyRideTimeData_StoredAfterARunningRead_IsReadAgain(string reader) => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        AssociateWorkspace With(DateOnly date, int closing, string ride) => FakeAssociatePassdownService.DefaultWorkspace(date) with
        {
            ParkHours = CheckedHours(new TimeOnly(closing, 0)),
            EarlyRideTime = EffectiveErt.NotConfigured with { Kind = EffectiveErtKind.Configured, Rides = [ride] },
        };
        lab.Service.WorkspaceFactory = date => With(date, 20, "Synthetic Older");
        var gate = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        var reads = 0;
        Task pending;
        if (reader == "date change")
        {
            lab.ViewModel.SelectedDate = Day2;
            pending = lab.ViewModel.PendingLoad;
        }
        else
        {
            pending = lab.ViewModel.RefreshNewPassdownDefaultsAsync();
        }

        lab.Service.LoadGate = null;
        lab.Service.WorkspaceFactory = date => With(date, 22, "Synthetic Newer");
        await (reader == "date change"
            ? lab.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day2))
            : lab.ViewModel.EarlyRideTimeEditor.SaveOverrideCommand.ExecuteAsync(null));
        lab.Service.WorkspaceFactory = date => ++reads == 1 ? With(date, 20, "Synthetic Older") : With(date, 22, "Synthetic Newer"); // the held read had seen the older data
        gate.SetResult(true);
        await pending;

        Assert.Equal(["Synthetic Newer"], lab.ViewModel.Workspace!.EarlyRideTime.Rides);
        Assert.Equal(new TimeOnly(22, 0), lab.ViewModel.Workspace!.ParkHours.OfficialClosing);
    });

    [Fact]
    public Task ACheckResultReadBeforeAnEarlyRideTimeSave_NeverPutsTheOldValueBack() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        AssociateWorkspace Now(DateOnly date) => FakeAssociatePassdownService.DefaultWorkspace(date) with { EarlyRideTime = lab.Ert.Resolve(date) };
        lab.Service.WorkspaceFactory = Now;
        var readBeforeTheSave = Now(Day1);
        lab.Service.CheckOnlineResultFactory = date => new AssociateOnlineCheckResult(readBeforeTheSave, FakeAssociatePassdownService.SuccessSummary(date));
        var check = lab.StartCheck();
        await RunErtActionAsync(lab, "override");

        await lab.FinishCheckAsync(check);

        Assert.Equal(["Synthetic Wheel"], lab.ViewModel.Workspace!.EarlyRideTime.Rides);
    });

    private static async Task RunErtActionAsync(Lab lab, string action)
    {
        var editor = lab.ViewModel.EarlyRideTimeEditor;
        await editor.OpenErtEditorCommand.ExecuteAsync(null);
        editor.MonthlyErtRidesText = "Synthetic Ride";
        editor.OverrideRidesText = "Synthetic Wheel";
        await (action switch
        {
            "monthly" => editor.SaveMonthlyErtCommand,
            "override" => editor.SaveOverrideCommand,
            _ => editor.RemoveOverrideCommand,
        }).ExecuteAsync(null);
        Assert.True(editor.IsErtEditorOpen);
    }

    // ---------------------------------------------------------------- typing and rapid changes while a date loads

    [Fact]
    public Task TextTypedWhileTheNextDateIsLoading_IsSavedToTheDateItsFieldsBelongTo() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l =>
        {
            l.Service.SimulateSyncImport(Day1, Draft(attendance: 1111));
            l.Service.SimulateSyncImport(Day2, Draft(attendance: 2222));
        });
        var load = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        lab.ViewModel.SelectedDate = Day2;
        lab.ViewModel.PreSoldsText = "77"; // Day 1's fields are still the ones on screen
        load.SetResult(true);
        await lab.ViewModel.PendingLoad;
        await lab.AutosaveAsync();

        lab.AssertShowing(Day2);
        Assert.Equal((1111, 77), (lab.Service.StoredDraft(Day1)!.ProjectedAttendance, lab.Service.StoredDraft(Day1)!.PreSolds));
        Assert.Equal((2222, null), (lab.Service.StoredDraft(Day2)!.ProjectedAttendance, lab.Service.StoredDraft(Day2)!.PreSolds));
    });

    [Fact]
    public Task ADateChangeOvertakenByANewerOne_NeverLoadsOverIt() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day3, Draft(attendance: 3333)));
        lab.ViewModel.PreSoldsText = "77";
        var save = new TaskCompletionSource<bool>();
        lab.Service.SaveGates.Enqueue(save);
        lab.ViewModel.SelectedDate = Day2; // waits for Day 1's save
        var second = lab.ViewModel.PendingLoad;
        lab.ViewModel.SelectedDate = Day3;
        save.SetResult(true);
        await second;
        await lab.ViewModel.PendingLoad;

        lab.AssertShowing(Day3);
        Assert.Equal("3,333", lab.ViewModel.ProjectedAttendanceText);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
        Assert.All(lab.Service.SaveCalls, call => Assert.Equal(Day1, call.OperatingDate));
    });

    /// <summary>
    /// The same in one exact order, the one that showed the older date under the newer one: the newer date is chosen after
    /// Day 1 is saved and before the waiting change to Day 2 goes on.
    /// </summary>
    [Fact]
    public Task ADateChangeOvertakenJustBeforeItsLoad_NeverLoadsOverTheNewerOne() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync(l => l.Service.SimulateSyncImport(Day3, Draft(attendance: 3333)));
        lab.ViewModel.PreSoldsText = "77";
        var save = new TaskCompletionSource<bool>();
        lab.Service.SaveGates.Enqueue(save);
        lab.ViewModel.SelectedDate = Day2;
        var second = lab.ViewModel.PendingLoad;
        var overtaken = false;
        lab.ViewModel.PropertyChanged += (_, e) =>
        {
            if (!overtaken && e.PropertyName == nameof(AssociateViewModel.AutosaveState) && lab.ViewModel.AutosaveState == AssociateAutosaveState.Saved)
            {
                overtaken = true;
                lab.ViewModel.SelectedDate = Day3;
            }
        };
        save.SetResult(true);
        await second;
        await lab.ViewModel.PendingLoad;

        Assert.True(overtaken);
        lab.AssertShowing(Day3);
        Assert.Equal("3,333", lab.ViewModel.ProjectedAttendanceText);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
        Assert.All(lab.Service.SaveCalls, call => Assert.Equal(Day1, call.OperatingDate));
    });

    [Fact]
    public Task TextTypedWhileADateFailsToLoad_IsStillSavedToItsOwnDate() => UiThreadPump.RunAsync(async () =>
    {
        var lab = await Lab.OpenAsync();
        var load = lab.Service.LoadGate = new TaskCompletionSource<bool>();
        lab.ViewModel.SelectedDate = Day2;
        lab.ViewModel.PreSoldsText = "77";
        load.SetException(new IOException("Synthetic read problem"));
        await lab.ViewModel.PendingLoad;

        Assert.NotNull(lab.ViewModel.LoadErrorMessage);
        Assert.Null(lab.ViewModel.Workspace);
        Assert.Equal(77, lab.Service.StoredDraft(Day1)!.PreSolds);
        Assert.Null(lab.Service.StoredDraft(Day2));
    });
}
