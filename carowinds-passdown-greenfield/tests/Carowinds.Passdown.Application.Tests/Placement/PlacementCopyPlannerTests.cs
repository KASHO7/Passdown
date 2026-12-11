using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 40C (spec §24A.13, D7): what a copy writes to a destination date. Synthetic names only.</summary>
public sealed class PlacementCopyPlannerTests
{
    private static readonly DateOnly Date = new(2026, 7, 4);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM");

    private static PlacementDay Source() => new(
        [
            new PlacementAssignment("admissions-one", "Synthetic Rivera", "Synthetic Lopez", false),
            new PlacementAssignment("waterpark-gate", "Synthetic Kim", "", false),
            new PlacementAssignment("sales", "", "", true),
        ],
        ["Synthetic Foster", "", "", ""]);

    [Fact]
    public void ConfirmedParkClosed_CopiesNothing()
    {
        var plan = PlacementCopyPlanner.Plan(Source(), Date, new PlacementParkDay(OperationsCalendarOperatingState.Closed), PlacementRuleSet.Defaults);

        Assert.True(plan.ParkClosed);
        Assert.True(plan.IsEmpty);
    }

    [Theory]
    [InlineData(OperationsCalendarOperatingState.PrivateBuyout)]
    [InlineData(OperationsCalendarOperatingState.CustomHours)]
    [InlineData(OperationsCalendarOperatingState.NotChecked)]
    [InlineData(OperationsCalendarOperatingState.NotPublished)]
    public void BuyoutManualOrUnknownDates_AreEligible(OperationsCalendarOperatingState state)
    {
        var plan = PlacementCopyPlanner.Plan(Source(), Date, new PlacementParkDay(state), PlacementRuleSet.Defaults);

        Assert.False(plan.ParkClosed);
        Assert.Equal("Synthetic Rivera", plan.Day.For("admissions-one")!.Open);
    }

    [Fact]
    public void LocationClosedOnTheDestination_IsSkipped_WithItsReason()
    {
        var rules = PlacementRuleSet.Defaults.WithRule("waterpark-gate",
            new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 6, 30), [])]),
            DateOnly.MinValue);

        var plan = PlacementCopyPlanner.Plan(Source(), Date, Open, rules);

        Assert.Null(plan.Day.For("waterpark-gate"));
        var skip = Assert.Single(plan.Skipped);
        Assert.Equal("waterpark-gate", skip.LocationId);
        Assert.StartsWith("Closed for the season", skip.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ClosedChoices_AreNotCopied_AndBreakersAre()
    {
        var plan = PlacementCopyPlanner.Plan(Source(), Date, Open, PlacementRuleSet.Defaults);

        Assert.Null(plan.Day.For("sales"));
        Assert.All(plan.Day.Assignments, a => Assert.False(a.IsClosed));
        Assert.Equal("Synthetic Foster", plan.Day.Breakers[0]);
        Assert.Equal("Synthetic Kim", plan.Day.For("waterpark-gate")!.Open); // seasonal with no dates behaves as manual
    }

    [Fact]
    public void NeverAddsNames()
    {
        var plan = PlacementCopyPlanner.Plan(PlacementDay.Empty, Date, Open, PlacementRuleSet.Defaults);

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Day.Assignments);
    }
}
