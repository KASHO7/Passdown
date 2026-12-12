using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Placement;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40C Milestone D (spec §24A.11, §24A.13): the Day view — default view, each location's status and reason,
/// conflicts, date and range choices, filters, factual summary, the remembered picture preview and "Edit hours in
/// Passdown…". Synthetic names only.
/// </summary>
public sealed class Phase40CDayViewTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM");

    private sealed record Harness(
        PlacementViewModel Placement,
        PlacementViewModelTests.InMemoryPlacementStore Store,
        Phase40CPlacementRulesTests.InMemoryRulesStore Rules,
        PlacementViewModelTests.MemoryDisplayStore Display,
        List<PlacementTable> Rendered);

    private static async Task<Harness> ActivatedAsync(PlacementParkDay park, PlacementDay? today = null, bool previewVisible = false, PlacementRulesLoadResult? rules = null)
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        if (today is not null)
        {
            store.Days[Today] = today;
        }

        var rulesStore = new Phase40CPlacementRulesTests.InMemoryRulesStore(rules);
        var display = new PlacementViewModelTests.MemoryDisplayStore(previewVisible);
        var rendered = new List<PlacementTable>();
        var placement = new PlacementViewModel(
            store, null, null, null,
            month =>
            {
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = park;
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: table =>
            {
                rendered.Add(table);
                return [1];
            },
            rulesStore: rulesStore,
            displayStore: display,
            now: () => Now);
        await placement.ActivateAsync();
        await placement.PendingPreview;
        return new Harness(placement, store, rulesStore, display, rendered);
    }

    private static PlacementRowViewModel Row(Harness h, string id) => h.Placement.DayEditor!.Rows.Single(r => r.LocationId == id);

    private static PlacementDay Names(params (string Id, string Open, string Close)[] rows) =>
        new(rows.Select(r => new PlacementAssignment(r.Id, r.Open, r.Close, false)).ToArray(), ["", "", "", ""]);

    // ----- Status column -----

    [Fact]
    public async Task ParkClosed_ClosesFollowingLocations_AndBlocksNewNames_ButManualLocationsStayEditable()
    {
        var h = await ActivatedAsync(Closed);

        Assert.True(h.Placement.IsDayEditing);
        var toll = Row(h, "toll-plaza");
        Assert.Equal("Closed — park closed", toll.StatusText);
        Assert.False(toll.IsEditable);
        Assert.Equal(PlacementDayFilter.Closed, toll.Category);

        var admissions = Row(h, "admissions-one");
        Assert.Equal("—", admissions.StatusText);
        Assert.Equal("Admissions One: no automatic status", admissions.StatusAutomationName);
        Assert.True(admissions.IsEditable);
    }

    [Fact]
    public async Task OpenPark_ShowsOpenByRule_AndAssigned_WithoutCountingEmptyAsMissing()
    {
        var h = await ActivatedAsync(Open, Names(("toll-plaza", "Synthetic Brooks", "Synthetic Young"), ("admissions-one", "Synthetic Rivera", "")));

        Assert.Equal("Assigned", Row(h, "toll-plaza").StatusText);
        Assert.Equal("Open with the park", Row(h, "access-control").StatusText);
        Assert.Equal("Assigned", Row(h, "admissions-one").StatusText);
        Assert.Equal("2 assigned · 2 open by rule", h.Placement.DaySummaryText); // Access Control, Guest Services
        Assert.DoesNotContain("fill", h.Placement.DaySummaryText!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NamesOnAnAutomaticallyClosedLocation_AreAConflict_NeverRemovedSilently_AndCanBeCleared()
    {
        var h = await ActivatedAsync(Closed, Names(("toll-plaza", "Synthetic Brooks", "")));

        var toll = Row(h, "toll-plaza");
        Assert.True(toll.IsConflict);
        Assert.True(toll.IsEditable);
        Assert.Equal("Has names, but closed — park closed", toll.StatusText);
        Assert.Equal("Synthetic Brooks", toll.Open);

        h.Placement.ClearNamesCommand.Execute(toll);
        await h.Placement.FlushAsync();

        Assert.False(toll.IsConflict);
        Assert.False(toll.IsEditable);
        Assert.True(h.Store.Days.GetValueOrDefault(Today)?.For("toll-plaza")?.IsEmpty ?? true);
    }

    // ----- Date and range choices -----

    [Fact]
    public async Task OpenForThisDate_AddsASavedException_ThenFollowItsRule_RemovesIt()
    {
        var h = await ActivatedAsync(Closed);
        var toll = Row(h, "toll-plaza");

        await h.Placement.OpenForDateCommand.ExecuteAsync(toll);

        var exception = Assert.Single(h.Rules.Current.Rules.Exceptions);
        Assert.Equal(("toll-plaza", Today, Today, PlacementExceptionState.Open), (exception.LocationId, exception.From, exception.To, exception.State));
        Assert.Equal(Now, exception.CreatedAt);
        Assert.True(toll.IsEditable);
        Assert.True(toll.HasDateChoice);
        Assert.Equal("Open for this date (exception)", toll.StatusText);

        await h.Placement.FollowRuleForDateCommand.ExecuteAsync(toll);

        Assert.Empty(h.Rules.Current.Rules.Exceptions);
        Assert.Equal("Closed — park closed", toll.StatusText);
    }

    [Fact]
    public async Task OpenForThisDate_WhenTheRuleAlreadyOpensIt_AddsNoException()
    {
        var h = await ActivatedAsync(Open);
        var saves = h.Rules.Saves.Count;

        await h.Placement.OpenForDateCommand.ExecuteAsync(Row(h, "toll-plaza"));

        Assert.Empty(h.Rules.Current.Rules.Exceptions);
        Assert.Equal(saves, h.Rules.Saves.Count);
    }

    [Fact]
    public async Task ClosedForThisDate_IsTheDatesOwnClosedChoice_SavedWithThePlacement()
    {
        var h = await ActivatedAsync(Open);
        var guest = Row(h, "guest-services");

        await h.Placement.CloseForDateCommand.ExecuteAsync(guest);
        await h.Placement.FlushAsync();

        Assert.True(h.Store.Days[Today].For("guest-services")!.IsClosed);
        Assert.Empty(h.Rules.Current.Rules.Exceptions);
        Assert.Equal("Closed for this date", guest.StatusText);
        Assert.False(guest.IsEditable);
    }

    [Fact]
    public async Task DateRange_IsSavedAsOneRange_DecidesTheStatus_AndCanBeRemoved()
    {
        var h = await ActivatedAsync(Open);
        var guest = Row(h, "guest-services");

        h.Placement.StartRangeCommand.Execute(guest);
        Assert.True(h.Placement.IsEditingRange);
        Assert.Equal("Guest Services (1230): status for a date range", h.Placement.RangeTitle);
        h.Placement.RangeFrom = Today.AddDays(-2);
        h.Placement.RangeTo = Today.AddDays(5);
        h.Placement.RangeState = PlacementExceptionStateOption.All.Single(o => o.State == PlacementExceptionState.Closed);
        await h.Placement.SaveRangeCommand.ExecuteAsync(null);

        var range = Assert.Single(h.Rules.Current.Rules.Exceptions);
        Assert.Equal((Today.AddDays(-2), Today.AddDays(5)), (range.From, range.To));
        Assert.False(h.Placement.IsEditingRange);
        Assert.Equal("Closed Dec 8 – Dec 15 (exception)", guest.StatusText);
        Assert.Equal("Guest Services (1230): closed Dec 8 – Dec 15, 2026.", h.Placement.StatusMessage);

        h.Placement.StartRangeCommand.Execute(guest);
        var item = Assert.Single(h.Placement.RangeExceptions);
        Assert.Equal("Closed Dec 8 – Dec 15, 2026", item.Text);
        await h.Placement.RemoveExceptionCommand.ExecuteAsync(item);

        Assert.Empty(h.Rules.Current.Rules.Exceptions);
        Assert.Equal("Open with the park", guest.StatusText);
    }

    [Fact]
    public async Task DateRange_EndingBeforeItStarts_CannotBeSaved()
    {
        var h = await ActivatedAsync(Open);
        h.Placement.StartRangeCommand.Execute(Row(h, "guest-services"));
        h.Placement.RangeTo = Today.AddDays(-1);

        Assert.Equal("The last day is before the first day.", h.Placement.RangeError);
        await h.Placement.SaveRangeCommand.ExecuteAsync(null);

        Assert.Empty(h.Rules.Current.Rules.Exceptions);
        Assert.True(h.Placement.IsEditingRange);
    }

    [Fact]
    public async Task UnreadableRulesFile_RefusesDateChoices_AndSaysWhy()
    {
        var h = await ActivatedAsync(Closed, rules: new PlacementRulesLoadResult(PlacementRuleSet.Empty, IsReadable: false, Existed: true));
        var toll = Row(h, "toll-plaza");

        await h.Placement.OpenForDateCommand.ExecuteAsync(toll);

        Assert.True(h.Placement.StatusIsError);
        Assert.Contains("couldn't be read", h.Placement.StatusMessage);
        Assert.Equal("—", toll.StatusText); // every location shows as manual
    }

    // ----- Filters -----

    [Fact]
    public async Task Filters_ShowAssignedUnassignedOrClosed_AndARowStaysWhileItIsBeingEdited()
    {
        var h = await ActivatedAsync(Closed, Names(("admissions-one", "Synthetic Rivera", "Synthetic Lopez")));

        h.Placement.SetFilterCommand.Execute(PlacementDayFilter.Assigned);
        Assert.Equal(["admissions-one"], h.Placement.DayEditor!.Rows.Where(r => r.IsShown).Select(r => r.LocationId));

        h.Placement.SetFilterCommand.Execute(PlacementDayFilter.Closed);
        Assert.Contains(h.Placement.DayEditor.Rows, r => r.IsShown && r.LocationId == "toll-plaza");
        Assert.DoesNotContain(h.Placement.DayEditor.Rows, r => r.IsShown && r.LocationId == "admissions-one");

        h.Placement.SetFilterCommand.Execute(PlacementDayFilter.Unassigned);
        var south = Row(h, "south-gate");
        Assert.True(south.IsShown);
        south.Open = "Synthetic Foster"; // now assigned — still shown until the filter changes
        Assert.True(south.IsShown);

        h.Placement.SetFilterCommand.Execute(PlacementDayFilter.Unassigned);
        Assert.False(south.IsShown);

        h.Placement.SetFilterCommand.Execute(PlacementDayFilter.All);
        Assert.All(h.Placement.DayEditor.Rows, r => Assert.True(r.IsShown));
        Assert.False(h.Placement.HasNoFilteredRows);
    }

    // ----- Picture preview -----

    [Fact]
    public async Task Preview_IsHiddenByDefault_NotDrawn_AndShowingItIsRemembered()
    {
        var h = await ActivatedAsync(Open, Names(("admissions-one", "Synthetic Rivera", "Synthetic Lopez")));

        Assert.False(h.Placement.IsPreviewVisible);
        Assert.Null(h.Placement.PreviewPng);
        Assert.Empty(h.Rendered);

        await h.Placement.TogglePreviewCommand.ExecuteAsync(null);
        await h.Placement.PendingPreview;

        Assert.True(h.Placement.IsPreviewVisible);
        Assert.True(h.Placement.IsDayPreviewShown);
        Assert.NotNull(h.Placement.PreviewPng);
        Assert.True(h.Display.Current.IsPreviewVisible);
        Assert.Equal("Hide picture preview", h.Placement.PreviewToggleText);
    }

    [Fact]
    public async Task Preview_ShownLastTime_IsShownAgain()
    {
        var h = await ActivatedAsync(Open, Names(("admissions-one", "Synthetic Rivera", "")), previewVisible: true);

        Assert.True(h.Placement.IsPreviewVisible);
        Assert.NotNull(h.Placement.PreviewPng);
    }

    // ----- Edit hours in Passdown (D5) -----

    [Fact]
    public async Task EditHoursInPassdown_SavesFirst_ThenOpensPassdownOnThatDate()
    {
        var h = await ActivatedAsync(Open);
        await h.Placement.NextCommand.ExecuteAsync(null);
        var main = PlacementViewModelTests.CreateMain(h.Placement);
        main.ShowPlacementSectionCommand.Execute(null);
        await main.PendingPlacementTransition;
        Row(h, "admissions-one").Open = "Synthetic Rivera";

        await h.Placement.EditHoursInPassdownCommand.ExecuteAsync(null);

        Assert.Equal("Synthetic Rivera", h.Store.Days[Today.AddDays(1)].For("admissions-one")!.Open);
        Assert.Equal(AppSection.AssociatePassdown, main.SelectedSection);
        Assert.Equal(Today.AddDays(1), main.Associate.SelectedDate);
        Assert.Equal(AssociateSection.Overview, main.Associate.SelectedSection);
    }
}
