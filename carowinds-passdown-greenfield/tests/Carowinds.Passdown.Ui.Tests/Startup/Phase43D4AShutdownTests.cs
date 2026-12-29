using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests.Startup;

/// <summary>
/// Phase 43D4A: installing an update ends the app through the same sequence as closing the window, so Placement synchronization gets its
/// bounded stop there too. The real coordinator with a workflow and a time of the test's own; no window, no updater.
/// </summary>
public sealed class Phase43D4AShutdownTests
{
    private const string Folder = "/synthetic/sync";

    /// <summary>The wiring itself: before the correction the app told the desktop lifetime to shut down at once, which asks nobody.</summary>
    [Fact]
    public void The_app_hands_the_update_to_the_shutdown_sequence_and_ends_nowhere_else()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Carowinds.Passdown.Desktop/App.axaml.cs"));
        Assert.Contains("restartHost.Close = shutdown.CloseForUpdateAsync;", app, StringComparison.Ordinal);
        Assert.Equal(1, app.Split("desktop.Shutdown()").Length - 1);
        Assert.Contains("() => StopPlacementSyncAsync(placementSync, logger),", app, StringComparison.Ordinal);
        Assert.Contains("() => StopPersonalSyncAsync(syncCoordinator, logger),", app, StringComparison.Ordinal); // Phase 43S2
        Assert.DoesNotContain("deliberately does not wait for a sync pass", app, StringComparison.Ordinal);
    }

    [Fact]
    public Task An_update_publishes_saved_changes_before_the_app_ends() => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.SaveSomething();
        await t.Sequence.CloseForUpdateAsync();
        Assert.Equal(["Finish", "Finish"], t.Workflow.Calls);
        Assert.Equal(["placement", "personal", "save", "end"], t.Steps);
        Assert.False(t.Sequence.OnRequested()); // what the lifetime asks from now on is let through
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_update_with_nothing_waiting_or_with_it_off_runs_nothing_and_ends(bool isOn) => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync(isOn);
        await t.Sequence.CloseForUpdateAsync();
        Assert.Equal(isOn ? 1 : 0, t.Workflow.Calls.Count);
        Assert.Equal("end", t.Steps[^1]);
        Assert.Equal(1, t.Ends);
    });

    [Fact]
    public Task An_update_never_waits_longer_than_the_limit_and_says_nothing_afterwards() => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.Workflow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); // the system keeps its file
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2);
        var events = 0;
        t.Coordinator.Changed += (_, _) => events++;
        t.Coordinator.Received += (_, _) => events++;
        var close = t.Sequence.CloseForUpdateAsync();
        await t.Time.PassAsync(PlacementSyncCoordinator.ClosingLimit * 0.9);
        await close;
        Assert.Equal(1, t.Ends);
        t.Workflow.Gate.SetResult();
        await manual;
        t.Coordinator.Request(PlacementSyncTrigger.Periodic);
        Assert.Equal(2, t.Workflow.Calls.Count);
        Assert.Equal(0, events);
    });

    [Fact]
    public Task Turning_off_and_updating_at_once_keeps_the_choice() => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.Workflow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manual = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2);
        var off = t.Coordinator.DisableAsync();
        await t.Sequence.CloseForUpdateAsync();
        Assert.False(t.Settings.Current.IsEnabled);
        Assert.Equal(1, t.Ends);
        t.Workflow.Gate.SetResult();
        await Task.WhenAll(manual, off);
        Assert.False(t.Settings.Current.IsEnabled);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Closing_and_updating_at_the_same_time_stops_everything_once(bool isUpdateFirst) => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.SaveSomething();
        t.Workflow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task update;
        if (isUpdateFirst)
        {
            update = t.Sequence.CloseForUpdateAsync();
            Assert.True(t.Sequence.OnRequested());
        }
        else
        {
            Assert.True(t.Sequence.OnRequested());
            update = t.Sequence.CloseForUpdateAsync();
        }

        await t.UntilAsync(() => t.Workflow.Calls.Count == 2);
        t.Workflow.Gate.SetResult();
        await update;
        await t.Sequence.Pending;
        Assert.Equal((1, 1), (t.Ends, t.Steps.Count(s => s == "placement")));
        Assert.Equal(2, t.Workflow.Calls.Count);
    });

    [Fact]
    public Task Closing_the_window_saves_stops_everything_and_ends_after_being_held_back_once() => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.CanSave = false;
        Assert.True(t.Sequence.OnRequested());
        await t.Sequence.Pending;
        Assert.Equal(["save", "held"], t.Steps);
        Assert.True(t.Now.IsEnabled); // still open, still on

        Assert.True(t.Sequence.OnRequested());
        await t.Sequence.Pending;
        Assert.Equal(["save", "held", "save", "placement", "personal", "others", "end"], t.Steps);
    });

    /// <summary>
    /// Phase 43S3: the system returns from no file operation of either synchronization. With the app's own two stops and real time, both
    /// ways of ending take the one limit, not the sum of two, and the app ends once.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Both_synchronizations_stuck_at_once_delay_the_end_by_one_limit_only(bool isUpdate) => UiThreadPump.RunAsync(async () =>
    {
        var t = await Scene.OnAsync();
        t.Workflow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stuck = new ManualResetEventSlim();
        var personal = new PersonalSyncCoordinator(new StuckPersonalSync(stuck), new FakePersonalSyncConflictResolutionService(), new Clock());
        _ = Task.Run(personal.Start);
        _ = t.Coordinator.SyncNowAsync();
        await t.UntilAsync(() => t.Workflow.Calls.Count == 2 && personal.CurrentStatus.IsSyncRunning);
        var ends = 0;
        var sequence = new AppShutdownSequence(
            _ => Task.FromResult(true),
            () => App.StopPlacementSyncAsync(t.Coordinator, NullLogger.Instance),
            () => App.StopPersonalSyncAsync(personal, NullLogger.Instance),
            () => Task.CompletedTask, () => false, () => { }, () => ends++, NullLogger.Instance);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (isUpdate)
        {
            await sequence.CloseForUpdateAsync();
        }
        else
        {
            Assert.True(sequence.OnRequested());
            await sequence.Pending;
        }

        Assert.Equal(1, ends);
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 3.5);
        stuck.Set();
        t.Workflow.Gate.SetResult();
    });

    private sealed class StuckPersonalSync(ManualResetEventSlim gate) : IPersonalSyncService
    {
        public Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default)
        {
            gate.Wait(TimeSpan.FromSeconds(20), CancellationToken.None); // ignores being cancelled and keeps its thread
            return Task.FromResult(PersonalSyncResult.Disabled());
        }
    }

    internal static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "AGENT_BUILD_SPEC.md")))
        {
            root = root.Parent;
        }

        return root.FullName;
    }

    private sealed class Scene
    {
        private readonly PlacementLocalChanges _changes = new();
        private readonly NotifyingAdmissionsRosterStore _roster;

        private Scene(bool isOn)
        {
            Settings.Current = new PlacementSyncSettings(isOn, Folder);
            _roster = new NotifyingAdmissionsRosterStore(new Roster(), _changes);
            Coordinator = new PlacementSyncCoordinator(Workflow, Settings, new Recovery(), _changes, new PlacementOpenEntries(), new Clock(), delay: Time.Delay);
            Sequence = new AppShutdownSequence(
                _ => { Steps.Add("save"); return Task.FromResult(CanSave); },
                () => { Steps.Add("placement"); return Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit); },
                () => { Steps.Add("personal"); return Task.CompletedTask; },
                () => { Steps.Add("others"); return Task.CompletedTask; },
                () =>
                {
                    var isFirst = !Steps.Contains("held");
                    if (isFirst)
                    {
                        Steps.Add("held");
                    }

                    return isFirst;
                },
                () => Steps.Add("resumed"),
                () => { Steps.Add("end"); Ends++; },
                NullLogger.Instance);
        }

        public Workflow Workflow { get; } = new();

        public Store Settings { get; } = new();

        public ManualTime Time { get; } = new();

        public PlacementSyncCoordinator Coordinator { get; }

        public PlacementSyncOverview Now => Coordinator.Current;

        public AppShutdownSequence Sequence { get; }

        public List<string> Steps { get; } = [];

        public int Ends { get; private set; }

        public bool CanSave { get; set; } = true;

        public static async Task<Scene> OnAsync(bool isOn = true)
        {
            var t = new Scene(isOn);
            await t.Coordinator.StartAsync();
            await t.UntilAsync(() => !isOn || t.Now.Activity == PlacementSyncActivity.LocalComplete);
            return t;
        }

        public void SaveSomething() => _roster.ApplyEditAsync(null!).GetAwaiter().GetResult();

        public async Task UntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 5000 && !condition(); i++)
            {
                await Task.Delay(1);
            }

            Assert.True(condition());
        }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class ManualTime
    {
        private readonly List<(TimeSpan Wait, TaskCompletionSource Done)> _waiting = [];

        public Task Delay(TimeSpan wait, CancellationToken stop)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            stop.Register(() => done.TrySetCanceled(stop));
            lock (_waiting)
            {
                _waiting.Add((wait, done));
            }

            return done.Task;
        }

        public async Task PassAsync(TimeSpan wait)
        {
            for (var i = 0; i < 5000; i++)
            {
                lock (_waiting)
                {
                    if (_waiting.FirstOrDefault(w => w.Wait == wait && !w.Done.Task.IsCompleted).Done is { } due)
                    {
                        due.SetResult();
                        return;
                    }
                }

                await Task.Delay(1);
            }

            Assert.Fail($"nothing waits {wait}");
        }
    }

    private sealed class Recovery : IPlacementRestoreRecovery
    {
        public PlacementRestoreState Check() => PlacementRestoreState.None;

        public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Roster : IAdmissionsRosterStore
    {
        public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdmissionsRosterEditResult(AdmissionsRoster.Empty, true, []));
    }

    private sealed class Store : IPlacementSyncSettingsStore
    {
        public PlacementSyncSettings Current { get; set; } = PlacementSyncSettings.Off;

        public Task<PlacementSyncSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(PlacementSyncSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }

    /// <summary>Only passes; ignores being cancelled, as a system that keeps a file does.</summary>
    private sealed class Workflow : IPlacementSyncWorkflow
    {
        public List<string> Calls { get; } = [];

        public TaskCompletionSource? Gate { get; set; }

        public async Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add("Finish");
            }

            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return new PlacementSyncPassResult(PlacementSyncStatus.Completed);
        }

        public Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncConfirmResult> ConfirmAsync(
            PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
