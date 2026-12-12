using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 40C (spec §24A.12): the separate location-rules file and its compatibility with the placement file.</summary>
public sealed class PlacementRulesStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-placement-rules-tests-{Guid.NewGuid():N}");

    public PlacementRulesStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string RulesPath => Path.Combine(_directory, "admissions-placement-rules.json");

    private string PlacementPath => Path.Combine(_directory, "admissions-placement.json");

    private static PlacementRuleSet Sample() => PlacementRuleSet.Defaults
        .WithRule("waterpark-gate", new PlacementLocationRule(PlacementRuleKind.Seasonal, [],
        [
            new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 8, 9), []),
            new PlacementSeason(new DateOnly(2026, 8, 10), null, [DayOfWeek.Sunday, DayOfWeek.Saturday]),
        ], RequiresParkOperating: false), new DateOnly(2026, 5, 1))
        .WithRule("sales", new PlacementLocationRule(PlacementRuleKind.Weekdays, [DayOfWeek.Friday], []), DateOnly.MinValue)
        .WithColor("custom-1", "#C5B0D5")
        .WithException(new PlacementLocationException("x1", "waterpark-gate", new DateOnly(2026, 10, 3), new DateOnly(2026, 10, 3), PlacementExceptionState.Open, new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)))
        .WithException(new PlacementLocationException("x2", "guest-services", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 14), PlacementExceptionState.Closed, new DateTimeOffset(2026, 9, 2, 0, 0, 0, TimeSpan.Zero)));

    [Fact]
    public async Task MissingFile_ReturnsDefaults_AndNeverWrites()
    {
        var result = await new FilePlacementRulesStore(RulesPath).LoadAsync();

        Assert.True(result.IsReadable);
        Assert.False(result.Existed);
        Assert.Same(PlacementRuleSet.Defaults, result.Rules);
        Assert.False(File.Exists(RulesPath));
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripsRulesVersionsColoursAndExceptions()
    {
        var store = new FilePlacementRulesStore(RulesPath);
        var saved = Sample();
        await store.SaveAsync(saved);

        var loaded = (await new FilePlacementRulesStore(RulesPath).LoadAsync()).Rules;

        foreach (var expected in saved.Locations)
        {
            var actual = loaded.For(expected.LocationId)!;
            Assert.Equal(expected.ColorHex, actual.ColorHex);
            Assert.Equal(expected.Versions.Select(v => v.EffectiveFrom), actual.Versions.Select(v => v.EffectiveFrom));
            Assert.All(expected.Versions.Zip(actual.Versions), pair => Assert.True(pair.First.Rule.SameAs(pair.Second.Rule)));
        }

        Assert.Equal(saved.Exceptions.OrderBy(e => e.Id), loaded.Exceptions.OrderBy(e => e.Id));
    }

    [Fact]
    public async Task UnreadableFile_IsReportedAsAllManual_AndNeverReplaced()
    {
        await File.WriteAllTextAsync(RulesPath, "{ not json");
        var store = new FilePlacementRulesStore(RulesPath);

        var result = await store.LoadAsync();
        Assert.False(result.IsReadable);
        Assert.Empty(result.Rules.Locations);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(Sample()));
        Assert.Equal("{ not json", await File.ReadAllTextAsync(RulesPath));
    }

    [Fact]
    public async Task NewerVersionFile_IsNotChanged()
    {
        await File.WriteAllTextAsync(RulesPath, """{ "Version": 99, "Locations": [], "Exceptions": [] }""");
        var store = new FilePlacementRulesStore(RulesPath);

        Assert.False((await store.LoadAsync()).IsReadable);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(Sample()));
    }

    [Fact]
    public async Task UnknownValues_AreIgnoredSafely()
    {
        await File.WriteAllTextAsync(RulesPath, """
        {
          "Version": 1,
          "Locations": [
            { "LocationId": "sales", "Color": "not-a-colour", "Rules": [ { "Kind": "Teleport", "Weekdays": ["Funday", "Monday"] } ] },
            null
          ],
          "Exceptions": [
            { "Id": "bad", "LocationId": "sales", "From": "2026-07-10", "To": "2026-07-01", "State": "Open" },
            { "Id": "ok", "LocationId": "sales", "From": "2026-07-10", "To": "2026-07-10", "State": "Closed" }
          ]
        }
        """);

        var rules = (await new FilePlacementRulesStore(RulesPath).LoadAsync()).Rules;

        var sales = rules.For("sales")!;
        Assert.Null(sales.ColorHex);
        Assert.Equal(PlacementRuleKind.Manual, sales.RuleOn(new DateOnly(2026, 7, 1)).Kind);
        Assert.Equal([DayOfWeek.Monday], sales.RuleOn(new DateOnly(2026, 7, 1)).Weekdays);
        Assert.Equal(["ok"], rules.Exceptions.Select(e => e.Id));
    }

    [Fact]
    public async Task SavingRules_NeverTouchesThePlacementFile()
    {
        var placements = new FilePlacementStore(PlacementPath);
        await placements.SaveDayAsync(new DateOnly(2026, 7, 11),
            new PlacementDay([new PlacementAssignment("waterpark-gate", "A. Sample", "B. Sample", false)], ["", "", "", ""]));
        var before = await File.ReadAllTextAsync(PlacementPath);

        await new FilePlacementRulesStore(RulesPath).SaveAsync(Sample());

        Assert.Equal(before, await File.ReadAllTextAsync(PlacementPath));
        using var json = JsonDocument.Parse(before);
        Assert.Equal(1, json.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact]
    public async Task RulesFile_HoldsNoNames()
    {
        await new FilePlacementRulesStore(RulesPath).SaveAsync(Sample());
        var text = await File.ReadAllTextAsync(RulesPath);

        Assert.DoesNotContain("Sample", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Open\":", text, StringComparison.Ordinal);
    }
}
