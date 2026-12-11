using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>
/// Phase 40C Milestone G (D2): a placement file written by Phase 40 opens unchanged with no rules file, and the placement
/// file Phase 40C writes stays in the version-1 shape a Phase 40 (rollback) build reads; rules live only in the separate
/// file. Synthetic names only.
/// </summary>
public sealed class Phase40CDataCompatibilityTests : IDisposable
{
    private const string Phase40File = """
        {
          "Version": 1,
          "Locations": [
            { "Id": "admissions-one", "Name": "Admissions One", "IsHidden": false },
            { "Id": "toll-plaza", "Name": "Toll Plaza (1260)", "IsHidden": false },
            { "Id": "sales", "Name": "Sales (1240)", "IsHidden": true }
          ],
          "Dates": {
            "2026-10-17": {
              "Assignments": [
                { "LocationId": "admissions-one", "Open": "Synthetic Rivera", "Close": "Synthetic Lopez", "IsClosed": false },
                { "LocationId": "toll-plaza", "Open": "", "Close": "", "IsClosed": true }
              ],
              "Breakers": [ "Synthetic Float", "", "", "" ]
            }
          }
        }
        """;

    private static readonly DateOnly Saved = new(2026, 10, 17);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-placement-compat-tests-{Guid.NewGuid():N}");

    public Phase40CDataCompatibilityTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PlacementPath, Phase40File);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string PlacementPath => Path.Combine(_directory, "admissions-placement.json");

    private string RulesPath => Path.Combine(_directory, "admissions-placement-rules.json");

    [Fact]
    public async Task APhase40File_WithNoRulesFile_OpensUnchanged()
    {
        var store = new FilePlacementStore(PlacementPath);

        var day = await store.LoadDayAsync(Saved);
        Assert.Equal("Synthetic Rivera", day.For("admissions-one")!.Open);
        Assert.True(day.For("toll-plaza")!.IsClosed);
        Assert.Equal("Synthetic Float", day.Breakers[0]);
        Assert.True((await store.LoadLocationsAsync()).Single(l => l.Id == "sales").IsHidden);

        var rules = await new FilePlacementRulesStore(RulesPath).LoadAsync();
        Assert.True(rules.IsReadable);
        Assert.False(rules.Existed);
        Assert.False(File.Exists(RulesPath));
        Assert.Equal(Phase40File, File.ReadAllText(PlacementPath)); // reading never rewrites it
    }

    [Fact]
    public async Task AfterPhase40CEdits_ThePlacementFileKeepsTheVersion1Shape()
    {
        var store = new FilePlacementStore(PlacementPath);
        var rulesStore = new FilePlacementRulesStore(RulesPath);
        await rulesStore.SaveAsync(PlacementRuleSet.Defaults
            .WithColor("admissions-one", "#F4A582")
            .WithException(new PlacementLocationException("x1", "toll-plaza", new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 25), PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch)));
        await store.SaveDayAsync(new DateOnly(2026, 10, 18), new PlacementDay([new PlacementAssignment("admissions-one", "Synthetic Kim", "", false)], ["", "", "", ""]));

        using var json = JsonDocument.Parse(File.ReadAllText(PlacementPath));
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("Version").GetInt32());
        Assert.Equal(["Version", "Locations", "Dates"], root.EnumerateObject().Select(p => p.Name));
        foreach (var date in root.GetProperty("Dates").EnumerateObject())
        {
            Assert.Equal(["Assignments", "Breakers"], date.Value.EnumerateObject().Select(p => p.Name));
            foreach (var assignment in date.Value.GetProperty("Assignments").EnumerateArray())
            {
                Assert.Equal(["LocationId", "Open", "Close", "IsClosed"], assignment.EnumerateObject().Select(p => p.Name));
            }
        }

        Assert.DoesNotContain("x1", File.ReadAllText(PlacementPath), StringComparison.Ordinal); // rules never enter the placement file
        var reread = new FilePlacementStore(PlacementPath);
        Assert.Equal("Synthetic Rivera", (await reread.LoadDayAsync(Saved)).For("admissions-one")!.Open);
        Assert.True((await reread.LoadDayAsync(Saved)).For("toll-plaza")!.IsClosed);
    }

    [Fact]
    public async Task RemovingTheRulesFile_LeavesEveryPlacement()
    {
        await new FilePlacementRulesStore(RulesPath).SaveAsync(PlacementRuleSet.Defaults.WithColor("admissions-one", "#F4A582"));
        File.Delete(RulesPath); // e.g. a rollback build never had it, or it was removed

        var day = await new FilePlacementStore(PlacementPath).LoadDayAsync(Saved);
        Assert.Equal("Synthetic Lopez", day.For("admissions-one")!.Close);
        Assert.Same(PlacementRuleSet.Defaults, (await new FilePlacementRulesStore(RulesPath).LoadAsync()).Rules);
    }
}
