using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 43D4A: turning off is saved before anything is waited for, and a step that fails never leaves the status behind.</summary>
public sealed partial class Phase43D4CoordinatorTests
{
    // ----- Regressions: each of these failed before the correction -----

    /// <summary>Found by the independent review for RC.18: a refused choice shares nothing, so it isn't a pass.</summary>
    [Theory]
    [InlineData(PlacementSyncDecisionStatus.NotFound)]
    [InlineData(PlacementSyncDecisionStatus.NotEligible)]
    public async Task A_refused_choice_leaves_the_status_and_what_still_waits(PlacementSyncDecisionStatus refused)
    {
        var t = await Scene.OnAsync();
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed, Skipped: [new PlacementSyncSkippedFile("other", "setup.json", PlacementSyncFileStatus.Malformed)]);
        await t.Coordinator.SyncNowAsync();
        await t.SaveSomethingAsync();
        var before = t.Now;
        t.Workflow.Decided = new PlacementSyncDecisionResult(refused, new PlacementSyncPassResult(PlacementSyncStatus.Completed));
        Assert.Equal(refused, (await t.Coordinator.Workflow.DecideAsync(Folder, null!, null!)).Status);
        Assert.Equal(before, t.Now);

        var passes = t.Workflow.Calls.Count(c => c == "Finish");
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Equal(passes + 1, t.Workflow.Calls.Count(c => c == "Finish")); // the saved change still goes out at closing
    }

    [Fact]
    public async Task Off_is_saved_at_once_while_a_pass_that_cannot_stop_is_still_running()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold(ignoresCancel: true);
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        var off = t.Coordinator.DisableAsync();
        await t.UntilAsync(() => !t.Settings.Current.IsEnabled);
        Assert.False(off.IsCompleted); // the system still has the pass's file
        Assert.False(t.Now.IsEnabled);

        // The app closes now, and starts again.
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        var next = new Scene(t.Settings.Current);
        await next.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.Disabled, next.Now.Activity);
        Assert.Empty(next.Workflow.Calls);

        t.Workflow.Release();
        await off;
        await manual;
        Assert.False(t.Settings.Current.IsEnabled);
    }

    [Fact]
    public async Task Off_that_could_not_be_saved_is_tried_again_by_itself()
    {
        var t = await Scene.OnAsync();
        t.Settings.Fails = true;
        await t.Coordinator.DisableAsync();
        Assert.True(t.Now is { IsEnabled: false, IsSettingUnsaved: true });
        t.Settings.Fails = false;
        await t.Time.PassAsync(PlacementSyncCoordinatorRetry);
        await t.UntilAsync(() => !t.Settings.Current.IsEnabled && !t.Now.IsSettingUnsaved);
        Assert.Empty(t.Time.Waiting);
        Assert.Single(t.Workflow.Calls);
    }

    [Fact]
    public async Task Off_that_could_not_be_saved_is_tried_once_more_when_the_app_closes()
    {
        var t = await Scene.OnAsync();
        t.Settings.Fails = true;
        await t.Coordinator.DisableAsync();
        t.Settings.Fails = false;
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.False(t.Settings.Current.IsEnabled);
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task A_restore_finished_after_off_could_not_be_saved_at_the_start_saves_it()
    {
        var t = new Scene(new PlacementSyncSettings(true, Folder)) { Restore = { State = PlacementRestoreState.Unfinished } };
        t.Settings.Fails = true;
        await t.Coordinator.StartAsync();
        t.Settings.Fails = false;
        t.Restore.State = PlacementRestoreState.None;
        t.Workflow.Restored = PlacementRestoreStatus.Restored;
        await t.Coordinator.Workflow.FinishRestoreAsync();
        Assert.False(t.Settings.Current.IsEnabled);
    }

    [Fact]
    public async Task A_confirmation_whose_choice_could_not_be_saved_does_not_look_complete()
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        var preview = await t.Coordinator.Workflow.CompareAsync(Folder);
        t.Settings.Fails = true;
        var result = await t.Coordinator.Workflow.ConfirmAsync(preview);
        Assert.NotEqual(PlacementSyncStatus.Completed, result.Status);
        Assert.NotNull(result.Backup);
        Assert.False(t.Now.IsEnabled);
        Assert.Null(t.Now.LastCompletedUtc);

        // The same for finishing a first synchronization.
        Assert.NotEqual(PlacementSyncStatus.Completed, (await t.Coordinator.Workflow.FinishAsync(Folder)).Status);
        t.Settings.Fails = false;
        Assert.Equal(PlacementSyncStatus.Completed, (await t.Coordinator.Workflow.FinishAsync(Folder)).Status);
        Assert.True(t.Now.IsEnabled && t.Settings.Current.IsEnabled);
    }

    [Fact]
    public async Task Another_folder_that_could_not_be_saved_leaves_the_earlier_one_and_asks_for_confirmation()
    {
        var t = await Scene.OnAsync();
        const string other = "/synthetic/other";
        t.Settings.Fails = true;
        t.Workflow.Situation = Situation(PlacementSyncDestinationStatus.Different, true, PlacementSyncUnfinished.None);
        await t.Coordinator.Workflow.ConfirmAsync(await t.Coordinator.Workflow.CompareAsync(other));
        Assert.Equal((Folder, true), (t.Now.Folder, t.Now.IsEnabled));
        Assert.Equal(PlacementSyncActivity.ConfirmationRequired, t.Now.Activity); // this computer now belongs to the other folder
        Assert.Equal(new PlacementSyncSettings(true, Folder), t.Settings.Current);
    }

    [Fact]
    public async Task A_stopped_pass_and_a_count_that_fails_never_leave_it_synchronizing()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Error = new OperationCanceledException();
        await t.Coordinator.SyncNowAsync();
        Assert.NotEqual(PlacementSyncActivity.Synchronizing, t.Now.Activity);

        var fresh = new Scene(new PlacementSyncSettings(true, Folder));
        fresh.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.FolderUnavailable);
        fresh.Workflow.LookError = new InvalidOperationException("synthetic");
        await fresh.Coordinator.StartAsync();
        await fresh.UntilAsync(() => fresh.Now.Activity == PlacementSyncActivity.DestinationUnavailable);
    }

    [Fact]
    public async Task Backups_open_while_a_pass_cannot_stop()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold(ignoresCancel: true);
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        var look = t.Coordinator.Workflow.LookAsync(string.Empty);
        var isOpen = await Task.WhenAny(look, Task.Delay(500)) == look;
        t.Workflow.Release();
        await manual;
        Assert.True(isOpen);
    }

    [Fact]
    public async Task Looking_that_waits_for_a_running_pass_can_be_cancelled()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold(ignoresCancel: true);
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        using var stop = new CancellationTokenSource();
        var look = t.Coordinator.Workflow.LookAsync(Folder, stop.Token);
        await stop.CancelAsync();
        var isOver = await Task.WhenAny(look, Task.Delay(500)) == look;
        t.Workflow.Release();
        await manual;
        Assert.True(isOver && look.IsCanceled);
    }

    // ----- What is said while it goes off -----

    [Fact]
    public async Task Turning_off_says_so_then_that_the_choice_is_saved_and_only_then_that_it_is_off()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold(ignoresCancel: true);
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        var seen = new List<(PlacementSyncActivity, bool)>();
        t.Coordinator.Changed += (_, _) =>
        {
            lock (seen)
            {
                seen.Add((t.Now.Activity, t.Now.IsOffSaved));
            }
        };
        var off = t.Coordinator.DisableAsync();
        await t.UntilAsync(() => t.Now.IsOffSaved);
        Assert.Equal([(PlacementSyncActivity.TurningOff, false), (PlacementSyncActivity.TurningOff, true)], seen.ToArray());

        // Nothing asked for meanwhile runs, neither now nor afterwards.
        await t.SaveSomethingAsync();
        t.Coordinator.Request(PlacementSyncTrigger.Periodic);
        await t.Coordinator.SyncNowAsync();
        t.Workflow.Release();
        await off;
        await manual;
        Assert.Equal((PlacementSyncActivity.Disabled, false), (t.Now.Activity, t.Now.IsOffSaved));
        Assert.Equal(2, t.Workflow.Calls.Count);
        Assert.Empty(t.Time.Waiting);
    }

    [Theory]
    [InlineData(PlacementSyncTrigger.LocalChange)]
    [InlineData(PlacementSyncTrigger.Periodic)]
    [InlineData(PlacementSyncTrigger.Retry)]
    [InlineData(PlacementSyncTrigger.Manual)]
    public async Task Whatever_pass_is_running_it_is_stopped_and_off_is_saved(PlacementSyncTrigger trigger)
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold();
        Task manual = Task.CompletedTask;
        switch (trigger)
        {
            case PlacementSyncTrigger.LocalChange:
                await t.SaveSomethingAsync();
                await t.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
                break;
            case PlacementSyncTrigger.Periodic:
                await t.Time.PassAsync(PlacementSyncCoordinator.PeriodicInterval);
                break;
            case PlacementSyncTrigger.Manual:
                manual = t.Coordinator.SyncNowAsync();
                break;
            default:
                t.Coordinator.Request(trigger);
                break;
        }

        await t.UntilAsync(() => t.Workflow.Running == 1);
        await t.Coordinator.DisableAsync();
        await manual;
        Assert.Equal((1, 0), (t.Workflow.Cancelled, t.Workflow.Running));
        Assert.Equal((false, PlacementSyncActivity.Disabled), (t.Settings.Current.IsEnabled, t.Now.Activity));
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task Off_twice_is_off_once_and_on_again_goes_on()
    {
        var t = await Scene.OnAsync();
        await Task.WhenAll(t.Coordinator.DisableAsync(), t.Coordinator.DisableAsync());
        await t.Coordinator.DisableAsync();
        Assert.Single(t.Settings.Saved);
        Assert.Equal(PlacementSyncActivity.Disabled, t.Now.Activity);

        Assert.Equal(PlacementSyncEnableResult.Enabled, await t.Coordinator.TryEnableAsync(Folder));
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
        Assert.True(t.Settings.Current.IsEnabled);
        Assert.Equal(1, t.Workflow.Most);
    }

    [Fact]
    public async Task On_again_after_off_could_not_be_saved_is_on_and_is_not_undone_by_the_retry()
    {
        var t = await Scene.OnAsync();
        t.Settings.Fails = true;
        await t.Coordinator.DisableAsync();
        Assert.Equal(PlacementSyncEnableResult.Enabled, await t.Coordinator.TryEnableAsync(Folder)); // the file never said anything else
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
        t.Settings.Fails = false;
        Assert.DoesNotContain(PlacementSyncCoordinatorRetry, t.Time.Waiting);
        Assert.True(t.Settings.Current.IsEnabled);
        Assert.False(t.Now.IsSettingUnsaved);
    }

    [Fact]
    public async Task Off_that_can_never_be_saved_runs_nothing_more_and_is_said()
    {
        var t = await Scene.OnAsync();
        t.Settings.Fails = true;
        await t.Coordinator.DisableAsync();
        foreach (var wait in new[] { 15, 30, 60, 120 })
        {
            await t.UntilAsync(() => t.Time.Waiting.Count == 1);
            await t.Time.PassAsync(TimeSpan.FromSeconds(wait));
        }

        await t.UntilAsync(() => t.Time.Waiting.Count == 0);
        Assert.True(t.Now is { IsEnabled: false, IsSettingUnsaved: true });
        await t.SaveSomethingAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Single(t.Workflow.Calls);
        Assert.True(t.Settings.Current.IsEnabled); // the documented limit: a choice that was never saved can't outlive the app
    }

    [Fact]
    public async Task Closing_waits_for_the_choice_no_longer_than_the_limit()
    {
        var t = await Scene.OnAsync();
        var gate = t.Settings.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var off = t.Coordinator.DisableAsync();
        var stop = t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        await t.UntilAsync(() => t.Time.Waiting.Contains(PlacementSyncCoordinator.ClosingLimit));
        Assert.False(stop.IsCompleted);
        await t.Time.PassAsync(PlacementSyncCoordinator.ClosingLimit);
        await stop;
        gate.SetResult();
        await off;
    }

    // ----- Integration for RC.18: the app stays open after all (a postponed update) -----

    [Fact]
    public async Task Started_again_after_a_stop_it_synchronizes_by_itself_and_says_so()
    {
        var t = await Scene.OnAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        await t.SaveSomethingAsync(); // while everything is stopped
        var events = 0;
        t.Coordinator.Changed += (_, _) => Interlocked.Increment(ref events);
        await t.Coordinator.StartAsync();
        await t.UntilAsync(() => t.Now is { Activity: PlacementSyncActivity.LocalComplete, HasWaitingChanges: false } && t.Workflow.Calls.Count == 2);
        Assert.True(events > 0);

        await t.UntilAsync(() => t.Time.Waiting.SequenceEqual([PlacementSyncCoordinator.PeriodicInterval])); // one timer, not two
        await t.SaveSomethingAsync();
        await t.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        await t.UntilAsync(() => t.Workflow.Calls.Count == 3);
        await t.Coordinator.SyncNowAsync();
        Assert.Equal(4, t.Workflow.Calls.Count);

        await t.SaveSomethingAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit); // and stops again, with its last pass
        Assert.Equal(5, t.Workflow.Calls.Count);
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task Started_again_while_the_last_pass_is_still_stuck_it_goes_on_after_it()
    {
        var t = await Scene.OnAsync();
        await t.SaveSomethingAsync();
        t.Workflow.Hold(ignoresCancel: true);
        var stop = t.Coordinator.StopAsync(TimeSpan.FromSeconds(2));
        await t.UntilAsync(() => t.Workflow.Running == 1);
        await t.Time.PassAsync(TimeSpan.FromSeconds(1.8));
        await t.UntilAsync(() => t.Time.Waiting.Contains(TimeSpan.FromSeconds(0.2)));
        await t.Time.PassAsync(TimeSpan.FromSeconds(0.2));
        await stop;

        await t.Coordinator.StartAsync();
        Assert.Equal(2, t.Workflow.Calls.Count);
        t.Workflow.Release();
        await t.UntilAsync(() => t.Workflow.Calls.Count == 3 && t.Now is { Activity: PlacementSyncActivity.LocalComplete, HasWaitingChanges: false });
        Assert.Equal(1, t.Workflow.Most);
    }

    [Fact]
    public async Task What_the_last_pass_received_is_said_when_the_app_stays_open()
    {
        var t = await Scene.OnAsync();
        await t.SaveSomethingAsync();
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed) { ChangedFields = ["order"] };
        var received = 0;
        t.Coordinator.Received += (_, _) => Interlocked.Increment(ref received);
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Equal(0, received);
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed);
        await t.Coordinator.StartAsync();
        await t.UntilAsync(() => received == 1);
    }

    [Fact]
    public async Task Off_stays_off_when_the_app_stays_open_and_a_choice_that_was_not_saved_is_tried_again()
    {
        var t = await Scene.OnAsync();
        t.Settings.Fails = true;
        await t.Coordinator.DisableAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.True(t.Settings.Current.IsEnabled); // the file still says on; the user's choice counts
        t.Settings.Fails = false;
        await t.Coordinator.StartAsync();
        await t.UntilAsync(() => t.Now is { IsEnabled: false, IsSettingUnsaved: false });
        Assert.False(t.Settings.Current.IsEnabled);
        Assert.Single(t.Workflow.Calls);
        Assert.Equal(PlacementSyncEnableResult.Enabled, await t.Coordinator.TryEnableAsync(Folder)); // it can be turned on
        await t.UntilAsync(() => t.Workflow.Calls.Count(c => c == "Finish") == 2);
    }
}
