using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D3A: combining two same-named locations, with the real engine, workflow, stores and files. Every computer has its own copy of
/// the folder, so late, partial and repeated delivery are real. Synthetic names; no cloud service.
/// </summary>
public sealed class PlacementLocationConsolidationTests : IDisposable
{
    private const string Booth = "Synthetic Booth";
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementSyncDecision Use = new(PlacementSyncDecisionKind.Use);
    private static readonly PlacementField Open = PlacementField.Open("custom-1");
    private static readonly PlacementField Close = PlacementField.Close("custom-1");
    private static readonly PlacementField Closed = PlacementField.Closed("custom-1");

    private readonly SyncSimulation _cloud = new();
    private readonly Guid _space = Guid.NewGuid();

    public void Dispose() => _cloud.Dispose();

    private static PlacementSyncWorkflow Workflow(SimulatedComputer computer) => new(
        computer.Placement, computer.Rules, computer.Roster, computer.Local, computer.State, Path.Combine(computer.Local, "placement-backups"), computer);

    /// <summary>Computers that each added the same-named location themselves, all connected and settled, the locations separate.</summary>
    private async Task<SimulatedComputer[]> ConnectedAsync(params Func<SimulatedComputer, Task>[] setup)
    {
        var computers = setup.Select((_, i) => _cloud.Add(((char)('a' + i)).ToString())).ToArray();
        foreach (var (computer, prepare) in computers.Zip(setup).Where(x => x.Second != WithoutIt))
        {
            await computer.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", Booth)]);
            await prepare(computer);
        }

        foreach (var computer in computers)
        {
            await computer.JoinAsync();
            await SyncManifestService.WriteIdentityAsync(computer.Folder, _space, DateTimeOffset.UnixEpoch); // the cloud service brings it too
            _cloud.DeliverAll();
        }

        await _cloud.SettleAsync();
        return computers;
    }

    private static Func<SimulatedComputer, Task> Sets(PlacementField field, string value, int days = 0) => c => c.SetAsync(Day.AddDays(days), field, value);

    private static readonly Func<SimulatedComputer, Task> Nothing = _ => Task.CompletedTask;

    /// <summary>A computer that never added the location; it only knows the others' two.</summary>
    private static readonly Func<SimulatedComputer, Task> WithoutIt = _ => Task.CompletedTask;

    private static async Task<PlacementSyncConfirmResult> CombineAsync(SimulatedComputer computer, int which = 0)
    {
        var workflow = Workflow(computer);
        var merge = (await workflow.GetReviewAsync())!.SamePlaces[which];
        var result = await workflow.CombineAsync(computer.Folder, merge);
        Assert.Equal(PlacementSyncStatus.Completed, result.Status);
        return result;
    }

    private static async Task<PlacementLocation[]> BoothsAsync(SimulatedComputer computer) => [.. (await computer.Placement.LoadLocationsAsync()).Where(l => l.Name == Booth)];

    /// <summary>The one row, by whatever id this computer has it.</summary>
    private static async Task<string> GetAsync(SimulatedComputer computer, PlacementField field, int days = 0)
    {
        var row = Assert.Single(await BoothsAsync(computer)).Id;
        return await computer.GetAsync(Day.AddDays(days), field with { LocationId = row });
    }

    private static async Task SetAsync(SimulatedComputer computer, PlacementField field, string value, int days = 0) =>
        await computer.SetAsync(Day.AddDays(days), field with { LocationId = Assert.Single(await BoothsAsync(computer)).Id }, value);

    /// <summary>One row, no entry of a location that isn't listed, the same data and the same open conflicts everywhere.</summary>
    private static async Task AssertOneAsync(params SimulatedComputer[] computers)
    {
        foreach (var computer in computers)
        {
            Assert.Single(await BoothsAsync(computer));
            var (_, locations, days) = await computer.Placement.LoadAllAsync(default);
            var known = locations.Select(l => l.Id).ToHashSet();
            Assert.All(days.Values.SelectMany(d => d.Assignments), a => Assert.Contains(a.LocationId, known));
            Assert.Equal(await Ids(computers[0]), await Ids(computer));
            if ((await computer.ConflictsAsync()).Count == 0)
            {
                Assert.Equal(await computers[0].ShownAsync(), await computer.ShownAsync());
            }
        }

        static async Task<string> Ids(SimulatedComputer c) => string.Join('\n', (await c.ConflictsAsync()).Select(x => $"{x.Id} {x.Token}"));
    }

    // Integration for RC.18: closed date ranges

    private static Func<SimulatedComputer, Task> ClosedFor(string id, int from, int to) => c => c.EditRulesAsync(
        new PlacementAddExceptionChange(new PlacementLocationException(id, "custom-1", Day.AddDays(from), Day.AddDays(to), PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch)));

    /// <summary>The rules file itself, not <see cref="SimulatedComputer.ShownAsync"/>, which shows a range under its remaining location either way.</summary>
    private static async Task AssertRangesOnTheRowAsync(SimulatedComputer computer, params string[] ranges)
    {
        var row = Assert.Single(await BoothsAsync(computer)).Id;
        var rules = (await computer.Rules.LoadAsync()).Rules;
        Assert.Equal(ranges, rules.Exceptions.Where(e => !e.IsSingleDate && e.LocationId == row).Select(e => e.Id).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(rules.Exceptions, e => !e.IsSingleDate && e.LocationId != row);
    }

    [Fact]
    public async Task Closed_date_ranges_of_both_locations_stay_in_force_and_later_passes_are_quiet()
    {
        var computers = await ConnectedAsync(ClosedFor("range-a", 1, 5), ClosedFor("range-b", 10, 15));
        await CombineAsync(computers[0]);
        await _cloud.SettleAsync();
        foreach (var computer in computers)
        {
            await AssertRangesOnTheRowAsync(computer, "range-a", "range-b");
        }

        foreach (var computer in computers)
        {
            var before = computer.Outbox();
            var pass = await computer.SyncAsync();
            Assert.Equal((0, 0, 0), (pass.LocalEdits, pass.Received, pass.Published));
            Assert.Equal(before, computer.Outbox());
        }
    }

    /// <summary>What an earlier test version left behind: the ranges on a location that isn't there any more.</summary>
    [Fact]
    public async Task A_range_already_left_on_a_missing_location_is_moved_by_the_next_pass()
    {
        var computers = await ConnectedAsync(ClosedFor("range-a", 1, 5), ClosedFor("range-b", 10, 15));
        var rows = new Dictionary<SimulatedComputer, string[]>();
        foreach (var computer in computers)
        {
            rows[computer] = [.. (await BoothsAsync(computer)).Select(l => l.Id)];
        }

        await CombineAsync(computers[0]);
        await _cloud.SettleAsync();
        foreach (var computer in computers)
        {
            var path = Path.Combine(computer.Local, "admissions-placement-rules.json");
            var row = Assert.Single(await BoothsAsync(computer)).Id;
            var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            var range = file["Exceptions"]!.AsArray().First(e => (string?)e!["Id"] == "range-b")!;
            Assert.Equal(row, (string?)range["LocationId"]);
            range["LocationId"] = rows[computer].Single(r => r != row);
            await File.WriteAllTextAsync(path, file.ToJsonString());
        }

        await _cloud.SettleAsync();
        foreach (var computer in computers)
        {
            await AssertRangesOnTheRowAsync(computer, "range-a", "range-b");
        }
    }

    // Separate by default, explicit

    [Fact]
    public async Task Same_named_locations_stay_separate_through_every_pass_until_confirmed()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B"));
        await _cloud.SettleAsync();
        foreach (var computer in c)
        {
            Assert.Equal(2, (await BoothsAsync(computer)).Length);
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Single((await Workflow(computer).GetReviewAsync())!.SamePlaces); // offered, and looking at it changes nothing
            Assert.False(computer.Records().Places.Any);
        }
    }

    [Fact]
    public async Task The_preview_says_exactly_what_would_happen_and_is_refused_when_anything_changed()
    {
        var c = await ConnectedAsync(
            async a => { await a.SetAsync(Day, Open, "Synthetic A"); await a.SetAsync(Day.AddDays(2), Open, "Synthetic Same"); await a.SetAsync(Day.AddDays(4), Close, "Synthetic Late"); },
            async b => { await b.SetAsync(Day, Open, "Synthetic B"); await b.SetAsync(Day.AddDays(2), Open, "Synthetic Same"); });
        var workflow = Workflow(c[0]);
        var merge = Assert.Single((await workflow.GetReviewAsync())!.SamePlaces);
        Assert.Equal((2, 1, 1), (merge.SharedDates, merge.SameEntries, merge.Conflicts.Count));
        Assert.Equal([2, 3], new[] { merge.One.Dates, merge.Other.Dates }.Order());
        Assert.Equal((3, 3), (merge.Together.Dates, merge.Together.Assignments));
        Assert.Equal((Day, Day.AddDays(4)), (merge.Together.First, merge.Together.Last));
        Assert.Equal(["Synthetic A", "Synthetic B"], merge.Conflicts[0].Candidates.Select(x => x.Value));

        await c[0].SetAsync(Day.AddDays(9), Open, "Synthetic New");
        Assert.Equal(PlacementSyncStatus.ComparisonChanged, (await workflow.CombineAsync(c[0].Folder, merge)).Status);
        Assert.Equal(2, (await BoothsAsync(c[0])).Length);
        Assert.False(c[0].Records().Places.Any);
    }

    // Meaning

    [Fact]
    public async Task Independent_entries_are_all_kept_once_and_each_still_says_where_it_came_from()
    {
        var c = await ConnectedAsync(
            async a => { await a.SetAsync(Day, Open, "Synthetic A"); await a.SetAsync(Day.AddDays(1), Open, "Synthetic A1"); await a.SetAsync(Day.AddDays(3), Open, "Synthetic Same"); },
            async b => { await b.SetAsync(Day, Close, "Synthetic B"); await b.SetAsync(Day.AddDays(2), Open, "Synthetic B2"); await b.SetAsync(Day.AddDays(3), Open, "Synthetic Same"); });
        await CombineAsync(c[0]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Equal(["Synthetic A", "Synthetic B", "Synthetic A1", "Synthetic B2", "Synthetic Same"],
                [await GetAsync(computer, Open), await GetAsync(computer, Close), await GetAsync(computer, Open, 1), await GetAsync(computer, Open, 2), await GetAsync(computer, Open, 3)]);

            // Insights contract (design §1): one event per date and field of the canonical location, its originals still separate fields.
            var records = computer.Records();
            var originals = records.Fields.Where(f => f.Key.StartsWith("day/", StringComparison.Ordinal) && f.Value.Values.Any(v => v.Value.Length > 0)).Select(f => f.Key).ToArray();
            Assert.Equal(6, originals.Length);
            Assert.Equal(5, originals.Select(records.Places.CanonicalKey).Distinct().Count());
            Assert.Contains($"day/2026-10-17/custom-1-{c[0].Id}/open", originals);
            Assert.Contains($"day/2026-10-17/custom-1-{c[1].Id}/close", originals);
        }
    }

    [Theory]
    [InlineData("Synthetic A")]
    [InlineData("Synthetic B")]
    public async Task Different_names_for_one_field_become_a_lasting_conflict_that_the_user_settles(string chosen)
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B"), WithoutIt);
        await CombineAsync(c[1]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            computer.Restart();
            Assert.Equal(["Synthetic A", "Synthetic B"], Assert.Single(await computer.ConflictsAsync()).Candidates.Select(x => x.Value));
        }

        await c[2].DecideAsync(Use, chosen);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Equal(chosen, await GetAsync(computer, Open));
        }
    }

    [Fact]
    public async Task A_cleared_entry_stays_cleared_and_a_blank_that_was_never_filled_clears_nothing()
    {
        var c = await ConnectedAsync(
            async a => { await a.SetAsync(Day, Open, "Synthetic A"); await a.SetAsync(Day.AddDays(1), Close, "Synthetic Own"); },
            Sets(Close, "Synthetic B"));
        var earlier = c[0].Outbox();
        await c[0].SetAsync(Day, Open, string.Empty);
        await _cloud.SettleAsync();
        await CombineAsync(c[1]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        SyncSimulation.Deliver(c[0], c[1], earlier); // the publication from before it was cleared arrives again
        await c[1].SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Equal((string.Empty, "Synthetic B", "Synthetic Own"), (await GetAsync(computer, Open), await GetAsync(computer, Close), await GetAsync(computer, Close, 1)));
        }
    }

    [Fact]
    public async Task A_name_against_an_explicit_clear_of_the_other_location_is_asked()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B"));
        await c[0].SetAsync(Day, Open, string.Empty);
        await _cloud.SettleAsync();
        await CombineAsync(c[0]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal([string.Empty, "Synthetic B"], Assert.Single(await c[1].ConflictsAsync()).Candidates.Select(x => x.Value));
    }

    [Theory]
    [InlineData(PlacementSyncDecisionKind.Names)]
    [InlineData(PlacementSyncDecisionKind.Closed)]
    public async Task Closed_on_one_side_and_names_on_the_other_are_asked(PlacementSyncDecisionKind decision)
    {
        var c = await ConnectedAsync(Sets(Closed, PlacementDay.ClosedValue), Sets(Open, "Synthetic B"));
        await CombineAsync(c[0]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(PlacementSyncConflictKind.ClosedAndNames, Assert.Single(await c[1].ConflictsAsync()).Kind);
        await c[1].DecideAsync(new PlacementSyncDecision(decision));
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        var names = decision == PlacementSyncDecisionKind.Names;
        Assert.Equal((names ? "Synthetic B" : string.Empty, names ? string.Empty : PlacementDay.ClosedValue), (await GetAsync(c[0], Open), await GetAsync(c[0], Closed)));
    }

    [Fact]
    public async Task Different_rule_histories_are_one_whole_choice_and_never_mixed()
    {
        var first = PlacementLocationRule.FollowsPark;
        var second = PlacementLocationRule.ClosedUntilReopened;
        var c = await ConnectedAsync(a => a.SetRuleAsync("custom-1", first), b => b.SetRuleAsync("custom-1", second));
        var before = c[0].Records().Fields.Where(f => f.Key.StartsWith("rule/custom-1-", StringComparison.Ordinal)).Select(f => f.Value.Pick().Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, before.Length);
        await CombineAsync(c[0]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(before, Assert.Single(await c[0].ConflictsAsync()).Candidates.Select(x => x.Value));
        await c[1].DecideAsync(Use, before[1]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            var rules = (await computer.Rules.LoadAsync()).Rules;
            Assert.Equal(before[1], PlacementSyncText.Rule(rules.For(Assert.Single(await BoothsAsync(computer)).Id)!.Versions));
            Assert.Single(rules.Locations, l => l.LocationId.StartsWith("custom-1", StringComparison.Ordinal) && l.Versions.Count > 0);
        }
    }

    // Late, repeated, partial, out of order

    /// <summary>The failure found by the Phase 43D3 review: an original came back from a computer that didn't know, and its entry was under both.</summary>
    [Fact]
    public async Task A_late_publication_under_an_original_never_brings_a_second_location_or_entry_back()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Nothing, Nothing);
        var late = c[2].Outbox();
        await CombineAsync(c[1]);                                // all three pairs at first glance: two of the three originals
        await CombineAsync(c[1]);                                // and the third
        SyncSimulation.Deliver(c[1], c[0]);
        await c[0].SyncAsync();
        await AssertOneAsync(c[0], c[1]);

        // C was away: it changed its own row, knowing nothing of the decision.
        await c[2].SetAsync(Day.AddDays(1), Open, "Synthetic C");
        await c[2].SyncAsync();
        SyncSimulation.Deliver(c[2], c[0]);
        SyncSimulation.Deliver(c[2], c[0], late); // an older file after the newer one
        await c[0].SyncAsync();
        SyncSimulation.Deliver(c[2], c[0]);
        SyncSimulation.Deliver(c[2], c[0]);
        await c[0].SyncAsync();
        c[0].Restart();
        await c[0].SyncAsync();
        Assert.Equal(("Synthetic A", "Synthetic C"), (await GetAsync(c[0], Open), await GetAsync(c[0], Open, 1)));

        _cloud.DeliverAll();
        await _cloud.SettleAsync(c[2], c[1], c[0]);
        await AssertOneAsync(c);
        Assert.Empty(await c[2].ConflictsAsync());
        Assert.Equal(("Synthetic A", "Synthetic C"), (await GetAsync(c[2], Open), await GetAsync(c[2], Open, 1)));
    }

    [Fact]
    public async Task An_edit_made_under_an_original_while_offline_is_a_conflict_only_where_it_differs()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Nothing);
        await CombineAsync(c[0]);
        await SetAsync(c[0], Open, "Synthetic Newer");
        await SetAsync(c[0], Close, "Synthetic Close");
        await c[0].SyncAsync();
        await c[1].SetAsync(Day, Open, "Synthetic Offline"); // B's own row was empty here: it can't know what A's says
        await c[1].SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(["Synthetic Newer", "Synthetic Offline"], Assert.Single(await c[0].ConflictsAsync()).Candidates.Select(x => x.Value));
        Assert.Equal("Synthetic Close", await GetAsync(c[1], Close));
    }

    [Fact]
    public async Task The_decision_or_the_history_may_arrive_first()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Close, "Synthetic B"));
        await c[0].SetAsync(Day.AddMonths(1), Open, "Synthetic November");
        await c[0].SyncAsync();
        await CombineAsync(c[0]);
        var all = c[0].Outbox();
        var newcomer = _cloud.Add("z");
        foreach (var part in all.Keys.OrderByDescending(k => k.EndsWith("setup.json", StringComparison.Ordinal)))
        {
            SyncSimulation.Deliver(c[0], c[1], new Dictionary<string, string> { [part] = all[part] });
            await c[1].SyncAsync();
            Assert.Single(await BoothsAsync(c[1]));
        }

        foreach (var part in all.Keys.OrderBy(k => k.EndsWith("setup.json", StringComparison.Ordinal)))
        {
            SyncSimulation.Deliver(c[0], newcomer, new Dictionary<string, string> { [part] = all[part] });
            await (Directory.Exists(newcomer.State) ? newcomer.SyncAsync() : newcomer.JoinAsync());
        }

        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync([.. c, newcomer]);
        Assert.Equal("Synthetic November", await newcomer.GetAsync(Day.AddMonths(1), Open with { LocationId = Assert.Single(await BoothsAsync(newcomer)).Id }));
    }

    [Fact]
    public async Task Decisions_made_without_knowing_each_other_all_hold_and_nothing_is_chosen()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B"), Sets(Open, "Synthetic C"));
        await CombineAsync(c[0], 0); // first with second
        await CombineAsync(c[1], 2); // second with third
        await CombineAsync(c[2], 1); // first with third
        _cloud.DeliverAll();
        await _cloud.SettleAsync(c[1], c[2], c[0]);
        await AssertOneAsync(c);
        Assert.Equal(["Synthetic A", "Synthetic B", "Synthetic C"], Assert.Single(await c[0].ConflictsAsync()).Candidates.Select(x => x.Value));
        Assert.All(c, x => Assert.Equal(new[] { c[0].Id, c[1].Id, c[2].Id }.Select(i => $"custom-1-{i}").Order(StringComparer.Ordinal), Assert.Single(x.Records().Places.Groups)));
    }

    /// <summary>
    /// Phase 43D4 (owner decision 2, 2026-12-20): one computer said the first and second are one place, another the second and third. Nobody
    /// combined the first and third, yet all three are one row everywhere, under the lowest id, every original id and entry is kept, and
    /// no value is chosen over another.
    /// </summary>
    [Fact]
    public async Task Compatible_decisions_combine_through_each_other()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B", 1), Sets(Close, "Synthetic C", 2));
        var ids = c.Select(x => $"custom-1-{x.Id}").Order(StringComparer.Ordinal).ToArray();
        var review = (await Workflow(c[0]).GetReviewAsync())!.SamePlaces;
        Assert.Equal(3, review.Count);
        await CombineAsync(c[0], Index(review, "custom-1", $"custom-1-{c[1].Id}")); // here the first computer's own is still "custom-1"
        _cloud.DeliverAll();
        await c[2].SyncAsync();
        // Here the first two are one already, so the third is offered with them as one location.
        var left = Assert.Single((await Workflow(c[2]).GetReviewAsync())!.SamePlaces);
        Assert.Contains("custom-1", new[] { left.Pair.One, left.Pair.Other }); // the third computer's own
        await CombineAsync(c[2]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        await AssertOneAsync(c);
        Assert.All(c, x => Assert.Equal(ids, Assert.Single(x.Records().Places.Groups)));
        Assert.All(c, x => Assert.Equal(ids[0], x.Records().Places.Canonical(ids[2])));
        foreach (var computer in c)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Empty((await Workflow(computer).GetReviewAsync())!.SamePlaces); // nothing is asked again
            Assert.Equal(("Synthetic A", "Synthetic B", "Synthetic C"), (await GetAsync(computer, Open), await GetAsync(computer, Open, 1), await GetAsync(computer, Close, 2)));
        }

        // Each entry still says which original it was made under.
        var fields = c[1].Records().Fields.Keys.Where(k => k.StartsWith("day/", StringComparison.Ordinal) && k.Contains("custom-1-", StringComparison.Ordinal)).ToArray();
        Assert.All(ids, id => Assert.Contains(fields, k => k.Contains(id, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Phase 43D4: the same chain where the originals hold different names for one field. The locations are one, and the field is one
    /// conflict with every name: none of them wins. (Whether two locations are separate is not recorded, so identity decisions can't
    /// contradict each other; see docs/phase43d4-placement-sync-production-integration.md §6.)
    /// </summary>
    [Fact]
    public async Task Combined_through_each_other_different_values_are_one_conflict_and_nothing_is_chosen()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Open, "Synthetic B"), Sets(Open, "Synthetic C"));
        var ids = c.Select(x => $"custom-1-{x.Id}").Order(StringComparer.Ordinal).ToArray();
        await CombineAsync(c[0], Index((await Workflow(c[0]).GetReviewAsync())!.SamePlaces, "custom-1", $"custom-1-{c[1].Id}"));
        _cloud.DeliverAll();
        await c[2].SyncAsync();
        await CombineAsync(c[2]);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();

        await AssertOneAsync(c);
        foreach (var computer in c)
        {
            var conflict = Assert.Single(await computer.ConflictsAsync());
            Assert.Equal(["Synthetic A", "Synthetic B", "Synthetic C"], conflict.Candidates.Select(x => x.Value).Order(StringComparer.Ordinal));
        }
    }

    private static int Index(IReadOnlyList<PlacementSyncPlaceMerge> merges, string one, string other) =>
        merges.Select((m, i) => (m, i)).SingleOrDefault(x => new[] { x.m.Pair.One, x.m.Pair.Other }.Order(StringComparer.Ordinal).SequenceEqual(new[] { one, other }.Order(StringComparer.Ordinal)), (null!, -1)) is { i: >= 0 } found ? found.i
            : throw new InvalidOperationException($"{one} {other} not in {string.Join("; ", merges.Select(m => m.Pair))}");

    // Interruption

    [Theory]
    [InlineData("NumberSaved")]
    [InlineData("RecordsSaved")]
    [InlineData("PlacesCombined")]
    [InlineData("RulesCombined")]
    [InlineData("WrittenRecorded")]
    [InlineData("Published")]
    public async Task A_stop_while_combining_is_finished_by_the_next_pass(string stage)
    {
        var c = await ConnectedAsync(
            async a => { await a.SetAsync(Day, Open, "Synthetic A"); await a.SetRuleAsync("custom-1", PlacementLocationRule.ClosedUntilReopened); },
            async b => { await b.SetAsync(Day, Open, "Synthetic B"); await b.SetAsync(Day, Close, "Synthetic B2"); });
        foreach (var computer in c) // where the user confirms, then where the decision arrives
        {
            var workflow = Workflow(computer);
            var merge = computer == c[0] ? Assert.Single((await workflow.GetReviewAsync())!.SamePlaces) : null;
            workflow.Engine.At = at => { if (at == stage) { throw new StopException(); } };
            await Assert.ThrowsAsync<StopException>(() => merge is not null ? workflow.CombineAsync(computer.Folder, merge) : (Task)workflow.FinishAsync(computer.Folder));
            computer.Restart();
            Assert.Equal(PlacementSyncStatus.Completed, (await computer.SyncAsync()).Status);
            _cloud.DeliverAll();
        }

        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(["Synthetic A", "Synthetic B"], Assert.Single(await c[1].ConflictsAsync()).Candidates.Select(x => x.Value));
        Assert.Equal("Synthetic B2", await GetAsync(c[0], Close));
    }

    [Fact]
    public async Task Without_a_backup_nothing_is_combined_here_or_published()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Nothing);
        var workflow = Workflow(c[0]);
        var merge = Assert.Single((await workflow.GetReviewAsync())!.SamePlaces);
        var published = c[0].Outbox();
        workflow.Backups.Writing = _ => throw new IOException("disk full");
        Assert.Equal(PlacementSyncStatus.BackupFailed, (await workflow.CombineAsync(c[0].Folder, merge)).Status);
        Assert.Equal(2, (await BoothsAsync(c[0])).Length);
        Assert.Equal(published, c[0].Outbox());
        await c[0].SyncAsync();
        Assert.Equal(2, (await BoothsAsync(c[0])).Length);
    }

    [Fact]
    public async Task An_unsaved_entry_keeps_both_rows_until_it_is_saved()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Nothing);
        c[1].Typing.Add((Day, Open));
        await CombineAsync(c[0]);
        _cloud.DeliverAll();
        var waiting = await c[1].SyncAsync();
        Assert.Equal((PlacementSyncStatus.Completed, 2), (waiting.Status, (await BoothsAsync(c[1])).Length));
        Assert.True(waiting.Held > 0);
        c[1].Typing.Clear();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
    }

    // Restore

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_is_local_and_joining_again_combines_again(bool settled)
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Close, "Synthetic B"));
        var result = await CombineAsync(c[0]);
        _cloud.DeliverAll();
        if (settled)
        {
            await _cloud.SettleAsync();
        }

        var workflow = Workflow(c[0]);
        Assert.Equal(PlacementBackupReason.Locations, (await workflow.ListBackupsAsync()).Single(b => b.Id == result.Backup).Reason);
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync(result.Backup!));
        Assert.Equal(2, (await BoothsAsync(c[0])).Length); // here it is as before
        await c[1].SyncAsync();
        Assert.Single(await BoothsAsync(c[1])); // elsewhere the decision holds

        var preview = await workflow.CompareAsync(c[0].Folder);
        Assert.Empty(preview.Comparison!.SamePlaces); // decided already, so not asked
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(("Synthetic A", "Synthetic B"), (await GetAsync(c[0], Open), await GetAsync(c[0], Close)));
        Assert.Empty(await c[0].ConflictsAsync());
    }

    [Fact]
    public async Task A_restore_before_anything_was_published_leaves_no_decision_anywhere()
    {
        var c = await ConnectedAsync(Sets(Open, "Synthetic A"), Sets(Close, "Synthetic B"));
        var workflow = Workflow(c[0]);
        workflow.Engine.At = at => { if (at == "WrittenRecorded") { throw new StopException(); } };
        var merge = Assert.Single((await workflow.GetReviewAsync())!.SamePlaces);
        await Assert.ThrowsAsync<StopException>(() => workflow.CombineAsync(c[0].Folder, merge));
        c[0].Restart();
        workflow = Workflow(c[0]);
        Assert.Single(await BoothsAsync(c[0]));
        Assert.Equal(PlacementRestoreStatus.Restored, await workflow.RestoreAsync((await workflow.ListBackupsAsync())[0].Id));
        var preview = await workflow.CompareAsync(c[0].Folder);
        Assert.Single(preview.Comparison!.SamePlaces); // asked again
        await workflow.ConfirmAsync(preview);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.All(c, x => Assert.Equal(2, BoothsAsync(x).Result.Length));
    }

    // Any order

    /// <summary>Edits, combining, partial and repeated deliveries and restarts in a random order on three computers. The order repeats; the computers' references are new every time, so which original is canonical varies too.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public async Task Any_order_ends_with_one_location_the_same_data_and_nothing_lost(int seed)
    {
        var random = new Random(seed);
        var c = await ConnectedAsync(Sets(Open, "Synthetic A0"), Sets(Open, "Synthetic B0", 1), Sets(Close, "Synthetic C0"));
        var last = new Dictionary<(string, int), string>();
        for (var step = 0; step < 40; step++)
        {
            var computer = c[random.Next(3)];
            switch (random.Next(7))
            {
                case 0 or 1:
                    var booths = await BoothsAsync(computer);
                    var day = random.Next(3);
                    var field = new[] { Open, Close, Closed }[random.Next(3)] with { LocationId = booths[random.Next(booths.Length)].Id };
                    await computer.SetAsync(Day.AddDays(day), field, random.Next(4) == 0 ? string.Empty : field.LocationId.Length > 0 && field == PlacementField.Closed(field.LocationId) ? PlacementDay.ClosedValue : $"Synthetic {step}");
                    break;
                case 2 when (await Workflow(computer).GetReviewAsync())!.SamePlaces is { Count: > 0 } pairs:
                    await Workflow(computer).CombineAsync(computer.Folder, pairs[random.Next(pairs.Count)]);
                    break;
                case 3:
                    computer.Restart();
                    break;
                case 4:
                    var outbox = computer.Outbox().Where(_ => random.Next(2) == 0).ToDictionary();
                    SyncSimulation.Deliver(computer, c[random.Next(3)], outbox);
                    break;
                default:
                    Assert.Equal(PlacementSyncStatus.Completed, (await computer.SyncAsync()).Status);
                    break;
            }
        }

        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        for (var pairs = 0; pairs < 2 && (await Workflow(c[0]).GetReviewAsync())!.SamePlaces.Count > 0; pairs++)
        {
            await CombineAsync(c[0]);
        }

        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);

        // Every value any original still has is shown, or its entry is open to review (several choices for one entry are settled one after the other).
        foreach (var computer in c)
        {
            var records = computer.Records();
            var choices = (await computer.ConflictsAsync()).SelectMany(x => x.Candidates).Select(x => x.Key[..x.Key.LastIndexOf('/')]).ToHashSet();
            var row = Assert.Single(await BoothsAsync(computer)).Id;
            foreach (var (key, value) in records.Fields.Where(f => f.Key.StartsWith("day/", StringComparison.Ordinal)).SelectMany(f => f.Value.Values.Select(v => (records.Places.CanonicalKey(f.Key), v.Value))))
            {
                Assert.True(PlacementSyncKeys.TryDay(key, out var date, out _, out _, out _));
                var part = key.Split('/')[3];
                var shown = await computer.GetAsync(date, part == "open" ? PlacementField.Open(row) : part == "close" ? PlacementField.Close(row) : PlacementField.Closed(row));
                Assert.True(shown == value || choices.Contains(key[..key.LastIndexOf('/')]), $"{key} {value}");
            }
        }

        // And every conflict can be settled, to the same data everywhere.
        for (var left = await c[1].ConflictsAsync(); left.Count > 0; left = await c[1].ConflictsAsync())
        {
            var decision = left[0].Kind == PlacementSyncConflictKind.ClosedAndNames ? new PlacementSyncDecision(PlacementSyncDecisionKind.Names) : Use with { Value = left[0].Candidates[^1].Value };
            Assert.Equal(PlacementSyncDecisionStatus.Decided, (await c[1].Engine.DecideAsync(c[1].Folder, left[0].Id, left[0].Token, decision)).Status);
        }

        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertOneAsync(c);
        Assert.Equal(await c[0].ShownAsync(), await c[2].ShownAsync());
    }
}
