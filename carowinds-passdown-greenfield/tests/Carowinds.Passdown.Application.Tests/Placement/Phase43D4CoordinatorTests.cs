using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>
/// Phase 43D4: when Placement synchronizes, and that it never does without the user's own, confirmed choice. The workflow, the saved choice
/// and the passing of time are the test's own; nothing sleeps. Synthetic data only.
/// </summary>
public sealed partial class Phase43D4CoordinatorTests
{
    private const string Folder = "/synthetic/sync";

    // ----- Off by default, and independent of everything else -----

    [Fact]
    public async Task Nothing_saved_means_off_and_nothing_ever_runs()
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.Disabled, t.Now.Activity);
        await t.SaveSomethingAsync();
        foreach (var trigger in Enum.GetValues<PlacementSyncTrigger>())
        {
            t.Coordinator.Request(trigger);
        }

        await t.Coordinator.SyncNowAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Empty(t.Workflow.Calls);
        Assert.Empty(t.Time.Waiting);
        Assert.Empty(t.Settings.Saved);
    }

    [Fact]
    public async Task An_unreadable_choice_is_off_and_is_not_replaced()
    {
        var t = new Scene(PlacementSyncSettings.Off with { IsUnreadable = true });
        await t.Coordinator.StartAsync();
        Assert.False(t.Now.IsEnabled);
        Assert.True(t.Now.IsSettingUnreadable);
        Assert.Empty(t.Workflow.Calls);
        Assert.Empty(t.Settings.Saved);
    }

    [Fact]
    public async Task On_without_a_folder_asks_for_setup_and_runs_nothing()
    {
        var t = new Scene(new PlacementSyncSettings(true, null));
        await t.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.SetupRequired, t.Now.Activity);
        Assert.Empty(t.Workflow.Calls);
    }

    // ----- Turning on -----

    [Theory]
    [InlineData(PlacementSyncDestinationStatus.Empty, false, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.HasPlacements, false, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.Different, true, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.Copy, true, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.Reset, true, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.Unverified, true, PlacementSyncUnfinished.None)]
    [InlineData(PlacementSyncDestinationStatus.Confirmed, true, PlacementSyncUnfinished.FirstSync)]
    [InlineData(PlacementSyncDestinationStatus.Confirmed, false, PlacementSyncUnfinished.None)]
    public async Task A_folder_that_must_be_compared_is_not_turned_on(PlacementSyncDestinationStatus status, bool isJoined, PlacementSyncUnfinished unfinished)
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        t.Workflow.Situation = Situation(status, isJoined, unfinished);
        Assert.Equal(PlacementSyncEnableResult.SetupNeeded, await t.Coordinator.TryEnableAsync(Folder));
        Assert.Equal(["Look"], t.Workflow.Calls);
        Assert.Empty(t.Settings.Saved);
        Assert.False(t.Now.IsEnabled);
    }

    [Fact]
    public async Task The_same_confirmed_folder_goes_on_without_another_comparison()
    {
        var t = new Scene(new PlacementSyncSettings(false, Folder));
        await t.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncEnableResult.Enabled, await t.Coordinator.TryEnableAsync(Folder));
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
        Assert.Equal(["Look", "Finish"], t.Workflow.Calls);
        Assert.Equal(new PlacementSyncSettings(true, Folder), Assert.Single(t.Settings.Saved));
    }

    [Fact]
    public async Task Comparing_alone_turns_nothing_on_and_confirming_does()
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        var preview = await t.Coordinator.Workflow.CompareAsync(Folder);
        Assert.Empty(t.Settings.Saved);
        Assert.False(t.Now.IsEnabled);

        await t.Coordinator.Workflow.ConfirmAsync(preview);
        Assert.True(t.Now.IsEnabled);
        Assert.Equal(Folder, t.Now.Folder);
        Assert.Equal(PlacementSyncActivity.LocalComplete, t.Now.Activity);
        Assert.Equal(["Compare", "Confirm"], t.Workflow.Calls);
    }

    [Theory]
    [InlineData(PlacementSyncStatus.ComparisonChanged)]
    [InlineData(PlacementSyncStatus.BackupFailed)]
    [InlineData(PlacementSyncStatus.FolderUnavailable)]
    public async Task A_confirmation_that_changed_nothing_turns_nothing_on(PlacementSyncStatus status)
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        t.Workflow.Confirm = new PlacementSyncConfirmResult(status);
        await t.Coordinator.Workflow.ConfirmAsync(await t.Coordinator.Workflow.CompareAsync(Folder));
        Assert.False(t.Now.IsEnabled);
        Assert.Empty(t.Settings.Saved);
    }

    [Fact]
    public async Task A_confirmed_but_interrupted_first_pass_is_on_not_complete_and_tried_again()
    {
        var t = new Scene(PlacementSyncSettings.Off);
        await t.Coordinator.StartAsync();
        t.Workflow.Confirm = new PlacementSyncConfirmResult(PlacementSyncStatus.Interrupted, new PlacementSyncPassResult(PlacementSyncStatus.Interrupted), "backup");
        await t.Coordinator.Workflow.ConfirmAsync(await t.Coordinator.Workflow.CompareAsync(Folder));
        Assert.True(t.Now.IsEnabled);
        Assert.Equal(PlacementSyncActivity.Interrupted, t.Now.Activity);
        await t.Time.PassAsync(PlacementSyncCoordinatorRetry);
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
    }

    [Fact]
    public async Task A_choice_that_cannot_be_saved_is_not_on()
    {
        var t = new Scene(new PlacementSyncSettings(false, Folder));
        await t.Coordinator.StartAsync();
        t.Settings.Fails = true;
        Assert.Equal(PlacementSyncEnableResult.NotSaved, await t.Coordinator.TryEnableAsync(Folder));
        Assert.False(t.Now.IsEnabled);
        Assert.True(t.Now.IsSettingUnsaved);
        Assert.Equal(["Look"], t.Workflow.Calls);
    }

    // ----- Turning off -----

    [Fact]
    public async Task Turning_off_stops_a_running_pass_keeps_the_folder_and_nothing_runs_after()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold();
        await t.SaveSomethingAsync();
        await t.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        await t.UntilAsync(() => t.Workflow.Running == 1);
        await t.Coordinator.DisableAsync();
        Assert.Equal(0, t.Workflow.Running);
        Assert.Equal(1, t.Workflow.Cancelled);
        Assert.Equal(new PlacementSyncSettings(false, Folder), t.Settings.Saved[^1]);
        Assert.Equal((PlacementSyncActivity.Disabled, Folder), (t.Now.Activity, t.Now.Folder));
        Assert.Empty(t.Time.Waiting);

        var calls = t.Workflow.Calls.Count;
        await t.SaveSomethingAsync();
        t.Coordinator.Request(PlacementSyncTrigger.Periodic);
        Assert.Equal(calls, t.Workflow.Calls.Count);
    }

    [Fact]
    public async Task Another_copy_of_the_app_turned_it_off_so_the_next_pass_does_not_run()
    {
        var t = await Scene.OnAsync();
        t.Settings.Current = new PlacementSyncSettings(false, Folder);
        var calls = t.Workflow.Calls.Count;
        await t.Coordinator.SyncNowAsync();
        Assert.Equal(calls, t.Workflow.Calls.Count);
        Assert.Equal(PlacementSyncActivity.Disabled, t.Now.Activity);
        Assert.Empty(t.Time.Waiting);
    }

    // ----- Schedule -----

    [Fact]
    public async Task Starting_runs_one_pass_and_then_waits_five_minutes()
    {
        var t = await Scene.OnAsync();
        Assert.Equal(["Finish"], t.Workflow.Calls);
        Assert.Equal([TimeSpan.FromMinutes(5)], t.Time.Waiting);
        await t.Time.PassAsync(PlacementSyncCoordinator.PeriodicInterval);
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2 && t.Time.Waiting.Count == 1);
    }

    [Fact]
    public async Task Many_quick_saves_are_one_pass_five_seconds_after_the_last()
    {
        var t = await Scene.OnAsync();
        for (var i = 0; i < 25; i++)
        {
            await t.SaveSomethingAsync();
        }

        Assert.Equal(PlacementSyncActivity.ChangesWaiting, t.Now.Activity);
        Assert.Single(t.Time.Waiting, TimeSpan.FromSeconds(5));
        Assert.Equal(["Finish"], t.Workflow.Calls);
        await t.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
        Assert.Equal(2, t.Workflow.Calls.Count);
        Assert.False(t.Now.HasWaitingChanges);
    }

    [Fact]
    public async Task A_save_that_changed_nothing_or_failed_is_no_reason_to_synchronize()
    {
        var t = await Scene.OnAsync();
        t.Roster.Result = new AdmissionsRosterEditResult(AdmissionsRoster.Empty, false, []);
        await t.SaveSomethingAsync();
        t.Roster.Error = new IOException("synthetic");
        await Assert.ThrowsAsync<IOException>(t.SaveSomethingAsync);
        Assert.DoesNotContain(PlacementSyncCoordinator.QuietTime, t.Time.Waiting);
        Assert.False(t.Now.HasWaitingChanges);
    }

    [Fact]
    public async Task Whatever_is_asked_for_during_a_pass_becomes_exactly_one_more_and_they_never_overlap()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold();
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        await t.SaveSomethingAsync();
        await t.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        for (var i = 0; i < 10; i++)
        {
            t.Coordinator.Request(PlacementSyncTrigger.Periodic);
            t.Coordinator.Request(PlacementSyncTrigger.Startup);
        }

        t.Workflow.Release();
        await manual;
        await t.UntilAsync(() => t.Now is { Activity: PlacementSyncActivity.LocalComplete, HasWaitingChanges: false });
        Assert.Equal(3, t.Workflow.Calls.Count); // start, Sync Now, and one for everything asked for meanwhile
        Assert.Equal(1, t.Workflow.Most);
    }

    [Fact]
    public async Task A_change_saved_during_a_pass_still_waits_after_it()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold();
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        await t.SaveSomethingAsync();
        t.Workflow.Release();
        await manual;
        Assert.Equal(PlacementSyncActivity.ChangesWaiting, t.Now.Activity);
    }

    [Fact]
    public async Task Opening_Placement_asks_at_most_once_a_minute()
    {
        var t = await Scene.OnAsync();
        t.Coordinator.Request(PlacementSyncTrigger.Opened);
        Assert.Single(t.Workflow.Calls);
        t.Clock.UtcNow += TimeSpan.FromMinutes(1);
        t.Coordinator.Request(PlacementSyncTrigger.Opened);
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2);
    }

    [Fact]
    public async Task An_unavailable_folder_is_tried_four_times_and_then_only_with_the_period()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.FolderUnavailable);
        await t.Coordinator.SyncNowAsync();
        foreach (var seconds in new[] { 15, 30, 60, 120 })
        {
            Assert.Equal(PlacementSyncActivity.DestinationUnavailable, t.Now.Activity);
            var calls = t.Workflow.Calls.Count(c => c == "Finish");
            await t.Time.PassAsync(TimeSpan.FromSeconds(seconds));
            await t.UntilAsync(() => t.Workflow.Calls.Count(c => c == "Finish") == calls + 1 && t.Now.Activity != PlacementSyncActivity.Synchronizing);
        }

        Assert.Equal([PlacementSyncCoordinator.PeriodicInterval], t.Time.Waiting);
        Assert.True(t.Now.IsEnabled); // never turned off by itself
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed);
        await t.Time.PassAsync(PlacementSyncCoordinator.PeriodicInterval);
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
    }

    [Theory]
    [InlineData(PlacementSyncStatus.OtherFolder)]
    [InlineData(PlacementSyncStatus.NotJoined)]
    [InlineData(PlacementSyncStatus.NewReference)]
    [InlineData(PlacementSyncStatus.ManyDates)]
    public async Task What_needs_the_user_is_said_and_not_tried_again_and_again(PlacementSyncStatus status)
    {
        var t = await Scene.OnAsync();
        t.Workflow.Pass = new PlacementSyncPassResult(status);
        await t.Coordinator.SyncNowAsync();
        Assert.Equal(PlacementSyncActivity.ConfirmationRequired, t.Now.Activity);
        Assert.Equal([PlacementSyncCoordinator.PeriodicInterval], t.Time.Waiting);
    }

    [Fact]
    public async Task A_value_that_waited_for_an_entry_is_fetched_once_the_entry_is_released()
    {
        var t = await Scene.OnAsync();
        var field = (new DateOnly(2026, 10, 17), PlacementField.Open("guest-services"));
        t.Entries.Set([field]);
        t.Entries.Set([]);
        Assert.DoesNotContain(PlacementSyncCoordinator.QuietTime, t.Time.Waiting); // nothing was held
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed, Held: 1);
        await t.Coordinator.SyncNowAsync();
        t.Entries.Set([field]);
        t.Entries.Set([]);
        Assert.Contains(PlacementSyncCoordinator.QuietTime, t.Time.Waiting);
    }

    [Fact]
    public async Task While_a_screen_is_open_no_pass_starts_by_itself_and_a_due_one_follows()
    {
        var t = await Scene.OnAsync();
        var hold = t.Coordinator.Hold();
        await t.Time.PassAsync(PlacementSyncCoordinator.PeriodicInterval);
        t.Coordinator.Request(PlacementSyncTrigger.Retry);
        Assert.Single(t.Workflow.Calls);
        hold.Dispose();
        hold.Dispose();
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2);
    }

    [Fact]
    public async Task An_unexpected_error_is_a_status_and_the_schedule_goes_on()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Error = new InvalidOperationException("synthetic");
        await t.Coordinator.SyncNowAsync();
        Assert.Equal(PlacementSyncActivity.Interrupted, t.Now.Activity);
        t.Workflow.Error = null;
        await t.Time.PassAsync(PlacementSyncCoordinatorRetry);
        await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete);
    }

    [Fact]
    public async Task Received_fields_tell_their_dates_and_whether_the_setup_changed()
    {
        var t = await Scene.OnAsync();
        var received = new List<PlacementSyncReceivedEventArgs>();
        t.Coordinator.Received += (_, e) => received.Add(e);
        await t.Coordinator.SyncNowAsync();
        Assert.Empty(received); // nothing changed, nothing to show
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed, Received: 1, ChangedFields: ["day/2026-10-17/guest-services/open"]);
        await t.Coordinator.SyncNowAsync();
        t.Workflow.Pass = new PlacementSyncPassResult(PlacementSyncStatus.Completed, Received: 1, ChangedFields: ["person/x/name"]);
        await t.Coordinator.SyncNowAsync();
        Assert.Equal([new DateOnly(2026, 10, 17)], received[0].Dates!);
        Assert.False(received[0].ChangesSetup);
        Assert.Empty(received[1].Dates!);
        Assert.True(received[1].ChangesSetup);
    }

    // ----- Decisions, restore and recovery -----

    [Fact]
    public async Task Decisions_would_publish_so_they_are_refused_while_it_is_off()
    {
        var t = new Scene(new PlacementSyncSettings(false, Folder));
        await t.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncDecisionStatus.NotPossibleNow, (await t.Coordinator.Workflow.DecideAsync(Folder, null!, null!)).Status);
        Assert.Equal(PlacementSyncStatus.NotJoined, (await t.Coordinator.Workflow.CombineAsync(Folder, null!)).Status);
        Assert.Empty(t.Workflow.Calls);
    }

    [Theory]
    [InlineData(PlacementRestoreStatus.Restored, false)]
    [InlineData(PlacementRestoreStatus.Interrupted, false)]
    [InlineData(PlacementRestoreStatus.BackupUnusable, true)]
    [InlineData(PlacementRestoreStatus.BackupFailed, true)]
    [InlineData(PlacementRestoreStatus.Busy, true)]
    public async Task A_restore_that_changed_something_turns_it_off_for_good(PlacementRestoreStatus status, bool staysOn)
    {
        var t = await Scene.OnAsync();
        t.Workflow.Restored = status;
        await t.Coordinator.Workflow.RestoreAsync("backup");
        Assert.Equal(staysOn, t.Now.IsEnabled);
        Assert.Equal(staysOn, t.Settings.Current.IsEnabled);
        Assert.Equal(staysOn ? 1 : 0, t.Time.Waiting.Count);
    }

    /// <summary>Phase 43D4A: keeping the current data is a way to finish a restore, so it leaves synchronization off, whatever comes of it.</summary>
    [Theory]
    [InlineData(PlacementRestoreStatus.CurrentKept)]
    [InlineData(PlacementRestoreStatus.ChangedMeanwhile)]
    [InlineData(PlacementRestoreStatus.Interrupted)]
    public async Task Keeping_the_current_data_is_off_before_and_after(PlacementRestoreStatus status)
    {
        var t = await Scene.OnAsync();
        Assert.Equal(PlacementCurrentDataStatus.Ready, (await t.Coordinator.Workflow.CheckCurrentDataAsync()).Status);
        Assert.True(t.Now.IsEnabled); // nothing is unfinished, so looking changes nothing

        t.Restore.State = PlacementRestoreState.Unfinished;
        await t.Coordinator.Workflow.CheckCurrentDataAsync();
        Assert.False(t.Settings.Current.IsEnabled);
        t.Workflow.Kept = status;
        Assert.Equal(status, await t.Coordinator.Workflow.KeepCurrentDataAsync("t"));
        Assert.False(t.Now.IsEnabled);
        Assert.False(t.Settings.Current.IsEnabled);
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task An_unfinished_restore_at_the_start_turns_it_off_and_runs_nothing()
    {
        var t = new Scene(new PlacementSyncSettings(true, Folder)) { Restore = { State = PlacementRestoreState.Unfinished } };
        await t.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.RecoveryRequired, t.Now.Activity);
        Assert.Empty(t.Workflow.Calls);
        Assert.False(t.Settings.Current.IsEnabled);
        Assert.Equal(PlacementSyncEnableResult.SetupNeeded, await t.Coordinator.TryEnableAsync(Folder));
    }

    [Theory]
    [InlineData(PlacementRestoreState.None, PlacementSyncUnfinished.None)]
    [InlineData(PlacementRestoreState.Unfinished, PlacementSyncUnfinished.Restore)]
    [InlineData(PlacementRestoreState.UnfinishedUnknown, PlacementSyncUnfinished.RestoreUnknown)]
    public async Task Backups_and_recovery_need_no_folder_and_no_setting(PlacementRestoreState state, PlacementSyncUnfinished expected)
    {
        var t = new Scene(PlacementSyncSettings.Off) { Restore = { State = state } };
        Assert.Equal(expected, (await t.Coordinator.Workflow.LookAsync(string.Empty)).Unfinished);
        Assert.Empty(await t.Coordinator.Workflow.ListBackupsAsync());
        // Phase 43D4A: only with something unfinished it is also asked whether a backup is left to finish it with.
        Assert.Equal(state == PlacementRestoreState.None ? ["List"] : ["HasNoUsableBackup", "List"], t.Workflow.Calls);
    }

    // ----- Closing -----

    [Fact]
    public async Task Closing_with_nothing_waiting_runs_nothing_and_ends_the_timers()
    {
        var t = await Scene.OnAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Single(t.Workflow.Calls);
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task Closing_publishes_saved_changes_once()
    {
        var t = await Scene.OnAsync();
        await t.SaveSomethingAsync();
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Equal(2, t.Workflow.Calls.Count);
        Assert.Empty(t.Time.Waiting);
    }

    [Fact]
    public async Task Closing_waits_for_a_running_pass_and_adds_one_only_when_something_was_saved_meanwhile()
    {
        var t = await Scene.OnAsync();
        t.Workflow.Hold();
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Running == 1);
        var stop = t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.False(stop.IsCompleted);
        t.Workflow.Release();
        await stop;
        await manual;
        Assert.Equal(2, t.Workflow.Calls.Count);
        Assert.Equal(1, t.Workflow.Most);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_never_waits_longer_than_the_limit_and_says_nothing_afterwards(bool notices)
    {
        var t = await Scene.OnAsync();
        await t.SaveSomethingAsync();
        t.Workflow.Hold(ignoresCancel: !notices);
        var events = 0;
        t.Coordinator.Changed += (_, _) => events++;
        t.Coordinator.Received += (_, _) => events++;
        var stop = t.Coordinator.StopAsync(TimeSpan.FromSeconds(2));
        await t.UntilAsync(() => t.Workflow.Running == 1);
        Assert.Equal([TimeSpan.FromSeconds(1.8)], t.Time.Waiting.Where(w => w < TimeSpan.FromSeconds(5)));
        await t.Time.PassAsync(TimeSpan.FromSeconds(1.8));
        if (!notices)
        {
            await t.UntilAsync(() => t.Time.Waiting.Contains(TimeSpan.FromSeconds(0.2)));
            await t.Time.PassAsync(TimeSpan.FromSeconds(0.2)); // the system is still busy with a file; the app closes anyway
        }

        await stop;
        t.Workflow.Release();
        await t.UntilAsync(() => t.Workflow.Running == 0);
        Assert.Equal(0, events);
        t.Coordinator.Request(PlacementSyncTrigger.Periodic);
        await t.Coordinator.SyncNowAsync();
        Assert.Equal(2, t.Workflow.Calls.Count);
    }

    [Fact]
    public async Task Closing_with_an_unfinished_restore_runs_nothing()
    {
        var t = await Scene.OnAsync();
        await t.SaveSomethingAsync();
        t.Restore.State = PlacementRestoreState.Unfinished;
        await t.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Single(t.Workflow.Calls);
    }

    private static readonly TimeSpan PlacementSyncCoordinatorRetry = TimeSpan.FromSeconds(15);

    private static PlacementSyncSituation Situation(PlacementSyncDestinationStatus status, bool isJoined, PlacementSyncUnfinished unfinished) =>
        new(PlacementSyncStatus.Completed, new PlacementSyncDestination(status, Guid.Empty, Folder), isJoined, unfinished, 0);

    private sealed class Scene
    {
        private readonly NotifyingAdmissionsRosterStore _roster;

        public Scene(PlacementSyncSettings saved)
        {
            Settings.Current = saved;
            var changes = new PlacementLocalChanges();
            _roster = new NotifyingAdmissionsRosterStore(Roster, changes);
            Coordinator = new PlacementSyncCoordinator(Workflow, Settings, Restore, changes, Entries, Clock, delay: Time.Delay);
        }

        public FakeWorkflow Workflow { get; } = new();

        public FakeSettings Settings { get; } = new();

        public FakeRestore Restore { get; } = new();

        public FakeRoster Roster { get; } = new();

        public ManualTime Time { get; } = new();

        public TestClock Clock { get; } = new();

        public PlacementOpenEntries Entries { get; } = new();

        public PlacementSyncCoordinator Coordinator { get; }

        public PlacementSyncOverview Now => Coordinator.Current;

        /// <summary>Turned on earlier, started, and the first pass is done.</summary>
        public static async Task<Scene> OnAsync()
        {
            var t = new Scene(new PlacementSyncSettings(true, Folder));
            await t.Coordinator.StartAsync();
            await t.UntilAsync(() => t.Now.Activity == PlacementSyncActivity.LocalComplete && t.Time.Waiting.Count == 1);
            return t;
        }

        public Task SaveSomethingAsync() => _roster.ApplyEditAsync(null!);

        /// <summary>Passes run on the thread pool; this waits for what they lead to, not for a time.</summary>
        public async Task UntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 5000 && !condition(); i++)
            {
                await Task.Delay(1);
            }

            Assert.True(condition(), $"never happened; now {Now}, calls {string.Join(',', Workflow.Calls)}, waiting {string.Join(',', Time.Waiting)}");
        }
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class ManualTime
    {
        private readonly List<(TimeSpan Wait, TaskCompletionSource Done)> _waiting = [];

        public IReadOnlyList<TimeSpan> Waiting
        {
            get
            {
                lock (_waiting)
                {
                    return [.. _waiting.Where(w => !w.Done.Task.IsCompleted).Select(w => w.Wait)];
                }
            }
        }

        public Task Delay(TimeSpan wait, CancellationToken stop)
        {
            var done = new TaskCompletionSource();
            stop.Register(() => done.TrySetCanceled(stop));
            lock (_waiting)
            {
                _waiting.Add((wait, done));
            }

            return done.Task;
        }

        /// <summary>Exactly this wait is over, and whoever waited has reacted (up to its own next wait) when this returns.</summary>
        public async Task PassAsync(TimeSpan wait)
        {
            TaskCompletionSource due;
            lock (_waiting)
            {
                due = _waiting.Last(w => w.Wait == wait && !w.Done.Task.IsCompleted).Done;
            }

            Assert.True(await Task.Run(due.TrySetResult)); // on a pool thread, where what follows runs at once
        }
    }

    private sealed class FakeSettings : IPlacementSyncSettingsStore
    {
        public PlacementSyncSettings Current { get; set; } = PlacementSyncSettings.Off;

        public List<PlacementSyncSettings> Saved { get; } = [];

        public bool Fails { get; set; }

        public Task<PlacementSyncSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        /// <summary>The disk is slow: a save ends only when this does.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task SaveAsync(PlacementSyncSettings settings, CancellationToken cancellationToken = default)
        {
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            if (Fails)
            {
                throw new IOException("synthetic");
            }

            Saved.Add(Current = settings);
        }
    }

    private sealed class FakeRestore : IPlacementRestoreRecovery
    {
        public PlacementRestoreState State { get; set; }

        public PlacementRestoreState Check() => State;

        public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeRoster : IAdmissionsRosterStore
    {
        public AdmissionsRosterEditResult Result { get; set; } = new(AdmissionsRoster.Empty, true, []);

        public Exception? Error { get; set; }

        public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default) =>
            Error is null ? Task.FromResult(Result) : Task.FromException<AdmissionsRosterEditResult>(Error);
    }

    private sealed class FakeWorkflow : IPlacementSyncWorkflow
    {
        private readonly Lock _lock = new();
        private readonly List<string> _calls = [];
        private TaskCompletionSource? _gate;
        private bool _ignoresCancel;

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_lock)
                {
                    return [.. _calls];
                }
            }
        }

        public int Running { get; private set; }

        public int Most { get; private set; }

        public int Cancelled { get; private set; }

        public Exception? Error { get; set; }

        public Exception? LookError { get; set; }

        public PlacementSyncPassResult Pass { get; set; } = new(PlacementSyncStatus.Completed);

        public PlacementSyncConfirmResult Confirm { get; set; } = new(PlacementSyncStatus.Completed, new PlacementSyncPassResult(PlacementSyncStatus.Completed), "backup");

        public PlacementSyncSituation Situation { get; set; } = Phase43D4CoordinatorTests.Situation(PlacementSyncDestinationStatus.Confirmed, true, PlacementSyncUnfinished.None);

        public PlacementRestoreStatus Restored { get; set; }

        public void Hold(bool ignoresCancel = false) => (_gate, _ignoresCancel) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), ignoresCancel);

        public void Release()
        {
            var gate = _gate;
            _gate = null;
            gate?.TrySetResult();
        }

        public async Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default)
        {
            Note("Finish");
            lock (_lock)
            {
                Running++;
                Most = Math.Max(Most, Running);
            }

            try
            {
                if (_gate is { } gate)
                {
                    await gate.Task.WaitAsync(_ignoresCancel ? CancellationToken.None : cancellationToken);
                }

                return Error is null ? Pass : throw Error;
            }
            catch (OperationCanceledException)
            {
                Cancelled++;
                throw;
            }
            finally
            {
                lock (_lock)
                {
                    Running--;
                }
            }
        }

        public Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default) =>
            LookError is null ? Noted("Look", Situation) : Task.FromException<PlacementSyncSituation>(LookError);

        public Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default) =>
            Noted("Compare", new PlacementSyncPreview(PlacementSyncStatus.Completed, new PlacementSyncDestination(PlacementSyncDestinationStatus.Empty, null, folder)));

        public Task<PlacementSyncConfirmResult> ConfirmAsync(
            PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default) => Noted("Confirm", Confirm);

        public Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default) => Noted<PlacementSyncReview?>("Review", null);

        public Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default) => Noted("Shown", true);

        public Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default) => Noted("Decide", Decided ?? throw new NotSupportedException());

        public PlacementSyncDecisionResult? Decided { get; set; }

        public Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default) => Noted<IReadOnlyList<PlacementSyncBackup>>("List", []);

        public Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default) => Noted("Restore", Restored);

        public Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default) => Noted("FinishRestore", Restored);

        public PlacementRestoreStatus Kept { get; set; } = PlacementRestoreStatus.CurrentKept;

        public Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default) => Noted("HasNoUsableBackup", false);

        public Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default) => Noted("CheckCurrent", new PlacementCurrentData(PlacementCurrentDataStatus.Ready, "t"));

        public Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default) => Noted("KeepCurrent", Kept);

        private Task<T> Noted<T>(string call, T result)
        {
            Note(call);
            return Task.FromResult(result);
        }

        private void Note(string call)
        {
            lock (_lock)
            {
                _calls.Add(call);
            }
        }
    }
}
