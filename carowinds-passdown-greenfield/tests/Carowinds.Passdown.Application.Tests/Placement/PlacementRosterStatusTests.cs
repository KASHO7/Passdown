using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 40D (owner decision R9): the roster panel's content — who is placed on a date, and where. Synthetic names.</summary>
public sealed class PlacementRosterStatusTests
{
    private static AdmissionsRoster Roster()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead)
            .Add("Synthetic Evans", AdmissionsRosterGroup.TeamLead)
            .Add("Synthetic Dale", AdmissionsRosterGroup.TeamLead);
        return roster.SetActive(roster.Find("Synthetic Dale")!.Id, false);
    }

    private static string Name(string id) => id switch
    {
        "admissions-one" => "Admissions One",
        "access-control" => "Access Control (1220)",
        "guest-services" => "Guest Services (1230)",
        _ => id,
    };

    private static PlacementRosterMemberStatus Member(PlacementRosterStatusResult result, string name) =>
        result.Supervisors.Concat(result.TeamLeads).Single(m => m.Member.DisplayName == name);

    [Fact]
    public void ListsActiveMembersByGroup_WithWhereEachIsPlaced()
    {
        var day = new PlacementDay(
            [
                new PlacementAssignment("admissions-one", "Synthetic Rivera", "Synthetic Patel", false),
                new PlacementAssignment("access-control", "synthetic kim / Someone Else", "", false),
            ],
            ["", "", "Synthetic Kim", ""]);

        var result = PlacementRosterStatus.For(Roster(), day, Name);

        Assert.Equal(["Synthetic Patel", "Synthetic Rivera"], result.Supervisors.Select(m => m.Member.DisplayName));
        Assert.Equal(["Synthetic Evans", "Synthetic Kim"], result.TeamLeads.Select(m => m.Member.DisplayName)); // inactive Dale left out
        Assert.Equal(["Admissions One · Open"], Member(result, "Synthetic Rivera").Spots.Select(s => s.ToString()));
        Assert.Equal(["Access Control (1220) · Open", "Breaker / Float · PM 1"], Member(result, "Synthetic Kim").Spots.Select(s => s.ToString()));
        Assert.False(Member(result, "Synthetic Evans").IsPlaced);
        Assert.Equal("3 of 4 roster members placed", result.Summary);
    }

    [Fact]
    public void TwoLocationsOnOneShift_IsMarked_ButOpenAndCloseOrBreakerIsNot()
    {
        var day = new PlacementDay(
            [
                new PlacementAssignment("admissions-one", "Synthetic Rivera", "Synthetic Patel", false),
                new PlacementAssignment("guest-services", "Synthetic Rivera", "Synthetic Patel", false),
                new PlacementAssignment("access-control", "Synthetic Kim", "Synthetic Kim", false),
            ],
            ["Synthetic Kim", "", "", ""]);

        var result = PlacementRosterStatus.For(Roster(), day, Name);

        Assert.True(Member(result, "Synthetic Rivera").IsPlacedTwice);
        Assert.True(Member(result, "Synthetic Patel").IsPlacedTwice);
        Assert.False(Member(result, "Synthetic Kim").IsPlacedTwice);
    }

    [Fact]
    public void ClosedLocations_AndEmptyRoster()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "Synthetic Rivera", "", IsClosed: true)], []);

        Assert.False(Member(PlacementRosterStatus.For(Roster(), day, Name), "Synthetic Rivera").IsPlaced);
        var empty = PlacementRosterStatus.For(AdmissionsRoster.Empty, day, Name);
        Assert.Equal(0, empty.ActiveCount);
        Assert.Equal("No active roster members", empty.Summary);
    }
}
