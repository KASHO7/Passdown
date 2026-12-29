using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40D Milestone C (owner decisions R3–R6, 2026-12-11): roster suggestions in Placement and the Admissions One rule
/// at the commit boundary, in Day, Week and copies. Synthetic names only.
/// </summary>
public sealed class Phase40DPlacementRosterTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM");
    private const string AdmissionsOne = PlacementEligibility.AdmissionsOneId;

    internal sealed class MemoryRoster(AdmissionsRoster roster) : IAdmissionsRosterStore
    {
        private AdmissionsRoster _roster = roster;

        public int Loads { get; private set; }

        public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Loads++;
            return Task.FromResult(new AdmissionsRosterLoadResult(_roster, true, true));
        }

        public Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_roster);
            _roster = result.Roster;
            return Task.FromResult(result);
        }
    }

    private static AdmissionsRoster Roster()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove)
            .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead)
            .Add("Synthetic Dale", AdmissionsRosterGroup.TeamLead);
        return roster.SetActive(roster.Find("Synthetic Dale")!.Id, false);
    }

    internal static async Task<(PlacementViewModel Placement, PlacementViewModelTests.InMemoryPlacementStore Store, AdmissionsRosterState State, MemoryRoster RosterStore)> CreateAsync(
        AdmissionsRoster? roster = null, Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null, bool withRoster = true,
        IPlacementDisplayPreferenceStore? display = null, IPlacementImageCopier? copier = null, Func<Documents.Placement.PlacementTable, byte[]>? renderPng = null)
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        seed?.Invoke(store);
        var rosterStore = new MemoryRoster(roster ?? Roster());
        var state = new AdmissionsRosterState(rosterStore);
        var placement = new PlacementViewModel(
            store, copier, null, null,
            month =>
            {
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = Open;
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: renderPng ?? (_ => [1]),
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(null),
            roster: withRoster ? state : null,
            displayStore: display);
        await placement.ActivateAsync();
        return (placement, store, state, rosterStore);
    }

    private static PlacementRowViewModel Row(PlacementViewModel placement, string id) => placement.DayEditor!.Rows.Single(r => r.LocationId == id);

    [Fact]
    public async Task TeamLeadInAdmissionsOne_IsNotSaved_ShowsWhyOnlyAfterLeavingTheField_AndHoldsTheDate()
    {
        var (placement, store, _, _) = await CreateAsync();
        var row = Row(placement, AdmissionsOne);

        row.Open = "Synthetic Kim";
        Assert.True(row.OpenIsBlocked);
        Assert.False(row.OpenShowsError); // never while typing
        Assert.Null(row.NameNote);

        row.CommitOpen();
        Assert.True(row.OpenShowsError);
        Assert.Equal("Admissions One needs Supervisor & Above: Synthetic Kim (Team Lead). Not saved.", row.NameNote);

        await placement.NextCommand.ExecuteAsync(null);
        Assert.Equal(Today, placement.Date); // held
        Assert.True(placement.StatusIsError);
        Assert.EndsWith("Correct or clear it to continue.", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(string.Empty, store.Days.GetValueOrDefault(Today)?.For(AdmissionsOne)?.Open ?? string.Empty);

        row.Open = "Synthetic Rivera";
        Assert.False(row.OpenShowsError);
        await placement.NextCommand.ExecuteAsync(null);
        Assert.Equal(Today.AddDays(1), placement.Date);
        Assert.Equal("Synthetic Rivera", store.Days[Today].For(AdmissionsOne)!.Open);
    }

    [Fact]
    public async Task OtherEditsOnTheSameDate_AreStillSaved_WhileAnAdmissionsOneEntryIsHeld()
    {
        var (placement, store, _, _) = await CreateAsync();
        Row(placement, AdmissionsOne).Close = "Synthetic Nobody";
        Row(placement, "access-control").Open = "Synthetic Kim";

        Assert.False(await placement.FlushAsync());

        var saved = store.Days[Today];
        Assert.Equal("Synthetic Kim", saved.For("access-control")!.Open);
        Assert.Equal(string.Empty, saved.For(AdmissionsOne)?.Close ?? string.Empty);
        Assert.Equal("Synthetic Nobody", Row(placement, AdmissionsOne).Close); // still on screen
    }

    [Fact]
    public async Task MultiNameEntry_NeedsEveryNameToBeSupervisor()
    {
        var (placement, store, _, _) = await CreateAsync();
        var row = Row(placement, AdmissionsOne);

        row.Open = "Synthetic Rivera/Synthetic Kim";
        Assert.False(await placement.FlushAsync());

        row.Open = "Synthetic Rivera/ synthetic patel";
        Assert.True(await placement.FlushAsync());
        Assert.Equal("Synthetic Rivera/ synthetic patel", store.Days[Today].For(AdmissionsOne)!.Open);
    }

    [Fact]
    public async Task EmptyRoster_AdmissionsOneTakesNoNewNames_AndSaysWhereToAddThem()
    {
        var (placement, _, _, _) = await CreateAsync(AdmissionsRoster.Empty);
        var row = Row(placement, AdmissionsOne);

        row.Open = "Synthetic Rivera";
        row.CommitOpen();

        Assert.Contains("Settings → Admissions Roster", row.NameNote, StringComparison.Ordinal);
        Assert.False(await placement.FlushAsync());
    }

    [Fact]
    public async Task InactiveMemberElsewhere_IsSaved_WithAQuietNote()
    {
        var (placement, store, _, _) = await CreateAsync();
        var row = Row(placement, "guest-services");

        row.Open = "Synthetic Dale";

        Assert.Equal("Inactive on the roster: Synthetic Dale", row.NameNote);
        Assert.False(row.NameNoteIsError);
        Assert.True(await placement.FlushAsync());
        Assert.Equal("Synthetic Dale", store.Days[Today].For("guest-services")!.Open);

        var breaker = placement.DayEditor!.Breakers[0];
        breaker.Name = "Synthetic Dale";
        Assert.Equal("Inactive on the roster: Synthetic Dale", breaker.NameNote);
    }

    [Fact]
    public async Task SavedEntriesThatFailTheRule_AreKept_AndFlaggedOnlyTodayAndLater()
    {
        var (placement, store, _, _) = await CreateAsync(seed: s =>
        {
            s.Days[Today] = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Kim", "", false)], ["", "", "", ""]);
            s.Days[Today.AddDays(-1)] = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Kim", "", false)], ["", "", "", ""]);
        });

        var today = Row(placement, AdmissionsOne);
        Assert.False(today.OpenIsBlocked);
        Assert.True(today.OpenShowsWarning);
        Assert.StartsWith("Saved earlier — Admissions One needs Supervisor & Above", today.NameNote, StringComparison.Ordinal);
        Assert.True(await placement.FlushAsync()); // never blocks and never rewrites

        await placement.PreviousCommand.ExecuteAsync(null);
        var past = Row(placement, AdmissionsOne);
        Assert.False(past.OpenShowsWarning);
        Assert.Null(past.NameNote);
        Assert.Equal("Synthetic Kim", store.Days[Today].For(AdmissionsOne)!.Open);
    }

    [Fact]
    public async Task Suggestions_FollowTheLocation_AndTheRosterAsItChanges()
    {
        var (placement, store, state, rosterStore) = await CreateAsync();
        var known = await store.LoadKnownNamesAsync(); // names used before (the test store's own list)

        Assert.Equal(["Synthetic Patel", "Synthetic Rivera"], Row(placement, AdmissionsOne).Suggestions);
        var elsewhere = Row(placement, "access-control").Suggestions;
        Assert.Equal(["Synthetic Kim", "Synthetic Patel", "Synthetic Rivera", .. known], elsewhere);
        Assert.DoesNotContain("Synthetic Dale", elsewhere);
        Assert.Equal(elsewhere, placement.DayEditor!.Breakers[0].Suggestions);

        await state.SaveAsync(state.Current.Add("Synthetic Brooks", AdmissionsRosterGroup.SupervisorAndAbove));
        Assert.Contains("Synthetic Brooks", Row(placement, AdmissionsOne).Suggestions);

        // Navigation never reads the roster again.
        await placement.NextCommand.ExecuteAsync(null);
        await placement.ShowWeekCommand.ExecuteAsync(null);
        Assert.Equal(1, rosterStore.Loads);
    }

    [Fact]
    public async Task WeekCells_UseTheSameRule()
    {
        var (placement, store, _, _) = await CreateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var cell = placement.WeekDays.Single(d => d.Date == Today).Rows.Single(r => r.LocationId == AdmissionsOne);
        Assert.Contains(placement.WeekRows.SelectMany(r => r.Cells), c => ReferenceEquals(c, cell)); // the grid edits the same row

        cell.Close = "Synthetic Kim";

        Assert.False(await placement.FlushAsync());
        Assert.Equal(string.Empty, store.Days.GetValueOrDefault(Today)?.For(AdmissionsOne)?.Close ?? string.Empty);
        Assert.True(cell.CloseShowsError);
    }

    [Fact]
    public async Task CopyFromPrevious_LeavesOutWhoCannotBePlaced_AndSaysSo()
    {
        var (placement, _, _, _) = await CreateAsync(seed: s =>
            s.Days[Today.AddDays(-1)] = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Rivera/Synthetic Kim", "Synthetic Patel", false)], ["Synthetic Dale", "", "", ""]));

        await placement.CopyFromPreviousCommand.ExecuteAsync(null);

        Assert.Equal("Synthetic Rivera", Row(placement, AdmissionsOne).Open);
        Assert.Equal("", placement.DayEditor!.Breakers[0].Name);
        Assert.Contains("Left out by the roster: Admissions One (Synthetic Kim is a Team Lead); Breaker / Float AM 1 (Synthetic Dale is inactive on the roster).", placement.StatusMessage, StringComparison.Ordinal);
        Assert.True(await placement.FlushAsync());
    }

    [Fact]
    public async Task CopyWeek_ReportsNamesLeftOutByTheRoster()
    {
        var monday = PlacementViewModel.MondayOf(Today);
        var (placement, store, _, _) = await CreateAsync(seed: s =>
        {
            s.Days[monday] = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Kim", "Synthetic Rivera", false)], ["", "", "", ""]);
            s.Days[monday.AddDays(1)] = new PlacementDay([new PlacementAssignment(AdmissionsOne, "Synthetic Kim", "Synthetic Rivera", false)], ["", "", "", ""]);
        });
        await placement.ShowWeekCommand.ExecuteAsync(null);

        await placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);

        Assert.Equal(new PlacementAssignment(AdmissionsOne, "", "Synthetic Rivera", false), store.Days[monday.AddDays(7)].For(AdmissionsOne));
        Assert.Contains("Left out by the roster: Admissions One on 2 dates (Synthetic Kim is a Team Lead).", placement.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutARoster_NothingIsChecked()
    {
        var (placement, store, _, _) = await CreateAsync(withRoster: false);
        Row(placement, AdmissionsOne).Open = "Synthetic Anyone";

        Assert.True(await placement.FlushAsync());
        Assert.Equal("Synthetic Anyone", store.Days[Today].For(AdmissionsOne)!.Open);
    }

    [Fact]
    public async Task TheBlockedEntry_NeverReachesThePicture()
    {
        var (placement, _, _, _) = await CreateAsync();
        Row(placement, AdmissionsOne).Open = "Synthetic Kim";

        var table = placement.DayEditor!.Table(PlacementDefaults.Locations, PlacementRuleSet.Defaults);

        Assert.DoesNotContain(table.Rows, r => r.Open.Contains("Synthetic Kim", StringComparison.Ordinal));
    }

    // ----- Milestone E: roster panel (R9) -----

    [Fact]
    public async Task RosterPanel_IsHiddenAtFirst_RemembersItsChoice_AndShowsOnlyInDayView()
    {
        var display = new PlacementViewModelTests.MemoryDisplayStore(previewVisible: true);
        var (placement, _, _, _) = await CreateAsync(display: display);
        Assert.True(placement.HasRosterPanel);
        Assert.False(placement.IsRosterPanelShown);

        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        Assert.True(placement.IsRosterPanelShown);
        Assert.Equal(new PlacementDisplayPreferences(true, true), display.Current); // the preview choice is kept

        await placement.ShowWeekCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelShown);

        var (again, _, _, _) = await CreateAsync(display: display);
        Assert.True(again.IsRosterPanelShown);
        var (noRoster, _, _, _) = await CreateAsync(withRoster: false, display: display);
        Assert.False(noRoster.HasRosterPanel);
        Assert.False(noRoster.IsRosterPanelShown);
    }

    [Fact]
    public async Task RosterPanel_FollowsTyping_ButNotAnEntryThatIsNotAllowed_AndFilters()
    {
        var (placement, _, state, _) = await CreateAsync();
        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        var panel = placement.RosterPanel;
        Assert.Equal("0 of 3 roster members placed", panel.Summary);

        Row(placement, "access-control").Open = "Synthetic Kim/Synthetic Patel";
        Assert.Equal("2 of 3 roster members placed", panel.Summary);
        Assert.Equal("Access Control (1220) · Open", panel.TeamLeads.Single().Detail);

        Row(placement, AdmissionsOne).Open = "Synthetic Kim"; // not allowed: never saved, so not counted
        Assert.Equal("Access Control (1220) · Open", panel.TeamLeads.Single().Detail);

        Row(placement, "guest-services").Open = "Synthetic Patel";
        Assert.True(panel.Supervisors.Single(m => m.Name == "Synthetic Patel").IsPlacedTwice);

        panel.SetFilterCommand.Execute(PlacementRosterPanelFilter.Unassigned);
        Assert.Equal(["Synthetic Rivera"], panel.Supervisors.Select(m => m.Name));
        Assert.False(panel.HasTeamLeads);

        await state.SaveAsync(state.Current.Add("Synthetic Evans", AdmissionsRosterGroup.TeamLead)); // roster changes reach the panel
        Assert.Equal(["Synthetic Evans"], panel.TeamLeads.Select(m => m.Name));
    }

    [Fact]
    public async Task EditRoster_SavesFirst_AndWaitsForAHeldEntry()
    {
        var (placement, store, _, _) = await CreateAsync();
        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        var requests = 0;
        placement.EditRosterRequested += (_, _) => requests++;

        Row(placement, AdmissionsOne).Open = "Synthetic Kim";
        placement.RosterPanel.EditRosterCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(0, requests);

        Row(placement, AdmissionsOne).Open = "Synthetic Rivera";
        placement.RosterPanel.EditRosterCommand.Execute(null);
        for (var i = 0; i < 20 && requests == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, requests);
        Assert.Equal("Synthetic Rivera", (await store.LoadDayAsync(Today)).For(AdmissionsOne)!.Open);
    }

    [Theory]
    [InlineData("Syn", "Syn")]
    [InlineData("Synthetic Rivera/Pat", "Pat")]
    [InlineData("Synthetic Rivera, Pa", "Pa")]
    [InlineData("Synthetic Rivera/", "")]
    public void Completion_WorksOnThePersonBeingTyped(string text, string part) =>
        Assert.Equal(part, PlacementNameCompletion.CurrentPart(text));

    [Theory]
    [InlineData("Syn", "Synthetic Patel", "Synthetic Patel")]
    [InlineData("Synthetic Rivera/Pat", "Synthetic Patel", "Synthetic Rivera/Synthetic Patel")]
    [InlineData("Synthetic Rivera, Pa", "Synthetic Patel", "Synthetic Rivera, Synthetic Patel")]
    public void Completion_KeepsTheEarlierPeople(string text, string chosen, string result)
    {
        Assert.Equal(result, PlacementNameCompletion.Complete(text, chosen));
        Assert.True(PlacementNameCompletion.Filter(text, chosen));
        Assert.False(PlacementNameCompletion.Filter("Synthetic Rivera/", chosen));
    }
}
