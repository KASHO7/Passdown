using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D4A (owner decision 4, 2026-12-20): who may be placed at Admissions One is decided at the moment of saving, by the roster as
/// saved then and by every open conflict received by then. Real stores and engine on simulated computers; synthetic names.
/// </summary>
public sealed class Phase43D4AEligibilityTests : IDisposable
{
    private const string Kim = "Synthetic Kim";
    private const string One = PlacementEligibility.AdmissionsOneId;
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open(One);
    private static readonly PlacementField Close = PlacementField.Close(One);

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    // ----- The same answer on every computer -----

    [Fact]
    public async Task A_contradicted_role_is_refused_on_both_computers_until_it_is_decided()
    {
        var (a, b) = await TwoAsync();
        await ContradictRoleAsync(a, b); // here Supervisor & Above, there Team Lead
        foreach (var computer in new[] { a, b })
        {
            var refusal = Assert.Single((await TryAsync(computer, Open, Kim)).Refused);
            Assert.Equal(PlacementNameIssue.Unsettled, Assert.Single(refusal.Check.NotAllowed).Issue);
            Assert.Equal("Synthetic Kim's eligibility for Admissions One is unresolved. Review the roster conflict before assigning them.", refusal.Check.Message);
            Assert.Equal((Open, Kim), (refusal.Field, refusal.Attempted));
            Assert.Equal(string.Empty, await computer.GetAsync(Day, Open));
        }
    }

    [Fact]
    public async Task A_contradicted_status_is_refused_on_both_computers_until_it_is_decided()
    {
        var (a, b) = await TwoAsync();
        await a.EditRosterAsync(r => r.SetActive(IdOf(r), false));
        await b.EditRosterAsync(r => r.SetActive(IdOf(r), false));
        await b.SyncAsync();
        await b.EditRosterAsync(r => r.SetActive(IdOf(r), true)); // chosen again there, without knowing of the other
        await _cloud.SettleAsync();
        await RefusedOnBothAsync(a, b, PlacementNameIssue.Unsettled);
    }

    [Theory]
    [InlineData(nameof(AdmissionsRosterGroup.SupervisorAndAbove), true)]
    [InlineData(nameof(AdmissionsRosterGroup.TeamLead), false)]
    public async Task A_decision_settles_it_everywhere_the_way_it_was_decided(string role, bool isAllowed)
    {
        var (a, b) = await TwoAsync();
        await ContradictRoleAsync(a, b);
        await a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Use, role));
        await _cloud.SettleAsync();
        foreach (var computer in new[] { a, b })
        {
            Assert.False((await computer.Roster.LoadAsync()).Roster.IsUnsettled(Kim));
            var result = await TryAsync(computer, Open, Kim);
            Assert.Equal(isAllowed ? [] : [PlacementNameIssue.TeamLead], result.Refused.SelectMany(r => r.Check.NotAllowed).Select(p => p.Issue));
        }
    }

    [Fact]
    public async Task Two_people_with_one_name_are_refused_only_where_they_differ()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        foreach (var (computer, others) in new[] { (a, AdmissionsRosterGroup.TeamLead), (b, AdmissionsRosterGroup.SupervisorAndAbove) })
        {
            await computer.EditRosterAsync(r => r.Add("Synthetic Same", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Mixed", others));
        }

        await JoinBothAsync(a, b);
        foreach (var computer in new[] { a, b })
        {
            Assert.Equal(PlacementEditStatus.Refused, (await TryAsync(computer, Open, "Synthetic Mixed")).Status);
            Assert.Equal(PlacementEditStatus.Applied, (await TryAsync(computer, Close, "Synthetic Same")).Status); // either one may work there
        }

        Assert.Equal(4, (await Everyone(a)).Concat(await Everyone(b)).Count()); // nobody merged, added or dropped here
        static async Task<IEnumerable<string>> Everyone(SimulatedComputer c) => (await c.Roster.LoadAsync()).Roster.Members.Select(m => m.DisplayName);
    }

    [Fact]
    public async Task A_computer_that_has_not_received_the_other_choice_goes_by_what_it_has()
    {
        var (a, b) = await TwoAsync();
        await b.EditRosterAsync(r => r.Move(IdOf(r), AdmissionsRosterGroup.TeamLead));
        await b.SyncAsync(); // published there; a is offline
        Assert.Equal(PlacementEditStatus.Applied, (await TryAsync(a, Open, Kim)).Status);
        Assert.Equal(PlacementEditStatus.Refused, (await TryAsync(b, Open, Kim)).Status);
    }

    [Fact]
    public async Task It_stays_refused_after_a_restart_while_off_and_with_the_folder_away()
    {
        var (a, b) = await TwoAsync();
        await ContradictRoleAsync(a, b);
        Directory.Move(a.Folder, a.Folder + " (away)");
        a.Restart(); // no pass runs: only what is recorded here
        Assert.Equal(PlacementEditStatus.Refused, (await TryAsync(a, Open, Kim)).Status);
        Assert.DoesNotContain(Kim, PlacementEligibility.Suggestions(true, (await a.Roster.LoadAsync()).Roster, []));
        Assert.Contains(Kim, PlacementEligibility.Suggestions(false, (await a.Roster.LoadAsync()).Roster, []));
        Assert.Equal(PlacementEditStatus.Applied, (await TryAsync(a, PlacementField.Open("sales"), Kim)).Status); // every other place is as before
    }

    // ----- What stays -----

    [Fact]
    public async Task Saved_and_received_entries_stay_and_a_clear_is_always_possible()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, Kim);
        await b.SetAsync(Day, Close, Kim);
        await b.SyncAsync(); // not received by a yet
        await ContradictRoleAsync(a, b);

        // Received while the name is unresolved: recorded there before, so it arrives and nothing is taken away.
        Assert.Equal((Kim, Kim), (await a.GetAsync(Day, Open), await a.GetAsync(Day, Close)));
        Assert.Equal((Kim, Kim), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));

        // The same value again and other fields of that date are no new assignment.
        var edit = new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "", Kim), new PlacementFieldEdit(PlacementField.Open("sales"), "", "Synthetic Lee")]);
        Assert.Equal(PlacementEditStatus.Applied, (await a.Placement.ApplyEditAsync(edit)).Status);
        Assert.Equal(PlacementEditStatus.Applied, (await a.Placement.ApplyEditAsync(new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, Kim, "")]))).Status);
        await _cloud.SettleAsync();
        Assert.Equal((string.Empty, Kim), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));
    }

    [Fact]
    public async Task A_refused_entry_is_never_published()
    {
        var (a, b) = await TwoAsync();
        await ContradictRoleAsync(a, b);
        var before = a.Outbox();
        await TryAsync(a, Open, Kim);
        Assert.Equal(0, (await a.SyncAsync()).Published);
        Assert.Equal(before, a.Outbox());
    }

    // ----- At the moment of saving -----

    [Theory]
    [InlineData("role")]
    [InlineData("status")]
    [InlineData("name")]
    public async Task A_change_of_the_roster_right_before_the_save_counts(string what)
    {
        var a = _cloud.Add("a");
        await a.EditRosterAsync(r => r.Add(Kim, AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Lee", AdmissionsRosterGroup.SupervisorAndAbove));
        var screen = (await a.Roster.LoadAsync()).Roster; // what the suggestions were made of
        Assert.True(PlacementEligibility.Check(One, Kim, screen).IsAllowed);
        await new FileAdmissionsRosterStore(a.Roster.FilePath).ApplyEditAsync(AdmissionsRosterEdit.Between(screen, what switch // another running copy
        {
            "role" => screen.Move(IdOf(screen), AdmissionsRosterGroup.TeamLead),
            "status" => screen.SetActive(IdOf(screen), false),
            _ => screen.Rename(IdOf(screen), "Synthetic Kimura"),
        }));

        var result = await a.Placement.ApplyEditAsync(new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "", Kim), new PlacementFieldEdit(Close, "", "Synthetic Lee")]));
        Assert.Equal((PlacementEditStatus.Refused, true), (result.Status, result.Changed));
        Assert.Equal((string.Empty, "Synthetic Lee"), (await a.GetAsync(Day, Open), await a.GetAsync(Day, Close))); // the other field is its own entry
    }

    [Fact]
    public async Task One_action_over_several_fields_is_saved_as_a_whole_or_not_at_all()
    {
        var a = _cloud.Add("a");
        await a.EditRosterAsync(r => r.Add(Kim, AdmissionsRosterGroup.TeamLead).Add("Synthetic Lee", AdmissionsRosterGroup.SupervisorAndAbove));
        var result = await a.Placement.ApplyEditAsync(new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "", Kim), new PlacementFieldEdit(PlacementField.Open("sales"), "", "Synthetic Lee")], IsAllOrNothing: true));
        Assert.Equal((PlacementEditStatus.Refused, false), (result.Status, result.Changed));
        Assert.True((await a.Placement.LoadDayAsync(Day)).IsEmpty);
    }

    /// <summary>A second running copy changes the role over and over while entries are saved: every entry saved was allowed at that moment.</summary>
    [Fact]
    public async Task Between_the_check_and_the_save_no_other_copy_can_change_the_roster()
    {
        var a = _cloud.Add("a");
        await a.EditRosterAsync(r => r.Add(Kim, AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Lee", AdmissionsRosterGroup.SupervisorAndAbove));
        var other = new FileAdmissionsRosterStore(a.Roster.FilePath);
        using (await other.LockAsync(default))
        {
            // Held elsewhere: the save waits, and with no turn it fails; it never goes ahead unchecked.
            var waiting = a.Placement.ApplyEditAsync(new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "", Kim)]));
            await Assert.ThrowsAsync<TimeoutException>(() => waiting);
            Assert.Equal(string.Empty, await a.GetAsync(Day, Open));
        }

        // And while a save holds the turn, the roster can't change: the change waits for the end of the save.
        var held = await a.Roster.HoldAsync(default);
        var change = other.ApplyEditAsync(AdmissionsRosterEdit.Between(held.Roster, held.Roster.Move(IdOf(held.Roster), AdmissionsRosterGroup.TeamLead)));
        await Task.Delay(60);
        Assert.False(change.IsCompleted);
        held.Turn.Dispose();
        Assert.True((await change).Changed);
        Assert.Equal(PlacementEditStatus.Refused, (await TryAsync(a, Open, Kim)).Status);
    }

    [Fact]
    public async Task Synchronization_records_nothing_about_people_during_a_save()
    {
        var (a, _) = await TwoAsync();
        await a.EditRosterAsync(r => r.Move(IdOf(r), AdmissionsRosterGroup.TeamLead));
        var reached = new List<string>();
        a.Engine.At = step => { lock (reached) { reached.Add(step); } };
        bool Has(string step) { lock (reached) { return reached.Contains(step); } }

        var held = await new FileAdmissionsRosterStore(a.Roster.FilePath).HoldAsync(default); // a save in another running copy
        var pass = Task.Run(() => a.SyncAsync());
        while (!Has("NumberSaved"))
        {
            await Task.Delay(5);
        }

        await Task.Delay(50);
        Assert.False(Has("RecordsSaved"));
        held.Turn.Dispose();
        Assert.Equal(PlacementSyncStatus.Completed, (await pass).Status);
        Assert.True(Has("RecordsSaved"));
    }

    [Fact]
    public async Task A_roster_that_cannot_be_read_allows_nobody_and_records_that_cannot_be_opened_stop_the_save()
    {
        var (a, _) = await TwoAsync();
        var state = Path.Combine(a.State, "computer.json");
        var text = await File.ReadAllTextAsync(state);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(state, UnixFileMode.None);
            await Assert.ThrowsAnyAsync<IOException>(() => TryAsync(a, Open, Kim));
            Assert.Contains((await a.Roster.LoadAsync()).Roster.Members, m => m.DisplayName == Kim); // the screens still have their roster
            File.SetUnixFileMode(state, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await File.WriteAllTextAsync(state, "{"); // damaged: synchronization stops by itself, and nothing is known to be open
        Assert.Equal(PlacementEditStatus.Applied, (await TryAsync(a, Open, Kim)).Status);
        await File.WriteAllTextAsync(state, text);
        await File.WriteAllTextAsync(a.Roster.FilePath, "{");
        Assert.Equal(PlacementEditStatus.Refused, (await TryAsync(a, Close, Kim)).Status);
    }

    // ----- Whole dates: a week copied, a workbook imported -----

    [Fact]
    public async Task Whole_dates_leave_out_who_is_not_allowed_from_a_date_on_and_say_so()
    {
        var a = _cloud.Add("a");
        await a.EditRosterAsync(r => r.Add(Kim, AdmissionsRosterGroup.TeamLead).Add("Synthetic Lee", AdmissionsRosterGroup.SupervisorAndAbove));
        PlacementDay Both() => new([new PlacementAssignment(One, Kim + "/Synthetic Lee", Kim, false), new PlacementAssignment("sales", Kim, "", false)], []);
        var saved = await a.Placement.SaveDaysIfEmptyAsync(
            new Dictionary<DateOnly, PlacementDay> { [Day.AddDays(-1)] = Both(), [Day] = Both(), [Day.AddDays(1)] = new([new PlacementAssignment(One, Kim, "", false)], []) }, checkedFrom: Day);

        Assert.Equal([Day.AddDays(-1), Day], saved.Dates);
        Assert.Equal((Kim + "/Synthetic Lee", Kim), (await a.GetAsync(Day.AddDays(-1), Open), await a.GetAsync(Day.AddDays(-1), Close))); // a record of what was
        Assert.Equal(("Synthetic Lee", string.Empty, Kim), (await a.GetAsync(Day, Open), await a.GetAsync(Day, Close), await a.GetAsync(Day, PlacementField.Open("sales"))));
        Assert.Equal([Day, Day, Day.AddDays(1)], saved.LeftOut.Select(l => l.Date));
        Assert.All(saved.LeftOut, l => Assert.Equal(new PlacementNameProblem(Kim, PlacementNameIssue.TeamLead), l.Problem));
    }

    // ----- Deciding a conflict about an Admissions One entry -----

    [Fact]
    public async Task Choosing_the_other_computers_entry_follows_the_rule_from_today_on()
    {
        var (a, b) = await TwoAsync();
        var future = new DateOnly(2099, 6, 1);
        var past = new DateOnly(2020, 6, 1);
        foreach (var date in new[] { past, future })
        {
            await a.SetAsync(date, Open, "Synthetic Lee");
            await b.SetAsync(date, Open, Kim);
        }

        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await ContradictRoleAsync(a, b);

        async Task<PlacementSyncDecisionStatus> UseAsync(SimulatedComputer computer, DateOnly date, string value)
        {
            var conflict = (await computer.ConflictsAsync()).Single(c => c.Id.StartsWith($"day/{date:yyyy-MM-dd}/", StringComparison.Ordinal));
            return (await computer.Engine.DecideAsync(computer.Folder, conflict.Id, conflict.Token, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, value))).Status;
        }

        var published = a.Outbox();
        Assert.Equal(PlacementSyncDecisionStatus.NotEligible, await UseAsync(a, future, Kim));
        Assert.Equal(PlacementSyncDecisionStatus.NotEligible, await UseAsync(a, future, "Synthetic Lee/" + Kim));
        Assert.Equal(published, a.Outbox());
        Assert.Equal("Synthetic Lee", await a.GetAsync(future, Open));
        Assert.Equal(PlacementSyncDecisionStatus.Decided, await UseAsync(a, past, Kim)); // what was recorded there
        Assert.Equal(PlacementSyncDecisionStatus.Decided, await UseAsync(b, future, Kim)); // its own saved entry stays its own
    }

    // ----- Helpers -----

    private static string IdOf(AdmissionsRoster roster) => roster.Find(Kim)!.Id;

    private static Task<PlacementEditResult> TryAsync(SimulatedComputer computer, PlacementField field, string value) =>
        computer.Placement.ApplyEditAsync(new PlacementDayEdit(Day, [new PlacementFieldEdit(field, "", value)]));

    private static async Task RefusedOnBothAsync(SimulatedComputer a, SimulatedComputer b, PlacementNameIssue issue)
    {
        foreach (var computer in new[] { a, b })
        {
            Assert.Equal(issue, Assert.Single(Assert.Single((await TryAsync(computer, Open, Kim)).Refused).Check.NotAllowed).Issue);
        }
    }

    /// <summary>Two joined computers with Synthetic Kim and Synthetic Lee as Supervisor &amp; Above.</summary>
    private async Task<(SimulatedComputer A, SimulatedComputer B)> TwoAsync()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.EditRosterAsync(r => r.Add(Kim, AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Lee", AdmissionsRosterGroup.SupervisorAndAbove));
        await JoinBothAsync(a, b);
        return (a, b);
    }

    private async Task JoinBothAsync(SimulatedComputer a, SimulatedComputer b)
    {
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
    }

    /// <summary>a says Supervisor &amp; Above, b says Team Lead, neither knowing the other.</summary>
    private async Task ContradictRoleAsync(SimulatedComputer a, SimulatedComputer b)
    {
        await a.EditRosterAsync(r => r.Move(IdOf(r), AdmissionsRosterGroup.TeamLead));
        await a.SyncAsync();
        await a.EditRosterAsync(r => r.Move(IdOf(r), AdmissionsRosterGroup.SupervisorAndAbove));
        await b.EditRosterAsync(r => r.Move(IdOf(r), AdmissionsRosterGroup.TeamLead));
        await _cloud.SettleAsync();
        Assert.Contains((await a.ConflictsAsync()), c => c.Id.EndsWith("/role", StringComparison.Ordinal));
        Assert.Equal((await a.ConflictsAsync()).Select(c => c.Id), (await b.ConflictsAsync()).Select(c => c.Id));
    }
}
