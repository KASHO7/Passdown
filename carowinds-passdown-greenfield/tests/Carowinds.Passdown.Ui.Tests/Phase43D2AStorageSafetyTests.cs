using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D2A (approved Phase 43C design, hazards H2 and H3): changes to the roster, locations and operating rules are as
/// narrow as assignment edits, and a file that can't be read is said so. Two screens with their own stores over the same
/// scratch files stand for two running copies of the app. Synthetic names only.
/// </summary>
public sealed class Phase43D2AStorageSafetyTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d2a-{Guid.NewGuid():N}");

    public Phase43D2AStorageSafetyTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PlacementPath => Path.Combine(_directory, "admissions-placement.json");

    private string RulesPath => Path.Combine(_directory, "admissions-placement-rules.json");

    private string RosterPath => Path.Combine(_directory, "admissions-roster.json");

    // ----- Roster -----

    private async Task<AdmissionsRosterSettingsViewModel> OpenRosterAsync()
    {
        var vm = new AdmissionsRosterSettingsViewModel(new AdmissionsRosterState(new FileAdmissionsRosterStore(RosterPath)));
        await vm.PendingLoad;
        vm.ShowInactive = true;
        return vm;
    }

    private async Task<AdmissionsRoster> StoredRosterAsync() => (await new FileAdmissionsRosterStore(RosterPath).LoadAsync()).Roster;

    private static AdmissionsRosterMemberViewModel Member(AdmissionsRosterSettingsViewModel vm, string name) =>
        vm.Supervisors.Concat(vm.TeamLeads).Single(m => m.Name == name);

    private static async Task AddAsync(AdmissionsRosterSettingsViewModel vm, string name, bool supervisor = false)
    {
        vm.NewName = name;
        vm.IsNewSupervisor = supervisor;
        await vm.AddCommand.ExecuteAsync(null);
    }

    private static async Task RenameAsync(AdmissionsRosterMemberViewModel row, string name)
    {
        row.StartRenameCommand.Execute(null);
        row.EditName = name;
        await row.SaveRenameCommand.ExecuteAsync(null);
    }

    private async Task SeedRosterAsync()
    {
        var vm = await OpenRosterAsync();
        await AddAsync(vm, "Synthetic Rivera", supervisor: true);
        await AddAsync(vm, "Synthetic Kim");
        await AddAsync(vm, "Synthetic Lopez");
    }

    [Fact]
    public Task Roster_StaleScreens_KeepEachOthersAdditions() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());

        await AddAsync(a, "Synthetic Patel");
        await AddAsync(b, "Synthetic Vance");

        var stored = await StoredRosterAsync();
        Assert.NotNull(stored.Find("Synthetic Patel"));
        Assert.NotNull(stored.Find("Synthetic Vance"));
        Assert.Equal(5, stored.Members.Count);
    });

    [Fact]
    public Task Roster_StaleScreen_RoleChange_KeepsAnotherRename() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());

        await RenameAsync(Member(a, "Synthetic Kim"), "Synthetic Kimball");
        await Member(b, "Synthetic Lopez").MoveCommand.ExecuteAsync(null);

        var stored = await StoredRosterAsync();
        Assert.NotNull(stored.Find("Synthetic Kimball"));
        Assert.True(stored.Find("Synthetic Lopez")!.IsSupervisor);
    });

    [Fact]
    public Task Roster_SamePerson_RenameAndRoleChange_BothStay() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());

        await RenameAsync(Member(a, "Synthetic Kim"), "Synthetic Kimball");
        await Member(b, "Synthetic Kim").MoveCommand.ExecuteAsync(null);

        Assert.True((await StoredRosterAsync()).Find("Synthetic Kimball")?.IsSupervisor);
    });

    [Fact]
    public Task Roster_StaleScreen_Deactivation_DoesNotReactivateAnother() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());

        await Member(a, "Synthetic Kim").ToggleActiveCommand.ExecuteAsync(null);
        await Member(b, "Synthetic Lopez").ToggleActiveCommand.ExecuteAsync(null);

        var stored = await StoredRosterAsync();
        Assert.False(stored.Find("Synthetic Kim")!.IsActive);
        Assert.False(stored.Find("Synthetic Lopez")!.IsActive);
        Assert.True(stored.Find("Synthetic Rivera")!.IsActive);
    });

    /// <summary>One screen: the second click lands before the first save has finished.</summary>
    [Fact]
    public Task Roster_TwoQuickChangesOnOneScreen_BothStay() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var vm = await OpenRosterAsync();

        var first = Member(vm, "Synthetic Kim").ToggleActiveCommand.ExecuteAsync(null);
        var second = Member(vm, "Synthetic Lopez").MoveCommand.ExecuteAsync(null);
        await Task.WhenAll(first, second);

        var stored = await StoredRosterAsync();
        Assert.False(stored.Find("Synthetic Kim")!.IsActive);
        Assert.True(stored.Find("Synthetic Lopez")!.IsSupervisor);
    });

    [Fact]
    public Task Roster_SameNameChangedTwice_IsNotOverwritten_AndSaysSo() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());

        await RenameAsync(Member(a, "Synthetic Kim"), "Synthetic Kimball");
        await RenameAsync(Member(b, "Synthetic Kim"), "Synthetic Kimura");

        var stored = await StoredRosterAsync();
        Assert.NotNull(stored.Find("Synthetic Kimball"));
        Assert.Null(stored.Find("Synthetic Kimura"));
        Assert.True(b.MessageIsError);
        Assert.Contains("Synthetic Kimball", b.Message, StringComparison.Ordinal);
        Assert.Contains("Synthetic Kimura", b.Message, StringComparison.Ordinal); // what was typed isn't lost without a word
        Assert.NotNull(Member(b, "Synthetic Kimball")); // the screen now shows what is saved
    });

    [Fact]
    public Task Roster_Bulk_IsAllOrNothing_WhenANameWasAddedMeanwhile() => UiThreadPump.RunAsync(async () =>
    {
        await SeedRosterAsync();
        var (a, b) = (await OpenRosterAsync(), await OpenRosterAsync());
        b.OpenBulkCommand.Execute(null);
        b.BulkText = "Synthetic Patel\nSynthetic Vance";
        b.PreviewBulkCommand.Execute(null);

        await AddAsync(a, "Synthetic Patel", supervisor: true);
        await b.SaveBulkCommand.ExecuteAsync(null);

        var stored = await StoredRosterAsync();
        Assert.True(stored.Find("Synthetic Patel")!.IsSupervisor);
        Assert.Null(stored.Find("Synthetic Vance"));
        Assert.True(b.MessageIsError);
        Assert.True(b.IsBulkOpen);
        Assert.Equal("Synthetic Patel\nSynthetic Vance", b.BulkText);
    });

    /// <summary>A repeated name is not shown, as before, but an unrelated change must not delete that person from the file.</summary>
    [Fact]
    public Task Roster_UnrelatedChange_KeepsEntriesTheListCannotShow() => UiThreadPump.RunAsync(async () =>
    {
        await File.WriteAllTextAsync(RosterPath, """
            { "Version": 1, "Members": [
              { "Id": "a", "DisplayName": "Synthetic Rivera", "Group": "SupervisorAndAbove", "IsActive": true },
              { "Id": "b", "DisplayName": "synthetic rivera", "Group": "TeamLead", "IsActive": true }
            ] }
            """);
        var vm = await OpenRosterAsync();

        await AddAsync(vm, "Synthetic Patel");

        Assert.NotNull((await StoredRosterAsync()).Find("Synthetic Patel"));
        Assert.Contains("\"Id\": \"b\"", await File.ReadAllTextAsync(RosterPath), StringComparison.Ordinal);
    });

    // ----- Locations and rules -----

    private async Task<PlacementViewModel> OpenAsync()
    {
        var placement = new PlacementViewModel(
            new FilePlacementStore(PlacementPath), null, null, null,
            month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"))),
            () => Today,
            delay: (_, token) => Task.Delay(Timeout.Infinite, token),
            renderPng: _ => [1],
            rulesStore: new FilePlacementRulesStore(RulesPath));
        await placement.ActivateAsync();
        return placement;
    }

    private async Task<PlacementViewModel> OpenLocationsAsync()
    {
        var placement = await OpenAsync();
        await placement.EditLocationsCommand.ExecuteAsync(null);
        return placement;
    }

    private static PlacementLocationEditorViewModel Location(PlacementViewModel placement, string id) => placement.LocationEditors.Single(e => e.Id == id);

    private Task<IReadOnlyList<PlacementLocation>> StoredLocationsAsync() => new FilePlacementStore(PlacementPath).LoadLocationsAsync();

    private async Task<PlacementRuleSet> StoredRulesAsync() => (await new FilePlacementRulesStore(RulesPath).LoadAsync()).Rules;

    [Fact]
    public Task Locations_StaleScreen_KeepsAnotherRenameAndAddition() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());

        Location(a, "sales").Name = "Synthetic Sales";
        a.AddLocationCommand.Execute(null);
        a.LocationEditors[^1].Name = "Synthetic Gate";
        await a.SaveLocationsCommand.ExecuteAsync(null);
        Location(b, "training").IsHidden = true;
        await b.SaveLocationsCommand.ExecuteAsync(null);

        var stored = await StoredLocationsAsync();
        Assert.Equal("Synthetic Sales", stored.Single(l => l.Id == "sales").Name);
        Assert.True(stored.Single(l => l.Id == "training").IsHidden);
        Assert.Contains(stored, l => l.Name == "Synthetic Gate");
    });

    [Fact]
    public Task Locations_AddedOnTwoScreens_GetDifferentIds_AndKeepTheirOwnNames() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());
        foreach (var (screen, name) in new[] { (a, "Synthetic Gate"), (b, "Synthetic Booth") })
        {
            screen.AddLocationCommand.Execute(null);
            screen.LocationEditors[^1].Name = name;
            await screen.SaveLocationsCommand.ExecuteAsync(null);
        }

        var added = (await StoredLocationsAsync()).Where(l => l.Name is "Synthetic Gate" or "Synthetic Booth").ToArray();
        Assert.Equal(2, added.Length);
        Assert.Equal(2, added.Select(l => l.Id).Distinct().Count());
    });

    [Fact]
    public Task Locations_Reordering_KeepsALocationAddedMeanwhile() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());
        a.AddLocationCommand.Execute(null);
        a.LocationEditors[^1].Name = "Synthetic Gate";
        await a.SaveLocationsCommand.ExecuteAsync(null);

        b.MoveLocationUpCommand.Execute(Location(b, "sales"));
        await b.SaveLocationsCommand.ExecuteAsync(null);

        var stored = await StoredLocationsAsync();
        Assert.Contains(stored, l => l.Name == "Synthetic Gate");
        var ids = stored.Select(l => l.Id).ToList();
        Assert.True(ids.IndexOf("sales") < ids.IndexOf("toll-plaza"));
    });

    [Fact]
    public Task Locations_SameNameChangedTwice_AsksBeforeReplacing() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());
        Location(a, "sales").Name = "Synthetic One";
        await a.SaveLocationsCommand.ExecuteAsync(null);

        Location(b, "sales").Name = "Synthetic Two";
        await b.SaveLocationsCommand.ExecuteAsync(null);

        Assert.Equal("Synthetic One", (await StoredLocationsAsync()).Single(l => l.Id == "sales").Name);
        Assert.True(b.IsEditingLocations);
        Assert.True(b.StatusIsError);
        Assert.Contains("Synthetic One", b.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Synthetic Two", Location(b, "sales").Name);

        await b.SaveLocationsCommand.ExecuteAsync(null); // having been told, the user saves again
        Assert.Equal("Synthetic Two", (await StoredLocationsAsync()).Single(l => l.Id == "sales").Name);
        Assert.False(b.IsEditingLocations);
    });

    [Fact]
    public Task Rules_StaleScreen_KeepsAnotherLocationsRule() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());

        Location(a, "sales").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.ClosedUntilReopened);
        await a.SaveLocationsCommand.ExecuteAsync(null);
        Location(b, "training").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.FollowsPark);
        await b.SaveLocationsCommand.ExecuteAsync(null);

        var stored = await StoredRulesAsync();
        Assert.Equal(PlacementRuleKind.ClosedUntilReopened, stored.RuleOn("sales", Today).Kind);
        Assert.Equal(PlacementRuleKind.FollowsPark, stored.RuleOn("training", Today).Kind);
    });

    [Fact]
    public Task Rules_SameRuleChangedTwice_AsksBeforeReplacing() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenLocationsAsync(), await OpenLocationsAsync());
        Location(a, "sales").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.ClosedUntilReopened);
        await a.SaveLocationsCommand.ExecuteAsync(null);

        Location(b, "sales").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.FollowsPark);
        await b.SaveLocationsCommand.ExecuteAsync(null);

        Assert.Equal(PlacementRuleKind.ClosedUntilReopened, (await StoredRulesAsync()).RuleOn("sales", Today).Kind);
        Assert.True(b.IsEditingLocations);
        Assert.True(b.StatusIsError);

        await b.SaveLocationsCommand.ExecuteAsync(null);
        Assert.Equal(PlacementRuleKind.FollowsPark, (await StoredRulesAsync()).RuleOn("sales", Today).Kind);
    });

    [Fact]
    public Task DateChoices_OnTwoStaleScreens_BothStay() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (await OpenAsync(), await OpenAsync());

        await a.OpenForDateCommand.ExecuteAsync(a.DayEditor!.Rows.Single(r => r.LocationId == "sales"));
        await b.OpenForDateCommand.ExecuteAsync(b.DayEditor!.Rows.Single(r => r.LocationId == "training"));

        var stored = await StoredRulesAsync();
        Assert.Equal(["sales", "training"], stored.Exceptions.Select(e => e.LocationId).Order());
        Assert.Equal(2, stored.Exceptions.Select(e => e.Id).Distinct().Count());
    });

    // ----- Strict reading -----

    [Fact]
    public Task NewerPlacementFile_IsNotShownAsEmpty_OrReplaced() => UiThreadPump.RunAsync(async () =>
    {
        const string newer = """{ "Version": 2, "Dates": {}, "SomethingNew": "Synthetic" }""";
        await File.WriteAllTextAsync(PlacementPath, newer);

        var placement = await OpenAsync();
        Assert.True(placement.StatusIsError);
        placement.DayEditor!.Rows[1].Open = "Synthetic Rivera";
        Assert.False(await placement.FlushAsync());

        Assert.Equal(newer, await File.ReadAllTextAsync(PlacementPath));
    });

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "Version": 1, "Dates": { "2026-12-10": { "Assignments": [ { "LocationId": "sales", "Op""")]
    [InlineData("")]
    public Task UnreadablePlacementFile_IsSaidSo_NotShownAsAnEmptyDay(string content) => UiThreadPump.RunAsync(async () =>
    {
        await File.WriteAllTextAsync(PlacementPath, content);

        var placement = await OpenAsync();

        Assert.True(placement.StatusIsError);
        Assert.Contains("couldn't be read", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(content, await File.ReadAllTextAsync(PlacementPath));
    });
}
