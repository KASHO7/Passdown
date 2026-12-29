using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Application.Tests.Placement;

/// <summary>Phase 43D1: the pure rule for one editor's changes on one date. Synthetic names only.</summary>
public sealed class PlacementDayEditTests
{
    private static readonly DateOnly Date = new(2026, 10, 17);
    private static readonly PlacementField Open = PlacementField.Open("sales");
    private static readonly PlacementField Close = PlacementField.Close("sales");

    private static PlacementDay Day(string open = "", string close = "", bool closed = false, params string[] breakers) =>
        new([new PlacementAssignment("custom-9", "Synthetic Other", "", false), new PlacementAssignment("sales", open, close, closed)], breakers);

    private static PlacementDayEdit Edit(params PlacementFieldEdit[] fields) => new(Date, fields);

    [Fact]
    public void Between_HoldsOnlyTheChangedFields_AndAClearIsAnExplicitEmptyValue()
    {
        var edit = PlacementDayEdit.Between(Date, Day("Synthetic Kim", "Synthetic Lopez", false, "Synthetic Evans"), Day("", "Synthetic Lopez", true, "Synthetic Evans", "Synthetic Hayes"));
        Assert.Equal(
            [new(Open, "Synthetic Kim", ""), new(PlacementField.Closed("sales"), "", PlacementDay.ClosedValue), new(PlacementField.Breaker(1), "", "Synthetic Hayes")],
            edit.Fields);
        Assert.True(PlacementDayEdit.Between(Date, Day("Synthetic Kim"), Day(" Synthetic Kim ")).IsEmpty);
    }

    [Fact]
    public void Apply_ChangesOnlyItsFields_AndLeavesEverythingElseInPlace()
    {
        var result = Edit(new PlacementFieldEdit(Open, "", "Synthetic Kim")).ApplyTo(Day("", "Synthetic Lopez", true, "Synthetic Evans"));
        Assert.Equal((PlacementEditStatus.Applied, true), (result.Status, result.Changed));
        Assert.True(result.Day.SameAs(Day("Synthetic Kim", "Synthetic Lopez", true, "Synthetic Evans")));
    }

    [Fact]
    public void Apply_Twice_IsAlreadyApplied()
    {
        var edit = Edit(new PlacementFieldEdit(Open, "Synthetic Kim", ""));
        var once = edit.ApplyTo(Day("Synthetic Kim", "Synthetic Lopez"));
        var twice = edit.ApplyTo(once.Day);
        Assert.Equal((PlacementEditStatus.AlreadyApplied, false), (twice.Status, twice.Changed));
        Assert.True(twice.Day.SameAs(once.Day));
    }

    [Theory]
    [InlineData("Synthetic Patel", "Synthetic Vance")]
    [InlineData("", "Synthetic Vance")] // cleared meanwhile: a stale change does not bring a name back
    [InlineData("Synthetic Patel", "")] // changed meanwhile: a stale clear does not remove it
    public void Apply_StaleField_IsAConflict_AndOtherFieldsStillGoThrough(string saved, string attempted)
    {
        var edit = Edit(new PlacementFieldEdit(Open, "Synthetic Kim", attempted), new PlacementFieldEdit(Close, "", "Synthetic Lopez"));
        var result = edit.ApplyTo(Day(saved));
        Assert.Equal((PlacementEditStatus.Conflict, true), (result.Status, result.Changed));
        Assert.Equal([new PlacementFieldConflict(Open, "Synthetic Kim", attempted, saved)], result.Conflicts);
        Assert.Equal(saved, result.Day.Value(Open));
        Assert.Equal("Synthetic Lopez", result.Day.Value(Close));
    }

    [Fact]
    public void Apply_AllOrNothing_WithOneConflict_ChangesNothing()
    {
        var edit = Edit(new PlacementFieldEdit(Open, "Synthetic Kim", "Synthetic Vance"), new PlacementFieldEdit(Close, "", "Synthetic Lopez")) with { IsAllOrNothing = true };
        var saved = Day("Synthetic Patel");
        var result = edit.ApplyTo(saved);
        Assert.Equal((PlacementEditStatus.Conflict, false), (result.Status, result.Changed));
        Assert.True(result.Day.SameAs(saved));
    }

    [Fact]
    public void ClosingAndReopening_KeepNames_AndClearingTheLastValueEmptiesTheDate()
    {
        var closed = PlacementField.Closed("sales");
        var named = new PlacementDay([new PlacementAssignment("sales", "Synthetic Kim", "", false)], []);
        var shut = Edit(new PlacementFieldEdit(closed, "", PlacementDay.ClosedValue)).ApplyTo(named).Day;
        Assert.Equal(new PlacementAssignment("sales", "Synthetic Kim", "", true), shut.For("sales"));
        Assert.True(Edit(new PlacementFieldEdit(closed, PlacementDay.ClosedValue, "")).ApplyTo(shut).Day.SameAs(named));
        Assert.True(Edit(new PlacementFieldEdit(Open, "Synthetic Kim", "")).ApplyTo(named).Day.IsEmpty);
    }
}
