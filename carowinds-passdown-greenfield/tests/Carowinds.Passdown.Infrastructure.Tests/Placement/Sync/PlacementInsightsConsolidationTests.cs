using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 44B2 (spec §24A.15): Insights over the files real locations are combined in. A combined location is one place and its
/// assignments count once; reading for Insights leaves the placement file as it is. Synthetic names; no cloud service.
/// </summary>
public sealed class PlacementInsightsConsolidationTests : IDisposable
{
    private const string Booth = "Synthetic Booth";
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly AdmissionsRoster Roster = new([new("kim", "Synthetic Kim", AdmissionsRosterGroup.TeamLead, true), new("patel", "Synthetic Patel", AdmissionsRosterGroup.TeamLead, true)]);

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private static async Task<PlacementInsights> InsightsAsync(SimulatedComputer computer)
    {
        var days = await computer.Placement.LoadRangeAsync(DateOnly.MinValue, DateOnly.MaxValue);
        return PlacementInsights.Create(days, Roster, await computer.Placement.LoadLocationsAsync(), PlacementRuleSet.Empty, Day.AddDays(30));
    }

    [Fact]
    public async Task A_combined_location_is_one_place_and_its_shared_entries_count_once()
    {
        SimulatedComputer[] computers = [_cloud.Add("a"), _cloud.Add("b")];
        foreach (var computer in computers)
        {
            await computer.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-1", Booth)]);
            await computer.SetAsync(Day, PlacementField.Open("custom-1"), "Synthetic Kim");
        }

        await computers[1].SetAsync(Day.AddDays(1), PlacementField.Close("custom-1"), "Synthetic Patel");
        foreach (var computer in computers)
        {
            await computer.JoinAsync();
            _cloud.DeliverAll();
        }

        await _cloud.SettleAsync();

        // Nobody has said they are the same yet: two places, one date, and both saved entries.
        var separate = await InsightsAsync(computers[0]);
        Assert.Equal(2, separate.Places.Count(p => p.Name == Booth));
        var all = separate.Period(PlacementInsightsPeriodKind.AllSaved);
        Assert.Equal((1, 2), (separate.Count("kim", null, all).Dates, separate.Count("kim", null, all).Assignments));

        var workflow = new PlacementSyncWorkflow(
            computers[0].Placement, computers[0].Rules, computers[0].Roster, computers[0].Local, computers[0].State, Path.Combine(computers[0].Local, "placement-backups"), computers[0]);
        var merge = Assert.Single((await workflow.GetReviewAsync())!.SamePlaces);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.CombineAsync(computers[0].Folder, merge)).Status);
        await _cloud.SettleAsync();

        foreach (var computer in computers)
        {
            var insights = await InsightsAsync(computer);
            var booth = Assert.Single(insights.Places, p => p.Name == Booth);
            all = insights.Period(PlacementInsightsPeriodKind.AllSaved);
            Assert.Equal((1, 1), (insights.Count("kim", booth.Id, all).Dates, insights.Count("kim", booth.Id, all).Assignments));
            Assert.Equal((1, 1), (insights.Count("kim", null, all).Dates, insights.Count("kim", null, all).Assignments));
            Assert.Equal(new PlacementInsightsCount(1, 0, 1, Day.AddDays(1)), insights.Count("patel", booth.Id, all));
            Assert.Equal((2, 2), (insights.Count(null, booth.Id, all).Dates, insights.Count(null, booth.Id, all).Assignments));
        }
    }

    [Fact]
    public async Task Reading_for_insights_leaves_every_file_as_it_is()
    {
        var computer = _cloud.Add("a");
        await computer.SetAsync(Day, PlacementField.Open("south-gate"), "Synthetic Kim/kim");
        var before = Files(computer.Local);
        Assert.NotEmpty(before);

        var insights = await InsightsAsync(computer);
        Assert.Equal("kim", Assert.Single(insights.Unresolved).Text);
        Assert.Equal(before, Files(computer.Local));

        static string[] Files(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O} {Convert.ToHexString(File.ReadAllBytes(f))}")];
    }
}
