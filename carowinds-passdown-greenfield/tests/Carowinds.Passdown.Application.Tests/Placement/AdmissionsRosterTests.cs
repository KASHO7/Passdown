using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 40D (owner decisions R1/R2, 2026-12-11): the Admissions roster rules. Synthetic names only.</summary>
public sealed class AdmissionsRosterTests
{
    private static int _next;

    private static string Id() => "m" + Interlocked.Increment(ref _next);

    private static AdmissionsRoster Sample() => AdmissionsRoster.Empty
        .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove, Id)
        .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead, Id);

    [Fact]
    public void Add_TrimsAndCollapsesSpaces_AndMembersAreActive()
    {
        var roster = AdmissionsRoster.Empty.Add("  Synthetic   Lopez ", AdmissionsRosterGroup.TeamLead, Id);

        var member = Assert.Single(roster.Members);
        Assert.Equal("Synthetic Lopez", member.DisplayName);
        Assert.True(member.IsActive);
        Assert.Equal(AdmissionsRosterGroup.TeamLead, member.Group);
    }

    [Theory]
    [InlineData("synthetic rivera")]
    [InlineData(" SYNTHETIC  RIVERA ")]
    public void Find_IgnoresCaseAndSpaces(string typed) =>
        Assert.Equal("Synthetic Rivera", Sample().Find(typed)?.DisplayName);

    [Theory]
    [InlineData("synthetic rivera", "already on the roster")]
    [InlineData("", "Enter a name")]
    [InlineData("   ", "Enter a name")]
    [InlineData("Synthetic A/Synthetic B", "/ or ,")]
    [InlineData("Synthetic A, Synthetic B", "/ or ,")]
    public void NameProblem_RejectsDuplicatesBlankAndSeparators(string name, string expected) =>
        Assert.Contains(expected, Sample().NameProblem(name), StringComparison.Ordinal);

    [Fact]
    public void NameProblem_RejectsTooLong() =>
        Assert.NotNull(Sample().NameProblem(new string('x', AdmissionsRoster.MaxNameLength + 1)));

    [Fact]
    public void Add_Duplicate_Throws_AndNeverCreatesASecondMember()
    {
        var roster = Sample();
        Assert.Throws<ArgumentException>(() => roster.Add("SYNTHETIC KIM", AdmissionsRosterGroup.SupervisorAndAbove, Id));
        Assert.Equal(2, roster.Members.Count);
    }

    [Fact]
    public void Duplicate_InactiveMember_IsStillADuplicate_AndIsNotReactivated()
    {
        var roster = Sample();
        var kim = roster.Find("Synthetic Kim")!;
        roster = roster.SetActive(kim.Id, false);

        Assert.Contains("inactive", roster.NameProblem("synthetic kim"), StringComparison.Ordinal);
        Assert.False(roster.Find("Synthetic Kim")!.IsActive);
    }

    [Fact]
    public void SameNamedPeople_UseDistinguishingDisplayNames()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Alex R", AdmissionsRosterGroup.TeamLead, Id)
            .Add("Synthetic Alex T", AdmissionsRosterGroup.TeamLead, Id);

        Assert.Equal(2, roster.Members.Count);
        Assert.NotEqual(roster.Find("Synthetic Alex R")!.Id, roster.Find("Synthetic Alex T")!.Id);
    }

    [Fact]
    public void Rename_KeepsId_AllowsChangingOwnCase_AndRejectsAnotherMembersName()
    {
        var roster = Sample();
        var rivera = roster.Find("Synthetic Rivera")!;

        var renamed = roster.Rename(rivera.Id, "SYNTHETIC RIVERA");
        Assert.Equal("SYNTHETIC RIVERA", renamed.FindById(rivera.Id)!.DisplayName);
        Assert.Throws<ArgumentException>(() => roster.Rename(rivera.Id, "synthetic kim"));
    }

    [Fact]
    public void Move_AndSetActive_ChangeOnlyThatMember()
    {
        var roster = Sample();
        var kim = roster.Find("Synthetic Kim")!;

        var promoted = roster.Move(kim.Id, AdmissionsRosterGroup.SupervisorAndAbove).SetActive(kim.Id, false);

        Assert.Equal(AdmissionsRosterGroup.SupervisorAndAbove, promoted.FindById(kim.Id)!.Group);
        Assert.False(promoted.FindById(kim.Id)!.IsActive);
        Assert.True(promoted.Find("Synthetic Rivera")!.IsActive);
        Assert.Equal(AdmissionsRosterGroup.TeamLead, roster.FindById(kim.Id)!.Group); // the original is unchanged
    }

    [Fact]
    public void HasActiveSupervisor_IgnoresInactiveSupervisors()
    {
        var roster = Sample();
        Assert.True(roster.HasActiveSupervisor);
        Assert.False(roster.SetActive(roster.Find("Synthetic Rivera")!.Id, false).HasActiveSupervisor);
        Assert.False(AdmissionsRoster.Empty.HasActiveSupervisor);
    }

    [Fact]
    public void PreviewBulk_ClassifiesEveryLine()
    {
        var preview = Sample().PreviewBulk(
            "Synthetic Patel\r\n\n  synthetic   rivera \nSynthetic Patel\nSynthetic Kim.\nSynthetic A/Synthetic B\nSynthetic Brooks\nsynthetic-brooks\n");

        Assert.Collection(preview,
            l => Assert.Equal(("Synthetic Patel", AdmissionsRosterBulkStatus.New), (l.Name, l.Status)),
            l => Assert.Equal(("synthetic rivera", AdmissionsRosterBulkStatus.AlreadyOnRoster), (l.Name, l.Status)),
            l => Assert.Equal(AdmissionsRosterBulkStatus.RepeatedInList, l.Status),
            l => Assert.Equal(("Synthetic Kim.", AdmissionsRosterBulkStatus.PossibleDuplicate), (l.Name, l.Status)),
            l => Assert.Equal(AdmissionsRosterBulkStatus.NeedsAttention, l.Status),
            l => Assert.Equal(("Synthetic Brooks", AdmissionsRosterBulkStatus.New), (l.Name, l.Status)),
            l => Assert.Equal(("synthetic-brooks", AdmissionsRosterBulkStatus.PossibleDuplicate), (l.Name, l.Status)));
    }

    [Fact]
    public void AddBulk_AddsOnlyNewLines_ToTheChosenGroup()
    {
        var roster = Sample();
        var preview = roster.PreviewBulk("Synthetic Patel\nSynthetic Rivera\nSynthetic Patel\nSynthetic Evans");

        var updated = roster.AddBulk(preview, AdmissionsRosterGroup.SupervisorAndAbove, Id);

        Assert.Equal(4, updated.Members.Count);
        Assert.All(new[] { "Synthetic Patel", "Synthetic Evans" },
            n => Assert.Equal(AdmissionsRosterGroup.SupervisorAndAbove, updated.Find(n)!.Group));
    }

    [Fact]
    public void Members_AreSortedByName()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Young", AdmissionsRosterGroup.TeamLead, Id)
            .Add("synthetic adams", AdmissionsRosterGroup.TeamLead, Id);

        Assert.Equal(["synthetic adams", "Synthetic Young"], roster.Members.Select(m => m.DisplayName));
    }
}
