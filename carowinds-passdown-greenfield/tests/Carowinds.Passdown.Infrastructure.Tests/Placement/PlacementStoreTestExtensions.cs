using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 43D1: the app has no whole-date save any more; tests set up a date as the edit that turns what is saved into it.</summary>
internal static class PlacementStoreTestExtensions
{
    public static async Task SaveDayAsync(this IPlacementStore store, DateOnly date, PlacementDay day)
    {
        var result = await store.ApplyEditAsync(PlacementDayEdit.Between(date, await store.LoadDayAsync(date), day));
        Assert.NotEqual(PlacementEditStatus.Conflict, result.Status);
    }

    /// <summary>Phase 43D2A: likewise for the lists that used to be saved whole.</summary>
    public static async Task SaveLocationsAsync(this IPlacementStore store, IReadOnlyList<PlacementLocation> locations)
    {
        var result = await store.ApplyLocationsEditAsync(new PlacementLocationsEdit(await store.LoadLocationsAsync(), locations));
        Assert.Empty(result.Conflicts);
    }

    public static async Task SaveAsync(this IAdmissionsRosterStore store, AdmissionsRoster roster)
    {
        var result = await store.ApplyEditAsync(AdmissionsRosterEdit.Between((await store.LoadAsync()).Roster, roster));
        Assert.Empty(result.Conflicts);
    }

    public static async Task SaveAsync(this IPlacementRulesStore store, PlacementRuleSet rules)
    {
        var before = (await store.LoadAsync()).Rules;
        var changes = new List<PlacementRuleChange>();
        foreach (var location in rules.Locations)
        {
            var expected = before.For(location.LocationId)?.Versions ?? [];
            foreach (var version in location.Versions.Where(v => !expected.Contains(v)))
            {
                changes.Add(new PlacementLocationRuleChange(location.LocationId, expected, version.Rule, version.EffectiveFrom));
                expected = [.. expected.Where(v => v.EffectiveFrom < version.EffectiveFrom), version];
            }

            if (location.ColorHex is { } color)
            {
                changes.Add(new PlacementMissingColorChange(location.LocationId, color));
            }
        }

        changes.AddRange(rules.Exceptions.Select(e => new PlacementAddExceptionChange(e)));
        Assert.Empty((await store.ApplyEditAsync(new PlacementRulesEdit(changes))).Conflicts);
    }
}
