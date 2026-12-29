using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D3: destination identity, comparing, confirming, backups, interruption and restore, with the real engine, stores and files on
/// simulated computers that each have their own copy of the folder. Synthetic names; no cloud service.
/// </summary>
public sealed class PlacementSyncWorkflowTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly PlacementField Close = PlacementField.Close("guest-services");

    private readonly SyncSimulation _simulation = new();

    public void Dispose() => _simulation.Dispose();

    private static PlacementSyncWorkflow Workflow(SimulatedComputer computer) => new(
        computer.Placement, computer.Rules, computer.Roster, computer.Local, computer.State, Path.Combine(computer.Local, "placement-backups"), computer);

    private static string Backups(SimulatedComputer computer) => Path.Combine(computer.Local, "placement-backups");

    private static string Manifest(string folder) => SyncPathService.GetManifestFilePath(folder);

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
    }

    private static Dictionary<string, string> Snapshot(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)).ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(File.ReadAllBytes(f)))
        : [];

    /// <summary>The whole folder, identity included, as the cloud service would deliver it.</summary>
    private static void DeliverFolder(SimulatedComputer from, SimulatedComputer to) => Copy(from.Folder, to.Folder);

    private static async Task<PlacementSyncConfirmResult> ConfirmAsync(PlacementSyncWorkflow workflow, string folder, params PlacementSyncPreparedDecision[] decisions)
    {
        var preview = await workflow.CompareAsync(folder);
        Assert.Equal(PlacementSyncStatus.Completed, preview.Status);
        Assert.NotNull(preview.Comparison);
        return await workflow.ConfirmAsync(preview, decisions);
    }

    private async Task<(SimulatedComputer Computer, PlacementSyncWorkflow Workflow)> JoinedAsync(string name = "A", string person = "Synthetic Rivera")
    {
        var computer = _simulation.Add(name);
        await computer.SetAsync(Day, Open, person);
        var workflow = Workflow(computer);
        Assert.Equal(PlacementSyncStatus.Completed, (await ConfirmAsync(workflow, computer.Folder)).Status);
        return (computer, workflow);
    }

    /// <summary>A has Rivera, B has Patel for the same field; A's folder has arrived at B. Neither has seen the other.</summary>
    private async Task<(SimulatedComputer A, SimulatedComputer B, PlacementSyncWorkflow WorkflowB)> DifferentAsync()
    {
        var (a, _) = await JoinedAsync();
        var b = _simulation.Add("B");
        await b.SetAsync(Day, Open, "Synthetic Patel");
        DeliverFolder(a, b);
        return (a, b, Workflow(b));
    }

    // Destination identity

    [Fact]
    public async Task A_first_folder_gets_its_identity_only_when_the_user_confirms()
    {
        var a = _simulation.Add("A");
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        var workflow = Workflow(a);

        var preview = await workflow.CompareAsync(a.Folder);
        Assert.Equal(PlacementSyncDestinationStatus.Empty, preview.Destination.Status);
        Assert.Null(preview.Destination.Space);
        Assert.Empty(Directory.GetFileSystemEntries(a.Folder));

        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
        Assert.True(File.Exists(Manifest(a.Folder)));
        var after = await workflow.LookAsync(a.Folder);
        Assert.Equal((PlacementSyncDestinationStatus.Confirmed, true, PlacementSyncUnfinished.None), (after.Destination.Status, after.IsJoined, after.Unfinished));
    }

    [Fact]
    public async Task An_existing_identity_is_used_and_never_rewritten()
    {
        var a = _simulation.Add("A");
        await SyncManifestService.WriteIdentityAsync(a.Folder, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        var before = File.ReadAllBytes(Manifest(a.Folder));
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        await ConfirmAsync(Workflow(a), a.Folder);
        Assert.Equal(before, File.ReadAllBytes(Manifest(a.Folder)));
    }

    [Fact]
    public async Task Another_folder_is_not_used_until_it_is_confirmed_and_the_first_one_is_left_alone()
    {
        var (a, workflow) = await JoinedAsync();
        var other = Directory.CreateDirectory(Path.Combine(a.Root, "other")).FullName;
        var first = Snapshot(a.Folder);

        Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(other)).Status);
        Assert.Empty(Directory.GetFileSystemEntries(other));

        var reference = a.Id;
        Assert.Equal(PlacementSyncDestinationStatus.Different, (await workflow.CompareAsync(other)).Destination.Status);
        Assert.Equal(reference, a.Id); // comparing changed nothing
        var result = await ConfirmAsync(workflow, other);
        Assert.Equal(PlacementSyncStatus.Completed, result.Status);
        Assert.Equal(PlacementBackupReason.OtherFolder, (await workflow.ListBackupsAsync())[0].Reason);
        Assert.NotEqual(reference, a.Id);
        Assert.Equal(first, Snapshot(a.Folder));
        Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(a.Folder)).Status);
    }

    [Fact]
    public async Task A_moved_folder_goes_on_without_a_new_confirmation()
    {
        var (a, workflow) = await JoinedAsync();
        var moved = Path.Combine(a.Root, "moved");
        Directory.Move(a.Folder, moved);
        Assert.Equal(PlacementSyncDestinationStatus.Confirmed, (await workflow.LookAsync(moved)).Destination.Status);
        await a.SetAsync(Day, Close, "Synthetic Patel");
        var pass = await workflow.FinishAsync(moved);
        Assert.Equal((PlacementSyncStatus.Completed, 1), (pass.Status, pass.Published));
        Assert.False(Directory.Exists(a.Folder));
    }

    [Fact]
    public async Task A_copy_beside_the_original_needs_a_new_confirmation()
    {
        var (a, workflow) = await JoinedAsync();
        var copy = Path.Combine(a.Root, "copy");
        Copy(a.Folder, copy);
        var before = Snapshot(copy);
        Assert.Equal(PlacementSyncDestinationStatus.Copy, (await workflow.LookAsync(copy)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(copy)).Status);
        Assert.Equal(before, Snapshot(copy));
    }

    [Theory]
    [InlineData("placements")]
    [InlineData("everything")]
    public async Task A_reset_folder_needs_a_new_confirmation(string gone)
    {
        var (a, workflow) = await JoinedAsync();
        Directory.Delete(gone == "placements" ? a.Exchange : SyncPathService.GetSyncFolderPath(a.Folder), recursive: true);

        Assert.Equal(PlacementSyncDestinationStatus.Reset, (await workflow.LookAsync(a.Folder)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.OtherFolder, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
    }

    /// <summary>Integration for RC.18: the same rule as Personal Sync's. A folder that something is in has an identity already, only not here yet.</summary>
    [Theory]
    [InlineData("placements of another computer", false)]
    [InlineData("placements of another computer", true)]
    [InlineData("personal sync data", false)]
    [InlineData("personal sync data", true)]
    [InlineData("something unknown", false)]
    public async Task A_folder_in_use_never_gets_a_new_identity(string inside, bool hasManifestWithoutIdentity)
    {
        var b = _simulation.Add("B");
        await b.SetAsync(Day, Open, "Synthetic Patel");
        if (inside == "placements of another computer")
        {
            var (a, _) = await JoinedAsync();
            DeliverFolder(a, b);
            File.Delete(Manifest(b.Folder));
        }
        else
        {
            var path = Path.Combine(SyncPathService.GetSyncFolderPath(b.Folder), inside == "something unknown" ? "later" : "notes", "synthetic.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }

        if (hasManifestWithoutIdentity)
        {
            File.WriteAllText(Manifest(b.Folder), """{"SyncSchemaVersion":1,"Product":"Carowinds Passdown Personal Sync","CreatedUtc":"2026-01-01T00:00:00+00:00"}""");
        }

        var before = Snapshot(b.Folder);
        var workflow = Workflow(b);
        var preview = await workflow.CompareAsync(b.Folder);
        if (preview.Comparison is not null)
        {
            await workflow.ConfirmAsync(preview);
        }

        Assert.Equal(before, Snapshot(b.Folder));
        Assert.Equal(PlacementSyncStatus.FolderUnreadable, preview.Status);
        Assert.Equal("Synthetic Patel", await b.GetAsync(Day, Open));
    }

    [Fact]
    public async Task An_identity_that_is_away_stops_everything_and_it_goes_on_when_it_is_back()
    {
        var (a, workflow) = await JoinedAsync();
        var manifest = await File.ReadAllBytesAsync(Manifest(a.Folder));
        File.Delete(Manifest(a.Folder));
        await a.SetAsync(Day, Close, "Synthetic Patel");
        var before = Snapshot(a.Folder);
        Assert.Equal(PlacementSyncStatus.FolderUnreadable, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Null((await workflow.CompareAsync(a.Folder)).Comparison); // nothing to confirm either
        Assert.Equal(before, Snapshot(a.Folder));

        await File.WriteAllBytesAsync(Manifest(a.Folder), manifest);
        var pass = await workflow.FinishAsync(a.Folder);
        Assert.Equal((PlacementSyncStatus.Completed, 1), (pass.Status, pass.Published));
    }

    [Fact]
    public async Task Data_that_arrives_while_confirming_stops_the_new_identity()
    {
        var a = _simulation.Add("A");
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        var workflow = Workflow(a);
        var preview = await workflow.CompareAsync(a.Folder);
        workflow.Engine.At = step =>
        {
            if (step == "BackedUp")
            {
                Directory.CreateDirectory(Path.Combine(SyncPathService.GetSyncFolderPath(a.Folder), "notes"));
            }
        };
        Assert.Equal(PlacementSyncStatus.FolderUnreadable, (await workflow.ConfirmAsync(preview)).Status);
        Assert.False(File.Exists(Manifest(a.Folder)));
    }

    [Fact]
    public async Task A_partly_deleted_folder_is_still_the_same_and_this_computer_publishes_its_files_again()
    {
        var (a, b, workflowB) = await DifferentAsync();
        Assert.Equal(PlacementSyncStatus.Completed, (await ConfirmAsync(workflowB, b.Folder)).Status);
        Directory.Delete(Path.Combine(b.Exchange, b.Id), recursive: true);
        var pass = await workflowB.FinishAsync(b.Folder);
        Assert.Equal(PlacementSyncStatus.Completed, pass.Status);
        Assert.True(pass.Published > 0);
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
    }

    [Theory]
    [InlineData("{ not json", PlacementSyncDestinationStatus.Unreadable, PlacementSyncStatus.FolderUnreadable)]
    [InlineData("""{"SyncSchemaVersion":1,"Product":"Something else","CreatedUtc":"2026-01-01T00:00:00+00:00","SyncSpaceId":"11111111-1111-1111-1111-111111111111"}""", PlacementSyncDestinationStatus.Unreadable, PlacementSyncStatus.FolderUnreadable)]
    [InlineData("""{"SyncSchemaVersion":99,"Product":"Carowinds Passdown Personal Sync","CreatedUtc":"2026-01-01T00:00:00+00:00","SyncSpaceId":"11111111-1111-1111-1111-111111111111"}""", PlacementSyncDestinationStatus.UpdateNeeded, PlacementSyncStatus.UpdateNeeded)]
    public async Task An_identity_that_is_not_understood_stops_everything_and_is_left_alone(string text, PlacementSyncDestinationStatus expected, PlacementSyncStatus status)
    {
        var (a, workflow) = await JoinedAsync();
        File.WriteAllText(Manifest(a.Folder), text);
        var before = Snapshot(a.Folder);
        await a.SetAsync(Day, Close, "Synthetic Patel");
        Assert.Equal(expected, (await workflow.LookAsync(a.Folder)).Destination.Status);
        Assert.Equal(status, (await workflow.FinishAsync(a.Folder)).Status);

        var b = _simulation.Add("B");
        Directory.CreateDirectory(Path.GetDirectoryName(Manifest(b.Folder))!);
        File.WriteAllText(Manifest(b.Folder), text);
        var preview = await Workflow(b).CompareAsync(b.Folder);
        Assert.Equal((status, null), (preview.Status, preview.Comparison));
        Assert.Equal(before, Snapshot(a.Folder));
        Assert.Equal(text, File.ReadAllText(Manifest(b.Folder)));
    }

    [Fact]
    public async Task An_unavailable_folder_is_never_taken_for_empty_or_created()
    {
        var (a, workflow) = await JoinedAsync();
        Directory.Move(a.Folder, a.Folder + "-away");
        Assert.Equal(PlacementSyncDestinationStatus.Unavailable, (await workflow.LookAsync(a.Folder)).Destination.Status);
        Assert.Equal(PlacementSyncStatus.FolderUnavailable, (await workflow.CompareAsync(a.Folder)).Status);
        Assert.Equal(PlacementSyncStatus.FolderUnavailable, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.False(Directory.Exists(a.Folder));
        Directory.Move(a.Folder + "-away", a.Folder);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(a.Folder)).Status);
    }

    [Fact]
    public async Task Two_computers_that_start_the_folder_together_end_with_the_same_data()
    {
        var (a, workflowA) = await JoinedAsync("A", "Synthetic Rivera");
        var b = _simulation.Add("B");
        await b.SetAsync(Day, Close, "Synthetic Patel");
        var workflowB = Workflow(b);
        Assert.Equal(PlacementSyncStatus.Completed, (await ConfirmAsync(workflowB, b.Folder)).Status); // neither has arrived at the other yet

        Assert.NotEqual(File.ReadAllText(Manifest(a.Folder)), File.ReadAllText(Manifest(b.Folder)));
        File.Copy(Manifest(a.Folder), Manifest(b.Folder), overwrite: true); // the cloud service keeps one identity
        _simulation.DeliverAll();
        Assert.Equal(PlacementSyncStatus.Completed, (await workflowB.FinishAsync(b.Folder)).Status);
        _simulation.DeliverAll();
        Assert.Equal(PlacementSyncStatus.Completed, (await workflowA.FinishAsync(a.Folder)).Status);
        Assert.Equal(await a.ShownAsync(), await b.ShownAsync());
        Assert.Equal(("Synthetic Rivera", "Synthetic Patel"), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));
    }

    // Comparison

    [Fact]
    public async Task The_comparison_describes_both_sides_and_changes_nothing()
    {
        var (a, _) = await JoinedAsync();
        await a.SetAsync(Day.AddDays(-400), Close, "Synthetic Hayes");
        await a.EditRosterAsync(r => r.Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Avery", AdmissionsRosterGroup.TeamLead));
        await a.EditRosterAsync(r => r.SetActive(r.Find("Synthetic Avery")!.Id, false));
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation(PlacementDefaults.NewLocationId(), "Synthetic Kiosk")]);
        await Workflow(a).FinishAsync(a.Folder);

        var b = _simulation.Add("B");
        await b.SetAsync(Day, Open, "Synthetic Patel");
        await b.SetAsync(Day, Close, "Synthetic Kim");
        await b.SetAsync(Day.AddDays(1), Open, "Synthetic Kim");
        DeliverFolder(a, b);
        var (local, folder) = (Snapshot(b.Local), Snapshot(b.Folder));
        var preview = await Workflow(b).CompareAsync(b.Folder);

        Assert.Equal(PlacementSyncDestinationStatus.HasPlacements, preview.Destination.Status);
        var comparison = preview.Comparison!;
        Assert.Equal((2, 0), (comparison.Here.Dates, comparison.Here.People));
        Assert.Equal((2, 2), (comparison.There.Dates, comparison.There.People));
        Assert.Equal((Day.AddDays(-400), Day), (comparison.There.First!.Value, comparison.There.Last!.Value));
        Assert.Equal(comparison.Here.Locations + 1, comparison.There.Locations);
        Assert.Contains(comparison.AddedHere, f => f.Value == "Synthetic Hayes");
        Assert.Contains(comparison.AddedHere, f => f.Key.EndsWith("/active", StringComparison.Ordinal) && f.Value == PlacementSyncKeys.Inactive);
        Assert.Equal(2, comparison.AddedThere.Count(f => f.Value == "Synthetic Kim"));
        var conflict = Assert.Single(comparison.Conflicts);
        Assert.Equal(["Synthetic Patel", "Synthetic Rivera"], conflict.Candidates.Select(c => c.Value));
        Assert.Equal("Guest Services (1230)", comparison.Labels!.Places["guest-services"]);
        Assert.Equal([a.Id], comparison.Labels.Others);
        Assert.Equal(local, Snapshot(b.Local));
        Assert.Equal(folder, Snapshot(b.Folder));
    }

    [Fact]
    public async Task Same_named_locations_stay_two_unless_the_user_says_they_are_one()
    {
        var (a, _) = await JoinedAsync();
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", "Synthetic Kiosk")]);
        await a.SetAsync(Day, PlacementField.Open("custom-1"), "Synthetic Hayes");
        await Workflow(a).FinishAsync(a.Folder);
        foreach (var (name, combine) in new[] { ("B", false), ("C", true) })
        {
            var b = _simulation.Add(name);
            await b.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", "Synthetic Kiosk")]);
            await b.SetAsync(Day.AddDays(1), PlacementField.Open("custom-1"), "Synthetic Kim");
            DeliverFolder(a, b);
            var workflow = Workflow(b);
            var preview = await workflow.CompareAsync(b.Folder);
            var place = Assert.Single(preview.Comparison!.SamePlaces);
            preview = combine ? await workflow.CompareAsync(b.Folder, [place.Pair]) : preview;
            Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
            Assert.Equal(combine ? 1 : 2, (await b.Placement.LoadLocationsAsync()).Count(l => l.Name == "Synthetic Kiosk"));
            Assert.Equal("Synthetic Kim", await b.GetAsync(Day.AddDays(1), PlacementField.Open("custom-1"))); // its own history keeps its own id
            Assert.Equal(combine ? "Synthetic Hayes" : string.Empty, await b.GetAsync(Day, PlacementField.Open("custom-1")));
        }
    }

    // Confirmation

    [Fact]
    public async Task Not_confirming_leaves_everything_as_it_was()
    {
        var (_, b, workflow) = await DifferentAsync();
        var (local, folder) = (Snapshot(b.Local), Snapshot(b.Folder));
        await workflow.CompareAsync(b.Folder);
        await workflow.CompareAsync(b.Folder);
        Assert.Equal(local, Snapshot(b.Local));
        Assert.Equal(folder, Snapshot(b.Folder));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await workflow.FinishAsync(b.Folder)).Status);
    }

    [Theory]
    [InlineData("local", "before")]
    [InlineData("remote", "before")]
    [InlineData("local", "BeforeBackup")]
    [InlineData("remote", "BeforeBackup")]
    [InlineData("local", "BackedUp")]
    [InlineData("remote", "BackedUp")]
    public async Task A_change_after_the_comparison_is_noticed_and_nothing_is_combined(string side, string when)
    {
        var (a, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        void Change() => Task.Run(async () =>
        {
            if (side == "local")
            {
                await b.SetAsync(Day, Close, "Synthetic Kim");
            }
            else
            {
                await a.SetAsync(Day, Close, "Synthetic Hayes");
                Assert.Equal(PlacementSyncStatus.Completed, (await Workflow(a).FinishAsync(a.Folder)).Status);
                DeliverFolder(a, b);
            }
        }).GetAwaiter().GetResult();

        if (when == "before")
        {
            Change();
        }
        else
        {
            workflow.Engine.At = step => { if (step == when) { Change(); } };
        }

        var backupsStarted = 0;
        workflow.Backups.Writing = _ => backupsStarted++;
        var result = await workflow.ConfirmAsync(preview);
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, result.Status);
        Assert.Equal(when != "before", backupsStarted > 0);
        Assert.Empty(await workflow.ListBackupsAsync()); // an unused backup doesn't push out a useful one
        Assert.False((await workflow.LookAsync(b.Folder)).IsJoined);
        Assert.Equal("Synthetic Patel", await b.GetAsync(Day, Open));
        Assert.Equal(side == "local" ? "Synthetic Kim" : string.Empty, await b.GetAsync(Day, Close));
        Assert.Single(Directory.GetDirectories(b.Exchange)); // only A's

        workflow.Engine.At = null;
        Assert.Equal(PlacementSyncStatus.Completed, (await ConfirmAsync(workflow, b.Folder)).Status);
    }

    [Fact]
    public async Task A_preview_of_one_folder_cannot_confirm_another()
    {
        var (_, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        Directory.Move(b.Folder, b.Folder + "-old");
        Directory.CreateDirectory(b.Folder);
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, (await workflow.ConfirmAsync(preview)).Status);
        Assert.Empty(Directory.GetFileSystemEntries(b.Folder));
    }

    [Fact]
    public async Task The_same_files_under_another_identity_need_a_new_look()
    {
        var (_, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        File.Delete(Manifest(b.Folder));
        await SyncManifestService.WriteIdentityAsync(b.Folder, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, (await workflow.ConfirmAsync(preview)).Status);
        Assert.False((await workflow.LookAsync(b.Folder)).IsJoined);
    }

    [Fact]
    public async Task Confirming_twice_does_it_once()
    {
        var (_, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
        var (shown, folder) = (await b.ShownAsync(), Snapshot(b.Folder));
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, (await workflow.ConfirmAsync(preview)).Status);
        Assert.Single(await workflow.ListBackupsAsync());
        Assert.Equal(shown, await b.ShownAsync());
        Assert.Equal(folder, Snapshot(b.Folder));
        Assert.Null((await workflow.CompareAsync(b.Folder)).Comparison); // nothing left to confirm
    }

    [Fact]
    public async Task Decisions_made_in_the_preview_are_recorded_and_the_others_stay_open()
    {
        var (a, b, workflow) = await DifferentAsync();
        await a.SetAsync(Day.AddDays(1), Open, "Synthetic Hayes");
        await Workflow(a).FinishAsync(a.Folder);
        await b.SetAsync(Day.AddDays(1), Open, "Synthetic Kim");
        DeliverFolder(a, b);

        var preview = await workflow.CompareAsync(b.Folder);
        Assert.Equal(2, preview.Comparison!.Conflicts.Count);
        var result = await workflow.ConfirmAsync(preview, [new PlacementSyncPreparedDecision(preview.Comparison.Conflicts[0], new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Rivera"))]);
        Assert.Equal((PlacementSyncStatus.Completed, 1, 0), (result.Status, result.Decided, result.NotDecided));
        Assert.Equal(("Synthetic Rivera", "Synthetic Kim"), (await b.GetAsync(Day, Open), await b.GetAsync(Day.AddDays(1), Open)));

        // Later: still open after a restart, then decided; both computers agree, and A's older file can't undo it.
        b.Restart();
        workflow = Workflow(b);
        var old = a.Outbox();
        var review = (await workflow.GetReviewAsync())!;
        var open = Assert.Single(review.Conflicts);
        Assert.Equal(PlacementSyncDecisionStatus.Decided, (await workflow.DecideAsync(b.Folder, open, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Kim"))).Status);
        Assert.Equal(PlacementSyncDecisionStatus.NotFound, (await workflow.DecideAsync(b.Folder, open, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Hayes"))).Status);
        SyncSimulation.Deliver(b, a);
        await Workflow(a).FinishAsync(a.Folder);
        SyncSimulation.Deliver(a, b, old);
        await workflow.FinishAsync(b.Folder);
        Assert.Empty((await workflow.GetReviewAsync())!.Conflicts);
        Assert.Equal(await b.ShownAsync(), await a.ShownAsync());
        Assert.Equal("Synthetic Kim", await a.GetAsync(Day.AddDays(1), Open));
    }

    [Fact]
    public async Task A_decision_on_more_than_twenty_dates_one_by_one_needs_no_second_question()
    {
        var a = _simulation.Add("A");
        var b = _simulation.Add("B");
        for (var i = 0; i < 25; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, "Synthetic Rivera");
            await b.SetAsync(Day.AddDays(i), Open, "Synthetic Patel");
        }

        await ConfirmAsync(Workflow(a), a.Folder);
        DeliverFolder(a, b);
        var workflow = Workflow(b);
        var preview = await workflow.CompareAsync(b.Folder);
        var result = await workflow.ConfirmAsync(preview, [.. preview.Comparison!.Conflicts.Select(c => new PlacementSyncPreparedDecision(c, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Rivera")))]);
        Assert.Equal((PlacementSyncStatus.Completed, 25), (result.Status, result.Decided));
        Assert.Equal("Synthetic Rivera", await b.GetAsync(Day.AddDays(24), Open));
    }

    [Fact]
    public async Task Unsaved_entries_are_counted_kept_and_neither_published_nor_replaced()
    {
        var (a, b, _) = await DifferentAsync();
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await Workflow(a).FinishAsync(a.Folder);
        DeliverFolder(a, b);
        using (var recovery = new FilePlacementRecoveryStore(b.Local))
        {
            await recovery.SaveAsync([new PlacementDayEdit(Day, [new PlacementFieldEdit(Close, string.Empty, "Synthetic Unsaved")])]);
        }

        var workflow = Workflow(b);
        var preview = await workflow.CompareAsync(b.Folder);
        Assert.Equal(1, preview.Comparison!.Unsaved);
        var result = await workflow.ConfirmAsync(preview);
        Assert.Equal((PlacementSyncStatus.Completed, 1), (result.Status, result.Pass!.Held));
        Assert.Equal(string.Empty, await b.GetAsync(Day, Close));
        Assert.DoesNotContain(b.Outbox(), f => f.Value.Contains("Unsaved", StringComparison.Ordinal));
        var backup = Assert.Single(Directory.GetDirectories(Backups(b)));
        Assert.Contains(Directory.GetFiles(backup), f => Path.GetFileName(f).StartsWith("placement-unsaved-", StringComparison.Ordinal));

        // Restarted: the entry is still there, and saving it meets the changed value only after the received one was written.
        b.Restart();
        using var again = new FilePlacementRecoveryStore(b.Local);
        Assert.Equal("Synthetic Unsaved", (await again.LoadAsync()).Edits.Single().Fields.Single().Value);
        await again.SaveAsync([]);
        await Workflow(b).FinishAsync(b.Folder);
        Assert.Equal("Synthetic Hayes", await b.GetAsync(Day, Close));
    }

    // Backups

    [Fact]
    public async Task A_backup_has_everything_belongs_together_and_stays_local()
    {
        var (_, b, workflow) = await DifferentAsync();
        await b.EditRosterAsync(r => r.Add("Synthetic Patel", AdmissionsRosterGroup.TeamLead));
        var before = Snapshot(b.Local).Where(f => !f.Key.Contains("placement-sync-state", StringComparison.Ordinal)).ToDictionary();
        var result = await ConfirmAsync(workflow, b.Folder);
        var backup = Assert.Single(await workflow.ListBackupsAsync());
        Assert.Equal((result.Backup, PlacementBackupReason.FirstSync, 1, 1, true), (backup.Id, backup.Reason, backup.Dates, backup.People, backup.IsUsable));
        var files = Snapshot(Path.Combine(Backups(b), backup.Id));
        Assert.All(before, f => Assert.Equal(f.Value, files[f.Key]));
        Assert.DoesNotContain(Snapshot(b.Folder).Keys, k => k.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Saves_during_the_copy_wait_so_the_three_files_match()
    {
        var a = _simulation.Add("A");
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        using (await Workflow(a).Backups.LockLocalFilesAsync(default))
        {
            var save = a.SetAsync(Day, Open, "Synthetic Patel");
            await Task.Delay(100);
            Assert.False(save.IsCompleted);
            Assert.DoesNotContain("Patel", File.ReadAllText(a.Placement.FilePath), StringComparison.Ordinal);
            _ = save.ContinueWith(_ => { }, TaskScheduler.Default);
        }

        await Task.Delay(100);
        Assert.Equal("Synthetic Patel", await a.GetAsync(Day, Open));
    }

    [Theory]
    [InlineData("admissions-placement.json")]
    [InlineData("backup.json")]
    public async Task Without_a_backup_nothing_is_combined(string file)
    {
        var (_, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        workflow.Backups.Writing = name => { if (name == file) { throw new IOException("disk full"); } };
        Assert.Equal(PlacementSyncStatus.BackupFailed, (await workflow.ConfirmAsync(preview)).Status);
        Assert.Empty(await workflow.ListBackupsAsync());
        Assert.False((await workflow.LookAsync(b.Folder)).IsJoined);
        Assert.Single(Directory.GetDirectories(b.Exchange));
    }

    [Theory]
    [InlineData("admissions-roster.json")]
    [InlineData("backup.json")]
    public async Task An_interrupted_backup_never_counts_and_is_cleared_away(string file)
    {
        var (_, b, workflow) = await DifferentAsync();
        await b.EditRosterAsync(r => r.Add("Synthetic Patel", AdmissionsRosterGroup.TeamLead));
        var preview = await workflow.CompareAsync(b.Folder);
        workflow.Backups.Writing = name => { if (name == file) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.ConfirmAsync(preview));
        Assert.Single(Directory.GetDirectories(Backups(b)));
        b.Restart();
        workflow = Workflow(b);
        Assert.Empty(await workflow.ListBackupsAsync());
        Assert.Equal((false, PlacementSyncUnfinished.None), ((await workflow.LookAsync(b.Folder)).IsJoined, (await workflow.LookAsync(b.Folder)).Unfinished));
        await ConfirmAsync(workflow, b.Folder);
        Assert.Single(Directory.GetDirectories(Backups(b)));
    }

    [Fact]
    public async Task Five_usable_backups_are_kept_and_others_neither_count_nor_go()
    {
        var (a, workflow) = await JoinedAsync();
        var first = Assert.Single(await workflow.ListBackupsAsync());
        var damaged = (await workflow.Backups.CreateAsync(PlacementBackupReason.BeforeRestore, false, default))!;
        File.AppendAllText(Path.Combine(Backups(a), damaged, "admissions-placement.json"), " ");
        Assert.False((await workflow.ListBackupsAsync()).Single(b => b.Id == damaged).IsUsable);
        for (var i = 0; i < 6; i++)
        {
            Assert.NotNull(await workflow.Backups.CreateAsync(PlacementBackupReason.BeforeRestore, false, default));
        }

        workflow.Backups.RemoveOld([first.Id]);
        var kept = await workflow.ListBackupsAsync();
        Assert.Equal(6, kept.Count(b => b.IsUsable)); // the five newest, and the one that is needed
        Assert.Contains(kept, b => b.Id == first.Id);
        Assert.Contains(kept, b => b.Id == damaged);
        workflow.Backups.RemoveOld([]);
        kept = await workflow.ListBackupsAsync();
        Assert.Equal(5, kept.Count(b => b.IsUsable));
        Assert.DoesNotContain(kept, b => b.Id == first.Id);
        Assert.Equal(kept.Select(b => b.Number).OrderDescending(), kept.Select(b => b.Number));
    }

    [Fact]
    public async Task An_unreadable_local_file_stops_the_comparison_and_is_not_backed_up_as_good()
    {
        var (_, b, workflow) = await DifferentAsync();
        File.WriteAllText(b.Placement.FilePath, "{ damaged");
        Assert.Equal(PlacementSyncStatus.LocalFileUnreadable, (await workflow.CompareAsync(b.Folder)).Status);
        Assert.Null(await workflow.Backups.CreateAsync(PlacementBackupReason.FirstSync, false, default));
    }

    // Interruption

    [Theory]
    [InlineData("BeforeBackup", false)]
    [InlineData("BackedUp", false)]
    [InlineData("Joined", true)]
    [InlineData("NumberSaved", true)]
    [InlineData("RecordsSaved", true)]
    [InlineData("LocationsWritten", true)]
    [InlineData("RulesWritten", true)]
    [InlineData("RosterWritten", true)]
    [InlineData("DatesWritten", true)]
    [InlineData("WrittenRecorded", true)]
    [InlineData("Published", true)]
    [InlineData("Done", true)]
    public async Task A_stop_at_any_step_is_before_everything_or_is_finished_later(string step, bool isConfirmed)
    {
        var (a, _) = await JoinedAsync();
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await a.EditRosterAsync(r => r.Add("Synthetic Rivera", AdmissionsRosterGroup.TeamLead));
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", "Synthetic Kiosk")]);
        await a.SetRuleAsync("sales", PlacementLocationRule.FollowsPark);
        await Workflow(a).FinishAsync(a.Folder);
        var b = _simulation.Add("B");
        await b.SetAsync(Day, Open, "Synthetic Patel");
        DeliverFolder(a, b);
        var workflow = Workflow(b);
        var preview = await workflow.CompareAsync(b.Folder);
        var before = await b.ShownAsync();
        workflow.Engine.At = at => { if (at == step) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.ConfirmAsync(preview));

        b.Restart();
        workflow = Workflow(b);
        var found = await workflow.LookAsync(b.Folder);
        Assert.Equal(isConfirmed, found.IsJoined);
        Assert.Equal(isConfirmed && step != "Done" ? PlacementSyncUnfinished.FirstSync : PlacementSyncUnfinished.None, found.Unfinished);
        if (!isConfirmed)
        {
            Assert.Equal(before, await b.ShownAsync());
            Assert.Single(Directory.GetDirectories(b.Exchange));
            Assert.Equal(PlacementSyncStatus.NotJoined, (await workflow.FinishAsync(b.Folder)).Status);
            return;
        }

        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(b.Folder)).Status);
        Assert.Equal(PlacementSyncUnfinished.None, (await workflow.LookAsync(b.Folder)).Unfinished);
        Assert.Equal(("Synthetic Patel", "Synthetic Hayes"), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));
        Assert.Single((await b.Roster.LoadAsync()).Roster.Members);
        Assert.Single(await b.Placement.LoadLocationsAsync(), l => l.Name == "Synthetic Kiosk");
        Assert.Single((await workflow.GetReviewAsync())!.Conflicts);
        Assert.True(Assert.Single(await workflow.ListBackupsAsync()).IsUsable);
    }

    [Fact]
    public async Task A_blocked_publication_leaves_the_first_sync_unfinished_until_a_pass_publishes_it()
    {
        var (_, b, workflow) = await DifferentAsync();
        var preview = await workflow.CompareAsync(b.Folder);
        workflow.Engine.Replace = (from, to) =>
        {
            if (to.StartsWith(b.Exchange, StringComparison.Ordinal))
            {
                throw new IOException("in use");
            }

            File.Move(from, to, overwrite: true);
        };
        Assert.Equal(PlacementSyncStatus.Interrupted, (await workflow.ConfirmAsync(preview)).Status);
        Assert.Equal(PlacementSyncUnfinished.FirstSync, (await workflow.LookAsync(b.Folder)).Unfinished);
        workflow.Engine.Replace = SharedFileReplace.Replace;
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.FinishAsync(b.Folder)).Status);
        Assert.Equal(PlacementSyncUnfinished.None, (await workflow.LookAsync(b.Folder)).Unfinished);
    }

    // Restore

    [Fact]
    public async Task Restoring_turns_synchronization_off_and_changes_nothing_in_the_folder()
    {
        var (a, b, workflow) = await DifferentAsync();
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await Workflow(a).FinishAsync(a.Folder);
        DeliverFolder(a, b);
        var original = await b.ShownAsync();
        var confirmed = await ConfirmAsync(workflow, b.Folder);
        Assert.Equal("Synthetic Hayes", await b.GetAsync(Day, Close));
        var folder = Snapshot(b.Folder);

        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync(confirmed.Backup!));
        Assert.Equal(original, await b.ShownAsync());
        Assert.Equal(folder, Snapshot(b.Folder));
        var found = await workflow.LookAsync(b.Folder);
        Assert.Equal((false, PlacementSyncUnfinished.None, PlacementSyncDestinationStatus.HasPlacements), (found.IsJoined, found.Unfinished, found.Destination.Status));
        Assert.Equal(PlacementSyncStatus.NotJoined, (await workflow.FinishAsync(b.Folder)).Status);
        Assert.Equal([PlacementBackupReason.BeforeRestore, PlacementBackupReason.FirstSync], (await workflow.ListBackupsAsync()).Select(x => x.Reason));
    }

    [Fact]
    public async Task A_restored_older_name_is_asked_about_and_never_replaces_a_newer_one()
    {
        var (a, workflowA) = await JoinedAsync();
        var old = (await workflowA.ListBackupsAsync())[0].Id;
        var b = _simulation.Add("B");
        DeliverFolder(a, b);
        await ConfirmAsync(Workflow(b), b.Folder);
        await b.SetAsync(Day, Open, "Synthetic Newer");
        await Workflow(b).FinishAsync(b.Folder);
        SyncSimulation.Deliver(b, a);
        await workflowA.FinishAsync(a.Folder);
        Assert.Equal("Synthetic Newer", await a.GetAsync(Day, Open));

        var reference = a.Id;
        Assert.Equal(PlacementRestoreStatus.Restored, await workflowA.RestoreAsync(old));
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
        var preview = await workflowA.CompareAsync(a.Folder);
        var conflict = Assert.Single(preview.Comparison!.Conflicts);
        Assert.Equal(["Synthetic Newer", "Synthetic Rivera"], conflict.Candidates.Select(c => c.Value));
        Assert.Equal([reference], preview.Comparison.Labels!.EarlierHere);
        Assert.Equal([b.Id], preview.Comparison.Labels.Others);

        await workflowA.ConfirmAsync(preview);
        SyncSimulation.Deliver(a, b);
        await Workflow(b).FinishAsync(b.Folder);
        Assert.Equal("Synthetic Newer", await b.GetAsync(Day, Open)); // B keeps its own until someone decides
        Assert.Single((await Workflow(b).GetReviewAsync())!.Conflicts);
    }

    [Theory]
    [InlineData("BackedUp", false)]
    [InlineData("Noted", true)]
    [InlineData("SyncStopped", true)]
    [InlineData("FileWritten", true)]
    public async Task An_interrupted_restore_is_finished_later(string step, bool isUnfinished)
    {
        var (a, b, workflow) = await DifferentAsync();
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await a.EditRosterAsync(r => r.Add("Synthetic Rivera", AdmissionsRosterGroup.TeamLead));
        await Workflow(a).FinishAsync(a.Folder);
        DeliverFolder(a, b);
        var original = await b.ShownAsync();
        var backup = (await ConfirmAsync(workflow, b.Folder)).Backup!;
        var combined = await b.ShownAsync();
        workflow.At = at => { if (at == step) { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));

        b.Restart();
        workflow = Workflow(b);
        Assert.Equal(isUnfinished ? PlacementSyncUnfinished.Restore : PlacementSyncUnfinished.None, (await workflow.LookAsync(b.Folder)).Unfinished);
        if (!isUnfinished)
        {
            Assert.Equal(combined, await b.ShownAsync());
            Assert.Equal(PlacementRestoreStatus.NothingToFinish, await workflow.FinishRestoreAsync());
            return;
        }

        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await workflow.CompareAsync(b.Folder)).Status);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await workflow.FinishAsync(b.Folder)).Status);
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.FinishRestoreAsync());
        Assert.Equal(original, await b.ShownAsync());
        Assert.Equal(PlacementSyncUnfinished.None, (await workflow.LookAsync(b.Folder)).Unfinished);
    }

    [Fact]
    public async Task An_entry_saved_after_an_interrupted_restore_is_not_overwritten_and_starting_again_keeps_it_in_a_backup()
    {
        var (a, b, workflow) = await DifferentAsync();
        await a.SetAsync(Day, Close, "Synthetic Hayes");
        await Workflow(a).FinishAsync(a.Folder);
        DeliverFolder(a, b);
        var backup = (await ConfirmAsync(workflow, b.Folder)).Backup!;
        workflow.At = at => { if (at == "SyncStopped") { throw new StopException(); } };
        await Assert.ThrowsAsync<StopException>(() => workflow.RestoreAsync(backup));
        workflow.At = null;
        await b.SetAsync(Day.AddDays(3), Open, "Synthetic Kim");

        Assert.Equal(PlacementRestoreStatus.ChangedMeanwhile, await workflow.FinishRestoreAsync());
        Assert.Equal("Synthetic Kim", await b.GetAsync(Day.AddDays(3), Open));
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.FinishRestoreAsync(startAgain: true));
        Assert.Equal(string.Empty, await b.GetAsync(Day.AddDays(3), Open));
        var newest = (await workflow.ListBackupsAsync())[0];
        Assert.Contains("Synthetic Kim", File.ReadAllText(Path.Combine(Backups(b), newest.Id, "admissions-placement.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_damaged_file_can_be_restored_and_the_damaged_one_is_kept()
    {
        var (a, workflow) = await JoinedAsync();
        File.WriteAllText(a.Placement.FilePath, "{ damaged");
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync((await workflow.ListBackupsAsync())[0].Id));
        Assert.Equal("Synthetic Rivera", await a.GetAsync(Day, Open));
        var kept = (await workflow.ListBackupsAsync())[0];
        Assert.False(kept.IsUsable);
        Assert.Equal("{ damaged", File.ReadAllText(Path.Combine(Backups(a), kept.Id, "admissions-placement.json")));
        Assert.Equal(PlacementRestoreStatus.BackupUnusable, await workflow.RestoreAsync(kept.Id));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("outside")]
    public async Task A_backup_that_is_not_intact_is_refused_and_nothing_changes(string how)
    {
        var (a, workflow) = await JoinedAsync();
        var id = (await workflow.ListBackupsAsync())[0].Id;
        var folder = Path.Combine(Backups(a), id);
        if (how == "changed")
        {
            File.WriteAllText(Path.Combine(folder, "admissions-placement.json"), """{"Version":1}""");
        }
        else if (how == "missing")
        {
            File.Delete(Path.Combine(folder, "admissions-placement.json"));
        }
        else
        {
            File.WriteAllText(Path.Combine(folder, "backup.json"), File.ReadAllText(Path.Combine(folder, "backup.json")).Replace("\"admissions-placement.json\"", "\"../admissions-placement.json\"", StringComparison.Ordinal));
        }

        var before = Snapshot(a.Local);
        Assert.Equal(PlacementRestoreStatus.BackupUnusable, await workflow.RestoreAsync(id));
        Assert.Equal(before, Snapshot(a.Local));
        Assert.True((await workflow.LookAsync(a.Folder)).IsJoined);
    }

    [Fact]
    public async Task A_damaged_restore_note_is_reported_and_a_backup_can_be_chosen_again()
    {
        var (a, workflow) = await JoinedAsync();
        File.WriteAllText(Path.Combine(a.State, "restore.json"), "{ cut");
        Assert.Equal(PlacementSyncUnfinished.RestoreUnknown, (await workflow.LookAsync(a.Folder)).Unfinished);
        Assert.Equal(PlacementSyncStatus.RestoreUnfinished, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync((await workflow.ListBackupsAsync())[0].Id));
        Assert.Equal(PlacementSyncUnfinished.None, (await workflow.LookAsync(a.Folder)).Unfinished);
    }

    // Conflicts of other kinds, with more than two computers

    [Fact]
    public async Task Three_computers_with_three_names_give_one_conflict_with_three_choices_everywhere()
    {
        var (a, b, workflowB) = await DifferentAsync();
        await ConfirmAsync(workflowB, b.Folder);
        var c = _simulation.Add("C");
        await c.SetAsync(Day, Open, "Synthetic Kim");
        DeliverFolder(b, c);
        var workflowC = Workflow(c);
        var preview = await workflowC.CompareAsync(c.Folder);
        Assert.Equal(3, Assert.Single(preview.Comparison!.Conflicts).Candidates.Count);
        Assert.Equal(2, preview.Comparison.Labels!.Others.Count);
        await workflowC.ConfirmAsync(preview);
        var conflict = Assert.Single((await workflowC.GetReviewAsync())!.Conflicts);
        Assert.Equal(PlacementSyncDecisionStatus.Decided, (await workflowC.DecideAsync(c.Folder, conflict, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Patel"))).Status);
        _simulation.DeliverAll();
        await Workflow(a).FinishAsync(a.Folder);
        await workflowB.FinishAsync(b.Folder);
        Assert.Equal(["Synthetic Patel", "Synthetic Patel", "Synthetic Patel"], [await a.GetAsync(Day, Open), await b.GetAsync(Day, Open), await c.GetAsync(Day, Open)]);
    }

    [Fact]
    public async Task A_decision_on_choices_that_changed_meanwhile_is_refused()
    {
        var (a, b, workflow) = await DifferentAsync();
        await ConfirmAsync(workflow, b.Folder);
        var shown = Assert.Single((await workflow.GetReviewAsync())!.Conflicts);
        await a.SetAsync(Day, Open, "Synthetic Third");
        await Workflow(a).FinishAsync(a.Folder);
        SyncSimulation.Deliver(a, b);
        await workflow.FinishAsync(b.Folder);
        var result = await workflow.DecideAsync(b.Folder, shown, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Rivera"));
        Assert.Equal(PlacementSyncDecisionStatus.Stale, result.Status);
        Assert.Equal("Synthetic Patel", await b.GetAsync(Day, Open));
        Assert.Contains(Assert.Single((await workflow.GetReviewAsync())!.Conflicts).Candidates, c => c.Value == "Synthetic Third");
    }
}
