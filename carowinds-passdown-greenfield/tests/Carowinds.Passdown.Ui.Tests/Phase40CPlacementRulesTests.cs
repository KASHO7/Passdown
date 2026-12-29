using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Placement;
using Carowinds.Passdown.Domain.Hours;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40C (spec §24A.2, §24A.10–12): Placement reads the Calendar's effective operation, and Edit locations edits the
/// location operating rules, stored apart from the placements. Synthetic names only.
/// </summary>
public sealed class Phase40CPlacementRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    internal sealed class InMemoryRulesStore(PlacementRulesLoadResult? initial = null) : IPlacementRulesStore
    {
        public PlacementRulesLoadResult Current { get; private set; } = initial ?? new PlacementRulesLoadResult(PlacementRuleSet.Defaults, IsReadable: true, Existed: false);

        public List<PlacementRuleSet> Saves { get; } = [];

        public bool FailSaves { get; set; }

        public Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default)
        {
            if (FailSaves || !Current.IsReadable)
            {
                throw new InvalidDataException("synthetic failure");
            }

            var result = edit.ApplyTo(Current.Rules);
            if (result.Changed)
            {
                Saves.Add(result.Rules);
                Current = new PlacementRulesLoadResult(result.Rules, IsReadable: true, Existed: true);
            }

            return Task.FromResult(result);
        }
    }

    private static (PlacementViewModel Placement, PlacementViewModelTests.InMemoryPlacementStore Store) Create(InMemoryRulesStore rules)
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        var placement = new PlacementViewModel(
            store, null, null, null,
            _ => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(new Dictionary<DateOnly, PlacementParkDay>()),
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: _ => [1],
            rulesStore: rules);
        return (placement, store);
    }

    // ----- Colours -----

    [Fact]
    public async Task Activation_StoresEachLocationsCurrentColour_Once()
    {
        var rules = new InMemoryRulesStore();
        var (placement, _) = Create(rules);

        await placement.ActivateAsync();

        var saved = Assert.Single(rules.Saves);
        var expected = PlacementTableBuilder.ColorsFor(PlacementDefaults.Locations);
        Assert.All(PlacementDefaults.Locations, l => Assert.Equal(expected[l.Id], saved.For(l.Id)!.ColorHex));
        Assert.Equal(PlacementLocationRule.FollowsPark, saved.RuleOn("toll-plaza", Today));

        await placement.ActivateAsync();
        Assert.Single(rules.Saves);
    }

    [Fact]
    public void StoredColours_DoNotShiftWhenCustomLocationsAreReordered()
    {
        PlacementLocation[] before = [new("custom-1", "Alpha"), new("custom-2", "Beta")];
        var frozen = PlacementViewModel.FreezeColors(PlacementRuleSet.Empty, before);
        PlacementLocation[] reordered = [before[1], before[0]];

        var colors = PlacementTableBuilder.ColorsFor(reordered, frozen);

        Assert.Equal(PlacementTableBuilder.ColorsFor(before)["custom-1"], colors["custom-1"]);
        Assert.Equal(PlacementTableBuilder.ColorsFor(before)["custom-2"], colors["custom-2"]);
        Assert.NotEqual(PlacementTableBuilder.ColorsFor(reordered)["custom-1"], colors["custom-1"]);
    }

    // ----- Edit locations and operating rules -----

    [Fact]
    public async Task EditLocations_ShowsEachLocationsRule()
    {
        var (placement, _) = Create(new InMemoryRulesStore());
        await placement.ActivateAsync();

        await placement.EditLocationsCommand.ExecuteAsync(null);

        Assert.True(placement.CanEditRules);
        Assert.Equal(Today, placement.RulesEffectiveFrom);
        Assert.Equal(PlacementRuleKind.FollowsPark, Editor(placement, "access-control").SelectedRule.Kind);
        Assert.Equal(PlacementRuleKind.Seasonal, Editor(placement, "waterpark-gate").SelectedRule.Kind);
        Assert.Equal("No season dates set yet", Editor(placement, "waterpark-gate").RuleSummary);
        Assert.Equal(PlacementRuleKind.Manual, Editor(placement, "admissions-one").SelectedRule.Kind);
    }

    [Fact]
    public async Task SavingARule_AppliesFromTheChosenDate_AndKeepsEarlierDates()
    {
        var rules = new InMemoryRulesStore();
        var (placement, _) = Create(rules);
        await placement.ActivateAsync();
        await placement.EditLocationsCommand.ExecuteAsync(null);

        var sales = Editor(placement, "sales");
        sales.SelectedRule = PlacementRuleOption.For(PlacementRuleKind.Weekdays);
        Assert.True(sales.IsExpanded);
        foreach (var day in sales.Weekdays)
        {
            day.IsChecked = day.Day is DayOfWeek.Saturday or DayOfWeek.Sunday;
        }

        Assert.Equal("Weekends", sales.RuleSummary);
        await placement.SaveLocationsCommand.ExecuteAsync(null);

        var saved = rules.Current.Rules;
        Assert.Equal(PlacementRuleKind.Manual, saved.RuleOn("sales", Today.AddDays(-1)).Kind);
        var rule = saved.RuleOn("sales", Today);
        Assert.Equal(PlacementRuleKind.Weekdays, rule.Kind);
        Assert.Equal([DayOfWeek.Sunday, DayOfWeek.Saturday], rule.Weekdays);
        Assert.Equal("Locations and operating rules saved.", placement.StatusMessage);
        Assert.Equal(PlacementLocationRule.FollowsPark, placement.Rules.RuleOn("toll-plaza", Today)); // untouched rules unchanged
    }

    [Fact]
    public async Task Seasons_CanBeAdded_OpenEnded_AndWeekendOnly()
    {
        var rules = new InMemoryRulesStore();
        var (placement, _) = Create(rules);
        await placement.ActivateAsync();
        await placement.EditLocationsCommand.ExecuteAsync(null);

        var waterpark = Editor(placement, "waterpark-gate");
        waterpark.AddSeasonCommand.Execute(new DateOnly(2027, 5, 22));
        waterpark.Seasons[0].IsOpenEnded = false;
        waterpark.Seasons[0].End = new DateOnly(2027, 8, 8);
        waterpark.AddSeasonCommand.Execute(null);
        Assert.Equal(new DateOnly(2027, 8, 9), waterpark.Seasons[1].Start);
        waterpark.Seasons[1].IsOpenEnded = false;
        waterpark.Seasons[1].End = new DateOnly(2027, 9, 6);
        foreach (var day in waterpark.Seasons[1].Weekdays)
        {
            day.IsChecked = day.Day is DayOfWeek.Saturday or DayOfWeek.Sunday;
        }

        Assert.Equal("2 date ranges", waterpark.RuleSummary);
        await placement.SaveLocationsCommand.ExecuteAsync(null);

        var rule = rules.Current.Rules.RuleOn("waterpark-gate", Today);
        Assert.Equal(2, rule.Seasons.Count);
        Assert.Empty(rule.Seasons[0].Weekdays); // every day
        Assert.Equal([DayOfWeek.Sunday, DayOfWeek.Saturday], rule.Seasons[1].Weekdays);
    }

    [Fact]
    public async Task InvalidSeason_BlocksSaving_AndSaysWhy()
    {
        var rules = new InMemoryRulesStore();
        var (placement, store) = Create(rules);
        await placement.ActivateAsync();
        var saves = rules.Saves.Count;
        var locationsBefore = store.Locations.ToArray();
        await placement.EditLocationsCommand.ExecuteAsync(null);

        var waterpark = Editor(placement, "waterpark-gate");
        waterpark.AddSeasonCommand.Execute(new DateOnly(2027, 5, 22));
        waterpark.Seasons[0].IsOpenEnded = false;
        waterpark.Seasons[0].End = new DateOnly(2027, 5, 1);
        await placement.SaveLocationsCommand.ExecuteAsync(null);

        Assert.True(placement.IsEditingLocations);
        Assert.True(placement.StatusIsError);
        Assert.Contains("last day is before the first day", placement.StatusMessage);
        Assert.Equal(saves, rules.Saves.Count);
        Assert.Equal(locationsBefore, store.Locations);
    }

    [Fact]
    public async Task UnreadableRulesFile_ShowsManual_LocationsStillSave_RulesUntouched()
    {
        var rules = new InMemoryRulesStore(new PlacementRulesLoadResult(PlacementRuleSet.Empty, IsReadable: false, Existed: true));
        var (placement, store) = Create(rules);

        await placement.ActivateAsync();

        Assert.False(placement.CanEditRules);
        Assert.True(placement.StatusIsError);
        Assert.Empty(rules.Saves);
        Assert.Equal(PlacementRuleKind.Manual, placement.Rules.RuleOn("toll-plaza", Today).Kind);

        await placement.EditLocationsCommand.ExecuteAsync(null);
        Editor(placement, "sales").Name = "Sales Booth";
        await placement.SaveLocationsCommand.ExecuteAsync(null);

        Assert.Contains(store.Locations, l => l.Name == "Sales Booth");
        Assert.Empty(rules.Saves);
        Assert.False(placement.StatusIsError);
    }

    [Fact]
    public async Task RulesSaveFailure_KeepsLocations_AndSaysRulesAreUnchanged()
    {
        var rules = new InMemoryRulesStore();
        var (placement, store) = Create(rules);
        await placement.ActivateAsync();
        await placement.EditLocationsCommand.ExecuteAsync(null);
        Editor(placement, "sales").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.FollowsPark);
        rules.FailSaves = true;

        await placement.SaveLocationsCommand.ExecuteAsync(null);

        Assert.NotEmpty(store.Locations);
        Assert.True(placement.StatusIsError);
        Assert.Contains("operating rules couldn't be saved", placement.StatusMessage);
        Assert.Equal(PlacementRuleKind.Manual, placement.Rules.RuleOn("sales", Today).Kind);
    }

    // ----- Effective park operation from the Calendar -----

    private static AssociateParkHoursView View(EffectiveHours effective, AssociateVerificationState verification = AssociateVerificationState.Verified) =>
        new(effective, new AssociateVerificationInfo(verification, null, null, null), effective.Status == EffectiveHoursStatus.Closed, effective.Opening, effective.Closing);

    private static readonly TimeOnly Noon = new(12, 0);
    private static readonly TimeOnly Eight = new(20, 0);

    [Fact]
    public void HoursSource_KeepsTheCalendarsOperatingState()
    {
        var open = PlacementHoursSource.From(OperationsCalendarOperatingState.Open,
            View(ParkHoursCalculator.Calculate(false, Noon, Eight, false, null, null, false, null, null)));
        Assert.Equal("12:00 PM – 8:00 PM", open.HoursText);
        Assert.Equal("11:15 AM", open.AvenueText);
        Assert.Equal("11:30 AM", open.NorthGateText);
        Assert.Empty(open.GateOverrideNotes);

        var buyout = PlacementHoursSource.From(OperationsCalendarOperatingState.PrivateBuyout,
            View(ParkHoursCalculator.Calculate(true, null, null, false, null, null, true, new TimeOnly(18, 0), new TimeOnly(23, 0))));
        Assert.True(buyout.IsPrivateBuyout);
        Assert.True(buyout.IsOperating);
        Assert.Equal("6:00 PM – 11:00 PM", buyout.HoursText);
        Assert.Equal("Park hours 6:00 PM – 11:00 PM · Private buyout", PlacementViewModel.DayHoursText(buyout));

        var buyoutNoHours = PlacementHoursSource.From(OperationsCalendarOperatingState.PrivateBuyout,
            View(ParkHoursCalculator.Calculate(true, null, null, false, null, null, true, null, null)));
        Assert.Null(buyoutNoHours.HoursText);
        Assert.Equal("Private buyout", PlacementViewModel.DayHoursText(buyoutNoHours));

        var manual = PlacementHoursSource.From(OperationsCalendarOperatingState.CustomHours,
            View(ParkHoursCalculator.Calculate(false, Noon, Eight, true, new TimeOnly(10, 0), Eight, false, null, null)));
        Assert.Equal("Park hours 10:00 AM – 8:00 PM · Manual hours", PlacementViewModel.DayHoursText(manual));

        var early = PlacementHoursSource.From(OperationsCalendarOperatingState.Open,
            View(ParkHoursCalculator.Calculate(false, Noon, Eight, false, null, null, false, null, null, northGateOverride: new TimeOnly(10, 30), avenueOverride: new TimeOnly(10, 0))));
        Assert.Equal(["Avenue opens 10:00 AM", "North Gate opens 10:30 AM"], early.GateOverrideNotes);

        var closed = PlacementHoursSource.From(OperationsCalendarOperatingState.Closed,
            View(ParkHoursCalculator.Calculate(true, null, null, false, null, null, false, null, null), AssociateVerificationState.Closed));
        Assert.True(closed.IsClosed);
        Assert.Equal("Park closed", PlacementViewModel.DayHoursText(closed));

        var unpublished = PlacementHoursSource.From(OperationsCalendarOperatingState.NotPublished,
            View(ParkHoursCalculator.Calculate(false, null, null, false, null, null, false, null, null), AssociateVerificationState.NotPublished));
        Assert.Equal(PlacementParkStatus.Unknown, unpublished.Status);
        Assert.Null(unpublished.HoursText);
        Assert.Equal("Hours not published", PlacementViewModel.DayHoursText(unpublished));
    }

    private static PlacementLocationEditorViewModel Editor(PlacementViewModel placement, string id) =>
        placement.LocationEditors.First(e => e.Id == id);
}
