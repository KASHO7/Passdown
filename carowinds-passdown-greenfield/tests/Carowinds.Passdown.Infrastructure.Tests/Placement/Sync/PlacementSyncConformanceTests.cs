using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D3A: what the conformance review found missing — changed folders whose original can't be checked, duplicate roster records,
/// kept backups and unfinished restores. Real engine, stores and files on simulated computers; synthetic names; no cloud service.
/// </summary>
public sealed class PlacementSyncConformanceTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly PlacementField Close = PlacementField.Close("guest-services");

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private static string Backups(SimulatedComputer computer) => Path.Combine(computer.Local, "placement-backups");

    private static PlacementSyncWorkflow Workflow(SimulatedComputer computer) => new(
        computer.Placement, computer.Rules, computer.Roster, computer.Local, computer.State, Backups(computer), computer);

    private static PlacementRestoreRecovery Recovery(SimulatedComputer c) => PlacementRestoreRecovery.Over(
        c.Placement.FilePath, c.Rules.FilePath, c.Roster.FilePath, c.Local, c.State, Backups(c));

    private static Dictionary<string, string> Snapshot(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)).ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(File.ReadAllBytes(f)));

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
    }

    private async Task<(SimulatedComputer Computer, PlacementSyncWorkflow Workflow, string Backup)> JoinedAsync(string name = "A")
    {
        var computer = _cloud.Add(name);
        await computer.SetAsync(Day, Open, "Synthetic Rivera");
        var workflow = Workflow(computer);
        var result = await workflow.ConfirmAsync(await workflow.CompareAsync(computer.Folder));
        Assert.Equal(PlacementSyncStatus.Completed, result.Status);
        return (computer, workflow, result.Backup!);
    }

    // Changed folder

    /// <summary>The failure found by the review: a copy was taken for the moved folder because the original couldn't be opened.</summary>
    [Theory]
    [InlineData("drive gone")]
    [InlineData("denied")]
    [InlineData("another folder there")]
    [InlineData("file there")]
    public async Task A_copy_is_not_used_when_the_original_cannot_be_checked(string how)
    {
        if (how == "denied" && OperatingSystem.IsWindows())
        {
            return;
        }

        var (a, workflow, _) = await JoinedAsync();
        var drive = Path.Combine(a.Root, "drive");
        var original = Path.Combine(drive, "sync");
        Directory.CreateDirectory(drive);
        Directory.Move(a.Folder, original);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(original)).Status);
        var copy = Path.Combine(a.Root, "copy");
        Copy(original, copy);

        // Another computer's newer name is waiting in the copy; this computer has a newer one of its own.
        var other = _cloud.Add("B");
        Copy(copy, other.Folder);
        await other.SetAsync(Day.AddDays(1), Open, "Synthetic Incoming");
        var theirs = Workflow(other);
        await theirs.ConfirmAsync(await theirs.CompareAsync(other.Folder));
        Copy(other.Folder, copy);
        await a.SetAsync(Day, Close, "Synthetic Outgoing");
        switch (how)
        {
            case "drive gone":
                Directory.Move(drive, drive + " (away)");
                break;
            case "denied":
                File.SetUnixFileMode(drive, UnixFileMode.None);
                break;
            case "file there":
                Directory.Delete(original, recursive: true);
                File.WriteAllText(original, "x");
                break;
            default:
                Directory.Delete(original, recursive: true);
                Directory.CreateDirectory(original);
                break;
        }

        try
        {
            var before = Snapshot(copy);
            Assert.Equal(PlacementSyncDestinationStatus.Unverified, (await workflow.LookAsync(copy)).Destination.Status);
            Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(copy)).Status);
            Assert.Equal(before, Snapshot(copy)); // nothing published
            Assert.Equal(string.Empty, await a.GetAsync(Day.AddDays(1), Open)); // nothing taken in
            var preview = await workflow.CompareAsync(copy);
            Assert.NotNull(preview.Comparison);

            // Confirmed explicitly, it is used from then on, and the original is not any more when it comes back.
            Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
            Assert.Equal("Synthetic Incoming", await a.GetAsync(Day.AddDays(1), Open));
        }
        finally
        {
            if (how == "denied")
            {
                File.SetUnixFileMode(drive, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (how is "drive gone" or "denied")
        {
            if (how == "drive gone")
            {
                Directory.Move(drive + " (away)", drive);
            }

            var returned = Snapshot(original);
            Assert.NotEqual(PlacementSyncDestinationStatus.Confirmed, (await workflow.LookAsync(original)).Destination.Status);
            Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(original)).Status);
            Assert.Equal(returned, Snapshot(original));
        }
    }

    [Fact]
    public async Task A_folder_renamed_in_place_goes_on_but_an_older_copy_at_another_place_does_not()
    {
        var (a, workflow, _) = await JoinedAsync();
        var older = Path.Combine(a.Root, "older");
        Copy(a.Folder, older);
        await a.SetAsync(Day, Close, "Synthetic Newer");
        await workflow.FinishAsync(a.Folder);
        var moved = Path.Combine(a.Root, "renamed");
        Directory.Move(a.Folder, moved);
        Assert.Equal(PlacementSyncDestinationStatus.Unverified, (await workflow.LookAsync(older)).Destination.Status); // it lacks this computer's latest
        Assert.Equal(PlacementSyncDestinationStatus.Confirmed, (await workflow.LookAsync(moved)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(moved)).Status);
    }

    [Fact]
    public async Task Another_name_for_the_same_folder_is_the_same_folder()
    {
        var (a, workflow, _) = await JoinedAsync();
        var alias = Path.Combine(a.Root, "alias");
        try
        {
            Directory.CreateSymbolicLink(alias, a.Folder);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            return; // needs a right that this account may not have
        }

        Assert.Equal(PlacementSyncDestinationStatus.Confirmed, (await workflow.LookAsync(alias)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(alias)).Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(a.Folder)).Status);
    }

    [Fact]
    public async Task The_same_place_with_another_identity_and_without_this_computers_files_is_asked()
    {
        var (a, workflow, _) = await JoinedAsync();
        Directory.Delete(SyncPathService.GetSyncFolderPath(a.Folder), recursive: true);
        var other = _cloud.Add("B");
        await other.SetAsync(Day, Open, "Synthetic Kim");
        var theirs = Workflow(other);
        await theirs.ConfirmAsync(await theirs.CompareAsync(other.Folder));
        Copy(other.Folder, a.Folder);
        var before = Snapshot(a.Folder);
        Assert.NotEqual(PlacementSyncDestinationStatus.Confirmed, (await workflow.LookAsync(a.Folder)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Equal(before, Snapshot(a.Folder));
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
    }

    // Two roster records with one name

    private async Task<(SimulatedComputer A, SimulatedComputer B)> SameNameAsync(AdmissionsRosterGroup here, bool isActiveHere, AdmissionsRosterGroup there, bool isActiveThere)
    {
        var (a, b) = (_cloud.Add("A"), _cloud.Add("B"));
        await a.EditRosterAsync(r => r.Add("Synthetic Same", here, () => "pa").SetActive("pa", isActiveHere));
        await b.EditRosterAsync(r => r.Add("Synthetic Same", there, () => "pb").SetActive("pb", isActiveThere));
        await a.SetAsync(Day, Open, "Synthetic Same");
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        return (a, b);
    }

    private static async Task<AdmissionsRosterMember[]> MembersAsync(SimulatedComputer c) => [.. (await c.Roster.LoadAsync()).Roster.Members];

    [Fact]
    public async Task Duplicate_names_keep_both_records_through_restarts_and_old_files_until_one_is_renamed()
    {
        var (a, b) = await SameNameAsync(AdmissionsRosterGroup.TeamLead, true, AdmissionsRosterGroup.SupervisorAndAbove, false);
        var old = b.Outbox();
        a.Restart();
        b.Restart();
        await _cloud.SettleAsync();
        SyncSimulation.Deliver(b, a, old);
        await a.SyncAsync();
        foreach (var c in new[] { a, b })
        {
            var people = c.Records().Fields.Keys.Where(k => k.StartsWith("person/", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
            Assert.Equal(["person/pa/active", "person/pa/name", "person/pa/role", "person/pb/active", "person/pb/name", "person/pb/role"], people); // no link, no third record
            Assert.Equal(PlacementSyncConflictKind.SameName, Assert.Single(await c.ConflictsAsync()).Kind);
        }

        Assert.Equal(new AdmissionsRosterMember("pa", "Synthetic Same", AdmissionsRosterGroup.TeamLead, true), Assert.Single(await MembersAsync(a)));
        Assert.Equal(new AdmissionsRosterMember("pb", "Synthetic Same", AdmissionsRosterGroup.SupervisorAndAbove, false), Assert.Single(await MembersAsync(b)));

        await a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Rename, "Synthetic Same Two", "pb"));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        foreach (var c in new[] { a, b })
        {
            Assert.Equal(["pa Synthetic Same TeamLead True", "pb Synthetic Same Two SupervisorAndAbove False"], (await MembersAsync(c)).Select(m => $"{m.Id} {m.DisplayName} {m.Group} {m.IsActive}").Order());
            Assert.Equal("Synthetic Same", await c.GetAsync(Day, Open)); // what was saved stays as it was written
            Assert.Empty(await c.ConflictsAsync());
        }
    }

    [Fact]
    public async Task Making_one_inactive_is_shared_and_leaves_the_name_to_settle()
    {
        var (a, b) = await SameNameAsync(AdmissionsRosterGroup.TeamLead, true, AdmissionsRosterGroup.TeamLead, true);
        await a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Deactivate, string.Empty, "pb"));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.True(Assert.Single(await MembersAsync(a)).IsActive);
        Assert.False(Assert.Single(await MembersAsync(b)).IsActive);
        Assert.Equal(PlacementSyncConflictKind.SameName, Assert.Single(await a.ConflictsAsync()).Kind);
    }

    /// <summary>A name in common never gives a role: each computer's own record decides, as before synchronization.</summary>
    [Theory]
    [InlineData(AdmissionsRosterGroup.TeamLead, true, false)]
    [InlineData(AdmissionsRosterGroup.SupervisorAndAbove, true, true)]
    [InlineData(AdmissionsRosterGroup.SupervisorAndAbove, false, false)]
    public async Task Admissions_one_follows_the_computers_own_record_while_names_are_duplicate(AdmissionsRosterGroup group, bool isActive, bool isAllowed)
    {
        var (a, _) = await SameNameAsync(group, isActive, AdmissionsRosterGroup.SupervisorAndAbove, true);
        var roster = (await a.Roster.LoadAsync()).Roster;
        Assert.Equal(isAllowed, roster.Members.Any(m => m is { IsActive: true, Group: AdmissionsRosterGroup.SupervisorAndAbove }));
    }

    /// <summary>Two computers changed one record's role and status differently: a third that doesn't have the person yet gets the one that allows less.</summary>
    [Fact]
    public async Task A_conflicting_role_never_makes_a_new_record_eligible()
    {
        var (a, b) = (_cloud.Add("A"), _cloud.Add("B"));
        await a.EditRosterAsync(r => r.Add("Synthetic Same", AdmissionsRosterGroup.TeamLead, () => "pa"));
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await a.EditRosterAsync(r => r.Move("pa", AdmissionsRosterGroup.SupervisorAndAbove));
        await b.EditRosterAsync(r => r.SetActive("pa", false));
        await a.SyncAsync();
        await b.SyncAsync();
        await a.EditRosterAsync(r => r.Rename("pa", "Synthetic Same A"));
        await a.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Empty(await a.ConflictsAsync()); // different fields; nothing to ask

        await a.EditRosterAsync(r => r.Move("pa", AdmissionsRosterGroup.TeamLead));
        await a.SyncAsync();
        await b.EditRosterAsync(r => r.Move("pa", AdmissionsRosterGroup.TeamLead));
        await b.EditRosterAsync(r => r.Move("pa", AdmissionsRosterGroup.SupervisorAndAbove));
        await b.EditRosterAsync(r => r.SetActive("pa", true));
        await b.SyncAsync();
        _cloud.DeliverAll();
        var c = _cloud.Add("C");
        _cloud.DeliverAll();
        await c.JoinAsync();
        Assert.All(await c.ConflictsAsync(), x => Assert.NotEqual(PlacementSyncConflictKind.SameName, x.Kind));
        var member = Assert.Single(await MembersAsync(c));
        Assert.True(member.Group == AdmissionsRosterGroup.TeamLead || (await c.ConflictsAsync()).All(x => x.Id != "person/pa/role"));
    }

    /// <summary>Only test builds before this phase wrote it. It is passed on, joins nobody and hides nobody.</summary>
    [Fact]
    public async Task An_earlier_one_person_record_is_kept_but_has_no_effect()
    {
        var (a, b) = await SameNameAsync(AdmissionsRosterGroup.TeamLead, true, AdmissionsRosterGroup.SupervisorAndAbove, true);
        var records = new PlacementSyncRecords(a.Records().Fields);
        records.Merge([KeyValuePair.Create("person/pb/same-as", (IReadOnlyList<PlacementSyncValue>)[new PlacementSyncValue("pa", PlacementSyncVersion.None.With("0123456789abcdef0123456789abcdef", 1))])]);
        Assert.Equal(PlacementSyncConflictKind.SameName, Assert.Single(records.Conflicts()).Kind);
        Assert.Equal("pa", Assert.Single(records.Fields["person/pb/same-as"].Values).Value);
        Assert.False(PlacementSyncKeys.IsKnown("person/pb/same-as"));
        Assert.Single(await MembersAsync(b));
    }

    // Backups

    private static void Damage(SimulatedComputer c, string id) => File.AppendAllText(Path.Combine(Backups(c), id, "admissions-placement.json"), " ");

    [Fact]
    public async Task Five_usable_backups_and_the_newest_damaged_one_are_kept_and_nothing_else_is_touched()
    {
        var (a, workflow, _) = await JoinedAsync();
        var made = new List<string>();
        for (var i = 0; i < 9; i++)
        {
            made.Add((await workflow.Backups.CreateAsync(PlacementBackupReason.BeforeRestore, false, default))!);
        }

        Damage(a, made[1]);
        Damage(a, made[2]);
        File.WriteAllText(Path.Combine(Backups(a), made[3], "backup.json"), "{ cut"); // its description can't be read any more
        Directory.CreateDirectory(Path.Combine(Backups(a), "My own folder"));
        File.WriteAllText(Path.Combine(Backups(a), "note.txt"), "mine");
        File.WriteAllText(Path.Combine(Backups(a), made[1], "extra.txt"), "someone put this here");

        var listed = await workflow.ListBackupsAsync();
        Assert.Equal(10, listed.Count);
        Assert.Equal(made[3], listed.First(b => !b.IsUsable).Id);
        Assert.Equal((PlacementBackupReason.Unknown, true), (listed.Single(b => b.Id == made[3]).Reason, listed.Single(b => b.Id == made[3]).Created != default));
        Assert.Equal(PlacementRestoreStatus.BackupUnusable, await workflow.RestoreAsync(made[3]));

        workflow.Backups.RemoveOld([]);
        listed = await workflow.ListBackupsAsync();
        Assert.Equal([made[8], made[7], made[6], made[5], made[4]], listed.Where(b => b.IsUsable).Select(b => b.Id));
        Assert.Equal([made[3], made[1]], listed.Where(b => !b.IsUsable).Select(b => b.Id)); // the second has a file that isn't ours
        Assert.True(Directory.Exists(Path.Combine(Backups(a), "My own folder")));
        Assert.True(File.Exists(Path.Combine(Backups(a), "note.txt")));
    }

    [Fact]
    public async Task The_last_usable_backup_stays_however_many_damaged_ones_follow()
    {
        var (a, workflow, first) = await JoinedAsync();
        for (var i = 0; i < 7; i++)
        {
            File.WriteAllText(a.Placement.FilePath, $"{{ damaged {i}");
            Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync(first)); // each attempt backs up what was there, damaged
            var listed = await workflow.ListBackupsAsync();
            Assert.Equal((1, 1), (listed.Count(b => b.IsUsable), listed.Count(b => !b.IsUsable)));
            Assert.Contains(listed, b => b.Id == first);
        }

        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
    }

    [Fact]
    public async Task A_backup_that_an_unfinished_restore_needs_is_kept_and_says_so()
    {
        var (a, workflow, first) = await JoinedAsync();
        for (var i = 0; i < 6; i++)
        {
            await workflow.Backups.CreateAsync(PlacementBackupReason.BeforeRestore, false, default);
        }

        workflow.At = at => { if (at == "SyncStopped") { throw new StopException(); } };
        await a.SetAsync(Day, Close, "Synthetic Later");
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(first));
        a.Restart();
        workflow = Workflow(a);
        var listed = await workflow.ListBackupsAsync();
        Assert.True(listed.Single(b => b.Id == first).IsNeeded);
        Assert.True(listed[0].IsNeeded); // what was there before
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.FinishRestoreAsync());
        Assert.DoesNotContain(await workflow.ListBackupsAsync(), b => b.IsNeeded);
    }

    [Fact]
    public async Task A_backup_that_cannot_be_removed_stays_and_is_tried_again()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (a, workflow, first) = await JoinedAsync();
        for (var i = 0; i < 5; i++)
        {
            await workflow.Backups.CreateAsync(PlacementBackupReason.BeforeRestore, false, default);
        }

        File.SetUnixFileMode(Path.Combine(Backups(a), first), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        workflow.Backups.RemoveOld([]);
        Assert.Contains(await workflow.ListBackupsAsync(), b => b.Id == first);
        File.SetUnixFileMode(Path.Combine(Backups(a), first), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        workflow.Backups.RemoveOld([]);
        Assert.DoesNotContain(await workflow.ListBackupsAsync(), b => b.Id == first);
    }

    // Unfinished restore

    /// <summary>A and B combined; then a restore on B stops at the n-th time a step is reached.</summary>
    private async Task<(SimulatedComputer B, string Backup)> StoppedRestoreAsync(string step, int times)
    {
        var (a, workflowA, _) = await JoinedAsync();
        await a.EditRosterAsync(r => r.Add("Synthetic Rivera", AdmissionsRosterGroup.TeamLead));
        await a.SetRuleAsync("sales", PlacementLocationRule.FollowsPark);
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await workflowA.FinishAsync(a.Folder);
        var b = _cloud.Add("B");
        await b.SetAsync(Day, Open, "Synthetic Patel");
        Copy(a.Folder, b.Folder);
        var workflow = Workflow(b);
        var backup = (await workflow.ConfirmAsync(await workflow.CompareAsync(b.Folder))).Backup!;
        var count = 0;
        workflow.At = at => { if (at == step && ++count == times) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));
        b.Restart();
        return (b, backup);
    }

    [Theory]
    [InlineData("SyncStopped", 1)] // before any file
    [InlineData("FileWritten", 1)]
    [InlineData("FileWritten", 2)]
    [InlineData("FileWritten", 3)]
    [InlineData("FilesWritten", 1)] // before it is recorded as done
    public async Task While_a_restore_is_unfinished_everything_refuses_and_changes_nothing(string step, int times)
    {
        var (b, backup) = await StoppedRestoreAsync(step, times);
        var (local, folder) = (Snapshot(b.Local), Snapshot(b.Folder));
        var workflow = Workflow(b);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await b.Engine.CompareAsync(b.Folder)).Status);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await workflow.CompareAsync(b.Folder)).Status);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await b.Engine.JoinAsync(b.Folder, "x")).Status);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await b.SyncAsync()).Status);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await b.Engine.DecideAsync(b.Folder, "x", "x", new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "x"))).Pass!.Status);
        Assert.Null(await workflow.GetReviewAsync());
        Assert.Equal(PlacementSyncUnfinished.Restore, (await workflow.LookAsync(b.Folder)).Unfinished);
        Assert.Equal(PlacementRestoreState.Unfinished, Recovery(b).Check()); // what ordinary Placement asks
        Assert.Equal(local, Snapshot(b.Local));
        Assert.Equal(folder, Snapshot(b.Folder));

        Assert.Equal(PlacementRestoreStatus.Restored, await Recovery(b).FinishAsync()); // finished from ordinary Placement
        Assert.Equal(PlacementRestoreState.None, Recovery(b).Check());
        Assert.Equal(("Synthetic Patel", string.Empty), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));
        Assert.Empty(await MembersAsync(b));
        Assert.Contains(await workflow.ListBackupsAsync(), x => x.Id == backup);
        Assert.Equal(folder, Snapshot(b.Folder));
        Assert.Equal(PlacementRestoreStatus.NothingToFinish, await Recovery(b).FinishAsync());
    }

    [Fact]
    public async Task Entries_that_were_not_saved_survive_a_restore_and_its_interruption()
    {
        var (a, workflow, backup) = await JoinedAsync();
        await a.SetAsync(Day, Open, "Synthetic Later");
        var recovery = new FilePlacementRecoveryStore(a.Local);
        await recovery.SaveAsync([new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "Synthetic Rivera", "Synthetic Typed")])]);
        var kept = Directory.GetFiles(a.Local, FilePlacementRecoveryStore.FilePattern);
        Assert.Single(kept);
        var text = File.ReadAllText(kept[0]);
        workflow.At = at => { if (at == "FileWritten") { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));
        Assert.Equal(text, File.ReadAllText(kept[0]));
        Assert.Equal(PlacementRestoreStatus.Restored, await Recovery(a).FinishAsync());
        Assert.Equal(text, File.ReadAllText(kept[0]));
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
    }

    [Fact]
    public async Task A_newer_edit_after_the_interruption_is_never_replaced_unasked()
    {
        var (b, _) = await StoppedRestoreAsync("SyncStopped", 1);
        await b.SetAsync(Day.AddDays(3), Open, "Synthetic Newer");
        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await Recovery(b).FinishAsync());
        Assert.Equal("Synthetic Newer", await b.GetAsync(Day.AddDays(3), Open));
        Assert.Equal(PlacementRestoreState.Unfinished, Recovery(b).Check());
        Assert.Equal(PlacementRestoreStatus.Restored, await Recovery(b).FinishAsync(startAgain: true));
        Assert.Contains(Directory.GetFiles(Backups(b), "admissions-placement.json", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("Synthetic Newer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_note_that_cannot_be_read_still_counts_as_unfinished()
    {
        var (b, backup) = await StoppedRestoreAsync("FileWritten", 1);
        File.WriteAllText(Path.Combine(b.State, "restore.json"), "{ cut");
        Assert.Equal(PlacementRestoreState.UnfinishedUnknown, Recovery(b).Check());
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await b.SyncAsync()).Status);
        Assert.Equal(PlacementRestoreStatus.Restored, await Workflow(b).RestoreAsync(backup));
        Assert.Equal(PlacementRestoreState.None, Recovery(b).Check());
    }

    // Boundaries

    /// <summary>Owner decision 5: what Placement takes from Personal Sync is the folder layout, its identity file and the file writer; never its settings, records or schedule.</summary>
    [Fact]
    public void Placement_synchronization_uses_only_the_folder_and_its_identity_from_personal_sync()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "AGENT_BUILD_SPEC.md")))
        {
            root = root.Parent;
        }

        string Read(string folder) => string.Join('\n', Directory.GetFiles(Path.Combine(root.FullName, "src", folder), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        var placement = Read("Carowinds.Passdown.Infrastructure/Placement") + Read("Carowinds.Passdown.Application/Placement");
        foreach (var foreign in new[] { "SyncConfiguration", "PersonalSyncService", "PersonalSyncCoordinator", "SyncEntityState", "SyncChangeTracker", "PersonalSyncSettings", "DeviceIdProvider" })
        {
            Assert.DoesNotContain(foreign, placement, StringComparison.Ordinal);
        }

        var personal = Read("Carowinds.Passdown.Infrastructure/PersonalSync") + Read("Carowinds.Passdown.Application/PersonalSync");
        Assert.DoesNotContain("PlacementSync", personal, StringComparison.Ordinal);
    }
}
