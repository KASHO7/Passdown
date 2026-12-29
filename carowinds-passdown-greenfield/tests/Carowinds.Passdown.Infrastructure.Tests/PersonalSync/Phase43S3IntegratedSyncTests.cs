using System.Text.Json;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using PersonalComputer = Carowinds.Passdown.Infrastructure.Tests.PersonalSync.Phase43S1LostEditTests.Computer;
using PlacementComputer = Carowinds.Passdown.Infrastructure.Tests.Placement.Sync.Phase43D4PlacementSyncIntegrationTests.Computer;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// Phase 43S3: Personal Sync and Placement Sync in one folder, with the real services, coordinators, database and files. Every simulated
/// computer has its own copy of the folder; copying files stands in for the cloud client. Synthetic names, no cloud service.
/// </summary>
public sealed class Phase43S3IntegratedSyncTests : IDisposable
{
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly SyncEntityType[] Types = [SyncEntityType.AssociateDraft, SyncEntityType.OperationalNote, SyncEntityType.MonthlyErt, SyncEntityType.ErtDateOverride];

    private readonly SyncSimulation _cloud = new();
    private readonly List<Machine> _running = [];

    public void Dispose()
    {
        foreach (var machine in _running)
        {
            machine.StopAsync().GetAwaiter().GetResult();
        }

        SqliteConnection.ClearAllPools();
        _cloud.Dispose();
    }

    // ----- One folder -----

    /// <summary>Whichever creates the folder's identity first: the other one must use the same, not replace it.</summary>
    [Fact]
    public async Task The_identity_of_a_new_folder_is_created_once_however_many_ask_at_the_same_moment()
    {
        for (var round = 0; round < 40; round++)
        {
            var folder = Path.Combine(_cloud.Add($"m{round}").Root, "new");
            Directory.CreateDirectory(folder);
            using var start = new Barrier(4);
            var ids = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    return SyncManifestService.WriteIdentityAsync(folder, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
                },
                TaskCreationOptions.LongRunning).Unwrap()));

            Assert.All(ids, id => Assert.Equal(SyncManifestOutcome.Ready, id.Outcome));
            Assert.Single(ids.Select(id => id.SyncSpaceId).Distinct());
            Assert.Equal(ids[0].SyncSpaceId, (await SyncManifestService.WriteIdentityAsync(folder, Guid.NewGuid(), DateTimeOffset.UnixEpoch)).SyncSpaceId);
            Assert.Single(Directory.GetFiles(SyncPathService.GetSyncFolderPath(folder))); // no temporary file left
        }
    }

    [Fact]
    public async Task Passes_at_the_same_time_write_only_their_own_files_and_everything_arrives()
    {
        var (a, b) = await TwoThatAgreeAsync();
        for (var round = 1; round <= 5; round++)
        {
            foreach (var type in Types)
            {
                await a.Personal.SaveAsync(type, 100 + round);
            }

            await a.Placement.SaveAsync(SyncSimulation.Day, Open, $"Synthetic Name {round}");
            var identity = await File.ReadAllBytesAsync(SyncPathService.GetManifestFilePath(a.Personal.Folder));

            await a.BothPassesAsync();
            Assert.Equal(identity, await File.ReadAllBytesAsync(SyncPathService.GetManifestFilePath(a.Personal.Folder)));
            DeliverEverything(a, b);
            await b.BothPassesAsync();

            Assert.Empty(await b.Personal.Conflicts.ListAsync());
            Assert.Equal(0, b.Placement.Coordinator.Current.Conflicts);
            foreach (var type in Types)
            {
                Assert.Equal(100 + round, await b.Personal.ReadAsync(type));
            }

            Assert.Equal($"Synthetic Name {round}", await b.Placement.Sim.GetAsync(SyncSimulation.Day, Open));
        }

        // Alone, each leaves every file of the other as it is, its unknown and temporary files included.
        var stray = Path.Combine(b.Placement.Sim.Exchange, b.Placement.Sim.Id, "setup.json.tmp-0123456789abcdef0123456789abcdef");
        await File.WriteAllTextAsync(stray, "unfinished");
        File.SetLastWriteTimeUtc(stray, DateTime.UtcNow.AddDays(-30));
        await b.Personal.SaveAsync(SyncEntityType.AssociateDraft, 300);
        var placements = FilesOf(b, isPlacement: true);
        await b.Personal.Sync.RunAsync();
        Assert.Equal(placements, FilesOf(b, isPlacement: true));

        await b.Placement.SaveAsync(SyncSimulation.Day, Open, "Synthetic Other");
        var personal = FilesOf(b, isPlacement: false);
        await b.Placement.Coordinator.SyncNowAsync();
        Assert.Equal(personal, FilesOf(b, isPlacement: false));
        Assert.NotEqual(placements, FilesOf(b, isPlacement: true));
    }

    /// <summary>Both computers used an empty folder offline at first, so each wrote an identity and the cloud keeps one of them.</summary>
    [Fact]
    public async Task Two_computers_that_started_the_folder_at_the_same_moment_lose_nothing_of_either_kind()
    {
        var (a, b) = (Start("a", 1), Start("b", 2));
        var (type, value) = (SyncEntityType.AssociateDraft, 111);
        foreach (var machine in new[] { a, b })
        {
            await machine.Personal.SaveAsync(type, value);
            await machine.Placement.Sim.SetAsync(SyncSimulation.Day.AddDays(value), Open, $"Synthetic {value}");
            await machine.Placement.ConfirmAsync();
            await machine.Personal.Sync.RunAsync();
            value += 111;
        }

        DeliverEverything(a, b); // the cloud keeps A's identity and A's draft under the shared name
        var before = FilesOf(b, isPlacement: false);
        Assert.Equal(PersonalSyncOutcome.Paused, (await b.Personal.Sync.RunAsync()).Outcome); // another identity: the user says whether it is the same folder
        Assert.Equal(before, FilesOf(b, isPlacement: false));
        var identity = (await SyncManifestService.ReadAsync(b.Personal.Folder)).SyncSpaceId!.Value;
        var settings = new PersonalSyncSettingsService(b.Personal.Configuration, new SyncFolderValidator(), new Phase43S1LostEditTests.FakeOneDriveLocationSuggestionProvider(), new Phase43S1LostEditTests.FakeDeviceIdProvider(b.DeviceId),
            new FakeClock(DateTimeOffset.UnixEpoch), stateRepository: b.Personal.States);
        await settings.DecideIdentityAsync(b.Personal.Folder, identity, isSameFolder: true);
        await b.BothPassesAsync();
        var conflict = Assert.Single(await b.Personal.Conflicts.ListAsync());
        Assert.Equal(222, await b.Personal.ReadAsync(type));
        Assert.Equal(PlacementSyncActivity.LocalComplete, b.Placement.Coordinator.Current.Activity);

        Assert.Equal(ConflictResolutionOutcome.Resolved, (await b.Personal.Resolution.ResolveKeepLocalAsync(type, conflict.EntityId)).Outcome);
        DeliverEverything(b, a);
        await a.BothPassesAsync();
        Assert.Equal(222, await a.Personal.ReadAsync(type));
        foreach (var machine in new[] { a, b })
        {
            Assert.Equal("Synthetic 111", await machine.Placement.Sim.GetAsync(SyncSimulation.Day.AddDays(111), Open));
            Assert.Equal("Synthetic 222", await machine.Placement.Sim.GetAsync(SyncSimulation.Day.AddDays(222), Open));
        }
    }

    [Fact]
    public async Task While_the_folder_is_away_both_say_so_and_keep_the_edits_and_afterwards_both_go_out()
    {
        var (a, b) = await TwoThatAgreeAsync();
        Directory.Move(a.Personal.Folder, a.Personal.Folder + " away");
        await a.Personal.SaveAsync(SyncEntityType.AssociateDraft, 111);
        await a.Placement.SaveAsync(SyncSimulation.Day, Open, "Synthetic Offline");
        a.Coordinator.Start();
        await Phase43D4PlacementSyncIntegrationTests.UntilAsync(() => a.Coordinator.CurrentStatus is { IsSyncRunning: false, LastAttemptUtc: not null });
        await a.Placement.Coordinator.SyncNowAsync();

        Assert.Equal(PersonalSyncAutomationState.Offline, a.Coordinator.CurrentStatus.State);
        Assert.Equal(PlacementSyncActivity.DestinationUnavailable, a.Placement.Coordinator.Current.Activity);
        Assert.False(Directory.Exists(a.Personal.Folder)); // neither makes a new one

        Directory.Move(a.Personal.Folder + " away", a.Personal.Folder);
        a = await RestartAsync(a);
        await a.BothPassesAsync();
        DeliverEverything(a, b);
        await b.BothPassesAsync();
        Assert.Equal(111, await b.Personal.ReadAsync(SyncEntityType.AssociateDraft));
        Assert.Equal("Synthetic Offline", await b.Placement.Sim.GetAsync(SyncSimulation.Day, Open));
    }

    [Fact]
    public async Task Restoring_Placement_changes_nothing_of_Personal_Sync_and_Personal_Sync_goes_on()
    {
        var (a, b) = await TwoThatAgreeAsync();
        await a.Placement.SaveAsync(SyncSimulation.Day, Open, "Synthetic Later");
        await a.BothPassesAsync();
        var personal = FilesOf(a, isPlacement: false);

        Assert.Equal(PlacementRestoreStatus.Restored, await a.Placement.Coordinator.Workflow.RestoreAsync((await a.Placement.Coordinator.Workflow.ListBackupsAsync())[0].Id));
        Assert.Equal(personal, FilesOf(a, isPlacement: false));
        Assert.False(a.Placement.Coordinator.Current.IsEnabled);

        await a.Personal.SaveAsync(SyncEntityType.OperationalNote, 111);
        Assert.Equal(1, (await a.Personal.Sync.RunAsync()).ExportedCount);
        DeliverEverything(a, b);
        await b.BothPassesAsync();
        Assert.Equal(111, await b.Personal.ReadAsync(SyncEntityType.OperationalNote));
    }

    // ----- Ending the app; closing the window and installing an update both stop the two beside each other -----

    /// <summary>The app ends while both work. What was saved arrives after the next start, once and without a question.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Ending_at_any_moment_loses_nothing_that_was_saved(int seed)
    {
        var random = new Random(seed);
        var (a, b) = await TwoThatAgreeAsync();
        for (var round = 1; round <= 12; round++)
        {
            foreach (var type in Types)
            {
                await a.Personal.SaveAsync(type, 100 + round);
            }

            await a.Placement.SaveAsync(SyncSimulation.Day, Open, $"Synthetic Name {round}");
            a.Coordinator.Start();
            a.Placement.Coordinator.Request(PlacementSyncTrigger.Periodic);
            await Task.Delay(random.Next(0, 25));
            a = await RestartAsync(a);
            AssertThatEveryFileIsWhole(a);

            if (round % 3 == 0) // meanwhile the other computer sees whatever got out
            {
                DeliverEverything(a, b);
                await b.BothPassesAsync();
                Assert.Empty(await b.Personal.Conflicts.ListAsync());
            }
        }

        await a.BothPassesAsync();
        DeliverEverything(a, b);
        await b.BothPassesAsync();
        Assert.Empty(await b.Personal.Conflicts.ListAsync());
        foreach (var type in Types)
        {
            Assert.Equal(112, await b.Personal.ReadAsync(type));
        }

        Assert.Equal("Synthetic Name 12", await b.Placement.Sim.GetAsync(SyncSimulation.Day, Open));
    }

    /// <summary>
    /// The narrowest moment: the file is in the folder, but the app is gone before it is recorded. The database then doesn't know the file, as after
    /// a loss of the database (Stage 4), so a later edit here is not put over it silently: this computer asks, the other one doesn't.
    /// </summary>
    [Theory]
    [InlineData(SyncEntityType.AssociateDraft)]
    [InlineData(SyncEntityType.OperationalNote)]
    [InlineData(SyncEntityType.MonthlyErt)]
    [InlineData(SyncEntityType.ErtDateOverride)]
    public async Task Ending_between_writing_a_file_and_recording_it_loses_nothing_and_asks_only_here(SyncEntityType type)
    {
        var (a, b) = await TwoThatAgreeAsync();
        await a.Personal.SaveAsync(type, 111);
        var stopped = Phase43S1LostEditTests.CreateComputer(a.Database, a.Personal.Folder, a.DeviceId, restarted: a.Personal, beforeTransaction: async () =>
        {
            if ((await File.ReadAllTextAsync(a.Personal.FileOf(type))).Contains("111", StringComparison.Ordinal))
            {
                throw new StopException();
            }
        });
        await Assert.ThrowsAsync<StopException>(() => stopped.Sync.RunAsync());

        DeliverEverything(a, b); // it may already have been uploaded
        await b.BothPassesAsync();
        Assert.Equal(111, await b.Personal.ReadAsync(type));

        a = await RestartAsync(a);
        await a.Personal.SaveAsync(type, 112);
        await a.BothPassesAsync();
        var question = Assert.Single(await a.Personal.Conflicts.ListAsync());
        Assert.Contains("111", question.RemotePayloadJson, StringComparison.Ordinal);
        Assert.Equal(112, await a.Personal.ReadAsync(type));
        Assert.Equal(ConflictResolutionOutcome.Resolved, (await a.Personal.Resolution.ResolveKeepLocalAsync(type, question.EntityId)).Outcome);
        await a.BothPassesAsync();
        DeliverEverything(a, b);
        await b.BothPassesAsync();
        Assert.Empty(await b.Personal.Conflicts.ListAsync());
        Assert.Equal(112, await b.Personal.ReadAsync(type));
        var atRest = await b.Personal.Sync.RunAsync();
        Assert.Equal((0, 0, 0), (atRest.ImportedCount, atRest.ExportedCount, atRest.ConflictCount));
    }

    // ----- Everything at once -----

    /// <summary>
    /// Random edits of both kinds, passes at the same time, late deliveries and restarts, with a fixed seed. No draft may be replaced by one
    /// that wasn't made from it, no placement may be missing, and in the end all computers show the same.
    /// </summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(3, 4)]
    public async Task No_random_schedule_of_both_loses_anything(int computers, int seed)
    {
        var random = new Random(seed);
        var type = Types[seed % Types.Length];
        var (a, b) = await TwoThatAgreeAsync();
        var all = new List<Machine> { a, b };
        for (var i = 2; i < computers; i++)
        {
            all.Add(await JoinAsync(Start($"c{i}", i + 1), a));
        }

        var madeFrom = new Dictionary<int, HashSet<int>> { [100] = [] };
        var placed = new Dictionary<int, string>();
        var next = 100;
        for (var step = 0; step < 90; step++)
        {
            var i = random.Next(computers);
            switch (random.NextDouble())
            {
                case < 0.2:
                    var before = (await all[i].Personal.ReadAsync(type))!.Value;
                    madeFrom[++next] = [before, .. madeFrom[before]];
                    await all[i].Personal.SaveAsync(type, next);
                    break;
                case < 0.4:
                    placed[i] = $"Synthetic {++next}";
                    await all[i].Placement.SaveAsync(SyncSimulation.Day.AddDays(i), Open, placed[i]);
                    break;
                case < 0.65:
                    await WatchAsync(i, all[i].BothPassesAsync);
                    break;
                case < 0.85:
                    var from = all[random.Next(computers)];
                    if (from != all[i])
                    {
                        DeliverEverything(from, all[i]);
                    }

                    break;
                default:
                    await WatchAsync(i, async () =>
                    {
                        all[i].Coordinator.Start();
                        all[i].Placement.Coordinator.Request(PlacementSyncTrigger.Periodic);
                        await Task.Delay(random.Next(0, 15));
                        all[i] = await RestartAsync(all[i]);
                    });
                    break;
            }
        }

        for (var round = 0; round < 3 * computers; round++)
        {
            for (var i = 0; i < computers; i++)
            {
                await WatchAsync(i, all[i].BothPassesAsync);
                foreach (var conflict in await all[i].Personal.Conflicts.ListAsync())
                {
                    var (own, theirs) = ((await all[i].Personal.ReadAsync(type))!.Value, madeFrom.Keys.Last(v => conflict.RemotePayloadJson!.Contains($"{v}", StringComparison.Ordinal)));
                    await all[i].Personal.Resolution.ResolveKeepLocalAsync(type, conflict.EntityId);
                    foreach (var version in madeFrom.Where(v => v.Key == own || v.Value.Contains(own)).Select(v => v.Value))
                    {
                        version.UnionWith([theirs, .. madeFrom[theirs]]); // decided
                    }
                }

                await all[i].BothPassesAsync();
                foreach (var other in all.Where(m => m != all[i]))
                {
                    DeliverEverything(all[i], other);
                }
            }
        }

        Assert.Single((await Task.WhenAll(all.Select(m => m.Personal.ReadAsync(type)))).Distinct());
        foreach (var machine in all)
        {
            Assert.Equal(0, machine.Placement.Coordinator.Current.Conflicts);
            foreach (var (i, name) in placed)
            {
                Assert.Equal(name, await machine.Placement.Sim.GetAsync(SyncSimulation.Day.AddDays(i), Open));
            }
        }

        async Task WatchAsync(int i, Func<Task> work)
        {
            var before = (await all[i].Personal.ReadAsync(type))!.Value;
            await work();
            var after = (await all[i].Personal.ReadAsync(type))!.Value;
            Assert.True(before == after || madeFrom[after].Contains(before), $"{before} was silently replaced by {after}");
        }
    }

    // ----- Computers and the folder between them -----

    /// <summary>The value 100 in every record, one placement, and both kinds of synchronization on.</summary>
    private async Task<(Machine A, Machine B)> TwoThatAgreeAsync()
    {
        var a = Start("a", 1);
        foreach (var type in Types)
        {
            await a.Personal.SaveAsync(type, 100);
        }

        await a.Placement.Sim.SetAsync(SyncSimulation.Day, Open, "Synthetic First");
        await a.Placement.ConfirmAsync();
        await a.Personal.Sync.RunAsync();
        var b = await JoinAsync(Start("b", 2), a);
        return (a, b);
    }

    private static async Task<Machine> JoinAsync(Machine machine, Machine from)
    {
        DeliverEverything(from, machine);
        await machine.Personal.Sync.RunAsync();
        await machine.Placement.ConfirmAsync();
        Assert.Equal(100, await machine.Personal.ReadAsync(SyncEntityType.AssociateDraft));
        Assert.Equal("Synthetic First", await machine.Placement.Sim.GetAsync(SyncSimulation.Day, Open));
        DeliverEverything(machine, from);
        return machine;
    }

    /// <summary>The cloud client: Personal Sync's shared files as they are there, and each computer's own Placement files.</summary>
    private static void DeliverEverything(Machine from, Machine to)
    {
        SyncSimulation.Deliver(from.Placement.Sim, to.Placement.Sim);
        foreach (var (name, bytes) in Read(from, isPlacement: false))
        {
            var target = Path.Combine(SyncPathService.GetSyncFolderPath(to.Personal.Folder), name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }
    }

    private static SortedDictionary<string, string> FilesOf(Machine machine, bool isPlacement) =>
        new(Read(machine, isPlacement).ToDictionary(f => f.Name, f => Convert.ToBase64String(f.Bytes)), StringComparer.Ordinal);

    private static IEnumerable<(string Name, byte[] Bytes)> Read(Machine machine, bool isPlacement)
    {
        var root = SyncPathService.GetSyncFolderPath(machine.Personal.Folder);
        return Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => f.StartsWith(machine.Placement.Sim.Exchange, StringComparison.Ordinal) == isPlacement)
            .Select(f => (Path.GetRelativePath(root, f), File.ReadAllBytes(f)));
    }

    private static void AssertThatEveryFileIsWhole(Machine machine)
    {
        foreach (var file in Directory.GetFiles(machine.Personal.Folder, "*.json", SearchOption.AllDirectories))
        {
            using var _ = JsonDocument.Parse(File.ReadAllText(file));
        }

        Assert.Empty(Directory.GetFiles(machine.Personal.Folder, "*.tmp-*", SearchOption.AllDirectories));
    }

    private Machine Start(string name, int number)
    {
        var sim = _cloud.Add(name);
        var (database, device) = (Path.Combine(sim.Local, "test.db"), Guid.Parse($"{number:D8}-4353-0000-0000-000000000000"));
        return Running(new Machine(new PlacementComputer(sim), Phase43S1LostEditTests.CreateComputer(database, sim.Folder, device), database, device));
    }

    /// <summary>Ends the app the way it ends itself, and starts it again: only files and the database survive.</summary>
    private async Task<Machine> RestartAsync(Machine machine)
    {
        await machine.StopAsync();
        machine.Placement.Sim.Restart();
        var again = Running(machine with
        {
            Placement = new PlacementComputer(machine.Placement.Sim),
            Personal = Phase43S1LostEditTests.CreateComputer(machine.Database, machine.Personal.Folder, machine.DeviceId, restarted: machine.Personal),
        });
        await again.Placement.Coordinator.StartAsync();
        return again;
    }

    private Machine Running(Machine machine)
    {
        machine = machine with { Coordinator = new PersonalSyncCoordinator(machine.Personal.Sync, machine.Personal.Resolution, new FakeClock(DateTimeOffset.UnixEpoch)) };
        _running.Add(machine);
        return machine;
    }

    private sealed record Machine(PlacementComputer Placement, PersonalComputer Personal, string Database, Guid DeviceId)
    {
        public PersonalSyncCoordinator Coordinator { get; init; } = null!;

        public Task BothPassesAsync() => Task.WhenAll(
            Task.Run(async () => Assert.Equal(PersonalSyncOutcome.Completed, (await Personal.Sync.RunAsync()).Outcome)), Task.Run(Placement.Coordinator.SyncNowAsync));

        public Task StopAsync() => Task.WhenAll(Coordinator.StopAsync(), Placement.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit));
    }
}
