using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 44B2 (spec §24A.15): the one calculation behind People, Locations, Matrix and Gaps. Synthetic names only.</summary>
public sealed class PlacementInsightsTests
{
    private const string A1 = PlacementEligibility.AdmissionsOneId;
    private const string Gate = "south-gate";
    private const string Guest = "guest-services";
    private const string Breaker = PlacementInsightsPlace.BreakerFloatId;
    private static readonly DateOnly Today = new(2026, 12, 22);

    private static readonly AdmissionsRoster Roster = new(
    [
        new("patel", "Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove, true),
        new("kim", "Synthetic Kim", AdmissionsRosterGroup.TeamLead, true),
        new("dalton", "Synthetic Dalton", AdmissionsRosterGroup.TeamLead, false),
    ]);

    private static PlacementAssignment At(string place, string open, string close = "", bool closed = false) => new(place, open, close, closed);

    private static PlacementDay Day(params PlacementAssignment[] rows) => new(rows, []);

    private static PlacementInsights Create(params (int DaysAgo, PlacementDay Day)[] days) => Create(Roster, PlacementDefaults.Locations, PlacementRuleSet.Empty, days);

    private static PlacementInsights Create(AdmissionsRoster roster, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules, params (int DaysAgo, PlacementDay Day)[] days) =>
        PlacementInsights.Create(days.ToDictionary(d => Today.AddDays(-d.DaysAgo), d => d.Day), roster, locations, rules, Today);

    private static PlacementInsightsPeriod Last90(PlacementInsights insights) => insights.Period(PlacementInsightsPeriodKind.Last90Days);

    [Fact]
    public void Dates_AreCountedOnce_AndAssignmentsEach()
    {
        var insights = Create(
            (3, Day(At(Gate, "Synthetic Kim", "Synthetic Kim"), At(Guest, "Synthetic Kim"))),
            (5, Day(At(Gate, "Synthetic Kim"))));
        var period = Last90(insights);

        Assert.Equal((2, 4), (insights.Count("kim", null, period).Dates, insights.Count("kim", null, period).Assignments));
        Assert.Equal(new PlacementInsightsCount(2, 2, 1, Today.AddDays(-3)), insights.Count("kim", Gate, period));
        Assert.Equal((1, 1), (insights.Count("kim", Guest, period).Dates, insights.Count("kim", Guest, period).Assignments));
        Assert.Equal((2, 4), (insights.Count(null, null, period).Dates, insights.Count(null, null, period).Assignments));
    }

    [Fact]
    public void SharedFields_CountForEachPerson_AndARepeatedNameOnce()
    {
        var insights = Create((1, Day(At(Gate, "Synthetic Kim / synthetic  PATEL, Synthetic Kim, Synthetic Patel"))));
        var period = Last90(insights);

        Assert.Equal(1, insights.Count("kim", Gate, period).Assignments);
        Assert.Equal(1, insights.Count("patel", Gate, period).Assignments);
        Assert.Equal((1, 2), (insights.Count(null, Gate, period).Dates, insights.Count(null, Gate, period).Assignments));
        Assert.Empty(insights.Unresolved);
    }

    [Fact]
    public void OnlyDatesBeforeToday_Count()
    {
        var day = Day(At(Gate, "Synthetic Kim"));
        var insights = Create((0, day), (-4, day), (1, day));

        Assert.Equal(1, insights.Count("kim", Gate, insights.Period(PlacementInsightsPeriodKind.AllSaved)).Dates);
        Assert.Equal(Today.AddDays(-1), insights.Count("kim", Gate, Last90(insights)).LastEver);
    }

    [Fact]
    public void AClosedLocation_IsNotCounted_EvenWithNames()
    {
        var insights = Create((2, Day(At(Gate, "Synthetic Kim", "", closed: true), At(Guest, "Closed", "Synthetic Kim"))));

        Assert.Equal(PlacementInsightsCount.Zero, insights.Count("kim", Gate, Last90(insights)));
        Assert.Equal(new PlacementInsightsCount(1, 0, 1, Today.AddDays(-2)), insights.Count("kim", Guest, Last90(insights)));
    }

    [Fact]
    public void PeriodCounts_AndTheLastDateOfAllHistory_AreSeparate()
    {
        var insights = Create((200, Day(At(Gate, "Synthetic Kim"))), (10, Day(At(Guest, "Synthetic Kim"))));
        var gate = insights.Count("kim", Gate, Last90(insights));

        Assert.Equal((0, 0), (gate.Dates, gate.Assignments));
        Assert.Equal(Today.AddDays(-200), gate.LastEver);
    }

    [Theory]
    [InlineData(PlacementInsightsPeriodKind.Last30Days, "2026-11-22")]
    [InlineData(PlacementInsightsPeriodKind.Last90Days, "2026-09-23")]
    [InlineData(PlacementInsightsPeriodKind.ThisYear, "2026-01-01")]
    [InlineData(PlacementInsightsPeriodKind.AllSaved, "2025-06-05")]
    public void Periods_EndYesterday(PlacementInsightsPeriodKind kind, string from)
    {
        var insights = Create((565, Day(At(Gate, "Synthetic Kim"))));
        Assert.Equal(new PlacementInsightsPeriod(DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), Today.AddDays(-1)), insights.Period(kind));
    }

    [Theory]
    [InlineData(30, PlacementRecency.Recent, 1)]
    [InlineData(31, PlacementRecency.Older, 0)]
    public void TheLast30Days_MeanTheSameForAPeriodAndForRecency(int daysAgo, PlacementRecency recency, int dates)
    {
        var insights = Create((daysAgo, Day(At(Gate, "Synthetic Kim"))));
        var count = insights.Count("kim", Gate, insights.Period(PlacementInsightsPeriodKind.Last30Days));
        Assert.Equal((dates, recency), (count.Dates, insights.Recency(count.LastEver, 30)));
        Assert.Equal(PlacementRecency.None, insights.Recency(null, 30));
    }

    [Fact]
    public void History_StaysWhateverTheRosterSaysToday()
    {
        // A Team Lead with an earlier Admissions One placement, and someone inactive.
        var insights = Create((9, Day(At(A1, "Synthetic Kim", "Synthetic Dalton"))));
        var period = Last90(insights);

        Assert.Equal(1, insights.Count("kim", A1, period).Dates);
        Assert.Equal(1, insights.Count("dalton", A1, period).Dates);
        Assert.False(PlacementInsights.IsEligible(Roster.FindById("kim")!, insights.Places[0]));
        Assert.Equal(["Synthetic Dalton", "Synthetic Kim", "Synthetic Patel"], insights.People.Select(p => p.DisplayName));
    }

    [Fact]
    public void ATextThatIsNotOnTheRoster_CountsForNobody_AndIsListed()
    {
        var insights = Create(
            (4, Day(At(Gate, "Kim", "Synthetic Kim"), At(Guest, "TBD/kim"))),
            (6, Day(At(Gate, "KIM"))));
        var period = Last90(insights);

        Assert.Equal(["Kim", "TBD"], insights.Unresolved.Select(u => u.Text), StringComparer.OrdinalIgnoreCase);
        Assert.Equal((1, 1), (insights.Count("kim", null, period).Dates, insights.Count("kim", null, period).Assignments));
        Assert.Equal(new PlacementInsightsCount(2, 4, 0, Today.AddDays(-4)), insights.CountUnresolved(null, period));
        Assert.Equal((2, 2), (insights.CountUnresolved(Gate, period).Dates, insights.CountUnresolved(Gate, period).Assignments));
        // Every assignment is somebody's or unresolved: nothing is lost and nothing counted twice.
        Assert.Equal(insights.Count(null, null, period).Assignments, insights.People.Sum(p => insights.Count(p.Id, null, period).Assignments) + insights.CountUnresolved(null, period).Assignments);
    }

    [Fact]
    public void BreakerAndFloat_AreOnePlace_CountedByAmAndPm()
    {
        var insights = Create((2, new PlacementDay([], ["Synthetic Kim", "Synthetic Kim", "Synthetic Patel", "Synthetic Kim"])));
        var period = Last90(insights);

        Assert.Equal(new PlacementInsightsCount(1, 2, 1, Today.AddDays(-2)), insights.Count("kim", Breaker, period));
        Assert.DoesNotContain(insights.Places, p => p.IsBreakerFloat);
        Assert.Equal(4, insights.Count(null, Breaker, period).Assignments);
    }

    [Fact]
    public void Locations_KeepTheirOrder_WithHiddenAndUnlistedOnesOnlyWhenTheyHaveHistory()
    {
        var insights = Create(
            Roster,
            [new("b", "Second"), new("a", "First"), new("h", "Hidden", true), new("e", "Hidden and empty", true)],
            PlacementRuleSet.Empty,
            (3, Day(At("h", "Synthetic Kim"), At("gone", "Synthetic Kim"))));

        Assert.Equal(["b", "a", "h", "gone"], insights.Places.Select(p => p.Id));
        Assert.Equal([false, false, true, true], insights.Places.Select(p => p.IsHidden));
    }

    [Fact]
    public void SameNamedLocations_NobodyCombined_StayApart()
    {
        var insights = Create(
            Roster,
            [new("one", "Synthetic Booth"), new("two", "Synthetic Booth")],
            PlacementRuleSet.Empty,
            (3, Day(At("one", "Synthetic Kim"), At("two", "Synthetic Kim"))));
        var period = Last90(insights);

        Assert.Equal((1, 1), (insights.Count("kim", "one", period).Dates, insights.Count("kim", "two", period).Dates));
        Assert.Equal((1, 2), (insights.Count("kim", null, period).Dates, insights.Count("kim", null, period).Assignments));
    }

    [Fact]
    public void ClosedThroughout_NeedsEveryPlacedDateClosed_AndNeverGuessesFromParkHours()
    {
        var rules = PlacementRuleSet.Empty
            .WithRule("waterpark-gate", PlacementLocationRule.ClosedUntilReopened, DateOnly.MinValue)
            .WithRule("toll-plaza", PlacementLocationRule.FollowsPark, DateOnly.MinValue);
        var insights = Create(
            Roster,
            PlacementDefaults.Locations,
            rules,
            (3, Day(At(Gate, "Synthetic Kim"), At("sales", "", "", closed: true))),
            (5, Day(At(Gate, "Synthetic Kim"), At("sales", "", "", closed: true), At("training", "", "", closed: true))),
            (200, Day(At("waterpark-gate", "Synthetic Kim"))));
        bool Closed(string id, PlacementInsightsPeriodKind kind = PlacementInsightsPeriodKind.Last90Days) =>
            insights.IsClosedThroughout(insights.Places.Single(p => p.Id == id), insights.Period(kind));

        Assert.True(Closed("waterpark-gate"));
        Assert.True(Closed("sales"));
        Assert.False(Closed("training"));
        Assert.False(Closed("toll-plaza"));
        Assert.False(Closed("waterpark-gate", PlacementInsightsPeriodKind.AllSaved)); // it has history there
    }

    [Theory]
    [InlineData(PlacementInsightsPeriodKind.Last30Days, 0, PlacementInsightsBucketUnit.Week, 5)]
    [InlineData(PlacementInsightsPeriodKind.Last90Days, 0, PlacementInsightsBucketUnit.Week, 13)]
    [InlineData(PlacementInsightsPeriodKind.ThisYear, 0, PlacementInsightsBucketUnit.Month, 12)]
    [InlineData(PlacementInsightsPeriodKind.AllSaved, 1000, PlacementInsightsBucketUnit.Quarter, 12)]
    [InlineData(PlacementInsightsPeriodKind.AllSaved, 3000, PlacementInsightsBucketUnit.Year, 9)]
    public void Bars_AreWeeksWhileTheyFit_AndCoverThePeriodExactly(PlacementInsightsPeriodKind kind, int first, PlacementInsightsBucketUnit unit, int count)
    {
        var insights = Create((1, Day(At(Gate, "Synthetic Kim"))), (Math.Max(first, 2), Day(At(Gate, "Synthetic Kim"))));
        var period = insights.Period(kind);
        var buckets = PlacementInsightsBuckets.For(period);

        Assert.Equal((unit, count), (buckets.Unit, buckets.Items.Count));
        Assert.Equal((period.From, period.To), (buckets.Items[0].From, buckets.Items[^1].To));
        Assert.All(buckets.Items.Zip(buckets.Items.Skip(1)), pair => Assert.Equal(pair.First.To.AddDays(1), pair.Second.From));
        Assert.Equal(insights.Count("kim", Gate, period).Dates, insights.Frequency("kim", Gate, buckets).Sum());
    }

    [Fact]
    public void TheFirstOfJanuary_HasNoDatesThisYear()
    {
        var insights = PlacementInsights.Create(
            new Dictionary<DateOnly, PlacementDay> { [new(2026, 12, 31)] = Day(At(Gate, "Synthetic Kim")) }, Roster, PlacementDefaults.Locations, PlacementRuleSet.Empty, new DateOnly(2027, 1, 1));
        var period = insights.Period(PlacementInsightsPeriodKind.ThisYear);

        Assert.True(period.IsEmpty);
        Assert.Empty(PlacementInsightsBuckets.For(period).Items);
        Assert.Equal((0, new DateOnly(2026, 12, 31)), (insights.Count("kim", null, period).Dates, insights.Count("kim", null, period).LastEver));
    }

    [Fact]
    public void NothingSaved_IsEmpty_NotAnError()
    {
        var insights = Create();
        Assert.Null(insights.FirstDate);
        Assert.All(Enum.GetValues<PlacementInsightsPeriodKind>(), k => Assert.Equal(0, insights.Count(null, null, insights.Period(k)).Dates));
        Assert.False(insights.IsClosedThroughout(insights.Places[0], Last90(insights)));
    }

    /// <summary>Counted a second, naive way over random data: the same numbers, so the fast index can't drift from the rules.</summary>
    [Fact]
    public void RandomHistory_MatchesACountByHand()
    {
        var random = new Random(44);
        string[] texts = ["", "Synthetic Kim", "synthetic patel", "Synthetic Dalton", "Riv", "Synthetic Kim/Riv", "Synthetic Patel, Synthetic Kim", "Closed"];
        string[] places = [A1, Gate, Guest, "sales"];
        var days = Enumerable.Range(-3, 160).Where(_ => random.Next(4) > 0).Select(d => (d, new PlacementDay(
            places.Select(p => At(p, texts[random.Next(texts.Length)], texts[random.Next(texts.Length)], random.Next(6) == 0)).ToArray(),
            Enumerable.Range(0, 4).Select(_ => texts[random.Next(texts.Length)]).ToArray()))).ToArray();
        var insights = Create(days);
        var period = Last90(insights);

        foreach (var member in Roster.Members)
        {
            foreach (var place in places)
            {
                var mine = days.Where(d => d.d is >= 1 and <= 90).Select(d => d.Item2.For(place)).OfType<PlacementAssignment>().Where(a => !a.IsClosed)
                    .Select(a => (Open: Has(a.Open), Close: Has(a.Close))).Where(a => a.Open || a.Close).ToArray();
                var count = insights.Count(member.Id, place, period);
                Assert.Equal((mine.Length, mine.Count(a => a.Open), mine.Count(a => a.Close)), (count.Dates, count.Opening, count.Closing));
            }

            bool Has(string text) => text.Split('/', ',').Any(n => string.Equals(n.Trim(), member.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
