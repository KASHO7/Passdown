using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>RC.19 Stage 4 (spec §8): what the Dashboard may say about a date's placement. Synthetic names.</summary>
public sealed class PlacementDayProgressTests
{
    private static readonly DateOnly Day = new(2026, 9, 9);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open);
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);

    private static PlacementAssignment At(string id, string open = "", string close = "", bool isClosed = false) => new(id, open, close, isClosed);

    private static PlacementDayProgress For(PlacementParkDay park, params PlacementAssignment[] assignments) =>
        PlacementDayProgress.For(Day, park, PlacementDefaults.Locations, new PlacementDay(assignments, []), PlacementRuleSet.Defaults);

    private static string Name(string id) => PlacementDefaults.Locations.Single(l => l.Id == id).Name;

    [Fact]
    public void NothingPlaced_NamesOnlyTheLocationsThatARuleOpens()
    {
        var progress = For(Open);
        Assert.Equal([Name("access-control"), Name("guest-services"), Name("toll-plaza")], progress.Missing.OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal((3, 0, false, true), (progress.Open, progress.Filled, progress.IsStarted, progress.HasOpenWork));
    }

    [Fact]
    public void UnknownHours_NeverCountAsMissing_NorAsComplete()
    {
        var progress = For(PlacementParkDay.NotChecked);
        Assert.Equal((0, 0, true), (progress.Open, progress.Missing.Count, progress.HasOpenWork));
    }

    [Fact]
    public void ParkClosed_LeavesNothingToEnter()
    {
        var progress = For(Closed);
        Assert.Equal((0, false, true), (progress.Open, progress.HasOpenWork, progress.IsParkClosed));
    }

    [Fact]
    public void NamesCount_WhereverTheyAre_AndClosedLocationsDoNot()
    {
        var progress = For(Open, At("access-control", "Synthetic A", "Synthetic B"), At("guest-services", isClosed: true), At("sales", "Synthetic C", "Synthetic D"), At("toll-plaza", "Synthetic E", "Synthetic F"));
        Assert.Equal((3, 0, 0, false), (progress.Open, progress.Missing.Count, progress.OneNameOnly.Count, progress.HasOpenWork));
    }

    [Fact]
    public void OneName_IsAHint_ExceptWhereItIsEnough_AndNeverOpenWork()
    {
        var progress = For(Closed, At("toll-plaza", "Synthetic A"), At("sales", close: "Synthetic B"), At("lost-and-found", "Synthetic C"), At("south-gate", close: "Synthetic D"), At("guest-experience", "Synthetic E", "Closed"));
        Assert.DoesNotContain(Name("lost-and-found"), progress.OneNameOnly);
        Assert.DoesNotContain(Name("south-gate"), progress.OneNameOnly);
        Assert.DoesNotContain(Name("guest-experience"), progress.OneNameOnly); // it closes early: that is said, not missing
        Assert.Contains(Name("sales"), progress.OneNameOnly);
        Assert.False(progress.HasOpenWork);
    }
}
