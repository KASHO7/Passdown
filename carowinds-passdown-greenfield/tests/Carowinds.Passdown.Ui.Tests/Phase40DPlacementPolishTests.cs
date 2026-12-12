using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40D post-implementation polish: the roster panel belongs to Day view only (its command is not offered in Week or
/// Overview, and the Day choice is kept and restored), while Week keeps roster suggestions and the Admissions One rule;
/// Week's summary counts operating and closed dates from park hours only. Synthetic names only.
/// </summary>
public sealed class Phase40DPlacementPolishTests
{
    [Fact]
    public async Task RosterCommand_IsOfferedInDayOnly_AndTheDayChoiceComesBack()
    {
        var display = new PlacementViewModelTests.MemoryDisplayStore(previewVisible: false);
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(display: display);
        Assert.True(placement.IsRosterPanelCommandAvailable);

        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        Assert.True(placement.IsRosterPanelShown);
        var saved = display.Current;

        await placement.ShowWeekCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelCommandAvailable);
        Assert.False(placement.IsRosterPanelShown);
        await placement.ToggleRosterPanelCommand.ExecuteAsync(null); // e.g. a stale key binding: does nothing here
        Assert.True(placement.IsRosterPanelVisible);
        Assert.Equal(saved, display.Current);

        await placement.ShowOverviewCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelCommandAvailable);
        Assert.False(placement.IsRosterPanelShown);

        await placement.ShowDayCommand.ExecuteAsync(null);
        Assert.True(placement.IsRosterPanelCommandAvailable);
        Assert.True(placement.IsRosterPanelShown);

        await placement.ToggleRosterPanelCommand.ExecuteAsync(null); // off in Day stays off after a trip to Week
        await placement.ShowWeekCommand.ExecuteAsync(null);
        await placement.ShowDayCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelShown);
        Assert.Equal(new PlacementDisplayPreferences(false, false), display.Current);
    }

    [Fact]
    public async Task RosterCommand_IsNotOffered_WithoutARoster()
    {
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(withRoster: false);
        Assert.False(placement.IsRosterPanelCommandAvailable);
    }

    [Fact]
    public async Task Week_KeepsRosterSuggestions_AndTheAdmissionsOneRule_WithNoRosterPanel()
    {
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelShown);
        var a1 = placement.WeekRows.Single(r => r.Cells[0].LocationId == PlacementEligibility.AdmissionsOneId).Cells[1];
        var other = placement.WeekRows.Single(r => r.Cells[0].LocationId == "access-control").Cells[1];

        Assert.NotEmpty(a1.Suggestions);
        Assert.True(other.Suggestions.Count > a1.Suggestions.Count); // Admissions One offers supervisors only

        a1.Open = "Synthetic Kim"; // a Team Lead in the synthetic roster
        a1.CommitOpen();
        Assert.True(a1.OpenShowsError);
        Assert.False(await placement.FlushAsync());
        var date = placement.WeekDays[1].Date;
        Assert.Equal(string.Empty, store.Days.GetValueOrDefault(date)?.For(PlacementEligibility.AdmissionsOneId)?.Open ?? string.Empty);
    }

    [Fact]
    public async Task ClosedTypedIntoAField_IsAStatus_NotAPerson()
    {
        // Phase 40E (spec §24A.6): "Closed" in a field is kept as typed but is not an employee: no Admissions One rejection,
        // not counted as assigned, no conflict on a closed location, never offered as a suggestion.
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var a1 = placement.WeekRows.Single(r => r.Cells[0].LocationId == PlacementEligibility.AdmissionsOneId).Cells[1];

        a1.Open = "Closed";
        a1.CommitOpen();

        Assert.False(a1.OpenShowsError);
        Assert.True(await placement.FlushAsync());
        Assert.Equal("Closed", store.Days[placement.WeekDays[1].Date].For(PlacementEligibility.AdmissionsOneId)!.Open);
        Assert.DoesNotContain(a1.Suggestions, s => s.Contains("Closed", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(PlacementEligibility.Names("Closed"));
    }

    [Theory]
    [InlineData(new[] { 1, 1, 0, 0, 0, 0, 0 }, "2 operating days · 5 closed days")]
    [InlineData(new[] { 1, 1, 1, 1, 1, 1, 1 }, "7 operating days")]
    [InlineData(new[] { 0, 0, 0, 0, 0, 0, 0 }, "7 closed days")]
    [InlineData(new[] { 2, 3, 0, 1, 4, 5, 6 }, "3 operating days · 1 closed day · 3 days not known")]
    [InlineData(new[] { 1, 0, 4, 4, 4, 4, 4 }, "1 operating day · 1 closed day · 5 days not known")]
    [InlineData(new[] { 1, 1, 1, 1, 1, 1, 5 }, "6 operating days · 1 day not known")]
    public void WeekOperatingSummary_CountsOnlyConfirmedClosures_AsClosed(int[] kinds, string expected)
    {
        // 0 closed, 1 open, 2 private buyout, 3 manual hours, 4 not checked, 5 not published, 6 unavailable.
        OperationsCalendarOperatingState[] states =
        [
            OperationsCalendarOperatingState.Closed, OperationsCalendarOperatingState.Open, OperationsCalendarOperatingState.PrivateBuyout,
            OperationsCalendarOperatingState.CustomHours, OperationsCalendarOperatingState.NotChecked,
            OperationsCalendarOperatingState.NotPublished, OperationsCalendarOperatingState.Unavailable,
        ];

        Assert.Equal(expected, PlacementViewModel.WeekOperatingSummary(kinds.Select(k => new PlacementParkDay(states[k]))));
    }
}
