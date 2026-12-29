using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Tests.TestSupport;

namespace Carowinds.Passdown.Application.Tests.PersonalSync;

/// <summary>
/// Phase 16F §33: coordinator scheduling behavior — startup trigger, debounce/coalescing, overlap
/// protection, retry/backoff, manual bypass, periodic safety sync, status classification, and clean
/// shutdown. Uses <see cref="ManualDelayScheduler"/> so every timing assertion is deterministic (§32) —
/// no test here sleeps for a real interval.
/// </summary>
public class PersonalSyncCoordinatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 6, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Periodic = TimeSpan.FromMinutes(5);

    private static PersonalSyncCoordinator CreateCoordinator(
        FakePersonalSyncService syncService,
        FakePersonalSyncConflictResolutionService? conflictService = null,
        FakeClock? clock = null,
        ManualDelayScheduler? scheduler = null,
        IReadOnlyList<TimeSpan>? backoff = null,
        TimeSpan? closingLimit = null) =>
        new(
            syncService,
            conflictService ?? new FakePersonalSyncConflictResolutionService(),
            clock ?? new FakeClock(Now),
            logger: null,
            debounceInterval: Debounce,
            periodicInterval: Periodic,
            backoffSchedule: backoff,
            delayAsync: (scheduler ?? new ManualDelayScheduler()).Delay,
            closingLimit: closingLimit);

    private static SyncConflictSummary MakeConflictSummary(SyncEntityType type) => new(
        type, "id", "Label", IsRemoteDeletion: false, IsLocalDeletion: false,
        Guid.NewGuid(), 1, Now, Now, HasNewerRemoteActivity: false);

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Condition was not met within the timeout.");
            }

            await Task.Delay(5);
        }
    }

    // A. Startup triggers one sync.
    [Fact]
    public void Start_TriggersExactlyOneStartupSyncPass()
    {
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService);

        coordinator.Start();

        Assert.Equal(1, syncService.RunCallCount);
    }

    [Fact]
    public void RequestSync_BeforeStart_IsANoOp()
    {
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService);

        coordinator.RequestSync(SyncTriggerReason.LocalChange);

        Assert.Equal(0, syncService.RunCallCount);
    }

    [Fact]
    public void Start_CalledTwice_OnlyTriggersOneStartupPass()
    {
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService);

        coordinator.Start();
        coordinator.Start();

        Assert.Equal(1, syncService.RunCallCount);
    }

    // B. Multiple quick local changes coalesce.
    [Fact]
    public async Task MultipleQuickLocalChanges_CoalesceIntoOneDebouncedPass()
    {
        var syncService = new FakePersonalSyncService();
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start();
        Assert.Equal(1, syncService.RunCallCount); // startup

        coordinator.RequestSync(SyncTriggerReason.LocalChange);
        coordinator.RequestSync(SyncTriggerReason.LocalChange);
        coordinator.RequestSync(SyncTriggerReason.LocalChange);

        Assert.True(scheduler.Elapse(Debounce));
        await WaitForAsync(() => syncService.RunCallCount == 2);

        await Task.Delay(20); // give any (incorrect) extra coalesced run a chance to appear.
        Assert.Equal(2, syncService.RunCallCount); // startup + exactly one coalesced pass, not three.
    }

    // C. Local change during an active sync produces exactly one follow-up.
    [Fact]
    public async Task LocalChangeDuringActiveSync_ProducesExactlyOneFollowUpPass_NeverParallel()
    {
        var syncService = new FakePersonalSyncService { HoldRuns = true };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);

        coordinator.Start(); // startup pass begins and blocks inside RunAsync.
        Assert.Equal(1, syncService.RunCallCount);

        coordinator.RequestSync(SyncTriggerReason.LocalChange);
        scheduler.Elapse(Debounce); // debounce elapses while the first pass is still running -> marks a follow-up pending.
        coordinator.RequestSync(SyncTriggerReason.LocalChange); // a second edit before the follow-up starts -> still just one follow-up.
        scheduler.Elapse(Debounce);

        Assert.Equal(1, syncService.RunCallCount); // no parallel run.

        syncService.ReleaseNextRun(); // let the first (startup) pass finish -> the one follow-up starts immediately.
        await WaitForAsync(() => syncService.RunCallCount == 2);
        Assert.Equal(2, syncService.RunCallCount);

        syncService.ReleaseNextRun(); // let the follow-up finish.
        await Task.Delay(20); // give any (incorrect) extra chained run a chance to appear.
        Assert.Equal(2, syncService.RunCallCount); // still exactly one follow-up — not five.
    }

    // D. Successful sync clears pending -> UpToDate, and records LastSuccessfulSyncUtc.
    [Fact]
    public void CleanSuccess_SetsUpToDate_AndRecordsLastSuccessfulSync()
    {
        var syncService = new FakePersonalSyncService();
        var clock = new FakeClock(Now);
        var coordinator = CreateCoordinator(syncService, clock: clock);

        coordinator.Start();

        var status = coordinator.CurrentStatus;
        Assert.Equal(PersonalSyncAutomationState.UpToDate, status.State);
        Assert.Equal(Now, status.LastSuccessfulSyncUtc);
        Assert.False(status.HasPendingChanges);
        Assert.False(status.IsSyncRunning);
    }

    // E/F. Unavailable folder schedules a retry; backoff increases and caps at the schedule's last step.
    [Fact]
    public async Task FolderUnavailable_SchedulesRetry_WithIncreasingBackoff_CappedAtScheduleEnd()
    {
        IReadOnlyList<TimeSpan> backoff = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)];
        var syncService = new FakePersonalSyncService
        {
            NextResult = new PersonalSyncResult(PersonalSyncOutcome.FolderUnavailable, 0, 0, 0, 0, 0, 0, "unavailable"),
        };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler, backoff: backoff);

        coordinator.Start(); // startup pass fails -> schedules retry #1 (15s).
        Assert.Equal(PersonalSyncAutomationState.Offline, coordinator.CurrentStatus.State);
        Assert.Equal(1, coordinator.CurrentStatus.RetryAttempt);
        Assert.True(coordinator.CurrentStatus.HasPendingChanges);

        Assert.True(scheduler.Elapse(TimeSpan.FromSeconds(15))); // retry #1 -> schedules retry #2 (30s).
        await WaitForAsync(() => coordinator.CurrentStatus.RetryAttempt == 2); // published only after the pass ended; the count alone is too early
        Assert.Equal(2, syncService.RunCallCount);

        Assert.True(scheduler.Elapse(TimeSpan.FromSeconds(30))); // retry #2 -> schedules retry #3 (1min).
        await WaitForAsync(() => coordinator.CurrentStatus.RetryAttempt == 3);
        Assert.Equal(3, syncService.RunCallCount);

        Assert.True(scheduler.Elapse(TimeSpan.FromMinutes(1))); // retry #3 -> attempt 4, capped at the schedule's last (1min) step.
        await WaitForAsync(() => coordinator.CurrentStatus.RetryAttempt == 4);
        Assert.Equal(4, syncService.RunCallCount);

        Assert.True(scheduler.Elapse(TimeSpan.FromMinutes(1))); // still capped at 1min, not growing further.
        await WaitForAsync(() => syncService.RunCallCount == 5);
    }

    // G. Success resets backoff.
    [Fact]
    public async Task SuccessAfterTransientFailures_ResetsBackoffToTheFirstStep()
    {
        IReadOnlyList<TimeSpan> backoff = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
        var syncService = new FakePersonalSyncService
        {
            NextResult = new PersonalSyncResult(PersonalSyncOutcome.FolderUnavailable, 0, 0, 0, 0, 0, 0, "unavailable"),
        };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler, backoff: backoff);

        coordinator.Start(); // fails -> retry #1 scheduled (15s).
        Assert.Equal(1, coordinator.CurrentStatus.RetryAttempt);

        syncService.NextResult = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null);
        Assert.True(scheduler.Elapse(TimeSpan.FromSeconds(15))); // retry #1 now succeeds.
        await WaitForAsync(() => coordinator.CurrentStatus.State == PersonalSyncAutomationState.UpToDate);

        Assert.Equal(0, coordinator.CurrentStatus.RetryAttempt);

        // A later failure starts back at the first backoff step, not continuing from attempt #2.
        syncService.NextResult = new PersonalSyncResult(PersonalSyncOutcome.FolderUnavailable, 0, 0, 0, 0, 0, 0, "unavailable");
        await coordinator.SyncNowAsync(); // Manual pass to observe the fresh failure synchronously.

        Assert.Equal(1, coordinator.CurrentStatus.RetryAttempt);
    }

    // A folder without its identity: OneDrive may still be loading it, so it is looked at again without the user.
    [Fact]
    public async Task Paused_IsLookedAtAgain_AndGoesOnByItself()
    {
        var syncService = new FakePersonalSyncService { NextResult = PersonalSyncResult.NotReady(PersonalSyncStatus.Paused, "paused") };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler, backoff: [TimeSpan.FromSeconds(15)]);

        coordinator.Start();
        Assert.Equal((PersonalSyncAutomationState.Paused, true), (coordinator.CurrentStatus.State, coordinator.CurrentStatus.HasPendingChanges));

        syncService.NextResult = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null);
        Assert.True(scheduler.Elapse(TimeSpan.FromSeconds(15)));
        await WaitForAsync(() => coordinator.CurrentStatus.State == PersonalSyncAutomationState.UpToDate);
    }

    // I. Manual Sync Now bypasses debounce.
    [Fact]
    public async Task SyncNowAsync_BypassesDebounce_AndReturnsAFreshResultImmediately()
    {
        var syncService = new FakePersonalSyncService();
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start();
        Assert.Equal(1, syncService.RunCallCount); // startup

        coordinator.RequestSync(SyncTriggerReason.LocalChange); // would otherwise wait out the debounce.

        var result = await coordinator.SyncNowAsync();

        Assert.Equal(2, syncService.RunCallCount); // ran immediately, not after 5s.
        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task SyncNowAsync_WhileAPassIsActive_WaitsThenRunsOneFreshPass_NeverInParallel()
    {
        var syncService = new FakePersonalSyncService { HoldRuns = true };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start(); // startup pass begins, blocked.
        Assert.Equal(1, syncService.RunCallCount);

        var manualTask = coordinator.SyncNowAsync();
        await Task.Delay(20);
        Assert.Equal(1, syncService.RunCallCount); // still waiting on the active pass — never parallel.

        syncService.ReleaseNextRun(); // startup pass finishes.
        await WaitForAsync(() => syncService.RunCallCount == 2);
        syncService.ReleaseNextRun(); // manual's own fresh pass finishes.

        var result = await manualTask;
        Assert.Equal(2, syncService.RunCallCount);
        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
    }

    // Periodic safety sync.
    [Fact]
    public async Task PeriodicIntervalElapsing_TriggersAnAdditionalPass_AndReArmsItself()
    {
        var syncService = new FakePersonalSyncService();
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start();
        Assert.Equal(1, syncService.RunCallCount);

        Assert.True(scheduler.Elapse(Periodic));
        await WaitForAsync(() => syncService.RunCallCount == 2);

        // Re-armed for the next interval. The loop re-arms asynchronously after pass #2 completes, so
        // wait for the new delay to exist rather than asserting it already does (Phase 18B: this
        // assertion raced the loop and failed ~40% of isolated runs on the 18A baseline).
        await WaitForAsync(() => scheduler.Elapse(Periodic));
        await WaitForAsync(() => syncService.RunCallCount == 3);
    }

    // StopAsync cancels the periodic loop and any pending debounce/retry.
    [Fact]
    public async Task StopAsync_CancelsThePeriodicLoop_NoFurtherAutomaticPassesRun()
    {
        var syncService = new FakePersonalSyncService();
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start();
        Assert.Equal(1, syncService.RunCallCount);

        await coordinator.StopAsync();

        Assert.False(scheduler.Elapse(Periodic)); // nothing left pending to elapse.
        Assert.Equal(1, syncService.RunCallCount);
    }

    [Fact]
    public async Task StopAsync_CancelsAPendingDebouncedLocalChange()
    {
        var syncService = new FakePersonalSyncService();
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler);
        coordinator.Start();
        coordinator.RequestSync(SyncTriggerReason.LocalChange);

        await coordinator.StopAsync();

        Assert.False(scheduler.Elapse(Debounce));
        Assert.Equal(1, syncService.RunCallCount); // only the startup pass ever ran.
    }

    /// <summary>Phase 43S2: whatever started the pass, stopping has a limit (43S1: a timer's pass was waited for without one, others not at all).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAsync_WaitsForAnyRunningPass_ButNoLongerThanTheLimit(bool isPeriodic)
    {
        var syncService = new FakePersonalSyncService { HoldRuns = !isPeriodic };
        var scheduler = new ManualDelayScheduler();
        var coordinator = CreateCoordinator(syncService, scheduler: scheduler, closingLimit: TimeSpan.FromMilliseconds(150));
        coordinator.Start();
        if (isPeriodic)
        {
            syncService.HoldRuns = true;
            await WaitForAsync(() => scheduler.Elapse(Periodic));
            await WaitForAsync(() => syncService.RunCallCount == 2);
        }

        var passes = syncService.RunCallCount;
        coordinator.RequestSync(SyncTriggerReason.Periodic); // asks for one more after this one

        var stop = coordinator.StopAsync();
        Assert.False(stop.IsCompleted);
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(coordinator.CurrentStatus.IsSyncRunning); // left behind

        syncService.NextResult = new PersonalSyncResult(PersonalSyncOutcome.FolderUnavailable, 0, 0, 0, 0, 0, 0, null);
        syncService.ReleaseNextRun();
        await WaitForAsync(() => !coordinator.CurrentStatus.IsSyncRunning);
        coordinator.RequestSync(SyncTriggerReason.Periodic);
        Assert.Equal(passes, syncService.RunCallCount); // neither the follow-up, nor a retry, nor a new request
        Assert.False(scheduler.Elapse(PersonalSyncCoordinator.DefaultBackoffSchedule[0]));
    }

    [Fact]
    public async Task StopAsync_CancelsTheRunningPass_AndEndsAtOnceWhenItReacts()
    {
        var syncService = new CancellablePass();
        var coordinator = new PersonalSyncCoordinator(syncService, new FakePersonalSyncConflictResolutionService(), new FakeClock(Now), closingLimit: TimeSpan.FromMinutes(1));
        coordinator.Start();
        var manual = coordinator.SyncNowAsync(); // waits for the startup pass

        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PersonalSyncOutcome.AlreadyRunning, (await manual.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        Assert.False(coordinator.CurrentStatus.IsSyncRunning);
    }

    /// <summary>Stage 3A: the check of the History files hears of the end only when the next sync could already begin, and as often as of the start.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFolderCheck_IsToldAfterTheSyncLetGo(bool throws)
    {
        IPersonalSyncService syncService = throws ? new FailingPass() : new FakePersonalSyncService();
        var check = new RecordingFolderCheck();
        var coordinator = new PersonalSyncCoordinator(syncService, new FakePersonalSyncConflictResolutionService(), new FakeClock(Now), delayAsync: new ManualDelayScheduler().Delay, historyFolderCheck: check);
        Task<PersonalSyncResult>? next = null;
        check.AtFirstEnd = () => next = coordinator.SyncNowAsync(); // only possible when nothing is held any more
        coordinator.Start();
        await next!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((2, 2), (check.Started, check.Ended.Count));
        Assert.Equal(!throws, check.Ended.All(outcome => outcome == PersonalSyncOutcome.Completed));
        Assert.False(check.IsStopped);
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(check.IsStopped);

        // An update was postponed: everything goes on, and a sync runs at once.
        coordinator.Start();
        Assert.False(check.IsStopped);
        Assert.Equal((3, 3), (check.Started, check.Ended.Count));
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ACancelledSync_TellsTheFolderCheckThatItEnded_WithoutAResult()
    {
        var check = new RecordingFolderCheck();
        var coordinator = new PersonalSyncCoordinator(new CancellablePass(), new FakePersonalSyncConflictResolutionService(), new FakeClock(Now), historyFolderCheck: check);
        coordinator.Start();
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForAsync(() => check.Ended.Count == 1);
        Assert.Equal((1, (PersonalSyncOutcome?)null), (check.Started, check.Ended[0]));
    }

    /// <summary>Stopped for an update that was then postponed, while a pass was stuck in the folder: the sync of the new start is not lost.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStartWhileTheStoppedPassStillRuns_IsFollowedByASync(bool endsAsCancelled)
    {
        var pass = new StuckPass(endsAsCancelled);
        var coordinator = new PersonalSyncCoordinator(pass, new FakePersonalSyncConflictResolutionService(), new FakeClock(Now), delayAsync: new ManualDelayScheduler().Delay, closingLimit: TimeSpan.FromMilliseconds(20));
        coordinator.Start();
        await WaitForAsync(() => pass.Runs == 1);
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        coordinator.Start();
        pass.Release.SetResult();
        await WaitForAsync(() => pass.Runs == 2);
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class StuckPass(bool endsAsCancelled) : IPersonalSyncService
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Runs { get; private set; }

        public async Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default)
        {
            Runs++;
            await Release.Task;
            if (endsAsCancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return PersonalSyncResult.AlreadyRunning();
        }
    }

    private sealed class FailingPass : IPersonalSyncService
    {
        public Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Synthetic");
    }

    private sealed class RecordingFolderCheck : IHistoryFolderCheckService
    {
        public event EventHandler? Changed { add { } remove { } }

        public int Started { get; private set; }

        public List<PersonalSyncOutcome?> Ended { get; } = [];

        public bool IsStopped { get; private set; }

        public Action? AtFirstEnd { get; set; }

        public Task<HistoryFolderReport> GetReportAsync(CancellationToken cancellationToken = default) => Task.FromResult(new HistoryFolderReport(HistoryFolderCheckState.NotCheckedYet));

        public Task CheckNowAsync() => Task.CompletedTask;

        public Task CheckAfterRepairAsync() => Task.CompletedTask;

        public void SyncStarting() => Started++;

        public void SyncEnded(PersonalSyncOutcome? outcome)
        {
            Ended.Add(outcome);
            var first = AtFirstEnd;
            AtFirstEnd = null;
            first?.Invoke();
        }

        public void Stop() => IsStopped = true;

        public void Start() => IsStopped = false;
    }

    private sealed class CancellablePass : IPersonalSyncService
    {
        public async Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    /// <summary>Phase 43S2: a change that could not go out is never shown as up to date.</summary>
    [Fact]
    public void CompletedWithChangesHeldBack_IsPending_AndTriesAgain()
    {
        var syncService = new FakePersonalSyncService { NextResult = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 1, 0, 1, 0, null) { HeldBackFiles = ["drafts/2026-09-09.json"] } };
        var coordinator = CreateCoordinator(syncService);
        coordinator.Start();

        Assert.Equal(PersonalSyncAutomationState.Pending, coordinator.CurrentStatus.State);
        Assert.Equal(1, coordinator.CurrentStatus.RetryAttempt);
        Assert.Contains("drafts/2026-09-09.json", coordinator.CurrentStatus.LastErrorMessage, StringComparison.Ordinal);
        Assert.Contains("newer version", coordinator.CurrentStatus.LastErrorMessage, StringComparison.Ordinal);
    }

    // Status classification.
    [Fact]
    public void CompletedWithMutableConflicts_SetsConflictAttentionState()
    {
        var conflictService = new FakePersonalSyncConflictResolutionService
        {
            NextConflicts = [MakeConflictSummary(SyncEntityType.AssociateDraft)],
        };
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService, conflictService);

        coordinator.Start();

        var status = coordinator.CurrentStatus;
        Assert.Equal(PersonalSyncAutomationState.ConflictAttention, status.State);
        Assert.Equal(1, status.ConflictCount);
        Assert.Equal(0, status.HistoryConflictCount);
    }

    /// <summary>A finalized conflict can wait for a long time. Something that couldn't be stored beside it must not wait with it.</summary>
    [Theory]
    [InlineData(SyncEntityType.FinalizedPassdown, PersonalSyncAutomationState.HistoryConflictAttention)]
    [InlineData(SyncEntityType.AssociateDraft, PersonalSyncAutomationState.ConflictAttention)]
    public void AFailureBesideAConflict_IsTriedAgainSoon(SyncEntityType waiting, PersonalSyncAutomationState state)
    {
        var syncService = new FakePersonalSyncService { NextResult = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 1, null) };
        var coordinator = CreateCoordinator(syncService, new FakePersonalSyncConflictResolutionService { NextConflicts = [MakeConflictSummary(waiting)] });

        coordinator.Start();

        Assert.Equal((state, 1), (coordinator.CurrentStatus.State, coordinator.CurrentStatus.RetryAttempt));
        Assert.NotNull(coordinator.CurrentStatus.LastErrorMessage);
    }

    [Fact]
    public void CompletedWithHistoryConflict_SetsHistoryConflictAttentionState_DistinctFromMutableConflict()
    {
        var conflictService = new FakePersonalSyncConflictResolutionService
        {
            NextConflicts = [MakeConflictSummary(SyncEntityType.FinalizedPassdown)],
        };
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService, conflictService);

        coordinator.Start();

        var status = coordinator.CurrentStatus;
        Assert.Equal(PersonalSyncAutomationState.HistoryConflictAttention, status.State);
        Assert.Equal(1, status.HistoryConflictCount);
        Assert.Equal(0, status.ConflictCount);
    }

    [Fact]
    public void Disabled_MapsToOffState()
    {
        var syncService = new FakePersonalSyncService { NextResult = PersonalSyncResult.Disabled() };
        var coordinator = CreateCoordinator(syncService);

        coordinator.Start();

        Assert.Equal(PersonalSyncAutomationState.Off, coordinator.CurrentStatus.State);
    }

    [Fact]
    public void NotConfigured_MapsToNotConfiguredState()
    {
        var syncService = new FakePersonalSyncService
        {
            NextResult = PersonalSyncResult.NotReady(PersonalSyncStatus.NotConfigured, null),
        };
        var coordinator = CreateCoordinator(syncService);

        coordinator.Start();

        Assert.Equal(PersonalSyncAutomationState.NotConfigured, coordinator.CurrentStatus.State);
    }

    [Fact]
    public void StatusChanged_RaisesOnEveryTransition()
    {
        var syncService = new FakePersonalSyncService();
        var coordinator = CreateCoordinator(syncService);
        var raisedCount = 0;
        coordinator.StatusChanged += (_, _) => raisedCount++;

        coordinator.Start();

        Assert.True(raisedCount >= 2); // at least "Syncing" then the final classified state.
    }

    [Fact]
    public async Task Phase26_StatusSummary_MentionsMergedPriceObservations_AndStaysUpToDate()
    {
        var syncService = new FakePersonalSyncService
        {
            NextResult = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 1, 2, 0, 0, 0, null, PriceObservationsMergedCount: 28, IncludesOfficialPriceHistory: true),
        };
        var coordinator = CreateCoordinator(syncService);

        await coordinator.SyncNowAsync();

        Assert.Equal(PersonalSyncAutomationState.UpToDate, coordinator.CurrentStatus.State);
        Assert.Equal("0 imported, 1 exported, 2 unchanged. Official price history: 28 new observations merged.", coordinator.CurrentStatus.LastResultSummary);
    }
}
