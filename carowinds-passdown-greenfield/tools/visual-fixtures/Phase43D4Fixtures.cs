using Avalonia.Threading;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// Phase 43D4: Settings → Placement Sync, its notice and the screens it opens, inside the app's own window. A status is set directly on a
/// stand-in coordinator; the comparison, backups and Placement data are real files of the simulated computers of
/// <see cref="PlacementSyncLab"/> (synthetic names, a new temporary folder, no cloud service).
/// </summary>
internal static class Phase43D4Fixtures
{
    public const string ShownFolder = @"C:\Users\associate\OneDrive - Personal\Carowinds Operations Sync";

    /// <summary>The simulated computers of the shot being taken; removed with the process.</summary>
    public static PlacementSyncLab? Lab { get; private set; }

    public static PlacementSyncLab NewLab(string scenario)
    {
        Lab?.Dispose();
        Lab = Wait(PlacementSyncLab.CreateAsync(scenario));
        return Lab;
    }

    /// <summary>A Settings section whose status is <paramref name="now"/>; its screens open over <paramref name="lab"/>'s real workflow.</summary>
    public static PlacementSyncSettingsViewModel Settings(PlacementSyncOverview now, PlacementSyncLab? lab = null, string? pick = null, IPlacementSyncDateIssues? dates = null, int failsAt = 0) =>
        new(new StandIn(now, lab, failsAt), new FakeSyncFolderPicker { NextResult = pick }, new ImmediateUiDispatcher(), dates: dates);

    public static PlacementSyncOverview On(PlacementSyncActivity activity, int conflicts = 0, PlacementSyncStatus? last = null, string? manyDates = null) =>
        new(activity, true, ShownFolder, conflicts, activity == PlacementSyncActivity.ChangesWaiting, new DateTimeOffset(2026, 10, 17, 14, 42, 0, TimeSpan.Zero), last, manyDates);

    public static readonly PlacementSyncOverview Off = new(PlacementSyncActivity.Disabled, false, null);

    /// <summary>What a pass does: a name from another computer is written into the file, then the screens are told.</summary>
    public static void Arrive(Fixture f, DateOnly date, PlacementField field, string value)
    {
        var store = Lab!.Here.Placement;
        var saved = Wait(store.LoadDayAsync(date)).Value(field);
        Wait(store.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, saved, value)])));
        var change = new PlacementSyncReceivedEventArgs([$"day/{date:yyyy-MM-dd}/x"]);
        f.Vm.Placement?.Receive(change);
        f.Vm.Associate.MorningMessage.RefreshPlacement(change.Dates);
        Pump();
    }

    /// <summary>The two same-named locations of the "PlacesJoined" computers are combined here.</summary>
    public static void Combine(PlacementSyncLab lab)
    {
        var merge = Wait(lab.Here.Workflow.GetReviewAsync())!.SamePlaces[0];
        Wait(lab.Here.Workflow.CombineAsync(lab.Folder, merge));
    }

    /// <summary>Waits until the screen the section opened has finished looking (no fixed time).</summary>
    public static void Opened(PlacementSyncSettingsViewModel settings)
    {
        for (var i = 0; i < 3000 && (settings.Screen is null || settings.Screen.Stage == PlacementSyncStage.Working || settings.IsBusy); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Pump();
    }

    public static void Pump()
    {
        for (var i = 0; i < 30; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    public static T Wait<T>(Task<T> task)
    {
        for (var i = 0; i < 3000 && !task.IsCompleted; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        return task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private sealed class StandIn(PlacementSyncOverview now, PlacementSyncLab? lab, int failsAt) : IPlacementSyncCoordinator
    {
        // The screens get the real coordinator's turn-taking workflow, as in the app; it is never started, so no pass runs by itself.
        private readonly Lazy<IPlacementSyncWorkflow> _workflow = new(() => lab is null
            ? throw new InvalidOperationException("No screens in this shot.")
            : new PlacementSyncCoordinator(
                failsAt > 0 ? Phase43D4AFixtures.FailingAt(lab.Here.Workflow, failsAt) : lab.Here.Workflow,
                new Carowinds.Passdown.Infrastructure.Placement.FilePlacementSyncSettingsStore(Path.Combine(lab.Here.Local, "placement-sync.json")),
                lab.Here.Recovery,
                new PlacementLocalChanges(),
                new PlacementOpenEntries(),
                new Clock(),
                delay: (_, token) => Task.Delay(Timeout.Infinite, token)).Workflow);

        public PlacementSyncOverview Current => now;

        public event EventHandler? Changed { add { } remove { } }

        public event EventHandler<PlacementSyncReceivedEventArgs>? Received { add { } remove { } }

        public IPlacementSyncWorkflow Workflow => _workflow.Value;

        public Task StartAsync() => Task.CompletedTask;

        public void Request(PlacementSyncTrigger trigger) { }

        public Task SyncNowAsync() => Task.CompletedTask;

        public Task<PlacementSyncEnableResult> TryEnableAsync(string folder) => Task.FromResult(PlacementSyncEnableResult.SetupNeeded);

        public Task DisableAsync() => Task.CompletedTask;

        public IDisposable Hold() => new Release();

        public Task StopAsync(TimeSpan limit) => Task.CompletedTask;

        private sealed class Release : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class Clock : Carowinds.Passdown.Application.Time.IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
