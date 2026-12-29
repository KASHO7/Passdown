using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;
using static Carowinds.Passdown.Infrastructure.Tests.Placement.Sync.Phase43D4PlacementSyncIntegrationTests;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D4A: what the safety review found untested, with the real coordinator, workflow, stores and files: the app ending in the middle
/// of a step, another folder, turning on again, and a first confirmation that was cut off. Synthetic names; no cloud service.
/// </summary>
public sealed class Phase43D4ARegressionTests : IDisposable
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

    private Computer Start(SimulatedComputer sim)
    {
        var computer = new Computer(sim);
        _running.Add(computer);
        return computer;
    }

    private async Task<Computer> RestartAsync(Computer earlier)
    {
        earlier.Sim.Restart();
        var computer = Start(earlier.Sim);
        await computer.Coordinator.StartAsync();
        return computer;
    }

    private async Task<Computer> ConfirmedAsync(string name = "a", string person = "Synthetic Rivera")
    {
        var a = Start(_cloud.Add(name));
        await a.Sim.SetAsync(Day, Open, person);
        await a.ConfirmAsync();
        return a;
    }

    private static string ManifestOf(string folder) => SyncPathService.GetManifestFilePath(folder);

    private static Dictionary<string, string> Files(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)).ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllText)
        : [];

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
    }

    private static Task QuietAsync(Computer computer) => UntilAsync(() => computer.Coordinator.Current.Activity == PlacementSyncActivity.LocalComplete);

    // ----- The app ends (the window or an update; both use the same bounded stop) -----

    [Fact]
    public async Task Closing_while_another_program_reads_the_published_file_keeps_it_whole_and_the_next_start_publishes()
    {
        var a = await ConfirmedAsync();
        var published = Files(a.Sim.Folder);
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        a.Workflow.Engine.Replace = (from, to) => { if (to.StartsWith(a.Sim.Exchange, StringComparison.Ordinal)) { throw new IOException("in use", unchecked((int)0x80070020)); } File.Move(from, to, overwrite: true); };
        await a.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        Assert.Equal(published, Files(a.Sim.Folder)); // the earlier file, whole; no temporary one
        Assert.Equal("Synthetic Patel", await a.Sim.GetAsync(Day, Close));

        var again = await RestartAsync(a);
        await QuietAsync(again);
        Assert.Contains(again.Sim.Outbox(), f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // turned off while it hangs, then closed at once
    public async Task A_file_operation_that_hangs_holds_neither_closing_nor_the_choice_and_starts_nothing_more(bool turnOff)
    {
        var a = await ConfirmedAsync();
        await a.Sim.SetAsync(Day.AddMonths(1), Open, "Synthetic Hayes"); // two files to publish
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        using var hangs = new ManualResetEventSlim();
        using var reached = new ManualResetEventSlim();
        var replaced = 0;
        a.Workflow.Engine.Replace = (from, to) =>
        {
            if (to.StartsWith(a.Sim.Exchange, StringComparison.Ordinal) && Interlocked.Increment(ref replaced) == 1)
            {
                reached.Set();
                hangs.Wait();
            }

            File.Move(from, to, overwrite: true);
        };
        var pass = a.Coordinator.SyncNowAsync();
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));
        var disabling = turnOff ? a.Coordinator.DisableAsync() : Task.CompletedTask;
        if (turnOff)
        {
            await UntilAsync(() => !a.Settings.LoadAsync().GetAwaiter().GetResult().IsEnabled); // saved although nothing could stop yet
        }

        var events = 0;
        var stopping = a.Coordinator.StopAsync(PlacementSyncCoordinator.ClosingLimit);
        if (!turnOff)
        {
            Assert.False(stopping.IsCompleted);
            await a.Time.PassAsync(TimeSpan.FromSeconds(1.8));
        }

        await stopping; // two seconds in all, while the operation still hangs
        Assert.False(pass.IsCompleted);
        a.Coordinator.Changed += (_, _) => events++;
        a.Coordinator.Received += (_, _) => events++;

        // The operation that had begun ends as the system ends it; no other file and no other pass follows, and nobody is told.
        hangs.Set();
        await Task.WhenAll(pass, disabling);
        Assert.Equal((1, 0), (replaced, events));
        Assert.Equal("Synthetic Patel", await a.Sim.GetAsync(Day, Close));
        Assert.Equal(!turnOff, (await a.Settings.LoadAsync()).IsEnabled);

        var again = await RestartAsync(a);
        if (turnOff)
        {
            Assert.Equal(PlacementSyncActivity.Disabled, again.Coordinator.Current.Activity);
            return;
        }

        await QuietAsync(again);
        Assert.Contains(again.Sim.Outbox(), f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal));
        Assert.Contains(again.Sim.Outbox(), f => f.Value.Contains("Synthetic Hayes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("RecordsSaved")] // before any local file
    [InlineData("LocationsWritten")]
    [InlineData("DatesWritten")] // before that is recorded
    [InlineData("WrittenRecorded")]
    public async Task Closing_while_received_changes_are_written_never_leaves_half_of_them_for_good(string step)
    {
        var (a, b) = (await ConfirmedAsync(), Start(_cloud.Add("b")));
        SyncSimulation.Deliver(a.Sim, b.Sim);
        CopySpace(a.Sim, b.Sim);
        await b.ConfirmAsync();
        await a.Sim.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", "Synthetic Kiosk")]);
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        await a.Coordinator.SyncNowAsync();
        SyncSimulation.Deliver(a.Sim, b.Sim);

        // The process ends at that step; what the coordinator still wants to do no longer happens.
        b.Workflow.Engine.At = at => { if (at == step) { throw new StopException(); } };
        await b.Coordinator.SyncNowAsync();
        await b.Coordinator.StopAsync(TimeSpan.Zero);

        var again = await RestartAsync(b);
        await QuietAsync(again);
        Assert.Equal("Synthetic Patel", await again.Sim.GetAsync(Day, Close));
        Assert.Contains(await again.Sim.Placement.LoadLocationsAsync(), l => l.Name == "Synthetic Kiosk");
        Assert.Empty(await again.Sim.ConflictsAsync());
    }

    [Fact]
    public async Task A_start_with_changes_to_publish_and_entries_that_were_never_saved_publishes_only_what_was_saved()
    {
        var a = await ConfirmedAsync();
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        await a.Coordinator.StopAsync(TimeSpan.Zero);
        using (var kept = new FilePlacementRecoveryStore(a.Sim.Local))
        {
            await kept.SaveAsync([new PlacementDayEdit(Day.AddDays(1), [new PlacementFieldEdit(Open, "", "Synthetic Unsaved")])]);
        }

        var again = await RestartAsync(a);
        await QuietAsync(again);
        Assert.Contains(again.Sim.Outbox(), f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal));
        Assert.DoesNotContain(Files(again.Sim.Folder), f => f.Value.Contains("Synthetic Unsaved", StringComparison.Ordinal));
        using var next = new FilePlacementRecoveryStore(a.Sim.Local);
        Assert.Single((await next.LoadAsync()).Edits);
    }

    // ----- Another folder -----

    private async Task<(Computer A, SimulatedComputer Other, string New)> WithAnotherFolderAsync()
    {
        var a = await ConfirmedAsync();
        var other = _cloud.Add("other");
        await other.SetAsync(Day.AddDays(2), Open, "Synthetic Kim");
        var workflow = Start(other);
        await workflow.ConfirmAsync();
        return (a, other, other.Folder);
    }

    [Fact]
    public async Task While_another_folder_is_compared_the_old_one_goes_on_and_the_new_one_gets_nothing()
    {
        var (a, _, folder) = await WithAnotherFolderAsync();
        var before = Files(folder);
        using var hangs = new ManualResetEventSlim();
        using var reached = new ManualResetEventSlim();
        await a.SaveAsync(Day, Close, "Synthetic Patel");
        a.Workflow.Engine.At = at => { if (at == "RecordsSaved") { reached.Set(); hangs.Wait(); } };
        var pass = a.Coordinator.SyncNowAsync();
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));
        var comparing = a.Coordinator.Workflow.CompareAsync(folder);
        await Task.Delay(50);
        Assert.False(comparing.IsCompleted); // in turn after the pass, so it can't describe a state that is half written
        a.Workflow.Engine.At = null;
        hangs.Set();
        await pass;
        var preview = await comparing;
        Assert.Equal(PlacementSyncStatus.Completed, preview.Status);
        Assert.Equal(before, Files(folder));
        Assert.Contains(a.Sim.Outbox(), f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal)); // the old one, as before

        // Left without confirming: everything as it was, and the old folder is still the one.
        await a.SaveAsync(Day, Close, "Synthetic Hayes");
        await a.Coordinator.SyncNowAsync();
        Assert.Equal((a.Sim.Folder, true), ((await a.Settings.LoadAsync()).Folder, a.Coordinator.Current.IsEnabled));
        Assert.Contains(a.Sim.Outbox(), f => f.Value.Contains("Synthetic Hayes", StringComparison.Ordinal));
        Assert.Equal(before, Files(folder));
    }

    [Theory]
    [InlineData("saved here", false)]
    [InlineData("from the old folder", false)]
    [InlineData("in the new folder", false)]
    [InlineData("in the new folder", true)] // while the backup is made
    public async Task What_changes_after_the_comparison_needs_a_new_one_before_anything_goes_to_the_new_folder(string what, bool duringBackup)
    {
        var (a, other, folder) = await WithAnotherFolderAsync();
        var c = Start(_cloud.Add("c"));
        SyncSimulation.Deliver(a.Sim, c.Sim);
        CopySpace(a.Sim, c.Sim);
        await c.ConfirmAsync();
        var preview = await a.Coordinator.Workflow.CompareAsync(folder);

        async Task ChangeAsync()
        {
            switch (what)
            {
                case "saved here":
                    await a.SaveAsync(Day, Close, "Synthetic Patel");
                    break;
                case "from the old folder":
                    await c.SaveAsync(Day, Close, "Synthetic Hayes");
                    await c.Coordinator.SyncNowAsync();
                    SyncSimulation.Deliver(c.Sim, a.Sim);
                    await a.Coordinator.SyncNowAsync();
                    Assert.Equal("Synthetic Hayes", await a.Sim.GetAsync(Day, Close));
                    break;
                default:
                    await other.SetAsync(Day.AddDays(3), Open, "Synthetic Newer");
                    await other.SyncAsync();
                    break;
            }
        }

        if (duringBackup)
        {
            a.Workflow.Engine.At = at => { if (at == "BeforeBackup") { ChangeAsync().GetAwaiter().GetResult(); } };
        }
        else
        {
            await ChangeAsync();
        }

        var before = Files(folder).Keys.ToHashSet();
        var result = await a.Coordinator.Workflow.ConfirmAsync(preview);
        a.Workflow.Engine.At = null;
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, result.Status);
        Assert.Empty(Files(folder).Keys.Except(before));
        Assert.Equal(new PlacementSyncSettings(true, a.Sim.Folder), await a.Settings.LoadAsync());

        // Compared again, it works, and has everything.
        Assert.Equal(PlacementSyncStatus.Completed, (await a.Coordinator.Workflow.ConfirmAsync(await a.Coordinator.Workflow.CompareAsync(folder))).Status);
        Assert.Equal(new PlacementSyncSettings(true, folder), await a.Settings.LoadAsync());
        Assert.Equal("Synthetic Kim", await a.Sim.GetAsync(Day.AddDays(2), Open));
    }

    [Theory]
    [InlineData("BackedUp", false)]
    [InlineData("Joined", true)]
    [InlineData("RecordsSaved", true)]
    [InlineData("DatesWritten", true)]
    [InlineData("Published", true)]
    public async Task Stopped_while_changing_the_folder_it_is_the_old_one_or_the_new_one_and_never_both(string step, bool isNew)
    {
        var (a, _, folder) = await WithAnotherFolderAsync();
        await a.SaveAsync(Day, Close, "Synthetic Patel"); // waits to be published
        var personal = Path.Combine(a.Sim.Local, "sync-config.json");
        await File.WriteAllTextAsync(personal, "{\"synthetic\":\"Personal Sync uses its own folder\"}");
        var preview = await a.Coordinator.Workflow.CompareAsync(folder);
        a.Workflow.Engine.At = at => { if (at == step) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => a.Coordinator.Workflow.ConfirmAsync(preview));
        a.Workflow.Engine.At = null;
        await a.Coordinator.StopAsync(TimeSpan.Zero);
        var (old, now) = (Files(a.Sim.Folder), Files(folder));

        // The saved choice still names the old folder. Once the new one is joined, nothing goes to the old one any more.
        var again = await RestartAsync(a);
        await UntilAsync(() => again.Coordinator.Current.Activity is PlacementSyncActivity.LocalComplete or PlacementSyncActivity.ConfirmationRequired);
        Assert.Equal(isNew ? PlacementSyncActivity.ConfirmationRequired : PlacementSyncActivity.LocalComplete, again.Coordinator.Current.Activity);
        Assert.Equal(now, Files(folder)); // and nothing to the new one before it is confirmed or finished by the user
        if (isNew)
        {
            Assert.Equal(old, Files(a.Sim.Folder));
        }
        else
        {
            Assert.Contains(again.Sim.Outbox(), f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal));
        }

        Assert.Equal("Synthetic Patel", await again.Sim.GetAsync(Day, Close));

        if (isNew)
        {
            Assert.Equal(PlacementSyncStatus.Completed, (await again.Coordinator.Workflow.FinishAsync(folder)).Status);
        }
        else
        {
            Assert.Equal(PlacementSyncStatus.Completed, (await again.Coordinator.Workflow.ConfirmAsync(await again.Coordinator.Workflow.CompareAsync(folder))).Status);
        }

        Assert.Equal(new PlacementSyncSettings(true, folder), await again.Settings.LoadAsync());
        var left = Files(a.Sim.Folder);
        await again.SaveAsync(Day, Close, "Synthetic Hayes");
        await again.Coordinator.SyncNowAsync();
        Assert.Contains(Files(folder), f => f.Value.Contains("Synthetic Hayes", StringComparison.Ordinal));
        Assert.Equal(left, Files(a.Sim.Folder));
        Assert.Equal("{\"synthetic\":\"Personal Sync uses its own folder\"}", await File.ReadAllTextAsync(personal));
    }

    // ----- On again -----

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("a waiting change", true)]
    [InlineData("an open conflict", true)]
    [InlineData("reset", false)] // the same place with nothing of the old data
    [InlineData("another identity", true)] // two computers began the folder at once and the cloud kept the other's: this computer's files are there (43D3A)
    [InlineData("replaced", false)] // another identity, and this computer's files are not there
    [InlineData("no identity", false)]
    [InlineData("a newer identity", false)]
    [InlineData("a copy beside it", false)]
    [InlineData("away", false)]
    [InlineData("unfinished restore", false)]
    [InlineData("damaged restore note", false)]
    [InlineData("a newer record", false)]
    public async Task Turning_on_again_goes_on_only_with_the_very_same_folder(string meanwhile, bool goesOn)
    {
        var (a, b) = (await ConfirmedAsync(), Start(_cloud.Add("b")));
        SyncSimulation.Deliver(a.Sim, b.Sim);
        CopySpace(a.Sim, b.Sim);
        await b.ConfirmAsync();
        await a.Coordinator.DisableAsync();
        var folder = a.Sim.Folder;
        switch (meanwhile)
        {
            case "a waiting change":
                await a.SaveAsync(Day, Close, "Synthetic Patel");
                break;
            case "an open conflict":
                await a.SaveAsync(Day, Open, "Synthetic Patel");
                await b.SaveAsync(Day, Open, "Synthetic Hayes");
                await b.Coordinator.SyncNowAsync();
                SyncSimulation.Deliver(b.Sim, a.Sim);
                break;
            case "reset":
                Directory.Delete(SyncPathService.GetSyncFolderPath(folder), recursive: true);
                break;
            case "another identity":
                var other = await ConfirmedAsync("x");
                File.Copy(ManifestOf(other.Sim.Folder), ManifestOf(folder), overwrite: true);
                break;
            case "replaced":
                var different = await ConfirmedAsync("y");
                Directory.Delete(SyncPathService.GetSyncFolderPath(folder), recursive: true);
                CopyFolder(different.Sim.Folder, folder);
                break;
            case "no identity":
                File.Delete(ManifestOf(folder));
                break;
            case "a newer identity":
                await File.WriteAllTextAsync(ManifestOf(folder), (await File.ReadAllTextAsync(ManifestOf(folder))).Replace("\"SyncSchemaVersion\": 1", "\"SyncSchemaVersion\": 99", StringComparison.Ordinal));
                Assert.Contains("99", await File.ReadAllTextAsync(ManifestOf(folder)), StringComparison.Ordinal);
                break;
            case "a copy beside it":
                CopyFolder(a.Sim.Folder, folder = a.Sim.Folder + " (copy)");
                break;
            case "away":
                Directory.Move(a.Sim.Folder, a.Sim.Folder + " (away)");
                break;
            case "unfinished restore" or "damaged restore note":
                a.Workflow.At = at => { if (at == "SyncStopped") { throw new StopException(); } };
                await Assert.ThrowsAsync<StopException>(async () => await a.Workflow.RestoreAsync((await a.Workflow.ListBackupsAsync())[0].Id));
                if (meanwhile == "damaged restore note")
                {
                    await File.WriteAllTextAsync(Path.Combine(a.Sim.State, "restore.json"), "{ damaged");
                }

                break;
            case "a newer record":
                await File.WriteAllTextAsync(Path.Combine(a.Sim.State, "computer.json"), "{\"Version\":99}");
                break;
        }

        var (before, local) = (Files(a.Sim.Folder), await a.Sim.GetAsync(Day, Open));
        Assert.Equal(goesOn ? PlacementSyncEnableResult.Enabled : PlacementSyncEnableResult.SetupNeeded, await a.Coordinator.TryEnableAsync(folder));
        Assert.Equal(goesOn, (await a.Settings.LoadAsync()).IsEnabled);
        if (!goesOn)
        {
            await Task.Delay(20);
            Assert.Equal(before, Files(a.Sim.Folder)); // looked at only
            Assert.Equal(local, await a.Sim.GetAsync(Day, Open));
            Assert.False(a.Coordinator.Current.IsEnabled);
            Assert.Empty(a.Time.Waiting);
            return;
        }

        await UntilAsync(() => a.Coordinator.Current.Activity == (meanwhile == "an open conflict" ? PlacementSyncActivity.ConflictsNeedReview : PlacementSyncActivity.LocalComplete));
        Assert.Equal(meanwhile == "an open conflict" ? 1 : 0, (await a.Sim.ConflictsAsync()).Count);
        Assert.Equal(meanwhile is "a waiting change" or "an open conflict", a.Sim.Outbox().Any(f => f.Value.Contains("Synthetic Patel", StringComparison.Ordinal)));
    }

    // ----- The first confirmation, cut off -----

    [Theory]
    [InlineData("BeforeBackup", false)]
    [InlineData("BackedUp", false)]
    [InlineData("Joined", true)]
    [InlineData("RecordsSaved", true)]
    [InlineData("WrittenRecorded", true)]
    [InlineData("Published", true)]
    [InlineData("Done", true)] // everything but the choice
    public async Task A_first_confirmation_that_was_cut_off_is_never_on_by_itself_and_can_be_finished(string step, bool isJoined)
    {
        var other = await ConfirmedAsync("other", "Synthetic Kim");
        var a = Start(_cloud.Add("a"));
        await a.Sim.SetAsync(Day, Close, "Synthetic Patel");
        SyncSimulation.Deliver(other.Sim, a.Sim);
        CopySpace(other.Sim, a.Sim);
        await a.Coordinator.StartAsync();
        var shared = Files(a.Sim.Folder);
        var preview = await a.Coordinator.Workflow.CompareAsync(a.Sim.Folder);
        Assert.Equal(shared, Files(a.Sim.Folder)); // not confirmed, not published
        a.Workflow.Engine.At = at => { if (at == step) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => a.Coordinator.Workflow.ConfirmAsync(preview));
        await a.Coordinator.StopAsync(TimeSpan.Zero);

        for (var start = 0; start < 2; start++)
        {
            var published = Files(a.Sim.Folder);
            a = await RestartAsync(a);
            await a.SaveAsync(Day.AddDays(start + 1), Open, "Synthetic Hayes");
            await a.Coordinator.SyncNowAsync();
            Assert.Equal((PlacementSyncActivity.Disabled, 0), (a.Coordinator.Current.Activity, a.Time.Waiting.Count));
            Assert.Equal(published, Files(a.Sim.Folder));
            Assert.Equal("Synthetic Patel", await a.Sim.GetAsync(Day, Close));
            await a.Coordinator.StopAsync(TimeSpan.Zero);
        }

        a = await RestartAsync(a);
        var status = isJoined
            ? (await a.Coordinator.Workflow.FinishAsync(a.Sim.Folder)).Status
            : (await a.Coordinator.Workflow.ConfirmAsync(await a.Coordinator.Workflow.CompareAsync(a.Sim.Folder))).Status;
        Assert.Equal(PlacementSyncStatus.Completed, status);
        Assert.True((await a.Settings.LoadAsync()).IsEnabled);
        Assert.Equal(("Synthetic Kim", "Synthetic Patel"), (await a.Sim.GetAsync(Day, Open), await a.Sim.GetAsync(Day, Close)));
        Assert.Contains(a.Sim.Outbox(), f => f.Value.Contains("Synthetic Hayes", StringComparison.Ordinal));
    }
}
