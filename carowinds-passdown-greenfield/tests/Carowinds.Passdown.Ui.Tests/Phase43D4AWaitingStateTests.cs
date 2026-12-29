using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4A: the synchronization screen never keeps saying that it is working once a step is over, however it ended, and a step that
/// only looks can be left. The workflow is the test's own; nothing sleeps. Synthetic data only.
/// </summary>
public sealed class Phase43D4AWaitingStateTests
{
    private const string Folder = "/synthetic/sync";

    // ----- Regressions: each of these failed before the correction -----

    [Theory]
    [InlineData("Compare")]
    [InlineData("Confirm")]
    [InlineData("Finish")]
    [InlineData("Backups")]
    [InlineData("Restore")]
    [InlineData("FinishRestore")]
    [InlineData("Review")]
    [InlineData("Combine")]
    public Task An_unexpected_error_in_any_step_is_said_and_can_be_checked_again(string step) => UiThreadPump.RunAsync(async () =>
    {
        var workflow = new Workflow();
        var screen = await AtAsync(workflow, step);
        workflow.Error = new InvalidOperationException("synthetic");
        await RunAsync(screen, step);
        Assert.Equal(PlacementSyncStage.Problem, screen.Stage);
        Assert.False(string.IsNullOrWhiteSpace(screen.ProblemText));
        Assert.True(screen.CancelCommand.CanExecute(null));

        workflow.Error = null;
        await screen.LoadCommand.ExecuteAsync(null);
        Assert.NotEqual(PlacementSyncStage.Problem, screen.Stage);
        Assert.False(screen.IsWorking);
    });

    [Fact]
    public Task A_comparison_that_takes_long_can_be_left_and_what_comes_back_later_is_ignored() => UiThreadPump.RunAsync(async () =>
    {
        var workflow = new Workflow { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var screen = new PlacementSyncViewModel(workflow, Folder);
        var closed = 0;
        screen.Closed += (_, _) => closed++;
        var opening = screen.OpenAsync(PlacementSyncOpening.Setup);
        Assert.True(screen.IsWorking);
        Assert.True(screen.CancelCommand.CanExecute(null));
        screen.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        workflow.Gate.SetResult();
        await opening;
        Assert.Equal(1, closed);
        Assert.False(screen.IsPreview);
        Assert.Equal(1, workflow.Calls.Count(c => c == "Look"));
        Assert.DoesNotContain("Compare", workflow.Calls);
    });

    [Fact]
    public Task A_step_that_changes_something_cannot_be_left_or_started_twice() => UiThreadPump.RunAsync(async () =>
    {
        var workflow = new Workflow();
        var screen = await AtAsync(workflow, "Confirm");
        workflow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirming = screen.ConfirmCommand.ExecuteAsync(null);
        Assert.False(screen.CancelCommand.CanExecute(null));
        Assert.False(screen.CanLeaveWork);
        Assert.False(screen.ConfirmCommand.CanExecute(null));
        screen.LeaveCommand.Execute(null);
        Assert.True(screen.IsWorking);
        workflow.Gate.SetResult();
        await confirming;
        Assert.True(screen.IsConnected);
        Assert.Equal(1, workflow.Calls.Count(c => c == "Confirm"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_choice_that_could_not_be_saved_is_never_shown_as_connected(bool isFinishing) => UiThreadPump.RunAsync(async () =>
    {
        var workflow = new Workflow();
        var step = isFinishing ? "Finish" : "Confirm";
        var screen = await AtAsync(workflow, step);
        workflow.Status = PlacementSyncStatus.SettingNotSaved;
        await RunAsync(screen, step);
        Assert.Equal(PlacementSyncStage.Problem, screen.Stage);
        Assert.Equal("Placement Sync isn't on", screen.ProblemTitle);
    });

    [Fact]
    public Task Settings_says_that_the_choice_was_not_saved_instead_of_opening_the_comparison() => UiThreadPump.RunAsync(async () =>
    {
        var store = new Store { Current = new PlacementSyncSettings(false, Folder), Fails = true };
        var workflow = new Workflow { IsConfirmed = true };
        var coordinator = new PlacementSyncCoordinator(workflow, store, new Recovery(), new PlacementLocalChanges(), new PlacementOpenEntries(), new Clock(), delay: (_, stop) => Task.Delay(Timeout.Infinite, stop));
        var settings = new PlacementSyncSettingsViewModel(coordinator, new FakeSyncFolderPicker(), new ImmediateUiDispatcher());
        await coordinator.StartAsync();
        settings.IsEnabled = true;
        await settings.PendingAction;
        Assert.False(settings.IsEnabled);
        Assert.Null(settings.Screen);
        Assert.Contains("couldn't be saved", settings.Message, StringComparison.Ordinal);
        Assert.False(settings.IsBusy);

        store.Fails = false;
        settings.IsEnabled = true;
        await settings.PendingAction;
        Assert.True(settings.IsEnabled);
        Assert.Null(settings.Message);

        // Off, and the disk fails again: off is what the switch shows, and the doubt is said.
        store.Fails = true;
        settings.IsEnabled = false;
        await settings.PendingAction;
        Assert.False(settings.IsEnabled);
        Assert.Equal("Disabled", settings.Status.Text);
        Assert.Contains("may be on again after a restart", settings.Status.Detail, StringComparison.Ordinal);
        await coordinator.StopAsync(TimeSpan.Zero);
    });

    private static async Task<PlacementSyncViewModel> AtAsync(Workflow workflow, string step)
    {
        workflow.IsConfirmed = step is "Finish" or "Review" or "Combine" or "Backups" or "Restore";
        workflow.Unfinished = step switch
        {
            "Finish" => PlacementSyncUnfinished.FirstSync,
            "FinishRestore" => PlacementSyncUnfinished.Restore,
            _ => PlacementSyncUnfinished.None,
        };
        var screen = new PlacementSyncViewModel(workflow, Folder);
        await screen.OpenAsync(PlacementSyncOpening.Setup);
        if (step == "Restore")
        {
            await screen.ShowBackupsCommand.ExecuteAsync(null);
            screen.ChooseBackupCommand.Execute(screen.Backups[0]);
        }
        else if (step == "Combine")
        {
            screen.ReviewCombineCommand.Execute(screen.SamePlaces[0]);
            screen.CombineCandidate!.IsOne = true;
        }

        return screen;
    }

    private static Task RunAsync(PlacementSyncViewModel screen, string step) => step switch
    {
        "Compare" => screen.LoadCommand.ExecuteAsync(null),
        "Confirm" => screen.ConfirmCommand.ExecuteAsync(null),
        "Finish" => screen.FinishCommand.ExecuteAsync(null),
        "Backups" => screen.ShowBackupsCommand.ExecuteAsync(null),
        "Restore" => screen.RestoreCommand.ExecuteAsync(null),
        "FinishRestore" => screen.FinishRestoreCommand.ExecuteAsync(null),
        "Review" => screen.ReviewCommand.ExecuteAsync(null),
        _ => screen.SaveCombineCommand.ExecuteAsync(null),
    };

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class Recovery : IPlacementRestoreRecovery
    {
        public PlacementRestoreState Check() => PlacementRestoreState.None;

        public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Store : IPlacementSyncSettingsStore
    {
        public PlacementSyncSettings Current { get; set; } = PlacementSyncSettings.Off;

        public bool Fails { get; set; }

        public Task<PlacementSyncSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(PlacementSyncSettings settings, CancellationToken cancellationToken = default)
        {
            Current = Fails ? throw new IOException("synthetic") : settings;
            return Task.CompletedTask;
        }
    }

    private sealed class Workflow : IPlacementSyncWorkflow
    {
        private static readonly PlacementSyncLabels Labels = PlacementSyncLabels.From(new PlacementSyncRecords(), "0123456789ab", []);

        public List<string> Calls { get; } = [];

        public Exception? Error { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public bool IsConfirmed { get; set; }

        public PlacementSyncUnfinished Unfinished { get; set; }

        public PlacementSyncStatus Status { get; set; } = PlacementSyncStatus.Completed;

        private static readonly PlacementSyncPlaceHistory Place = new("a", "Synthetic Gate", false, [], 0, 0, null, null, false, 0);

        private static readonly PlacementSyncPlaceMerge Merge = new("t", Place, Place with { Id = "b" }, Place, 0, 0, []);

        private async Task<T> AnswerAsync<T>(string call, Func<T> answer)
        {
            lock (Calls)
            {
                Calls.Add(call);
            }

            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return Error is null ? answer() : throw Error;
        }

        public Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default) => AnswerAsync("Look", () => new PlacementSyncSituation(
            PlacementSyncStatus.Completed, new PlacementSyncDestination(IsConfirmed ? PlacementSyncDestinationStatus.Confirmed : PlacementSyncDestinationStatus.Empty, Guid.Empty, folder), IsConfirmed, Unfinished, 1));

        public Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default) => AnswerAsync("Compare", () =>
            new PlacementSyncPreview(PlacementSyncStatus.Completed, new PlacementSyncDestination(PlacementSyncDestinationStatus.Empty, null, folder),
                new PlacementSyncComparison("t", 0, 0, 0, 0, 0, 0, [], [], []) { Labels = Labels }));

        public Task<PlacementSyncConfirmResult> ConfirmAsync(
            PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default) =>
            AnswerAsync("Confirm", () => new PlacementSyncConfirmResult(Status, new PlacementSyncPassResult(PlacementSyncStatus.Completed), "backup"));

        public Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default) => AnswerAsync("Finish", () => new PlacementSyncPassResult(Status));

        public Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default) => AnswerAsync<PlacementSyncReview?>("Review", () => new PlacementSyncReview([], Labels, [Merge]));

        public Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default) => AnswerAsync("Shown", () => true);

        public Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default) => AnswerAsync("Combine", () => new PlacementSyncConfirmResult(PlacementSyncStatus.Completed));

        public Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default) =>
            AnswerAsync<IReadOnlyList<PlacementSyncBackup>>("List", () => [new PlacementSyncBackup("20261220-100000-00000000", 1, DateTimeOffset.UnixEpoch, PlacementBackupReason.FirstSync, 1, 1, 1, true, false)]);

        public Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default) => AnswerAsync("Restore", () => PlacementRestoreStatus.Restored);

        public Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default) => AnswerAsync("FinishRestore", () => PlacementRestoreStatus.Restored);

        public Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default) => AnswerAsync("HasNoUsableBackup", () => false);

        public Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default) => AnswerAsync("CheckCurrent", () => new PlacementCurrentData(PlacementCurrentDataStatus.Ready, "t"));

        public Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default) => AnswerAsync("KeepCurrent", () => PlacementRestoreStatus.CurrentKept);
    }
}
