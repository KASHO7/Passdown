using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>Phase 43D2B: what the owner relies on, with two or three simulated computers over real files.</summary>
public sealed class PlacementSyncEngineTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");
    private static readonly PlacementField Close = PlacementField.Close("guest-services");
    private static readonly PlacementField Closed = PlacementField.Closed("guest-services");
    private static readonly PlacementSyncDecision Use = new(PlacementSyncDecisionKind.Use);

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private async Task<(SimulatedComputer A, SimulatedComputer B)> TwoAsync()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        return (a, b);
    }

    private static async Task AssertSameAsync(params SimulatedComputer[] computers)
    {
        var first = await computers[0].ShownAsync();
        foreach (var computer in computers)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Equal(first, await computer.ShownAsync());
        }
    }

    // ---- The mandatory 111 / 222 acceptance test and its variants (brief §22) ----

    public static TheoryData<string> FailurePatterns => new("assignments", "assignment-and-clear", "clear-and-assignment", "roster", "location", "rule");

    [Theory]
    [MemberData(nameof(FailurePatterns))]
    public async Task Two_independent_choices_published_before_either_arrives_are_a_lasting_conflict_until_someone_decides(string pattern)
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.SetAsync(Day, Open, "Synthetic Start");
        await a.EditRosterAsync(r => r.Add("Synthetic One", AdmissionsRosterGroup.TeamLead, () => "person-1"));
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        async Task Choose(SimulatedComputer computer, bool first)
        {
            var name = first ? "Synthetic 111" : "Synthetic 222";
            switch (pattern)
            {
                case "assignments": await computer.SetAsync(Day, Open, name); break;
                case "assignment-and-clear": await computer.SetAsync(Day, Open, first ? name : ""); break;
                case "clear-and-assignment": await computer.SetAsync(Day, Open, first ? "" : name); break;
                case "roster": await computer.EditRosterAsync(r => r.Rename("person-1", name)); break;
                case "location": await computer.EditLocationsAsync(l => [.. l.Select(x => x.Id == "sales" ? x with { Name = name } : x)]); break;
                default: await computer.SetRuleAsync("sales", first ? PlacementLocationRule.ClosedUntilReopened : PlacementLocationRule.FollowsPark); break;
            }
        }

        await Choose(a, true);
        await Choose(b, false);

        // Both publish before either has the other's file: the case the existing Personal Sync loses.
        Assert.Equal(1, (await a.SyncAsync()).Published);
        Assert.Equal(1, (await b.SyncAsync()).Published);
        var (oldA, oldB) = (a.Outbox(), b.Outbox());
        var (shownA, shownB) = (await a.ShownAsync(), await b.ShownAsync());
        Assert.NotEqual(shownA, shownB);

        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        foreach (var (computer, shown) in new[] { (a, shownA), (b, shownB) })
        {
            var conflict = Assert.Single(await computer.ConflictsAsync());
            Assert.Equal(PlacementSyncConflictKind.Values, conflict.Kind);
            Assert.Equal(2, conflict.Candidates.Count);
            Assert.Equal([a.Id, b.Id], conflict.Candidates.SelectMany(c => c.Computers).Order(StringComparer.Ordinal).OrderBy(c => c == a.Id ? 0 : 1));
            Assert.Equal(shown, await computer.ShownAsync()); // each keeps its own choice on screen
        }

        Assert.Equal((await a.ConflictsAsync())[0].Token, (await b.ConflictsAsync())[0].Token);

        // Still there, once, after repeated passes and a restart.
        a.Restart();
        b.Restart();
        for (var i = 0; i < 3; i++)
        {
            var again = await a.SyncAsync();
            Assert.Equal((1, 0, 0, 0), (again.Conflicts, again.LocalEdits, again.Received, again.Published));
            await b.SyncAsync();
        }

        Assert.Single(await b.ConflictsAsync());

        // The user decides for B's choice, on A.
        await a.DecideAsync(Use, (await a.ConflictsAsync())[0].Candidates.Single(c => c.Computers.Contains(b.Id)).Value);
        Assert.Equal(shownB, await a.ShownAsync());
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(shownB, await b.ShownAsync());

        // Old files arriving again can't bring the other choice back.
        SyncSimulation.Deliver(a, b, oldA);
        Assert.Equal(0, (await b.SyncAsync()).Received);
        SyncSimulation.Deliver(b, a, oldB);
        Assert.Equal(0, (await a.SyncAsync()).Received);
        await AssertSameAsync(a, b);
        Assert.Equal(shownB, await b.ShownAsync());
    }

    // ---- What merges by itself ----

    [Fact]
    public async Task Different_dates_locations_halves_and_breaker_slots_all_merge()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic A");
        await b.SetAsync(Day, Close, "Synthetic B");
        await a.SetAsync(Day, PlacementField.Open("sales"), "Synthetic C");
        await b.SetAsync(Day, PlacementField.Open("training"), "Synthetic D");
        await a.SetAsync(Day, PlacementField.Breaker(0), "Synthetic E");
        await b.SetAsync(Day, PlacementField.Breaker(3), "Synthetic F");
        await b.SetAsync(Day.AddDays(40), Open, "Synthetic G");
        await a.SetAsync(Day.AddDays(-300), Closed, PlacementDay.ClosedValue);
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        await AssertSameAsync(a, b);
        var day = await a.Placement.LoadDayAsync(Day);
        Assert.Equal(["Synthetic E", "", "", "Synthetic F"], day.Breakers);
        Assert.Equal(("Synthetic A", "Synthetic B"), (day.Value(Open), day.Value(Close)));
        Assert.Equal("Synthetic G", await a.GetAsync(Day.AddDays(40), Open));
        Assert.Equal(PlacementDay.ClosedValue, await b.GetAsync(Day.AddDays(-300), Closed));
    }

    [Fact]
    public async Task The_same_choice_made_twice_is_agreement()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic A");
        await b.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);

        // And it counts as known by both: either can change it without a conflict.
        await b.SetAsync(Day, Open, "Synthetic B");
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic B", await a.GetAsync(Day, Open));
    }

    [Fact]
    public async Task A_cleared_name_stays_cleared_whatever_arrives_later()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic A");
        await _cloud.SettleAsync();
        var old = a.Outbox();
        await b.SetAsync(Day, Open, "");
        await _cloud.SettleAsync();
        Assert.Equal("", await a.GetAsync(Day, Open));

        var c = _cloud.Add("c");
        SyncSimulation.Deliver(a, c, old); // a third computer first sees only the old file
        await c.JoinAsync();
        Assert.Equal("Synthetic A", await c.GetAsync(Day, Open));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b, c);
        Assert.Equal("", await c.GetAsync(Day, Open));
        Assert.Contains("guest-services/open", a.Outbox().Single(f => f.Key.EndsWith("2026-10.json", StringComparison.Ordinal)).Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PlacementSyncDecisionKind.Closed, "Closed", "")]
    [InlineData(PlacementSyncDecisionKind.Names, "", "Synthetic New")]
    [InlineData(PlacementSyncDecisionKind.ClosedAndNames, "Closed", "Synthetic New")]
    public async Task Closing_a_location_while_its_names_change_elsewhere_is_reviewed(PlacementSyncDecisionKind decision, string closed, string open)
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic Old");
        await _cloud.SettleAsync();
        await a.SetAsync(Day, Closed, PlacementDay.ClosedValue);
        await b.SetAsync(Day, Open, "Synthetic New");
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        foreach (var computer in new[] { a, b })
        {
            Assert.Equal(PlacementSyncConflictKind.ClosedAndNames, Assert.Single(await computer.ConflictsAsync()).Kind);
        }

        Assert.Equal(("Closed", "Synthetic Old"), (await a.GetAsync(Day, Closed), await a.GetAsync(Day, Open)));
        Assert.Equal(("", "Synthetic New"), (await b.GetAsync(Day, Closed), await b.GetAsync(Day, Open)));

        await b.DecideAsync(new PlacementSyncDecision(decision));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal((closed, open), (await a.GetAsync(Day, Closed), await a.GetAsync(Day, Open)));
    }

    [Fact]
    public async Task Closing_a_location_while_seeing_its_names_is_not_a_conflict()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic A");
        await _cloud.SettleAsync();
        await b.SetAsync(Day, Closed, PlacementDay.ClosedValue);
        await _cloud.SettleAsync();
        await a.SetAsync(Day, Open, "Synthetic B");
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(("Closed", "Synthetic B"), (await b.GetAsync(Day, Closed), await b.GetAsync(Day, Open)));
    }

    // ---- Roster ----

    [Fact]
    public async Task Different_details_of_one_person_merge_and_the_same_detail_is_reviewed()
    {
        var (a, b) = await TwoAsync();
        await a.EditRosterAsync(r => r.Add("Synthetic One", AdmissionsRosterGroup.TeamLead, () => "p1").Add("Synthetic Two", AdmissionsRosterGroup.TeamLead, () => "p2"));
        await _cloud.SettleAsync();
        await a.EditRosterAsync(r => r.Rename("p1", "Synthetic Uno").SetActive("p2", false));
        await b.EditRosterAsync(r => r.Move("p1", AdmissionsRosterGroup.SupervisorAndAbove).Move("p2", AdmissionsRosterGroup.SupervisorAndAbove));
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(new AdmissionsRosterMember("p1", "Synthetic Uno", AdmissionsRosterGroup.SupervisorAndAbove, true), (await b.Roster.LoadAsync()).Roster.FindById("p1"));
        Assert.Equal(new AdmissionsRosterMember("p2", "Synthetic Two", AdmissionsRosterGroup.SupervisorAndAbove, false), (await a.Roster.LoadAsync()).Roster.FindById("p2"));

        // Reactivated here, renamed there: merge. Two roles at once can't differ from each other with two roles, so a rename twice.
        await a.EditRosterAsync(r => r.Rename("p2", "Synthetic Dos"));
        await b.EditRosterAsync(r => r.Rename("p2", "Synthetic Deux").SetActive("p2", true));
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Equal("person/p2/name", Assert.Single(await a.ConflictsAsync()).Id);
        Assert.True((await a.Roster.LoadAsync()).Roster.FindById("p2")!.IsActive);
    }

    [Fact]
    public async Task The_same_name_added_on_two_computers_stays_two_records_until_one_is_renamed()
    {
        var (a, b) = await TwoAsync();
        await a.EditRosterAsync(r => r.Add("Synthetic Same", AdmissionsRosterGroup.TeamLead, () => "pa"));
        await b.EditRosterAsync(r => r.Add("Synthetic  Same", AdmissionsRosterGroup.SupervisorAndAbove, () => "pb"));
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        foreach (var computer in new[] { a, b })
        {
            Assert.Equal(PlacementSyncConflictKind.SameName, Assert.Single(await computer.ConflictsAsync()).Kind);
            Assert.Single((await computer.Roster.LoadAsync()).Roster.Members); // its own entry, untouched
        }

        await b.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Rename, "Synthetic Same B", "pb"));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(["Synthetic Same", "Synthetic Same B"], (await a.Roster.LoadAsync()).Roster.Members.Select(m => m.DisplayName));
        Assert.Equal([AdmissionsRosterGroup.TeamLead, AdmissionsRosterGroup.SupervisorAndAbove], (await a.Roster.LoadAsync()).Roster.Members.Select(m => m.Group));
    }

    [Fact]
    public async Task Similar_names_are_never_joined_and_saved_dates_keep_their_text()
    {
        var (a, b) = await TwoAsync();
        await a.EditRosterAsync(r => r.Add("Synthetic Alex R", AdmissionsRosterGroup.TeamLead, () => "pa"));
        await b.EditRosterAsync(r => r.Add("Synthetic Alex R.", AdmissionsRosterGroup.TeamLead, () => "pb"));
        await b.SetAsync(Day, Open, "Synthetic Al");
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(2, (await a.Roster.LoadAsync()).Roster.Members.Count);
        await a.EditRosterAsync(r => r.Rename("pa", "Synthetic Alexandra"));
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic Al", await a.GetAsync(Day, Open));
    }

    // ---- Locations, order, colours, rules ----

    [Fact]
    public async Task Locations_added_on_both_and_moved_on_both_all_stay_in_one_order()
    {
        var (a, b) = await TwoAsync();
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-aaa", "Synthetic Booth A")]);
        await b.EditLocationsAsync(l => [new PlacementLocation("custom-bbb", "Synthetic Booth B"), .. l]);
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);

        await a.EditLocationsAsync(l => [.. l.Reverse()]);
        await b.EditLocationsAsync(l => [.. l.Skip(2), .. l.Take(2)]);
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b); // decided the same way on both, no conflict (decision D4)
        Assert.Equal(13, (await a.Placement.LoadLocationsAsync()).Count);
    }

    [Fact]
    public async Task Old_style_custom_ids_that_mean_two_places_stay_two_places_and_saved_dates_are_not_rewritten()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        foreach (var (computer, name) in new[] { (a, "Synthetic Booth A"), (b, "Synthetic Booth B") })
        {
            await computer.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", name)]);
            await computer.SetAsync(Day, PlacementField.Open("custom-1"), $"At {name}");
        }

        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        await AssertSameAsync(a, b);
        foreach (var (computer, own, other) in new[] { (a, "Synthetic Booth A", "Synthetic Booth B"), (b, "Synthetic Booth B", "Synthetic Booth A") })
        {
            var locations = await computer.Placement.LoadLocationsAsync();
            Assert.Equal(own, locations.Single(l => l.Id == "custom-1").Name);
            Assert.Equal($"At {own}", await computer.GetAsync(Day, PlacementField.Open("custom-1")));
            Assert.Equal($"At {other}", await computer.GetAsync(Day, PlacementField.Open(locations.Single(l => l.Name == other).Id)));
        }
    }

    [Fact]
    public async Task A_same_named_place_is_one_only_when_accepted_in_the_comparison()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        foreach (var computer in new[] { a, b })
        {
            await computer.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", "Synthetic Booth")]);
        }

        await a.SetAsync(Day, PlacementField.Open("custom-1"), "Synthetic A");
        await b.SetAsync(Day, PlacementField.Close("custom-1"), "Synthetic B");
        await a.JoinAsync();
        _cloud.DeliverAll();
        Assert.Equal("Synthetic Booth", Assert.Single((await b.Engine.CompareAsync(b.Folder)).Comparison!.SamePlaces).One.Name);
        await b.JoinAsync(samePlaces: true);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(12, (await b.Placement.LoadLocationsAsync()).Count);
        Assert.Equal("Synthetic A", await b.GetAsync(Day, PlacementField.Open("custom-1")));
        Assert.Equal("Synthetic B", await a.GetAsync(Day, PlacementField.Close("custom-1")));
    }

    [Fact]
    public async Task Rules_choices_ranges_and_colours_reach_the_other_computer_and_removals_too()
    {
        var (a, b) = await TwoAsync();
        var season = new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(Day, Day.AddDays(90), [DayOfWeek.Friday, DayOfWeek.Monday])]);
        await a.SetRuleAsync("waterpark-gate", season);
        await b.SetRuleAsync("sales", PlacementLocationRule.ClosedUntilReopened);
        var range = new PlacementLocationException("x1", "sales", Day, Day.AddDays(5), PlacementExceptionState.Open, DateTimeOffset.UnixEpoch);
        await a.EditRulesAsync(
            new PlacementMissingColorChange("sales", "#112233"),
            new PlacementDateChoiceChange("sales", Day, [], new PlacementLocationException("x2", "sales", Day, Day, PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch)),
            new PlacementAddExceptionChange(range));
        await b.EditRulesAsync(new PlacementMissingColorChange("sales", "#445566"), new PlacementAddExceptionChange(range with { To = Day.AddDays(9) })); // its own "x1"
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        var rules = (await b.Rules.LoadAsync()).Rules;
        Assert.Equal(2, rules.Exceptions.Count(e => !e.IsSingleDate)); // overlapping ranges are both kept
        Assert.Equal(PlacementExceptionState.Closed, rules.Exceptions.Single(e => e.IsSingleDate).State);
        Assert.True(rules.RuleOn("waterpark-gate", Day).SameAs(season));

        await b.EditRulesAsync([.. rules.Exceptions.Select(e => new PlacementRemoveExceptionChange(e.Id))]);
        await _cloud.SettleAsync();
        Assert.Empty((await a.Rules.LoadAsync()).Rules.Exceptions);
        await AssertSameAsync(a, b);
    }

    // ---- Order of arrival ----

    [Fact]
    public async Task Names_for_a_place_that_has_not_arrived_wait_and_then_appear()
    {
        var (a, b) = await TwoAsync();
        await a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-new", "Synthetic Booth")]);
        await a.SetRuleAsync("custom-new", PlacementLocationRule.FollowsPark);
        await a.SetAsync(Day, PlacementField.Open("custom-new"), "Synthetic A");
        await a.SyncAsync();
        var files = a.Outbox();
        SyncSimulation.Deliver(a, b, files.Where(f => !f.Key.EndsWith("setup.json", StringComparison.Ordinal)).ToDictionary());

        var waiting = await b.SyncAsync();
        Assert.Equal((1, 0), (waiting.Waiting, waiting.Received));
        Assert.Equal(11, (await b.Placement.LoadLocationsAsync()).Count); // no placeholder
        b.Restart();
        Assert.Equal((1, 0), ((await b.SyncAsync()).Waiting, (await b.SyncAsync()).Published));

        SyncSimulation.Deliver(a, b);
        Assert.Equal(0, (await b.SyncAsync()).Waiting);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic A", await b.GetAsync(Day, PlacementField.Open("custom-new")));
    }

    // ---- Unsaved entries ----

    [Fact]
    public async Task A_field_being_typed_is_not_replaced_and_saving_it_becomes_a_conflict()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        _cloud.DeliverAll();
        b.Typing.Add((Day, Open));
        Assert.Equal((1, 0), ((await b.SyncAsync()).Held, (await b.SyncAsync()).Received));
        Assert.Equal("", await b.GetAsync(Day, Open));

        // The received value was never shown, so what is saved now did not take it into account.
        await b.SetAsync(Day, Open, "Synthetic B");
        b.Typing.Clear();
        await b.SyncAsync();
        Assert.Equal("Synthetic B", await b.GetAsync(Day, Open));
        Assert.Equal(2, Assert.Single(await b.ConflictsAsync()).Candidates.Count);
    }

    [Fact]
    public async Task An_unsaved_entry_kept_from_an_earlier_run_holds_its_field_and_is_never_published()
    {
        var (a, b) = await TwoAsync();
        using (var recovery = new Infrastructure.Placement.FilePlacementRecoveryStore(b.Local))
        {
            await recovery.SaveAsync([new PlacementDayEdit(Day, [new PlacementFieldEdit(Open, "", "Synthetic Unsaved")])]);
        }

        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        _cloud.DeliverAll();
        Assert.Equal(1, (await b.SyncAsync()).Held);
        Assert.Equal("", await b.GetAsync(Day, Open));
        Assert.DoesNotContain(b.Outbox().Values, t => t.Contains("Unsaved", StringComparison.Ordinal));
        Assert.Single(Directory.GetFiles(b.Local, "placement-unsaved-*.json"));
    }

    [Fact]
    public async Task Typing_a_new_value_settles_a_conflict_only_once_it_was_shown()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic 111");
        await b.SetAsync(Day, Open, "Synthetic 222");
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        await a.SetAsync(Day, Open, "Synthetic 333"); // without having been shown the conflict
        await _cloud.SettleAsync();
        var conflict = Assert.Single(await a.ConflictsAsync());
        Assert.Equal(["Synthetic 222", "Synthetic 333"], conflict.Candidates.Select(c => c.Value));
        Assert.False(conflict.IsShown);

        Assert.True(await a.Engine.MarkShownAsync([(conflict.Id, conflict.Token)]));
        Assert.True(Assert.Single(await a.ConflictsAsync()).IsShown);
        await a.SetAsync(Day, Open, "Synthetic 444");
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic 444", await b.GetAsync(Day, Open));
    }

    [Fact]
    public async Task A_decision_on_choices_that_changed_meanwhile_is_refused_and_two_different_decisions_conflict_again()
    {
        var (a, b) = await TwoAsync();
        await a.SetAsync(Day, Open, "Synthetic 111");
        await b.SetAsync(Day, Open, "Synthetic 222");
        await a.SyncAsync();
        await b.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        var stale = Assert.Single(await a.ConflictsAsync());
        await a.SetAsync(Day, Open, "Synthetic 333");
        Assert.Equal(PlacementSyncDecisionStatus.Stale, (await a.Engine.DecideAsync(a.Folder, stale.Id, stale.Token, Use with { Value = "Synthetic 222" })).Status);
        Assert.Equal("Synthetic 333", await a.GetAsync(Day, Open));
        Assert.Equal(PlacementSyncDecisionStatus.NotFound, (await a.Engine.DecideAsync(a.Folder, "day/2026-10-18/sales/open", stale.Token, Use)).Status);
        await _cloud.SettleAsync();

        await a.DecideAsync(Use, "Synthetic 333");
        await b.DecideAsync(Use, "Synthetic 222");
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Equal(["Synthetic 222", "Synthetic 333"], Assert.Single(await b.ConflictsAsync()).Candidates.Select(c => c.Value));
    }

    // ---- The first comparison ----

    [Fact]
    public async Task Comparing_changes_nothing_and_says_what_joining_would_do()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.SetAsync(Day, Open, "Synthetic Same");
        await a.SetAsync(Day, Close, "Synthetic Only A");
        await a.SetAsync(Day, PlacementField.Breaker(1), "Synthetic Different A");
        await a.SetAsync(Day.AddDays(1), Open, "Synthetic A2");
        await b.SetAsync(Day, Open, "Synthetic Same");
        await b.SetAsync(Day, PlacementField.Breaker(1), "Synthetic Different B");
        await b.SetAsync(Day.AddDays(2), Open, "Synthetic B2");
        await a.JoinAsync();
        _cloud.DeliverAll();

        var before = Snapshot(b.Root);
        var comparison = (await b.Engine.CompareAsync(b.Folder)).Comparison!;
        Assert.Equal(before, Snapshot(b.Root));
        Assert.Equal((1, 1, 1), (comparison.DatesOnlyHere, comparison.DatesOnlyThere, comparison.NamesAddedToExistingDates));
        Assert.Equal((1, 1, 2), (comparison.Equal, comparison.OnlyHere, comparison.OnlyThere));
        Assert.Single(comparison.Conflicts);

        // Nothing happens without the confirmation, or with one for something else.
        Assert.Equal(PlacementSyncStatus.NotJoined, (await b.SyncAsync()).Status);
        Assert.Null(await b.Engine.GetConflictsAsync());
        await b.SetAsync(Day.AddDays(3), Open, "Synthetic Later");
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, (await b.Engine.JoinAsync(b.Folder, comparison.Token)).Status);
        Assert.False(Directory.Exists(Path.Combine(b.Exchange, "none")) || File.Exists(Path.Combine(b.State, "computer.json")));

        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic Only A", await b.GetAsync(Day, Close)); // a blank from before syncing is not a deletion
        Assert.Equal("Synthetic Different B", await b.GetAsync(Day, PlacementField.Breaker(1)));
        Assert.Single(await a.ConflictsAsync());
    }

    private static string Snapshot(string root) => string.Join('\n', Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(f => $"{f}:{File.ReadAllText(f)}"));

    [Fact]
    public async Task Many_replaced_dates_wait_for_a_confirmation_of_exactly_that()
    {
        var (a, b) = await TwoAsync();
        for (var i = 0; i < 25; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, $"Synthetic {i}");
        }

        await _cloud.SettleAsync(); // adding is never held up
        for (var i = 0; i < 25; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, "");
        }

        var outgoing = await a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.ManyDates, 0), (outgoing.Status, outgoing.Published));
        Assert.Equal(PlacementSyncStatus.ManyDates, (await a.SyncAsync("something else")).Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await a.SyncAsync(outgoing.ManyDatesToken)).Status);

        _cloud.DeliverAll();
        var incoming = await b.SyncAsync();
        Assert.Equal((PlacementSyncStatus.ManyDates, "Synthetic 3"), (incoming.Status, await b.GetAsync(Day.AddDays(3), Open)));
        Assert.Equal(25, (await b.SyncAsync(incoming.ManyDatesToken)).Received);
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
    }
}
