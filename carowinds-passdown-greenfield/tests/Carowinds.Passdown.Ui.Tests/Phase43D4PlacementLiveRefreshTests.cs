using System.ComponentModel;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4: Placement on screen while synchronization writes its files. "Another computer" is a second store over the same file, as a
/// pass writes it; the screen is then told which fields changed, as the coordinator tells it. Saves happen only on a flush, so every order is
/// exact. Synthetic names only.
/// </summary>
public sealed class Phase43D4PlacementLiveRefreshTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private const string Guest = "guest-services";
    private const string Sales = "sales";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d4-{Guid.NewGuid():N}");

    public Phase43D4PlacementLiveRefreshTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FilePath => Path.Combine(_directory, "admissions-placement.json");

    private PlacementOpenEntries Entries { get; } = new();

    private async Task<PlacementViewModel> OpenAsync(IPlacementRulesStore? rules = null)
    {
        await new FilePlacementStore(FilePath).SaveDaysIfEmptyAsync(new Dictionary<DateOnly, PlacementDay>
        {
            [Today] = new([new PlacementAssignment(Guest, "Synthetic Rivera", "Synthetic Lopez", false), new PlacementAssignment(Sales, "Synthetic Kim", "", false)], ["Synthetic Evans", "", "", ""]),
        });
        var placement = new PlacementViewModel(
            new FilePlacementStore(FilePath), null, new Reader(), new Picker(),
            month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"))),
            () => Today,
            delay: (_, token) => Task.Delay(Timeout.Infinite, token),
            renderPng: _ => [1],
            rulesStore: rules ?? new Phase40CPlacementRulesTests.InMemoryRulesStore(null),
            openEntries: Entries);
        await placement.ActivateAsync();
        return placement;
    }

    /// <summary>What a pass does: writes the field in the file, then says which one it was.</summary>
    private async Task ArriveAsync(PlacementViewModel placement, DateOnly date, PlacementField field, string value)
    {
        var other = new FilePlacementStore(FilePath);
        var saved = (await other.LoadDayAsync(date)).Value(field);
        Assert.Empty((await other.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, saved, value)]))).Conflicts);
        placement.Receive(new PlacementSyncReceivedEventArgs([$"day/{date:yyyy-MM-dd}/x"]));
        await placement.PendingReceive;
    }

    private static PlacementRowViewModel Row(PlacementViewModel placement, string id, DateOnly? date = null) => placement.DayEditor is { } day
        ? day.Rows.Single(r => r.LocationId == id)
        : placement.WeekDays.Single(d => d.Date == (date ?? Today)).Rows.Single(r => r.LocationId == id);

    [Fact]
    public Task Day_shows_a_received_name_in_place_and_keeps_the_date_and_filter() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        placement.SetFilterCommand.Execute(PlacementDayFilter.Assigned);
        var row = Row(placement, Guest);
        await ArriveAsync(placement, Today, PlacementField.Close(Guest), "Synthetic Patel");
        Assert.Same(row, Row(placement, Guest)); // the same row, so focus and scrolling stay
        Assert.Equal("Synthetic Patel", row.Close);
        Assert.Equal((Today, PlacementDayFilter.Assigned, PlacementViewMode.Day), (placement.Date, placement.Filter, placement.Mode));
        Assert.False(placement.DayEditor!.IsDirty); // shown, not an edit of this screen
    });

    [Fact]
    public Task A_change_on_another_date_changes_nothing_on_screen() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var row = Row(placement, Guest);
        await ArriveAsync(placement, Today.AddDays(20), PlacementField.Open(Guest), "Synthetic Patel");
        Assert.Same(row, Row(placement, Guest));
        Assert.Equal("Synthetic Rivera", row.Open);
    });

    [Fact]
    public Task Week_shows_a_received_name_on_its_date() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        await ArriveAsync(placement, Today.AddDays(1), PlacementField.Open(Sales), "Synthetic Patel");
        Assert.Equal("Synthetic Patel", Row(placement, Sales, Today.AddDays(1)).Open);
        Assert.Equal(PlacementViewMode.Week, placement.Mode);
    });

    [Fact]
    public Task Overview_shows_a_received_date() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        await placement.ShowOverviewCommand.ExecuteAsync(null);
        var before = placement.Overview.Entries.Single(e => e.Date == Today.AddDays(3)).StatusText;
        await ArriveAsync(placement, Today.AddDays(3), PlacementField.Open(Guest), "Synthetic Patel");
        Assert.Equal("Not started", before);
        Assert.NotEqual(before, placement.Overview.Entries.Single(e => e.Date == Today.AddDays(3)).StatusText);
        Assert.Equal(PlacementViewMode.Overview, placement.Mode);
    });

    /// <summary>Phase 44B2: a received date counts at once, and what was chosen in Insights stays.</summary>
    [Fact]
    public Task Insights_counts_a_received_date_and_keeps_the_selection() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        await placement.ShowInsightsCommand.ExecuteAsync(null);
        var insights = placement.Insights;
        insights.ShowCommand.Execute(PlacementInsightsPage.Names);
        await ArriveAsync(placement, Today.AddDays(-2), PlacementField.Open(Guest), "Synthetic Unlisted/Synthetic Visitor");
        Assert.Equal("Names to check (2)", insights.NamesMenuText);
        insights.SelectedName = insights.Names[1];
        await ArriveAsync(placement, Today.AddDays(-1), PlacementField.Open(Guest), "Synthetic Another");
        Assert.Equal(3, insights.Names.Count);
        Assert.Equal("Synthetic Visitor", insights.SelectedName!.Name);
        Assert.Equal((PlacementViewMode.Insights, PlacementInsightsPage.Names), (placement.Mode, insights.View));
    });

    [Fact]
    public Task The_field_being_typed_in_is_shared_and_is_never_replaced() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var row = Row(placement, Guest);
        placement.BeginEntry(row, isOpen: true);
        Assert.Contains((Today, PlacementField.Open(Guest)), Entries.Current);
        Assert.True(row.HoldsSuggestions); // the open suggestion list isn't rebuilt under the user

        row.Open = "Synthetic Pa"; // typing; not saved
        var changes = new List<string?>();
        ((INotifyPropertyChanged)row).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await ArriveAsync(placement, Today, PlacementField.Close(Guest), "Synthetic Hayes"); // the other field of the same row
        await ArriveAsync(placement, Today, PlacementField.Open(Guest), "Synthetic Vance"); // the very field

        Assert.Same(row, Row(placement, Guest));
        Assert.Equal("Synthetic Pa", row.Open);
        Assert.Equal("Synthetic Hayes", row.Close);
        Assert.DoesNotContain(nameof(PlacementRowViewModel.Open), changes);
        Assert.DoesNotContain(nameof(PlacementRowViewModel.Suggestions), changes);

        // Finishing the entry asks, as any newer saved value does (Phase 43D1); nothing chooses for the user.
        row.Open = "Synthetic Patel";
        placement.EndEntry(row, isOpen: true);
        Assert.False(await placement.FlushAsync());
        Assert.True(placement.HasSaveConflict);
        Assert.Equal("Synthetic Vance", (await new FilePlacementStore(FilePath).LoadDayAsync(Today)).For(Guest)!.Open);
        Assert.Contains((Today, PlacementField.Open(Guest)), Entries.Current); // still unsaved, so still not replaced by a pass
    });

    [Fact]
    public Task A_received_value_for_an_unsaved_but_unfocused_entry_waits_too() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var breaker = placement.DayEditor!.Breakers[1];
        placement.BeginEntry(breaker, isOpen: true);
        breaker.Name = "Synthetic Ortiz";
        placement.EndEntry(breaker, isOpen: true);
        Assert.Contains((Today, PlacementField.Breaker(1)), Entries.Current); // left but not saved yet
        await ArriveAsync(placement, Today, PlacementField.Breaker(1), "Synthetic Vance");
        Assert.Equal("Synthetic Ortiz", breaker.Name);
    });

    [Fact]
    public Task A_received_location_waits_while_a_name_is_typed_and_is_laid_out_after() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var row = Row(placement, Guest);
        placement.BeginEntry(row, isOpen: false);
        row.Close = "Synthetic Lo";

        var other = new FilePlacementStore(FilePath);
        var before = await other.LoadLocationsAsync();
        Assert.Empty((await other.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, [.. before, new PlacementLocation("custom-9", "Synthetic Kiosk")]))).Conflicts);
        placement.Receive(new PlacementSyncReceivedEventArgs(["place/custom-9/name"]));
        await placement.PendingReceive;

        Assert.True(placement.IsReceivedWaiting);
        Assert.Same(row, Row(placement, Guest));
        Assert.Equal("Synthetic Lo", row.Close);
        Assert.DoesNotContain(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");

        row.Close = "Synthetic Lopez";
        placement.EndEntry(row, isOpen: false);
        Assert.True(await placement.FlushAsync());
        await placement.PendingReceive;
        Assert.False(placement.IsReceivedWaiting);
        Assert.Contains(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");
        Assert.Equal("Synthetic Lopez", Row(placement, Guest).Close);
    });

    [Fact]
    public Task Nothing_is_read_while_another_section_is_shown_and_it_is_all_read_on_return() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        Assert.True(await placement.DeactivateAsync());
        await ArriveAsync(placement, Today, PlacementField.Open(Sales), "Synthetic Patel");
        Assert.True(placement.IsReceivedWaiting);
        Assert.Equal("Synthetic Kim", Row(placement, Sales).Open);
        await placement.ActivateAsync();
        Assert.Equal("Synthetic Patel", Row(placement, Sales).Open);
    });

    [Fact]
    public Task Many_quick_arrivals_end_with_the_latest_saved_values() => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var other = new FilePlacementStore(FilePath);
        for (var i = 0; i < 8; i++)
        {
            var saved = (await other.LoadDayAsync(Today)).Value(PlacementField.Open(Sales));
            await other.ApplyEditAsync(new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open(Sales), saved, $"Synthetic {i}")]));
            placement.Receive(new PlacementSyncReceivedEventArgs([$"day/{Today:yyyy-MM-dd}/x"]));
        }

        await placement.PendingReceive;
        Assert.Equal("Synthetic 7", Row(placement, Sales).Open);
    });

    // ----- Phase 43D4A: an open editor, panel or import waits, and closing it shows what is saved now -----

    private async Task AddKioskAsync(PlacementViewModel placement)
    {
        var other = new FilePlacementStore(FilePath);
        var before = await other.LoadLocationsAsync();
        Assert.Empty((await other.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, [.. before, new PlacementLocation("custom-9", "Synthetic Kiosk")]))).Conflicts);
        placement.Receive(new PlacementSyncReceivedEventArgs(["place/custom-9/name"]));
        await placement.PendingReceive;
    }

    [Theory]
    [InlineData("locations", false)]
    [InlineData("locations", true)]
    [InlineData("range", false)]
    [InlineData("range", true)]
    [InlineData("import", false)]
    [InlineData("import", true)]
    public Task What_arrives_under_an_open_editor_waits_and_closing_it_shows_the_latest(string what, bool save) => UiThreadPump.RunAsync(async () =>
    {
        var placement = await OpenAsync();
        var row = Row(placement, Sales);
        switch (what)
        {
            case "locations":
                await placement.EditLocationsCommand.ExecuteAsync(null);
                placement.LocationEditors.Single(e => e.Id == Sales).Name = "Synthetic Sales";
                placement.LocationEditors.Single(e => e.Id == Sales).SelectedRule = PlacementRuleOption.For(PlacementRuleKind.FollowsPark);
                break;
            case "range":
                placement.StartRangeCommand.Execute(row);
                placement.RangeTo = Today.AddDays(2);
                break;
            default:
                await placement.ImportCommand.ExecuteAsync(null);
                Assert.True(placement.IsImporting);
                break;
        }

        var editors = placement.LocationEditors.ToArray();
        await AddKioskAsync(placement);
        await ArriveAsync(placement, Today, PlacementField.Close(Guest), "Synthetic Hayes");
        await ArriveAsync(placement, Today, PlacementField.Close(Guest), "Synthetic Vance"); // the latest one counts
        Assert.True(placement.IsReceivedWaiting);
        Assert.Same(row, Row(placement, Sales));
        Assert.DoesNotContain(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");
        Assert.Equal(editors, placement.LocationEditors); // nothing under the editor changed
        switch (what)
        {
            case "locations":
                Assert.Equal("Synthetic Sales", placement.LocationEditors.Single(e => e.Id == Sales).Name);
                await (save ? placement.SaveLocationsCommand : placement.CancelLocationsCommand).ExecuteAsync(null);
                break;
            case "range":
                Assert.Equal((row, Today.AddDays(2)), (placement.RangeRow, placement.RangeTo));
                await Run(save ? placement.SaveRangeCommand : placement.CancelRangeCommand);
                break;
            default:
                await Run(save ? placement.ConfirmImportCommand : placement.CancelImportCommand);
                break;
        }

        await placement.PendingReceive;
        Assert.False(placement.IsReceivedWaiting);
        Assert.Contains(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");
        Assert.Equal("Synthetic Vance", Row(placement, Guest).Close);
        Assert.Equal(("Synthetic Rivera", "Synthetic Vance"), (Row(placement, Guest).Open, (await new FilePlacementStore(FilePath).LoadDayAsync(Today)).For(Guest)!.Close));
        var names = (await new FilePlacementStore(FilePath).LoadLocationsAsync()).ToDictionary(l => l.Id, l => l.Name);
        Assert.Equal("Synthetic Kiosk", names["custom-9"]); // a save of the editor doesn't remove what it never showed
        Assert.Equal(what == "locations" && save, names[Sales] == "Synthetic Sales");

        static async Task Run(System.Windows.Input.ICommand command)
        {
            if (command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand running)
            {
                await running.ExecuteAsync(null);
            }
            else
            {
                command.Execute(null);
            }
        }
    });

    /// <summary>A pass never combines two rows while one of their entries is open (43D3A); here the user types in another shift of the row that stays.</summary>
    [Fact]
    public Task Two_locations_combined_while_a_name_is_typed_become_one_row_after_it() => UiThreadPump.RunAsync(async () =>
    {
        var store = new FilePlacementStore(FilePath);
        var placement = await OpenAsync();
        await AddKioskAsync(placement);
        await ArriveAsync(placement, Today, PlacementField.Open("custom-9"), "Synthetic Patel");
        var row = Row(placement, Guest);
        placement.BeginEntry(row, isOpen: false);
        row.Close = "Synthetic Lo";

        // What a pass writes in one step: the names are in the row that stays, and the other location is gone.
        await store.ApplyEditAsync(new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open("custom-9"), "Synthetic Patel", string.Empty), new PlacementFieldEdit(PlacementField.Close(Sales), string.Empty, "Synthetic Patel")]));
        var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(FilePath))!;
        var places = file["Locations"]!.AsArray();
        places.Remove(places.Single(p => (string?)p!["Id"] == "custom-9"));
        await File.WriteAllTextAsync(FilePath, file.ToJsonString());
        placement.Receive(new PlacementSyncReceivedEventArgs(["same/x", $"day/{Today:yyyy-MM-dd}/x"]));
        await placement.PendingReceive;
        Assert.Same(row, Row(placement, Guest));
        Assert.Equal("Synthetic Lo", row.Close);
        Assert.Contains(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");
        Assert.True(placement.IsReceivedWaiting);

        row.Close = "Synthetic Lopez";
        placement.EndEntry(row, isOpen: false);
        Assert.True(await placement.FlushAsync());
        await placement.PendingReceive;
        Assert.False(placement.IsReceivedWaiting);
        Assert.DoesNotContain(placement.DayEditor!.Rows, r => r.LocationId == "custom-9");
        Assert.Equal(("Synthetic Patel", "Synthetic Lopez"), (Row(placement, Sales).Close, Row(placement, Guest).Close));
        Assert.Equal("Synthetic Lopez", (await store.LoadDayAsync(Today)).For(Guest)!.Close);
    });

    [Fact]
    public Task While_a_newer_value_waits_for_an_answer_other_fields_still_arrive_and_both_answers_are_kept_right() => UiThreadPump.RunAsync(async () =>
    {
        foreach (var keepMine in new[] { true, false })
        {
            var mine = $"Synthetic Mine {keepMine}";
            var placement = await OpenAsync();
            var row = Row(placement, Guest);
            var saved = (await new FilePlacementStore(FilePath).LoadDayAsync(Today)).For(Guest)!.Open;
            placement.BeginEntry(row, isOpen: true);
            row.Open = mine;
            await ArriveAsync(placement, Today, PlacementField.Open(Guest), "Synthetic Theirs");
            placement.EndEntry(row, isOpen: true);
            Assert.False(await placement.FlushAsync());
            Assert.True(placement.HasSaveConflict);
            await ArriveAsync(placement, Today, PlacementField.Open(Sales), $"Synthetic {keepMine}");
            Assert.Equal($"Synthetic {keepMine}", Row(placement, Sales).Open);
            Assert.True(placement.HasSaveConflict);
            Assert.Equal(mine, Row(placement, Guest).Open);

            await (keepMine ? placement.KeepMyEntryCommand : placement.UseSavedValueCommand).ExecuteAsync(null);
            await placement.PendingReceive;
            Assert.False(placement.HasSaveConflict);
            Assert.Equal(keepMine ? mine : "Synthetic Theirs", (await new FilePlacementStore(FilePath).LoadDayAsync(Today)).For(Guest)!.Open);
            Assert.NotEqual(saved, Row(placement, Guest).Open);
            Assert.True(await placement.DeactivateAsync());
        }
    });

    private sealed class Reader : IPlacementWorkbookReader
    {
        public Task<PlacementWorkbookReadResult> ReadAsync(string path, string? sheetName, IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementWorkbookReadResult("2026", new Dictionary<DateOnly, PlacementDay> { [Today.AddDays(5)] = new([new PlacementAssignment(Sales, "Synthetic Import", "", false)], []) }, [], ["2026"]));
    }

    private sealed class Picker : IPlacementWorkbookPicker
    {
        public Task<string?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("synthetic.xlsx");
    }
}
