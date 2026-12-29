using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D4A (owner decision 3, 2026-12-20): a restore was interrupted and no backup can finish it. A copy first, then a strict check;
/// only three files that are proven to be one saved state can be kept. Real files on a simulated computer; synthetic names.
/// </summary>
public sealed class Phase43D4AGuardedRecoveryTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly string[] DataFiles = ["admissions-placement.json", "admissions-placement-rules.json", "admissions-roster.json"];

    private const string NewerState = "{\"Version\":99}";

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private static string Backups(SimulatedComputer computer) => Path.Combine(computer.Local, "placement-backups");

    private static string Marker(SimulatedComputer computer) => Path.Combine(computer.State, "restore.json");

    private static PlacementSyncWorkflow Workflow(SimulatedComputer computer) => new(computer.Placement, computer.Rules, computer.Roster, computer.Local, computer.State, Backups(computer), computer);

    private static Dictionary<string, string> Snapshot(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)).ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(File.ReadAllBytes(f)));

    private static Dictionary<string, string> Data(SimulatedComputer computer) => DataFiles.Where(f => File.Exists(Path.Combine(computer.Local, f))).ToDictionary(f => f, f => File.ReadAllText(Path.Combine(computer.Local, f)));

    /// <summary>One joined computer; everything changed since its first backup; then putting that backup back stopped at a step.</summary>
    private async Task<SimulatedComputer> StoppedAsync(string step, int times = 1)
    {
        var a = _cloud.Add("a");
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-synthetic", "Synthetic Kiosk")]);
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        await a.EditRosterAsync(r => r.Add("Synthetic Rivera", AdmissionsRosterGroup.TeamLead));
        await a.SetRuleAsync("sales", PlacementLocationRule.FollowsPark);
        var workflow = Workflow(a);
        var backup = (await workflow.ConfirmAsync(await workflow.CompareAsync(a.Folder))).Backup!;
        await a.SetAsync(Day, Open, "Synthetic Patel");
        await a.EditRosterAsync(r => r.Add("Synthetic Patel", AdmissionsRosterGroup.TeamLead));
        await a.SetRuleAsync("sales", PlacementLocationRule.ClosedUntilReopened);
        await workflow.FinishAsync(a.Folder);
        var count = 0;
        workflow.At = at => { if (at == step && ++count == times) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));
        a.Restart();
        return a;
    }

    /// <summary>What each backup holds is damaged; its description, which says what the files were, isn't.</summary>
    private static void DamageContents(SimulatedComputer computer)
    {
        foreach (var file in Directory.GetDirectories(Backups(computer)).SelectMany(d => DataFiles.Select(f => Path.Combine(d, f))).Where(File.Exists))
        {
            File.WriteAllText(file, "{");
        }
    }

    private static string[] Copies(SimulatedComputer computer) =>
        [.. Directory.Exists(Backups(computer)) ? Directory.GetDirectories(Backups(computer)).Where(d => File.Exists(Path.Combine(d, "backup.json")) && File.ReadAllText(Path.Combine(d, "backup.json")).Contains("\"Preserved\"", StringComparison.Ordinal)) : []];

    // ----- When it can be finished -----

    [Theory]
    [InlineData("SyncStopped", 1, "Synthetic Patel")] // no file was replaced yet
    [InlineData("FilesWritten", 1, "Synthetic Rivera")] // all were, only the note was left
    public async Task Files_that_are_exactly_one_saved_state_can_be_kept(string step, int times, string expected)
    {
        var a = await StoppedAsync(step, times);
        DamageContents(a);
        var unsaved = Path.Combine(a.Local, "placement-unsaved-synthetic.json");
        await File.WriteAllTextAsync(unsaved, "not an entry"); // kept, whatever it is
        var (before, folder, note) = (Data(a), Snapshot(a.Folder), await File.ReadAllBytesAsync(Marker(a)));
        var workflow = Workflow(a);
        Assert.True((await workflow.LookAsync(a.Folder)).HasNoUsableBackup);

        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal(PlacementCurrentDataStatus.Ready, found.Status);
        Assert.Equal((1, 0, 1), (found.Dates, found.UnknownLocations, found.UnreadableEntries));
        Assert.All(found.Files, f => Assert.Equal(PlacementFileStatus.Valid, f.Status));
        Assert.Equal(before, Data(a)); // looking changes nothing
        Assert.Equal(PlacementRestoreState.Unfinished, new PlacementRestoreRecovery(a.State, null!).Check());

        // The copy has everything, byte for byte, the note and the records included, and is no backup.
        var copy = Assert.Single(Copies(a));
        Assert.Equal(note, await File.ReadAllBytesAsync(Path.Combine(copy, "state", "restore.json")));
        Assert.All(before, f => Assert.Equal(f.Value, File.ReadAllText(Path.Combine(copy, f.Key))));
        Assert.Equal("not an entry", await File.ReadAllTextAsync(Path.Combine(copy, Path.GetFileName(unsaved))));
        Assert.True(File.Exists(Path.Combine(copy, "state", "computer.json")));
        var listed = (await workflow.ListBackupsAsync()).Single(b => b.Reason == PlacementBackupReason.Preserved);
        Assert.Equal((false, true), (listed.IsUsable, listed.IsNeeded));
        Assert.Equal(PlacementRestoreStatus.BackupUnusable, await workflow.RestoreAsync(listed.Id));

        Assert.Equal(PlacementRestoreStatus.CurrentKept, await workflow.KeepCurrentDataAsync(found.Token!));
        Assert.Equal(before, Data(a));
        Assert.Equal(expected, await a.GetAsync(Day, Open));
        Assert.True(File.Exists(unsaved));
        Assert.False(File.Exists(Marker(a)));
        Assert.Equal(folder, Snapshot(a.Folder)); // nothing published
        Assert.Single(Copies(a));

        // Not joined: only a fresh comparison leads back.
        Assert.Equal(PlacementSyncStatus.NotJoined, (await workflow.FinishAsync(a.Folder)).Status);
        var preview = await workflow.CompareAsync(a.Folder);
        Assert.Equal(PlacementSyncStatus.Completed, preview.Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
        Assert.Equal(expected, await a.GetAsync(Day, Open)); // what another record says is asked about, not put over it
        Assert.Equal(PlacementRestoreStatus.NothingToFinish, await workflow.KeepCurrentDataAsync(found.Token!));
    }

    [Fact]
    public async Task It_works_with_the_folder_away_and_with_a_note_that_cannot_be_read()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        await File.WriteAllTextAsync(Marker(a), "{ damaged");
        Directory.Move(a.Folder, a.Folder + " (away)");
        var workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal(PlacementCurrentDataStatus.Ready, found.Status);
        Assert.Equal("{ damaged", await File.ReadAllTextAsync(Path.Combine(Assert.Single(Copies(a)), "state", "restore.json")));
        Assert.Equal(PlacementRestoreStatus.CurrentKept, await workflow.KeepCurrentDataAsync(found.Token!));
        Assert.False(Directory.Exists(a.Folder));
    }

    [Fact]
    public async Task Locations_nobody_knows_are_reported_and_stay()
    {
        var a = _cloud.Add("a");
        await a.SetAsync(Day, PlacementField.Open("custom-unknown"), "Synthetic Rivera");
        var workflow = Workflow(a);
        var backup = (await workflow.ConfirmAsync(await workflow.CompareAsync(a.Folder))).Backup!;
        workflow.At = at => { if (at == "SyncStopped") { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));
        DamageContents(a);
        workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal((PlacementCurrentDataStatus.Ready, 1), (found.Status, found.UnknownLocations));
        await workflow.KeepCurrentDataAsync(found.Token!);
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, PlacementField.Open("custom-unknown")));
    }

    // ----- When it can't -----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Files_that_can_each_be_read_but_are_from_two_states_are_never_kept(int written)
    {
        var a = await StoppedAsync("FileWritten", written);
        DamageContents(a);
        await BlockedAsync(a, PlacementCurrentDataStatus.NotConsistent, f => Assert.Equal(PlacementFileStatus.Valid, f));
    }

    [Fact]
    public async Task Without_any_backup_nothing_shows_that_the_files_belong_together()
    {
        var a = await StoppedAsync("SyncStopped");
        Directory.Delete(Backups(a), recursive: true);
        await BlockedAsync(a, PlacementCurrentDataStatus.NotConsistent, f => Assert.Equal(PlacementFileStatus.Valid, f));
    }

    [Fact]
    public async Task A_change_saved_after_the_interruption_is_not_the_known_state_and_stays_as_it_is()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        await a.SetAsync(Day.AddDays(3), Open, "Synthetic Newer"); // another running copy, or an earlier version of the app
        await BlockedAsync(a, PlacementCurrentDataStatus.NotConsistent, _ => { });
        Assert.Equal("Synthetic Newer", await a.GetAsync(Day.AddDays(3), Open));
        Assert.Contains("Synthetic Newer", await File.ReadAllTextAsync(Path.Combine(Copies(a)[0], DataFiles[0])), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("admissions-placement.json", "{", PlacementFileStatus.Malformed)]
    [InlineData("admissions-placement.json", "{\"Version\":99}", PlacementFileStatus.UnsupportedVersion)]
    [InlineData("admissions-placement-rules.json", "not json", PlacementFileStatus.Malformed)]
    [InlineData("admissions-roster.json", "", PlacementFileStatus.Malformed)]
    public async Task A_damaged_or_newer_file_is_copied_as_it_is_and_never_replaced_by_an_empty_one(string name, string text, PlacementFileStatus expected)
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        await File.WriteAllTextAsync(Path.Combine(a.Local, name), text);
        var found = await BlockedAsync(a, PlacementCurrentDataStatus.NotValid, _ => { });
        Assert.Equal(expected, found.Files.Single(f => f.File == (PlacementDataFile)Array.IndexOf(DataFiles, name)).Status);
        Assert.Equal(text, await File.ReadAllTextAsync(Path.Combine(Copies(a)[0], name)));
    }

    [Fact]
    public async Task Damaged_locations_inside_a_readable_file_are_not_valid()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        var path = Path.Combine(a.Local, DataFiles[0]);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        var key = node.Select(p => p.Key).Single(k => k.Equals("locations", StringComparison.OrdinalIgnoreCase));
        node[key]!.AsArray().Add(node[key]![0]!.DeepClone()); // two with one id
        await File.WriteAllTextAsync(path, node.ToJsonString());
        var found = await BlockedAsync(a, PlacementCurrentDataStatus.NotValid, _ => { });
        Assert.Equal(PlacementFileStatus.ConflictingIds, found.Files[0].Status);
    }

    [Fact]
    public async Task A_missing_file_is_said_and_nothing_is_made_up_for_it()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        File.Delete(Path.Combine(a.Local, DataFiles[2]));
        var found = await BlockedAsync(a, PlacementCurrentDataStatus.NotConsistent, _ => { });
        Assert.Equal(PlacementFileStatus.Missing, found.Files[2].Status);
        Assert.False(File.Exists(Path.Combine(a.Local, DataFiles[2])));
    }

    [Fact]
    public async Task A_damaged_synchronization_record_is_not_touched_by_the_check_and_starts_again_as_always()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        await File.WriteAllTextAsync(Path.Combine(a.State, "computer.json"), "{ damaged");
        var (before, state) = (Data(a), Snapshot(a.State));
        var found = await Workflow(a).CheckCurrentDataAsync();
        Assert.Equal(PlacementCurrentDataStatus.Ready, found.Status);
        Assert.Equal(state, Snapshot(a.State));
        Assert.Equal(PlacementRestoreStatus.CurrentKept, await Workflow(a).KeepCurrentDataAsync(found.Token!));
        Assert.Equal(before, Data(a));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await a.SyncAsync()).Status);
        Assert.Contains(Directory.GetFiles(a.State), f => File.ReadAllText(f) == "{ damaged"); // put aside, not removed
    }

    [Fact]
    public async Task A_synchronization_record_from_a_newer_version_needs_help_and_is_not_replaced()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        await File.WriteAllTextAsync(Path.Combine(a.State, "computer.json"), NewerState);
        await BlockedAsync(a, PlacementCurrentDataStatus.NeedsHelp, _ => { });
        Assert.Equal(NewerState, await File.ReadAllTextAsync(Path.Combine(Copies(a)[0], "state", "computer.json")));
    }

    [Fact]
    public async Task With_a_usable_backup_or_nothing_unfinished_it_does_nothing()
    {
        var a = await StoppedAsync("FileWritten");
        Assert.False((await Workflow(a).LookAsync(a.Folder)).HasNoUsableBackup);
        Assert.Equal(PlacementCurrentDataStatus.BackupAvailable, (await Workflow(a).CheckCurrentDataAsync()).Status);
        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await Workflow(a).KeepCurrentDataAsync("anything"));
        Assert.Empty(Copies(a));
        Assert.Equal(PlacementRestoreStatus.Restored, await Workflow(a).FinishRestoreAsync());
        Assert.Equal(PlacementCurrentDataStatus.NothingToFinish, (await Workflow(a).CheckCurrentDataAsync()).Status);
        Assert.False((await Workflow(a).LookAsync(a.Folder)).HasNoUsableBackup);
    }

    [Fact]
    public async Task A_backup_that_can_only_not_be_opened_now_is_not_given_up()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var a = await StoppedAsync("SyncStopped");
        var newest = Directory.GetDirectories(Backups(a)).Order(StringComparer.Ordinal).Last();
        DamageContents(a);
        await File.WriteAllTextAsync(Path.Combine(newest, DataFiles[1]), await File.ReadAllTextAsync(Path.Combine(a.Local, DataFiles[1])));
        File.SetUnixFileMode(Path.Combine(newest, DataFiles[0]), UnixFileMode.None);
        Assert.Equal(PlacementCurrentDataStatus.BackupAvailable, (await Workflow(a).CheckCurrentDataAsync()).Status);
        File.SetUnixFileMode(Path.Combine(newest, DataFiles[0]), UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    // ----- Interrupted, repeated, failing -----

    [Theory]
    [InlineData("admissions-placement.json")]
    [InlineData("state/restore.json")]
    [InlineData("backup.json")]
    public async Task A_copy_that_cannot_be_made_stops_everything(string failing)
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        var (local, before) = (Snapshot(a.State), Data(a));
        var workflow = Workflow(a);
        workflow.Backups.Writing = name => { if (name == failing) { throw new IOException("disk full"); } };
        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal((PlacementCurrentDataStatus.NotPreserved, null), (found.Status, found.Token));
        Assert.Empty(found.Files); // nothing was looked at
        Assert.Equal(local, Snapshot(a.State));
        Assert.Equal(before, Data(a));
        Assert.Empty(Copies(a));
        workflow.Backups.Writing = null;
        Assert.Equal(PlacementCurrentDataStatus.Ready, (await workflow.CheckCurrentDataAsync()).Status);
    }

    [Theory]
    [InlineData("Writing")] // while the copy is made
    [InlineData("Preserved")]
    [InlineData("Examined")] // before anything was confirmed
    [InlineData("SyncStopped")]
    [InlineData("Checked")] // before the note is removed
    public async Task Stopped_at_any_step_it_is_still_unfinished_and_can_be_done_again(string step)
    {
        var a = await StoppedAsync("FilesWritten");
        DamageContents(a);
        var before = Data(a);
        var workflow = Workflow(a);
        workflow.At = at => { if (at == step) { throw new StopException(); } };
        workflow.Backups.Writing = name => { if (step == "Writing" && name == DataFiles[1]) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(async () => await workflow.KeepCurrentDataAsync((await workflow.CheckCurrentDataAsync()).Token!));

        a.Restart();
        Assert.True(File.Exists(Marker(a)));
        Assert.Equal(before, Data(a));
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await a.SyncAsync()).Status);
        workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal(PlacementCurrentDataStatus.Ready, found.Status);
        Assert.InRange(Copies(a).Length, 1, 2); // the same content is not copied over and over
        Assert.Equal(PlacementRestoreStatus.CurrentKept, await workflow.KeepCurrentDataAsync(found.Token!));
        Assert.Equal(before, Data(a));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await a.SyncAsync()).Status);
    }

    [Fact]
    public async Task Stopped_right_after_it_was_finished_nothing_synchronizes_by_itself()
    {
        var a = await StoppedAsync("FilesWritten");
        DamageContents(a);
        var workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        workflow.At = at => { if (at == "Done") { throw new StopException(); } }; // before "off" is saved, had it not been already
        await Assert.ThrowsAsync<StopException>(() => workflow.KeepCurrentDataAsync(found.Token!));
        a.Restart();
        Assert.False(File.Exists(Marker(a)));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await a.SyncAsync()).Status);
        Assert.Single(Copies(a));
    }

    [Fact]
    public async Task What_changed_after_the_check_is_not_confirmed_by_it()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        var workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        await a.SetAsync(Day, Open, "Synthetic Newer");
        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await workflow.KeepCurrentDataAsync(found.Token!));
        Assert.True(File.Exists(Marker(a)));
        Assert.Equal("Synthetic Newer", await a.GetAsync(Day, Open));

        await a.SetAsync(Day, Open, "Synthetic Patel"); // as before, but the copy was changed
        await File.WriteAllTextAsync(Path.Combine(Copies(a)[0], DataFiles[0]), "{");
        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await workflow.KeepCurrentDataAsync(found.Token!));
    }

    [Fact]
    public async Task Every_copy_stays_until_the_restore_is_finished_and_none_pushes_out_a_backup()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        var workflow = Workflow(a);
        for (var i = 1; i <= 3; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, "Synthetic Newer");
            await workflow.CheckCurrentDataAsync();
            await workflow.CheckCurrentDataAsync(); // the same again: no second copy
            Assert.Equal(i, Copies(a).Length);
        }

        // A usable backup comes back (put back by hand), and finishes the restore with it.
        workflow.Backups.RemoveOld([.. workflow.Backups.PreservedIds()]);
        Assert.Equal(3, Copies(a).Length);
        File.Delete(Marker(a));
        for (var i = 0; i < 6; i++)
        {
            Assert.NotNull(await workflow.Backups.CreateAsync(PlacementBackupReason.OtherFolder, false, default));
        }

        workflow.Backups.RemoveOld([]);
        var left = await workflow.ListBackupsAsync();
        Assert.Equal((5, 1), (left.Count(b => b.IsUsable), left.Count(b => b.Reason == PlacementBackupReason.Preserved)));
        Assert.Equal(1, left.Count(b => !b.IsUsable && b.Reason != PlacementBackupReason.Preserved));
    }

    [Fact]
    public async Task Another_running_copy_has_its_turn_first_and_nothing_is_logged_by_name()
    {
        var a = await StoppedAsync("SyncStopped");
        DamageContents(a);
        var log = new List<string>();
        var workflow = new PlacementSyncWorkflow(a.Placement, a.Rules, a.Roster, a.Local, a.State, Backups(a), a, logger: new ListedLog(log));
        using (await PlacementFileLock.AcquireAsync(Path.Combine(a.State, "computer.json"), TimeSpan.Zero, default))
        {
            Assert.Equal(PlacementCurrentDataStatus.Busy, (await workflow.CheckCurrentDataAsync()).Status);
            Assert.Equal(PlacementRestoreStatus.Busy, await workflow.KeepCurrentDataAsync("x"));
        }

        using (await PlacementFileLock.AcquireAsync(a.Rules.FilePath, TimeSpan.Zero, default))
        {
            Assert.Equal(PlacementCurrentDataStatus.NotPreserved, (await workflow.CheckCurrentDataAsync()).Status);
        }

        await workflow.KeepCurrentDataAsync((await workflow.CheckCurrentDataAsync()).Token!);
        Assert.NotEmpty(log);
        Assert.All(log, l => Assert.False(l.Contains("Synthetic", StringComparison.Ordinal) || l.Contains(a.Local, StringComparison.Ordinal), l));
    }

    private static async Task<PlacementCurrentData> BlockedAsync(SimulatedComputer a, PlacementCurrentDataStatus expected, Action<PlacementFileStatus> eachFile)
    {
        var (before, state, folder) = (Data(a), Snapshot(a.State), Snapshot(a.Folder));
        var workflow = Workflow(a);
        var found = await workflow.CheckCurrentDataAsync();
        Assert.Equal(expected, found.Status);
        Assert.All(found.Files, f => eachFile(f.Status));
        Assert.Single(Copies(a));
        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await workflow.KeepCurrentDataAsync(found.Token!)); // a confirmation alone makes nothing safe
        Assert.True(File.Exists(Marker(a)));
        Assert.Equal(before, Data(a));
        Assert.Equal(state, Snapshot(a.State));
        Assert.Equal(folder, Snapshot(a.Folder));
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await a.SyncAsync()).Status);
        return found;
    }

    private sealed class ListedLog(List<string> lines) : Microsoft.Extensions.Logging.ILogger<PlacementSyncWorkflow>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception));
    }
}
