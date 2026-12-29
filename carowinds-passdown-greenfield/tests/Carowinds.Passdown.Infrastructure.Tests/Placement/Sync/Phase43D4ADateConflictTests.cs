using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>Phase 43D4A (43C §9.2, owner decision 5): which open conflicts affect one date's placement. Synthetic names.</summary>
public sealed class Phase43D4ADateConflictTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 10, 17); // a Saturday
    private static readonly string Here = new('a', 32);
    private static readonly string There = new('b', 32);

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private static KeyValuePair<string, PlacementSyncField> Field(string key, params string[] values)
    {
        var known = values.Select((v, i) => new PlacementSyncValue(v, PlacementSyncVersion.None.With(i == 0 ? Here : There, 1))).ToArray();
        return KeyValuePair.Create(key, new PlacementSyncField([.. known.OrderBy(v => v.Value, StringComparer.Ordinal)], known[0]));
    }

    private static PlacementSyncDateIssues On(PlacementDay? saved, params KeyValuePair<string, PlacementSyncField>[] fields)
    {
        Assert.All(fields, f => Assert.All(f.Value.Values, v => Assert.True(PlacementSyncKeys.IsValid(f.Key, v.Value), f.Key)));
        return PlacementSyncDateConflicts.On(Date, new PlacementSyncRecords(fields), saved ?? PlacementDay.Empty, new PlacementSyncIds([]));
    }

    private static string Rule(params (DateOnly From, PlacementLocationRule Rule)[] versions) => PlacementSyncText.Rule([.. versions.Select(v => new PlacementRuleVersion(v.From, v.Rule))]);

    private static string Range(DateOnly from, DateOnly to, string place = "sales") =>
        PlacementSyncText.Range(new PlacementLocationException("r", place, from, to, PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch), place);

    [Theory]
    [InlineData("day/2026-10-17/sales/open", "Synthetic Kim", "Synthetic Lee", 1)]
    [InlineData("day/2026-10-17/sales/close", "Synthetic Kim", "", 1)]
    [InlineData("day/2026-10-17/breaker/0", "Synthetic Kim", "Synthetic Lee", 1)]
    [InlineData("day/2026-10-17/breaker/3", "", "Synthetic Lee", 1)] // Float
    [InlineData("day/2026-10-17/sales/closed", "Closed", "", 1)]
    [InlineData("day/2026-10-16/sales/open", "Synthetic Kim", "Synthetic Lee", 0)]
    [InlineData("day/2026-10-18/breaker/0", "Synthetic Kim", "Synthetic Lee", 0)]
    [InlineData("day/2025-10-17/sales/open", "Synthetic Kim", "Synthetic Lee", 0)]
    [InlineData("choice/sales/2026-10-17", "Open", "Closed", 1)]
    [InlineData("choice/sales/2026-10-18", "Open", "Closed", 0)]
    [InlineData("person/p1/name", "Synthetic Kim", "Synthetic Lee", 0)]
    [InlineData("person/p1/role", "TeamLead", "SupervisorAndAbove", 0)]
    [InlineData("person/p1/active", "Active", "Inactive", 0)]
    [InlineData("place/sales/color", "#000000", "#FFFFFF", 0)] // decided without asking
    public void One_field(string key, string here, string there, int expected) =>
        Assert.Equal(new PlacementSyncDateIssues(expected, 0), On(null, Field(key, here, there)));

    [Fact]
    public void Nothing_open_is_nothing_to_say()
    {
        Assert.True(On(null).IsNone);
        Assert.True(On(null, Field("day/2026-10-17/sales/open", "Synthetic Kim")).IsNone);
    }

    [Fact]
    public void Closed_on_one_computer_and_named_on_another_counts_on_its_date()
    {
        KeyValuePair<string, PlacementSyncField>[] fields =
        [
            KeyValuePair.Create("day/2026-10-17/sales/closed", One("Closed", There)),
            KeyValuePair.Create("day/2026-10-17/sales/open", One("Synthetic Kim", Here)),
        ];
        Assert.Single(new PlacementSyncRecords(fields).Conflicts());
        Assert.Equal(1, On(null, fields).Conflicts);
        Assert.Equal(0, PlacementSyncDateConflicts.On(Date.AddDays(1), new PlacementSyncRecords(fields), PlacementDay.Empty, new PlacementSyncIds([])).Conflicts);

        static PlacementSyncField One(string value, string by) => new([new PlacementSyncValue(value, PlacementSyncVersion.None.With(by, 1))], null);
    }

    [Fact]
    public void A_date_range_counts_where_any_of_the_choices_covers_the_date()
    {
        Assert.Equal(1, On(null, Field("range/r1", Range(Date.AddDays(-9), Date.AddDays(-2)), Range(Date.AddDays(-9), Date))).Conflicts);
        Assert.Equal(1, On(null, Field("range/r1", string.Empty, Range(Date, Date.AddDays(3)))).Conflicts); // removed there
        Assert.Equal(0, On(null, Field("range/r1", Range(Date.AddDays(-9), Date.AddDays(-2)), Range(Date.AddDays(1), Date.AddDays(5)))).Conflicts);
    }

    [Fact]
    public void A_rule_counts_where_the_choices_give_the_date_another_status()
    {
        var always = (DateOnly.MinValue, PlacementLocationRule.FollowsPark);
        Assert.Equal(1, Count(Rule(always), Rule(always, (Date, PlacementLocationRule.ClosedUntilReopened))));
        Assert.Equal(0, Count(Rule(always), Rule(always, (Date.AddDays(1), PlacementLocationRule.ClosedUntilReopened)))); // from tomorrow on
        Assert.Equal(1, Count(Rule(always), string.Empty));
        var (weekend, saturday) = (new PlacementLocationRule(PlacementRuleKind.Weekdays, [DayOfWeek.Saturday, DayOfWeek.Sunday], []), new PlacementLocationRule(PlacementRuleKind.Weekdays, [DayOfWeek.Saturday], []));
        Assert.Equal(0, Count(Rule((DateOnly.MinValue, weekend)), Rule((DateOnly.MinValue, saturday)))); // a Saturday is the same in both
        var season = new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(Date.AddDays(-5), Date.AddDays(5), [])]);
        Assert.Equal(1, Count(Rule((DateOnly.MinValue, season)), Rule((DateOnly.MinValue, season with { Seasons = [new PlacementSeason(Date.AddDays(-5), Date.AddDays(-1), [])] }))));

        static int Count(string here, string there) => On(null, Field("rule/sales", here, there)).Conflicts;
    }

    [Fact]
    public void A_location_counts_where_it_has_something_on_the_date()
    {
        var name = Field("place/sales/name", "Synthetic Sales", "Synthetic Shop");
        var visible = Field("place/sales/visible", "Visible", "Hidden");
        Assert.Equal(0, On(null, name, visible).Conflicts);
        Assert.Equal(0, On(null, name, Field("day/2026-10-18/sales/open", "Synthetic Kim")).Conflicts);
        Assert.Equal(2, On(null, name, visible, Field("day/2026-10-17/sales/open", "Synthetic Kim")).Conflicts);
        Assert.Equal(1, On(new PlacementDay([new PlacementAssignment("sales", "", "Synthetic Kim", false)], []), name).Conflicts); // saved here, not recorded yet
        Assert.Equal(0, On(new PlacementDay([new PlacementAssignment("sales", "", "", false)], []), name).Conflicts);
    }

    [Fact]
    public void A_combined_location_counts_through_every_one_of_its_originals()
    {
        var (low, high) = ("custom-" + new string('1', 32), "custom-" + new string('2', 32));
        var same = Field($"place/{high}/same-as", low);
        Assert.Equal(1, On(null, same, Field($"day/2026-10-17/{high}/open", "Synthetic Kim", "Synthetic Lee")).Conflicts);
        Assert.Equal(1, On(null, same, Field($"day/2026-10-17/{high}/open", "Synthetic Kim"), Field($"day/2026-10-17/{low}/open", "Synthetic Lee")).Conflicts); // one each
        Assert.Equal(0, On(null, same, Field($"day/2026-10-18/{high}/open", "Synthetic Kim", "Synthetic Lee")).Conflicts);
        Assert.Equal(1, On(null, same, Field($"place/{low}/name", "Synthetic Kiosk", "Synthetic Stand"), Field($"day/2026-10-17/{high}/open", "Synthetic Kim")).Conflicts); // used under its earlier id
        Assert.Equal(1, On(new PlacementDay([new PlacementAssignment(high, "Synthetic Kim", "", false)], []), same, Field($"place/{low}/name", "Synthetic Kiosk", "Synthetic Stand")).Conflicts);
    }

    [Fact]
    public void Two_separate_locations_with_one_name_count_only_where_both_are_used()
    {
        var (one, other) = ("custom-" + new string('1', 32), "custom-" + new string('2', 32));
        var names = new[] { Field($"place/{one}/name", "Synthetic Kiosk"), Field($"place/{other}/name", "synthetic kiosk") };
        Assert.True(On(null, names).IsNone);
        Assert.True(On(null, [.. names, Field($"day/2026-10-17/{one}/open", "Synthetic Kim")]).IsNone);
        Assert.Equal(new PlacementSyncDateIssues(0, 1), On(null, [.. names, Field($"day/2026-10-17/{one}/open", "Synthetic Kim"), Field($"day/2026-10-17/{other}/close", "Synthetic Lee")]));
    }

    [Fact]
    public void Several_kinds_are_counted_without_the_unrelated_ones() => Assert.Equal(3, On(null,
        Field("day/2026-10-17/sales/open", "Synthetic Kim", "Synthetic Lee"),
        Field("day/2026-10-17/breaker/1", "Synthetic Kim", "Synthetic Lee"),
        Field("choice/toll-plaza/2026-10-17", "Open", "Closed"),
        Field("day/2026-10-01/sales/open", "Synthetic Kim", "Synthetic Lee"),
        Field("person/p1/role", "TeamLead", "SupervisorAndAbove"),
        Field("choice/toll-plaza/2026-10-19", "Open", "Closed")).Conflicts);

    // ----- Over the files -----

    [Fact]
    public async Task Read_from_what_synchronization_recorded_without_a_folder_and_without_changing_anything()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        var reader = new PlacementSyncDateIssueReader(new PlacementSyncRecordReader(a.State), a.Placement);
        Assert.True((await reader.LoadAsync(SyncSimulation.Day)).IsNone); // never connected
        await a.SetAsync(SyncSimulation.Day, PlacementField.Open("sales"), "Synthetic Kim");
        await b.SetAsync(SyncSimulation.Day, PlacementField.Open("sales"), "Synthetic Lee");
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Single(await a.ConflictsAsync());

        Directory.Move(a.Folder, a.Folder + " (away)");
        var before = Directory.GetFiles(a.State, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc);
        Assert.Equal(new PlacementSyncDateIssues(1, 0), await reader.LoadAsync(SyncSimulation.Day));
        Assert.True((await reader.LoadAsync(SyncSimulation.Day.AddDays(1))).IsNone);
        Assert.True((await reader.LoadAsync(SyncSimulation.Day.AddYears(1))).IsNone);
        Assert.Equal(before, Directory.GetFiles(a.State, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc));
    }

    [Fact]
    public async Task What_is_open_has_one_token_that_changes_with_the_choices_only()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.SetAsync(SyncSimulation.Day, PlacementField.Open("sales"), "Synthetic Kim");
        await b.SetAsync(SyncSimulation.Day, PlacementField.Open("sales"), "Synthetic Lee");
        await a.JoinAsync();
        Assert.Equal(string.Empty, (await a.SyncAsync()).ConflictsToken);
        _cloud.DeliverAll();
        await b.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        var token = (await a.SyncAsync()).ConflictsToken;
        Assert.Matches("^[0-9a-f]{64}$", token);
        Assert.Equal(token, (await a.SyncAsync()).ConflictsToken);
        await a.SetAsync(SyncSimulation.Day, PlacementField.Close("sales"), "Synthetic Kim"); // something else
        Assert.Equal(token, (await a.SyncAsync()).ConflictsToken);
        await a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Lee"));
        Assert.Equal(string.Empty, (await a.SyncAsync()).ConflictsToken);
    }
}
