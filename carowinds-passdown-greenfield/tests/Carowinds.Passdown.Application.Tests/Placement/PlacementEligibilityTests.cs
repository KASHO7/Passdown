using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 40D (owner decisions R3–R6, 2026-12-11): who may be placed where, suggestions and roster-aware copies. Synthetic names.</summary>
public sealed class PlacementEligibilityTests
{
    private const string AdmissionsOne = PlacementEligibility.AdmissionsOneId;

    private static AdmissionsRoster Roster()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Avery", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead)
            .Add("Synthetic Dale", AdmissionsRosterGroup.TeamLead);
        return roster.SetActive(roster.Find("Synthetic Avery")!.Id, false).SetActive(roster.Find("Synthetic Dale")!.Id, false);
    }

    [Theory]
    [InlineData("Synthetic Rivera")]
    [InlineData(" synthetic   RIVERA ")]
    [InlineData("Synthetic Rivera/Synthetic Patel")]
    [InlineData("Synthetic Rivera, Synthetic Patel")]
    [InlineData("")]
    [InlineData("Closed")]
    public void AdmissionsOne_AllowsOnlyActiveSupervisors(string text) =>
        Assert.True(PlacementEligibility.Check(AdmissionsOne, text, Roster()).IsAllowed);

    [Theory]
    [InlineData("Synthetic Kim", PlacementNameIssue.TeamLead, "Synthetic Kim (Team Lead)")]
    [InlineData("Synthetic Avery", PlacementNameIssue.Inactive, "Synthetic Avery (inactive)")]
    [InlineData("Synthetic Nobody", PlacementNameIssue.NotOnRoster, "Synthetic Nobody (not on the roster)")]
    [InlineData("Synthetic Rivera/Synthetic Kim", PlacementNameIssue.TeamLead, "Synthetic Kim (Team Lead)")]
    public void AdmissionsOne_RefusesEveryOtherName(string text, PlacementNameIssue issue, string described)
    {
        var check = PlacementEligibility.Check(AdmissionsOne, text, Roster());

        Assert.False(check.IsAllowed);
        Assert.Equal(issue, Assert.Single(check.NotAllowed).Issue);
        Assert.Equal($"Admissions One needs Supervisor & Above: {described}.", check.Message);
    }

    [Fact]
    public void AdmissionsOne_WithNoSupervisorsOnTheRoster_AcceptsNoNewNames()
    {
        var check = PlacementEligibility.Check(AdmissionsOne, "Synthetic Rivera", AdmissionsRoster.Empty);

        Assert.False(check.IsAllowed);
        Assert.Contains("Settings → Admissions Roster", check.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("access-control")]
    [InlineData(null)] // Breaker / Float
    public void OtherLocations_AllowAnyText_AndNoteInactiveMembers(string? locationId)
    {
        var roster = Roster();
        Assert.True(PlacementEligibility.Check(locationId, "Synthetic Kim/Synthetic Nobody", roster).IsAllowed);
        Assert.Null(PlacementEligibility.Check(locationId, "Synthetic Kim", roster).Note);

        var inactive = PlacementEligibility.Check(locationId, "Synthetic Dale", roster);
        Assert.True(inactive.IsAllowed);
        Assert.Equal("Inactive on the roster: Synthetic Dale", inactive.Note);
    }

    [Fact]
    public void Suggestions_AdmissionsOne_AreActiveSupervisorsOnly()
    {
        Assert.Equal(["Synthetic Patel", "Synthetic Rivera"], PlacementEligibility.Suggestions(true, Roster(), ["Synthetic Kim", "Synthetic Old"]));
    }

    [Fact]
    public void Suggestions_Elsewhere_RosterFirst_ThenKnownNames_WithoutInactiveOrRepeats()
    {
        var list = PlacementEligibility.Suggestions(false, Roster(), ["synthetic kim", "Synthetic Old", "Synthetic Dale", "Synthetic Old "]);

        Assert.Equal(["Synthetic Kim", "Synthetic Patel", "Synthetic Rivera", "Synthetic Old"], list);
    }

    [Fact]
    public void Filter_KeepsAllowedNames_AndSaysWhyOthersWereLeftOut()
    {
        var (text, removed) = PlacementEligibility.Filter(AdmissionsOne, "Synthetic Rivera/Synthetic Kim", Roster());

        Assert.Equal("Synthetic Rivera", text);
        Assert.Equal(PlacementNameIssue.TeamLead, Assert.Single(removed).Issue);
        Assert.Equal(("Synthetic Kim/Synthetic Nobody", 0), (PlacementEligibility.Filter("access-control", "Synthetic Kim/Synthetic Nobody", Roster()).Text, 0));
        Assert.Equal("", PlacementEligibility.Filter("access-control", "Synthetic Dale", Roster()).Text);
    }

    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "10:00 AM – 8:00 PM");

    [Fact]
    public void Copy_WithRoster_LeavesOutWhoCouldNotBeTypedThere()
    {
        var source = new PlacementDay(
            [
                new PlacementAssignment(AdmissionsOne, "Synthetic Rivera", "Synthetic Kim", false),
                new PlacementAssignment("access-control", "Synthetic Kim", "Synthetic Dale", false),
            ],
            ["Synthetic Dale", "Synthetic Kim", "", ""]);

        var plan = PlacementCopyPlanner.Plan(source, new DateOnly(2026, 12, 14), Open, PlacementRuleSet.Defaults, Roster());

        Assert.Equal(new PlacementAssignment(AdmissionsOne, "Synthetic Rivera", "", false), plan.Day.For(AdmissionsOne));
        Assert.Equal(new PlacementAssignment("access-control", "Synthetic Kim", "", false), plan.Day.For("access-control"));
        Assert.Equal(["", "Synthetic Kim", "", ""], plan.Day.Breakers);
        Assert.All(plan.Skipped, k => Assert.True(k.IsEligibility));
        Assert.Contains(plan.Skipped, k => k.LocationId == AdmissionsOne && k.Reason == "Synthetic Kim is a Team Lead");
        Assert.Contains(plan.Skipped, k => k.LocationId == "Breaker / Float AM 1" && k.Reason == "Synthetic Dale is inactive on the roster");
    }

    [Fact]
    public void Copy_WithoutRoster_IsUnchanged()
    {
        var source = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Kim", "", false)], ["Synthetic Dale", "", "", ""]);

        var plan = PlacementCopyPlanner.Plan(source, new DateOnly(2026, 12, 14), Open, PlacementRuleSet.Defaults);

        Assert.Equal("Synthetic Kim", plan.Day.For(AdmissionsOne)!.Open);
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void Copy_WithAnEmptyRoster_CopiesNoAdmissionsOneNames()
    {
        var source = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Rivera", "", false)], ["", "", "", ""]);

        var plan = PlacementCopyPlanner.Plan(source, new DateOnly(2026, 12, 14), Open, PlacementRuleSet.Defaults, AdmissionsRoster.Empty);

        Assert.Null(plan.Day.For(AdmissionsOne));
        Assert.Equal("no Supervisor & Above on the roster yet", Assert.Single(plan.Skipped).Reason);
    }
}
