using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 40C (spec §24A.10–12): effective park operation for Placement and the location operating rules.</summary>
public sealed class PlacementLocationRuleEvaluatorTests
{
    private static readonly DateOnly Saturday = new(2026, 7, 11);
    private static readonly DateOnly Tuesday = new(2026, 7, 14);

    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM");
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);
    private static readonly PlacementParkDay Buyout = new(OperationsCalendarOperatingState.PrivateBuyout, "6:00 PM – 11:00 PM");
    private static readonly PlacementParkDay BuyoutNoHours = new(OperationsCalendarOperatingState.PrivateBuyout);
    private static readonly PlacementParkDay Manual = new(OperationsCalendarOperatingState.CustomHours, "9:00 AM – 9:00 PM");
    private static readonly PlacementParkDay NotPublished = new(OperationsCalendarOperatingState.NotPublished);
    private static readonly PlacementParkDay Unavailable = new(OperationsCalendarOperatingState.Unavailable);

    private static readonly DateTimeOffset Created = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    // ----- Effective park operation -----

    [Fact]
    public void ParkDay_MapsEveryCalendarState()
    {
        Assert.Equal(PlacementParkStatus.Operating, Open.Status);
        Assert.Equal(PlacementParkStatus.Operating, Manual.Status);
        Assert.Equal(PlacementParkStatus.Operating, Buyout.Status);
        Assert.Equal(PlacementParkStatus.Operating, BuyoutNoHours.Status);
        Assert.Equal(PlacementParkStatus.Closed, Closed.Status);
        Assert.Equal(PlacementParkStatus.Unknown, NotPublished.Status);
        Assert.Equal(PlacementParkStatus.Unknown, Unavailable.Status);
        Assert.Equal(PlacementParkStatus.Unknown, PlacementParkDay.NotChecked.Status);
    }

    [Fact]
    public void ParkDay_Text_NeverInventsHours()
    {
        Assert.Equal("10:00 AM – 10:00 PM", Open.ShortText);
        Assert.Equal("Park closed", Closed.ShortText);
        Assert.Equal("Hours not published", NotPublished.ShortText);
        Assert.Equal("Hours unavailable", Unavailable.ShortText);
        Assert.Equal("Hours not checked", PlacementParkDay.NotChecked.ShortText);
        Assert.Equal("Hours not set", BuyoutNoHours.ShortText);
        Assert.Equal("Private buyout", Buyout.KindText);
        Assert.Equal("Manual hours", Manual.KindText);
        Assert.Null(Open.KindText);
        Assert.False(Buyout.IsClosed);
    }

    [Fact]
    public void ParkDay_GateOverrideNotes_OnlyForChangedEntrances()
    {
        var ordinary = Open with { AvenueText = "9:15 AM", NorthGateText = "9:30 AM" };
        Assert.Empty(ordinary.GateOverrideNotes);
        Assert.Equal("Avenue 9:15 AM · North Gate 9:30 AM", ordinary.GateText);

        var early = ordinary with { AvenueText = "8:30 AM", IsAvenueOverridden = true };
        Assert.Equal(["Avenue opens 8:30 AM"], early.GateOverrideNotes);

        var both = early with { NorthGateText = "8:45 AM", IsNorthGateOverridden = true };
        Assert.Equal(["Avenue opens 8:30 AM", "North Gate opens 8:45 AM"], both.GateOverrideNotes);
    }

    // ----- Initial rules -----

    [Theory]
    [InlineData("access-control")]
    [InlineData("guest-services")]
    [InlineData("toll-plaza")]
    public void ParkFollowingLocations_FollowEffectiveOperation(string id)
    {
        var rules = PlacementRuleSet.Defaults;
        Assert.Equal(PlacementLocationStatus.Operating, Eval(id, Saturday, Open, rules).Status);
        Assert.Equal(PlacementLocationStatus.Operating, Eval(id, Saturday, Manual, rules).Status);
        Assert.Equal(PlacementLocationStatus.Operating, Eval(id, Saturday, Buyout, rules).Status);
        Assert.Equal(PlacementLocationStatus.Operating, Eval(id, Saturday, BuyoutNoHours, rules).Status);
        Assert.Equal(PlacementLocationStatus.Closed, Eval(id, Saturday, Closed, rules).Status);
        Assert.Equal(PlacementLocationStatus.Unknown, Eval(id, Saturday, NotPublished, rules).Status);
        Assert.Equal(PlacementLocationStatus.Unknown, Eval(id, Saturday, PlacementParkDay.NotChecked, rules).Status);
    }

    [Fact]
    public void BuyoutReason_SaysPrivateBuyout()
    {
        Assert.Equal("Open with the park (private buyout)", Eval("toll-plaza", Saturday, Buyout, PlacementRuleSet.Defaults).Reason);
    }

    [Fact]
    public void OtherDefaultLocations_AreManual_AndWaterparkHasNoInventedSeason()
    {
        Assert.Equal(PlacementLocationStatus.Manual, Eval("admissions-one", Saturday, Open, PlacementRuleSet.Defaults).Status);
        Assert.Equal(PlacementLocationStatus.Manual, Eval("custom-1", Saturday, Closed, PlacementRuleSet.Defaults).Status);
        var waterpark = Eval("waterpark-gate", Saturday, Open, PlacementRuleSet.Defaults);
        Assert.Equal(PlacementLocationStatus.Manual, waterpark.Status);
        Assert.Equal("Seasonal — no season dates set", waterpark.Reason);
    }

    // ----- Seasonal Waterpark -----

    private static PlacementRuleSet WaterparkSeasons() => PlacementRuleSet.Defaults.WithRule(
        "waterpark-gate",
        new PlacementLocationRule(PlacementRuleKind.Seasonal, [],
        [
            new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 8, 9), []),
            new PlacementSeason(new DateOnly(2026, 8, 10), new DateOnly(2026, 9, 7), [DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday]),
        ]),
        DateOnly.MinValue);

    [Fact]
    public void Waterpark_InsideSeason_FollowsPark()
    {
        Assert.Equal(PlacementLocationStatus.Operating, Eval("waterpark-gate", Tuesday, Open, WaterparkSeasons()).Status);
        Assert.Equal(PlacementLocationStatus.Closed, Eval("waterpark-gate", Tuesday, Closed, WaterparkSeasons()).Status);
    }

    [Fact]
    public void Waterpark_WeekendOnlyPeriod()
    {
        var rules = WaterparkSeasons();
        Assert.Equal(PlacementLocationStatus.Operating, Eval("waterpark-gate", new DateOnly(2026, 8, 15), Open, rules).Status); // Saturday
        var weekday = Eval("waterpark-gate", new DateOnly(2026, 8, 19), Open, rules); // Wednesday
        Assert.Equal(PlacementLocationStatus.Closed, weekday.Status);
        Assert.Equal("Closed on Wednesdays this season", weekday.Reason);
    }

    [Fact]
    public void Waterpark_OutsideSeason_IsClosedWithReason()
    {
        var after = Eval("waterpark-gate", new DateOnly(2026, 10, 3), Open, WaterparkSeasons());
        Assert.Equal(PlacementLocationStatus.Closed, after.Status);
        Assert.True(after.IsAutomaticallyClosed);
        Assert.Equal("Closed for the season — last day was Sep 7", after.Reason);

        var before = Eval("waterpark-gate", new DateOnly(2026, 4, 4), Open, WaterparkSeasons());
        Assert.Equal("Closed for the season — reopens May 23", before.Reason);
    }

    [Fact]
    public void Seasonal_OpenEndedRange_And_WithoutParkRequirement()
    {
        var rules = PlacementRuleSet.Empty.WithRule("custom-1",
            new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 6, 1), null, [])], RequiresParkOperating: false),
            DateOnly.MinValue);
        Assert.Equal(PlacementLocationStatus.Operating, Eval("custom-1", new DateOnly(2027, 1, 2), Closed, rules).Status);
        Assert.Equal(PlacementLocationStatus.Closed, Eval("custom-1", new DateOnly(2026, 5, 31), Open, rules).Status);
    }

    [Fact]
    public void Seasonal_UnknownParkStatus_IsUnknownNotClosed()
    {
        Assert.Equal(PlacementLocationStatus.Unknown, Eval("waterpark-gate", Tuesday, NotPublished, WaterparkSeasons()).Status);
    }

    // ----- Other rule kinds -----

    [Fact]
    public void Weekdays_RuleAppliesToChosenDaysOnly()
    {
        var rules = PlacementRuleSet.Empty.WithRule("sales",
            new PlacementLocationRule(PlacementRuleKind.Weekdays, [DayOfWeek.Saturday, DayOfWeek.Sunday], []), DateOnly.MinValue);
        Assert.Equal(PlacementLocationStatus.Operating, Eval("sales", Saturday, Open, rules).Status);
        Assert.Equal(PlacementLocationStatus.Closed, Eval("sales", Saturday, Closed, rules).Status);
        Assert.Equal("Closed on Tuesdays", Eval("sales", Tuesday, Open, rules).Reason);
    }

    [Fact]
    public void ClosedUntilReopened_NeedsNoReopeningDate()
    {
        var rules = PlacementRuleSet.Defaults.WithRule("guest-services", PlacementLocationRule.ClosedUntilReopened, new DateOnly(2026, 7, 1));
        Assert.Equal(PlacementLocationStatus.Closed, Eval("guest-services", new DateOnly(2030, 1, 1), Open, rules).Status);
        Assert.Equal("Closed until reopened", Eval("guest-services", Saturday, Open, rules).Reason);

        var reopened = rules.WithRule("guest-services", PlacementLocationRule.FollowsPark, new DateOnly(2026, 8, 1));
        Assert.Equal(PlacementLocationStatus.Closed, Eval("guest-services", Saturday, Open, reopened).Status);
        Assert.Equal(PlacementLocationStatus.Operating, Eval("guest-services", new DateOnly(2026, 8, 2), Open, reopened).Status);
    }

    [Fact]
    public void CustomLocation_RuleIsConfigurable()
    {
        var rules = PlacementRuleSet.Defaults.WithRule("custom-3", PlacementLocationRule.FollowsPark, DateOnly.MinValue);
        Assert.Equal(PlacementLocationStatus.Closed, Eval("custom-3", Saturday, Closed, rules).Status);
    }

    // ----- History (effective-dated versions) -----

    [Fact]
    public void ChangingARule_DoesNotChangeEarlierDates()
    {
        var changeDay = new DateOnly(2026, 9, 1);
        var rules = PlacementRuleSet.Defaults.WithRule("access-control", PlacementLocationRule.Manual, changeDay);

        Assert.Equal(PlacementLocationStatus.Closed, Eval("access-control", new DateOnly(2026, 8, 31), Closed, rules).Status);
        Assert.Equal(PlacementLocationStatus.Manual, Eval("access-control", changeDay, Closed, rules).Status);
        Assert.Equal(2, rules.For("access-control")!.Versions.Count);
    }

    [Fact]
    public void WithRule_SameRule_IsUnchanged_AndLaterVersionsAreReplaced()
    {
        var rules = PlacementRuleSet.Defaults;
        Assert.Same(rules, rules.WithRule("toll-plaza", PlacementLocationRule.FollowsPark, new DateOnly(2026, 9, 1)));

        var changed = rules.WithRule("toll-plaza", PlacementLocationRule.Manual, new DateOnly(2026, 9, 1))
            .WithRule("toll-plaza", PlacementLocationRule.ClosedUntilReopened, new DateOnly(2026, 8, 1));
        Assert.Equal(
            [DateOnly.MinValue, new DateOnly(2026, 8, 1)],
            changed.For("toll-plaza")!.Versions.Select(v => v.EffectiveFrom));
    }

    // ----- Exceptions and precedence -----

    private static PlacementLocationException Ex(string id, string location, DateOnly from, DateOnly to, PlacementExceptionState state, int minutesAfter = 0) =>
        new(id, location, from, to, state, Created.AddMinutes(minutesAfter));

    [Fact]
    public void SingleDateOpen_ReopensOutOfSeason()
    {
        var date = new DateOnly(2026, 10, 3);
        var rules = WaterparkSeasons().WithException(Ex("x1", "waterpark-gate", date, date, PlacementExceptionState.Open));
        var state = Eval("waterpark-gate", date, Buyout, rules);
        Assert.Equal(PlacementLocationStatus.Operating, state.Status);
        Assert.Equal(PlacementStatusSource.DateException, state.Source);
        Assert.Equal(PlacementLocationStatus.Closed, Eval("waterpark-gate", date.AddDays(1), Open, rules).Status);
    }

    [Fact]
    public void RangeClosure_ClosesTemporarily()
    {
        var rules = PlacementRuleSet.Defaults.WithException(Ex("x1", "guest-services", new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 19), PlacementExceptionState.Closed));
        var inside = Eval("guest-services", Saturday, Open, rules);
        Assert.Equal(PlacementLocationStatus.Closed, inside.Status);
        Assert.Equal("Closed Jul 6 – Jul 19 (exception)", inside.Reason);
        Assert.Equal(PlacementLocationStatus.Operating, Eval("guest-services", new DateOnly(2026, 7, 20), Open, rules).Status);
    }

    [Fact]
    public void SingleDate_BeatsRange_AndFollowUsesTheRule()
    {
        var rules = PlacementRuleSet.Defaults
            .WithException(Ex("x1", "guest-services", new DateOnly(2026, 7, 6), new DateOnly(2026, 7, 19), PlacementExceptionState.Closed))
            .WithException(Ex("x2", "guest-services", Saturday, Saturday, PlacementExceptionState.Follow));
        var state = Eval("guest-services", Saturday, Open, rules);
        Assert.Equal(PlacementLocationStatus.Operating, state.Status);
        Assert.Equal(PlacementStatusSource.Rule, state.Source);
    }

    [Fact]
    public void OverlappingRanges_ShortestWins_ThenMostRecent()
    {
        var rules = PlacementRuleSet.Defaults
            .WithException(Ex("long", "toll-plaza", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31), PlacementExceptionState.Closed, minutesAfter: 10))
            .WithException(Ex("short", "toll-plaza", new DateOnly(2026, 7, 10), new DateOnly(2026, 7, 12), PlacementExceptionState.Open));
        Assert.Equal("short", Eval("toll-plaza", Saturday, Closed, rules).Exception!.Id);

        var tie = PlacementRuleSet.Defaults
            .WithException(Ex("older", "toll-plaza", new DateOnly(2026, 7, 10), new DateOnly(2026, 7, 12), PlacementExceptionState.Closed))
            .WithException(Ex("newer", "toll-plaza", new DateOnly(2026, 7, 11), new DateOnly(2026, 7, 13), PlacementExceptionState.Open, minutesAfter: 5));
        Assert.Equal(PlacementLocationStatus.Operating, Eval("toll-plaza", Saturday, Open, tie).Status);
        Assert.Equal("newer", Eval("toll-plaza", Saturday, Open, tie).Exception!.Id);
    }

    [Fact]
    public void DateClosedChoice_TakesPrecedence_AndIsNotAutomatic()
    {
        var rules = PlacementRuleSet.Defaults.WithException(Ex("x1", "toll-plaza", Saturday, Saturday, PlacementExceptionState.Open));
        var state = PlacementLocationRuleEvaluator.Evaluate("toll-plaza", Saturday, Open, rules, closedOnDate: true);
        Assert.Equal(PlacementLocationStatus.Closed, state.Status);
        Assert.False(state.IsAutomaticallyClosed);
    }

    [Fact]
    public void ExceptionsForOtherLocations_DoNotApply()
    {
        var rules = PlacementRuleSet.Defaults.WithException(Ex("x1", "sales", Saturday, Saturday, PlacementExceptionState.Closed));
        Assert.Equal(PlacementLocationStatus.Operating, Eval("toll-plaza", Saturday, Open, rules).Status);
    }

    [Fact]
    public void Exception_EndingBeforeItStarts_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => PlacementRuleSet.Empty.WithException(Ex("x", "sales", Tuesday, Saturday, PlacementExceptionState.Open)));
    }

    private static PlacementLocationState Eval(string id, DateOnly date, PlacementParkDay park, PlacementRuleSet rules) =>
        PlacementLocationRuleEvaluator.Evaluate(id, date, park, rules);
}
