using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D4: the production pieces together — the saved choice, the coordinator, the real workflow, stores and files — on simulated
/// computers that each have their own copy of the folder. Time passes when a test says so. Synthetic names; no cloud service, no network.
/// </summary>
public sealed class Phase43D4PlacementSyncIntegrationTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly PlacementField Close = PlacementField.Close("guest-services");

    private readonly SyncSimulation _cloud = new();
    private readonly List<Computer> _running = [];

    public void Dispose()
    {
        foreach (var computer in _running)
        {
            computer.Coordinator.StopAsync(TimeSpan.Zero).GetAwaiter().GetResult();
        }

        _cloud.Dispose();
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

    // ----- The saved choice -----

    [Fact]
    public async Task No_file_is_off_and_loading_writes_nothing()
    {
        var path = Path.Combine(_cloud.Add("x").Local, "placement-sync.json");
        Assert.Equal(PlacementSyncSettings.Off, await new FilePlacementSyncSettingsStore(path).LoadAsync());
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"Folder\":\"/synthetic\"}")]
    [InlineData("{\"IsEnabled\":\"yes\",\"Folder\":\"/synthetic\"}")]
    public async Task Anything_that_cannot_be_read_completely_is_off_and_is_left_as_it_is(string text)
    {
        var path = Path.Combine(_cloud.Add("x").Local, "placement-sync.json");
        await File.WriteAllTextAsync(path, text);
        var loaded = await new FilePlacementSyncSettingsStore(path).LoadAsync();
        Assert.False(loaded.IsEnabled);
        Assert.True(loaded.IsUnreadable);
        Assert.Equal(text, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task The_choice_and_its_folder_are_kept_and_nothing_else()
    {
        var path = Path.Combine(_cloud.Add("x").Local, "placement-sync.json");
        var store = new FilePlacementSyncSettingsStore(path);
        await store.SaveAsync(new PlacementSyncSettings(true, "/synthetic/sync"));
        Assert.Equal(new PlacementSyncSettings(true, "/synthetic/sync"), await store.LoadAsync());
        await store.SaveAsync(new PlacementSyncSettings(false, "/synthetic/sync"));
        Assert.Equal(new PlacementSyncSettings(false, "/synthetic/sync"), await store.LoadAsync());
        Assert.Equal(["Folder", "IsEnabled"], System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path)).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!)); // no temporary file left
    }

    // ----- Off until confirmed, in the app -----

    [Fact]
    public void The_app_saves_the_choice_on_only_from_a_confirmed_comparison()
    {
        var root = RepositoryRoot();
        var sources = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText);

        // One place writes "on", in one method; everything that reaches that method is a confirmation by the user.
        Assert.Equal(["src/Carowinds.Passdown.Application/Placement/Sync/PlacementSyncCoordinator.cs"],
            sources.Where(s => s.Value.Contains("new PlacementSyncSettings(true", StringComparison.Ordinal)).Select(s => s.Key));
        Assert.Equal(
            [
                "src/Carowinds.Passdown.Application/Placement/Sync/PlacementSyncCoordinator.cs",
                "src/Carowinds.Passdown.Application/Placement/Sync/PlacementSyncSettings.cs",
                "src/Carowinds.Passdown.Desktop/App.axaml.cs", // only makes the store and hands it to the coordinator
                "src/Carowinds.Passdown.Infrastructure/Placement/FilePlacementSyncSettingsStore.cs",
            ],
            sources.Where(s => s.Value.Contains("IPlacementSyncSettingsStore", StringComparison.Ordinal)).Select(s => s.Key).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(".SaveAsync(", sources["src/Carowinds.Passdown.Desktop/App.axaml.cs"].Split("IPlacementSyncSettingsStore")[1].Split('\n')[0], StringComparison.Ordinal);
        var coordinator = sources["src/Carowinds.Passdown.Application/Placement/Sync/PlacementSyncCoordinator.cs"] + sources["src/Carowinds.Passdown.Application/Placement/Sync/PlacementSyncCoordinator.Workflow.cs"];
        Assert.Equal(3, CountOf(coordinator, "TurnOnAsync(")); // its definition; TryEnable (the confirmed folder, unchanged); JoinedAsync
        Assert.Equal(3, CountOf(coordinator, "JoinedAsync(")); // Phase 43D4A: its definition; ConfirmAsync and FinishAsync of a confirmation
        Assert.Equal(1, CountOf(coordinator, "TrySaveAsync(new PlacementSyncSettings(true"));
        Assert.Equal(1, CountOf(coordinator, "owner.JoinedAsync(preview.Destination.Folder, pass"));
        Assert.Equal(1, CountOf(coordinator, "owner.JoinedAsync(folder, pass"));

        // Nothing of Personal Sync decides it, or is decided by it.
        Assert.All(sources.Where(s => s.Key.Contains("/PersonalSync/", StringComparison.Ordinal) || s.Key.EndsWith("PersonalSyncCoordinator.cs", StringComparison.Ordinal)),
            s => Assert.DoesNotContain("PlacementSync", s.Value, StringComparison.Ordinal));
        var settingsView = sources["src/Carowinds.Passdown.Desktop/ViewModels/PlacementSyncSettingsViewModel.cs"];
        Assert.DoesNotContain("IPlacementSyncSettingsStore", settingsView, StringComparison.Ordinal);
        Assert.DoesNotContain("IPersonalSync", settingsView, StringComparison.Ordinal);

        // The scheduled refresh (the app closed) never starts it.
        Assert.All(sources.Where(s => s.Key.Contains("/ScheduledRefresh/", StringComparison.Ordinal)), s => Assert.DoesNotContain("Placement", s.Value, StringComparison.Ordinal));
        var app = sources["src/Carowinds.Passdown.Desktop/App.axaml.cs"];
        Assert.Equal(1, CountOf(app, "StartPlacementSync(placementSync"));
        Assert.True(app.IndexOf("StartPlacementSync(placementSync", StringComparison.Ordinal) > app.IndexOf("desktop.MainWindow = mainWindow", StringComparison.Ordinal));

        static int CountOf(string text, string part) => text.Split(part).Length - 1;
    }

    [Fact]
    public async Task An_upgraded_computer_with_Placement_data_and_a_Personal_Sync_folder_stays_off()
    {
        // Placement data, a Personal Sync folder with its identity, and even other computers' Placement files: none of it is consent.
        var other = _cloud.Add("other");
        await other.SetAsync(Day, Open, "Synthetic Rivera");
        await other.JoinAsync();
        var a = await StartAsync("a", other.Folder);
        await a.Sim.SetAsync(Day, Close, "Synthetic Patel");
        await a.Coordinator.StartAsync();
        await a.SaveAsync(Day, Open, "Synthetic Kim");
        a.Coordinator.Request(PlacementSyncTrigger.Periodic);
        await a.Coordinator.SyncNowAsync();

        Assert.Equal(PlacementSyncActivity.Disabled, a.Coordinator.Current.Activity);
        Assert.False(Directory.Exists(a.Sim.State));
        Assert.False(File.Exists(a.SettingsPath));
        Assert.Equal([other.Id], Directory.GetDirectories(other.Exchange).Select(Path.GetFileName));
        Assert.Empty(a.Time.Waiting);
    }

    // ----- Two computers -----

    [Fact]
    public async Task Confirmed_on_two_computers_a_saved_change_arrives_by_itself_and_typing_waits()
    {
        var a = await StartAsync("a");
        var b = await StartAsync("b");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        Assert.True((await a.Settings.LoadAsync()).IsEnabled);
        SyncSimulation.Deliver(a.Sim, b.Sim);
        CopySpace(a.Sim, b.Sim);
        await b.ConfirmAsync();
        Assert.Equal("Synthetic Rivera", await b.Sim.GetAsync(Day, Open));

        // A change saved on b goes out five seconds after the last save, without anyone asking.
        await b.SaveAsync(Day, Close, "Synthetic Patel");
        Assert.Equal(PlacementSyncActivity.ChangesWaiting, b.Coordinator.Current.Activity);
        await b.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        await UntilAsync(() => b.Coordinator.Current.Activity == PlacementSyncActivity.LocalComplete);
        SyncSimulation.Deliver(b.Sim, a.Sim);

        // a is typing in that field: it is not replaced, and is fetched once the entry is left.
        a.Entries.Set([(Day, Close)]);
        await a.Time.PassAsync(PlacementSyncCoordinator.PeriodicInterval);
        await UntilAsync(() => a.Coordinator.Current.Activity == PlacementSyncActivity.LocalComplete && a.Received.Count == 0 && a.Time.Waiting.Count == 1);
        Assert.Equal(string.Empty, await a.Sim.GetAsync(Day, Close));
        a.Entries.Set([]);
        await a.Time.PassAsync(PlacementSyncCoordinator.QuietTime);
        await UntilAsync(() => a.Received.Count == 1);
        Assert.Equal("Synthetic Patel", await a.Sim.GetAsync(Day, Close));
        Assert.Equal([Day], a.Received[0].Dates!);
        Assert.False(a.Received[0].ChangesSetup);
    }

    [Fact]
    public async Task Only_Placement_files_are_written_and_Personal_Sync_is_never_started()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        await a.Coordinator.SyncNowAsync();

        // The folder's identity is the one file outside Placement's own folder, as approved (43C §13); no drafts, notes or ERT.
        var written = Directory.GetFiles(a.Sim.Folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(a.Sim.Folder, f).Replace('\\', '/')).ToArray();
        Assert.All(written, f => Assert.True(f.StartsWith("Carowinds Operations Sync/admissions-placement/", StringComparison.Ordinal) || f == "Carowinds Operations Sync/manifest.json", f));
        Assert.False(File.Exists(Path.Combine(a.Sim.Local, "sync-config.json")));
    }

    [Fact]
    public async Task Turning_off_keeps_everything_and_the_same_folder_goes_on_without_comparing_again()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        var published = a.Sim.Outbox();
        await a.Coordinator.DisableAsync();
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        Assert.Equal(published, a.Sim.Outbox()); // nothing published while off
        Assert.Equal(new PlacementSyncSettings(false, a.Sim.Folder), await a.Settings.LoadAsync());
        Assert.Single(await a.Coordinator.Workflow.ListBackupsAsync());

        Assert.Equal(PlacementSyncEnableResult.Enabled, await a.Coordinator.TryEnableAsync(a.Sim.Folder));
        await UntilAsync(() => a.Coordinator.Current.Activity == PlacementSyncActivity.LocalComplete);
        Assert.NotEqual(published, a.Sim.Outbox()); // what waited is published now
        Assert.Single(await a.Coordinator.Workflow.ListBackupsAsync()); // no second comparison, so no second backup
    }

    [Fact]
    public async Task Another_folder_needs_its_own_comparison_and_the_old_one_stays_in_use_until_then()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        var other = Directory.CreateDirectory(Path.Combine(a.Sim.Root, "other folder")).FullName;
        Assert.Equal(PlacementSyncEnableResult.SetupNeeded, await a.Coordinator.TryEnableAsync(other));
        Assert.Equal(a.Sim.Folder, a.Coordinator.Current.Folder);
        Assert.Empty(Directory.GetFileSystemEntries(other));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await a.Coordinator.Workflow.CombineAsync(other, null!)).Status);
        await a.Coordinator.SyncNowAsync();
        Assert.Equal(PlacementSyncActivity.LocalComplete, a.Coordinator.Current.Activity);
    }

    [Fact]
    public async Task A_restore_turns_Placement_Sync_off_and_after_a_restart_it_is_still_off()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        Assert.Equal(PlacementRestoreStatus.Restored, await a.Coordinator.Workflow.RestoreAsync((await a.Coordinator.Workflow.ListBackupsAsync())[0].Id));
        Assert.False((await a.Settings.LoadAsync()).IsEnabled);
        Assert.Contains(a.Received, r => r.Fields is null);

        var again = await StartAsync("a", restart: a);
        await again.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.Disabled, again.Coordinator.Current.Activity);
        Assert.Equal(PlacementSyncEnableResult.SetupNeeded, await again.Coordinator.TryEnableAsync(a.Sim.Folder)); // compared again first
    }

    [Fact]
    public async Task A_restore_interrupted_before_the_choice_was_saved_is_off_at_the_next_start()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        var workflow = new PlacementSyncWorkflow(a.Sim.Placement, a.Sim.Rules, a.Sim.Roster, a.Sim.Local, a.Sim.State, a.Backups);
        workflow.At = at => { if (at == "SyncStopped") { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(async () => await workflow.RestoreAsync((await workflow.ListBackupsAsync())[0].Id)); // the app stopped
        Assert.True((await a.Settings.LoadAsync()).IsEnabled);

        var again = await StartAsync("a", restart: a);
        await again.Coordinator.StartAsync();
        Assert.Equal(PlacementSyncActivity.RecoveryRequired, again.Coordinator.Current.Activity);
        Assert.False((await again.Settings.LoadAsync()).IsEnabled);
        Assert.Empty(again.Time.Waiting);
    }

    [Fact]
    public async Task A_restart_with_saved_changes_publishes_them_at_the_start()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        await a.SaveAsync(Day, Close, "Synthetic Patel"); // saved, then the app ends before the quiet time
        var published = a.Sim.Outbox();
        await a.Coordinator.StopAsync(TimeSpan.Zero);

        var again = await StartAsync("a", restart: a);
        await again.Coordinator.StartAsync();
        await UntilAsync(() => again.Coordinator.Current.Activity == PlacementSyncActivity.LocalComplete);
        Assert.NotEqual(published, again.Sim.Outbox());
    }

    [Fact]
    public async Task An_unavailable_folder_at_the_start_is_said_and_nothing_is_created()
    {
        var a = await StartAsync("a");
        await a.Sim.SetAsync(Day, Open, "Synthetic Rivera");
        await a.ConfirmAsync();
        await a.Coordinator.StopAsync(TimeSpan.Zero);
        Directory.Move(a.Sim.Folder, a.Sim.Folder + " (away)");

        var again = await StartAsync("a", restart: a);
        await again.Coordinator.StartAsync();
        await UntilAsync(() => again.Coordinator.Current.Activity == PlacementSyncActivity.DestinationUnavailable);
        Assert.False(Directory.Exists(a.Sim.Folder));
        Assert.True(again.Coordinator.Current.IsEnabled);
        await again.SaveAsync(Day, Close, "Synthetic Patel"); // Placement itself keeps working
        Assert.Equal("Synthetic Patel", await again.Sim.GetAsync(Day, Close));
    }

    // ----- Helpers -----

    internal static void CopySpace(SimulatedComputer from, SimulatedComputer to)
    {
        var manifest = Path.Combine(SyncPathService.GetSyncFolderPath(from.Folder), "manifest.json");
        File.Copy(manifest, Path.Combine(SyncPathService.GetSyncFolderPath(to.Folder), "manifest.json"), overwrite: true);
    }

    private async Task<Computer> StartAsync(string name, string? folder = null, Computer? restart = null)
    {
        var sim = restart?.Sim ?? (folder is null ? _cloud.Add(name) : new SimulatedComputer(Path.Combine(Path.GetDirectoryName(_cloud.Add(name).Root)!, name + "-shared")) { Folder = folder });
        if (restart is not null)
        {
            sim.Restart();
        }

        var computer = new Computer(sim);
        _running.Add(computer);
        await Task.CompletedTask;
        return computer;
    }

    internal static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 10000 && !condition(); i++)
        {
            await Task.Delay(1);
        }

        Assert.True(condition(), "never happened");
    }

    internal sealed class Computer
    {
        private readonly NotifyingPlacementStore _screen;

        public Computer(SimulatedComputer sim)
        {
            Sim = sim;
            var changes = new PlacementLocalChanges();
            _screen = new NotifyingPlacementStore(sim.Placement, changes);
            Settings = new FilePlacementSyncSettingsStore(SettingsPath);
            var workflow = Workflow = new PlacementSyncWorkflow(sim.Placement, sim.Rules, sim.Roster, sim.Local, sim.State, Backups, Entries);
            Coordinator = new PlacementSyncCoordinator(
                workflow, Settings, new PlacementRestoreRecovery(sim.State, workflow.FinishRestoreAsync), changes, Entries, new Clock(), delay: Time.Delay);
            Coordinator.Received += (_, e) =>
            {
                lock (Received)
                {
                    Received.Add(e);
                }
            };
        }

        public SimulatedComputer Sim { get; }

        public string SettingsPath => Path.Combine(Sim.Local, "placement-sync.json");

        public string Backups => Path.Combine(Sim.Local, "placement-backups");

        public FilePlacementSyncSettingsStore Settings { get; }

        public PlacementOpenEntries Entries { get; } = new();

        public PlacementSyncWorkflow Workflow { get; }

        public ManualTime Time { get; } = new();

        public PlacementSyncCoordinator Coordinator { get; }

        public List<PlacementSyncReceivedEventArgs> Received { get; } = [];

        /// <summary>As Placement saves: through the store the screens use.</summary>
        public async Task SaveAsync(DateOnly date, PlacementField field, string value)
        {
            var saved = (await _screen.LoadDayAsync(date)).Value(field);
            Assert.Empty((await _screen.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, saved, value)]))).Conflicts);
        }

        /// <summary>As the comparison screen does: compare, then confirm exactly that.</summary>
        public async Task ConfirmAsync()
        {
            await Coordinator.StartAsync();
            var preview = await Coordinator.Workflow.CompareAsync(Sim.Folder);
            var result = await Coordinator.Workflow.ConfirmAsync(preview);
            Assert.Equal(PlacementSyncStatus.Completed, result.Status);
            Assert.True(Coordinator.Current.IsEnabled);
            Received.Clear();
        }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    }

    internal sealed class ManualTime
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
            await UntilAsync(() => Waiting.Contains(wait));
            TaskCompletionSource due;
            lock (_waiting)
            {
                due = _waiting.Last(w => w.Wait == wait && !w.Done.Task.IsCompleted).Done;
            }

            due.TrySetResult();
        }
    }
}
