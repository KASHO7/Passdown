using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 43D2A: the pure rules for changing the roster, locations and operating rules. Synthetic names only.</summary>
public sealed class Phase43D2AEditTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    // ----- Roster -----

    private static AdmissionsRoster Roster() => AdmissionsRoster.Empty
        .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove, () => "r")
        .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead, () => "k");

    [Fact]
    public void Roster_Between_HoldsOnlyThePeopleThatChange()
    {
        var edit = AdmissionsRosterEdit.Between(Roster(), Roster().Rename("k", "Synthetic Kimball"));
        Assert.Equal("k", Assert.Single(edit.Changes).After.Id);
    }

    [Fact]
    public void Roster_RepeatedEdit_ChangesNothing()
    {
        var edit = AdmissionsRosterEdit.Between(Roster(), Roster().Move("k", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Vance", AdmissionsRosterGroup.TeamLead, () => "v"));
        var once = edit.ApplyTo(Roster());
        var twice = edit.ApplyTo(once.Roster);

        Assert.True(once.Changed);
        Assert.False(twice.Changed);
        Assert.Empty(twice.Conflicts);
    }

    [Fact]
    public void Roster_AddingANameAddedMeanwhile_IsAConflict_NeverAMerge()
    {
        var edit = AdmissionsRosterEdit.Between(Roster(), Roster().Add("Synthetic Vance", AdmissionsRosterGroup.TeamLead, () => "mine"));
        var result = edit.ApplyTo(Roster().Add("synthetic  vance", AdmissionsRosterGroup.SupervisorAndAbove, () => "theirs"));

        Assert.Equal(AdmissionsRosterConflictKind.NameTaken, Assert.Single(result.Conflicts).Kind);
        Assert.Null(result.Roster.FindById("mine"));
        Assert.True(result.Roster.FindById("theirs")!.IsSupervisor);
    }

    [Fact]
    public void Roster_SimilarButDifferentNames_AreDifferentPeople()
    {
        var edit = AdmissionsRosterEdit.Between(Roster(), Roster().Add("Synthetic Kim R", AdmissionsRosterGroup.TeamLead, () => "kr"));
        Assert.Empty(edit.ApplyTo(Roster().Add("Synthetic Kim R.", AdmissionsRosterGroup.TeamLead, () => "krd")).Conflicts);
    }

    [Fact]
    public void Roster_PersonMissingFromTheFile_IsAConflict_NotANewPerson()
    {
        var result = AdmissionsRosterEdit.Between(Roster(), Roster().SetActive("k", false)).ApplyTo(AdmissionsRoster.Empty);
        Assert.Equal(AdmissionsRosterConflictKind.Missing, Assert.Single(result.Conflicts).Kind);
        Assert.Empty(result.Roster.Members);
    }

    // ----- Locations -----

    private static readonly PlacementLocation A = new("a", "Alpha"), B = new("b", "Beta"), C = new("c", "Gamma"), New = new("n", "New");

    private static string Order(PlacementLocationsEditResult result) => string.Concat(result.Locations.Select(l => l.Id));

    [Fact]
    public void Locations_Moved_WhileOneWasAdded_KeepsItAfterTheLocationItFollowed() =>
        Assert.Equal("cabn", Order(new PlacementLocationsEdit([A, B, C], [C, A, B]).ApplyTo([A, B, New, C])));

    [Fact]
    public void Locations_NotMoved_FollowAnOrderChangedMeanwhile()
    {
        var result = new PlacementLocationsEdit([A, B, C], [A with { Name = "Alpha 2" }, B, C]).ApplyTo([C, B, A]);
        Assert.Equal("cba", Order(result));
        Assert.Equal("Alpha 2", result.Locations[2].Name);
    }

    [Fact]
    public void Locations_MovedTwoDifferentWays_IsAConflict_AndAcknowledgingItAppliesTheSecond()
    {
        var edit = new PlacementLocationsEdit([A, B, C], [C, A, B]);
        var result = edit.ApplyTo([B, A, C]);

        Assert.Equal(PlacementLocationConflictKind.Order, Assert.Single(result.Conflicts).Kind);
        Assert.Equal("bac", Order(result));
        Assert.Equal("cab", Order(new PlacementLocationsEdit(edit.AcknowledgedBefore(result), edit.After).ApplyTo([B, A, C])));
    }

    [Fact]
    public void Locations_SameMoveTwice_ChangesNothing() =>
        Assert.False(new PlacementLocationsEdit([A, B, C], [C, A, B]).ApplyTo([C, A, B]).Changed);

    [Fact]
    public void Locations_NewOnePlacedInTheMiddle_StaysThere() =>
        Assert.Equal("anbc", Order(new PlacementLocationsEdit([A, B, C], [A, New, B, C]).ApplyTo([A, B, C])));

    [Fact]
    public void Locations_AcknowledgingOneConflict_StillProtectsAnotherNewerChange()
    {
        var edit = new PlacementLocationsEdit([A, B], [A with { Name = "Mine" }, B]);
        var result = edit.ApplyTo([A with { Name = "Theirs" }, B with { Name = "Beta 2" }]);

        var again = new PlacementLocationsEdit(edit.AcknowledgedBefore(result), edit.After).ApplyTo(result.Locations);
        Assert.Equal(["Mine", "Beta 2"], again.Locations.Select(l => l.Name));
    }

    [Fact]
    public void Locations_OneMissingFromTheEditor_IsKept() =>
        Assert.Equal("abc", Order(new PlacementLocationsEdit([A, B, C], [A, B with { IsHidden = true }]).ApplyTo([A, B, C])));

    [Fact]
    public void NewIds_AreUniqueAcrossComputers_AndSayNothingAboutTheLocation()
    {
        // Each call is as independent as another computer: no list, name, counter or clock goes in.
        var ids = Enumerable.Range(0, 20_000).Select(_ => PlacementDefaults.NewLocationId()).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(ids.Take(50), id => Assert.Matches("^custom-[0-9a-f]{32}$", id));
        Assert.Matches("^x[0-9a-f]{32}$", PlacementRuleSet.NewExceptionId());
        Assert.NotEqual(PlacementRuleSet.NewExceptionId(), PlacementRuleSet.NewExceptionId());
    }

    // ----- Rules -----

    private static PlacementLocationException Single(string id, string location, PlacementExceptionState state = PlacementExceptionState.Open) =>
        new(id, location, Today, Today, state, DateTimeOffset.UnixEpoch);

    private static PlacementRulesEditResult Apply(PlacementRuleSet saved, params PlacementRuleChange[] changes) => new PlacementRulesEdit(changes).ApplyTo(saved);

    [Fact]
    public void Rules_OneConflict_MeansNoneOfTheSaveIsMade()
    {
        var saved = PlacementRuleSet.Defaults.WithRule("sales", PlacementLocationRule.ClosedUntilReopened, Today);
        var result = Apply(saved,
            new PlacementLocationRuleChange("training", [], PlacementLocationRule.FollowsPark, Today),
            new PlacementLocationRuleChange("sales", [], PlacementLocationRule.FollowsPark, Today));

        Assert.Equal("sales", Assert.IsType<PlacementLocationRuleChange>(Assert.Single(result.Conflicts)).LocationId);
        Assert.Same(saved, result.Rules);
    }

    [Fact]
    public void Rules_SameRuleChosenTwice_IsNotAConflict()
    {
        var saved = PlacementRuleSet.Defaults.WithRule("sales", PlacementLocationRule.FollowsPark, Today);
        var result = Apply(saved, new PlacementLocationRuleChange("sales", [], PlacementLocationRule.FollowsPark, Today));
        Assert.False(result.Changed);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void Rules_StoredColour_IsNeverReplacedByTheComputedOne() =>
        Assert.Equal("#111111", Apply(PlacementRuleSet.Defaults.WithColor("sales", "#111111"), new PlacementMissingColorChange("sales", "#222222")).Rules.For("sales")!.ColorHex);

    [Fact]
    public void DateChoice_MadeDifferentlyMeanwhile_IsAConflict_TheSameIsNot()
    {
        var saved = PlacementRuleSet.Defaults.WithException(Single("theirs", "sales"));

        Assert.Single(Apply(saved, new PlacementDateChoiceChange("sales", Today, [], Single("mine", "sales", PlacementExceptionState.Closed))).Conflicts);
        var same = Apply(saved, new PlacementDateChoiceChange("sales", Today, [], Single("mine", "sales")));
        Assert.Empty(same.Conflicts);
        Assert.Equal(["theirs"], same.Rules.Exceptions.Select(e => e.Id));
    }

    [Fact]
    public void RemovingAnExceptionTwice_ChangesNothing() =>
        Assert.False(Apply(PlacementRuleSet.Defaults, new PlacementRemoveExceptionChange("gone")).Changed);
}
