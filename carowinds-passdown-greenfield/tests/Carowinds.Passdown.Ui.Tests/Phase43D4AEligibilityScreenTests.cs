using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4A (owner decision 4, 2026-12-20): every way an Admissions One entry is made on screen, over the real files, when the roster or
/// an open roster conflict changed after the screen read it. Synthetic names; saves happen only on a flush.
/// </summary>
public sealed class Phase43D4AEligibilityScreenTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private const string One = PlacementEligibility.AdmissionsOneId;
    private const string Kim = "Synthetic Kim";
    private const string Lee = "Synthetic Lee";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d4a-{Guid.NewGuid():N}");
    private readonly FilePlacementStore _store;
    private readonly FileAdmissionsRosterStore _rosterStore;

    public Phase43D4AEligibilityScreenTests()
    {
        Directory.CreateDirectory(_directory);
        _rosterStore = new FileAdmissionsRosterStore(Path.Combine(_directory, "admissions-roster.json"), records: new PlacementSyncRecordReader(StateDirectory));
        _store = new FilePlacementStore(Path.Combine(_directory, "admissions-placement.json"), roster: _rosterStore);
        _rosterStore.ApplyEditAsync(AdmissionsRosterEdit.Between(
            AdmissionsRoster.Empty,
            AdmissionsRoster.Empty.Add(Kim, AdmissionsRosterGroup.SupervisorAndAbove, () => "kim").Add(Lee, AdmissionsRosterGroup.SupervisorAndAbove, () => "lee"))).GetAwaiter().GetResult();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string StateDirectory => Path.Combine(_directory, "placement-sync-state");

    private async Task<(PlacementViewModel Placement, AdmissionsRosterState Roster)> OpenAsync(
        IReadOnlyDictionary<DateOnly, PlacementDay>? import = null, IPlacementRecoveryStore? recovery = null)
    {
        var roster = new AdmissionsRosterState(_rosterStore);
        var placement = new PlacementViewModel(
            _store, null, import is null ? null : new Reader(import), import is null ? null : new Picker(),
            month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"))),
            () => Today,
            delay: (_, token) => Task.Delay(Timeout.Infinite, token),
            renderPng: _ => [1],
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(null),
            roster: roster,
            recovery: recovery);
        await placement.ActivateAsync();
        return (placement, roster);
    }

    /// <summary>Synchronization received a contradictory role for Synthetic Kim; the screen wasn't told yet.</summary>
    private void Contradict() => OpenRosterConflict.Write(StateDirectory, OpenRosterConflict.Role(new AdmissionsRosterMember("kim", Kim, AdmissionsRosterGroup.SupervisorAndAbove, true)));

    private async Task<PlacementDay> SavedAsync(DateOnly? date = null) => await _store.LoadDayAsync(date ?? Today);

    private static PlacementRowViewModel Row(PlacementViewModel placement, DateOnly? date = null) => (placement.DayEditor ?? placement.WeekDays.Single(d => d.Date == (date ?? Today))).Rows.Single(r => r.LocationId == One);

    [Theory]
    [InlineData(PlacementViewMode.Day)]
    [InlineData(PlacementViewMode.Week)]
    public Task A_conflict_received_after_the_name_was_picked_is_refused_at_the_save_and_the_entry_stays(PlacementViewMode mode) => UiThreadPump.RunAsync(async () =>
    {
        await _store.ApplyEditAsync(new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open(One), "", Lee)]));
        var (placement, _) = await OpenAsync();
        if (mode == PlacementViewMode.Week)
        {
            await placement.ShowWeekCommand.ExecuteAsync(null);
        }

        var row = Row(placement);
        Assert.Contains(Kim, row.Suggestions);
        row.Open = Kim; // picked with the mouse or the keyboard, or typed: the same entry
        Row(placement).Close = Lee;
        Contradict();
        Assert.False(row.OpenIsBlocked); // the screen doesn't know

        Assert.False(await placement.FlushAsync()); // the date and view stay until the entry is corrected or cleared
        Assert.Equal((Lee, Lee), ((await SavedAsync()).Value(PlacementField.Open(One)), (await SavedAsync()).Value(PlacementField.Close(One))));
        Assert.Equal(Kim, row.Open);
        Assert.True(row.OpenShowsError);
        Assert.Contains("Synthetic Kim's eligibility for Admissions One is unresolved. Review the roster conflict before assigning them.", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Not saved.", row.NameNote, StringComparison.Ordinal);
        Assert.DoesNotContain(Kim, row.Suggestions);

        row.Open = string.Empty; // an explicit clear is always possible
        Assert.True(await placement.FlushAsync());
        Assert.Equal(string.Empty, (await SavedAsync()).Value(PlacementField.Open(One)));
    });

    [Fact]
    public Task While_the_list_is_open_a_received_conflict_changes_neither_the_text_nor_the_list() => UiThreadPump.RunAsync(async () =>
    {
        var (placement, roster) = await OpenAsync();
        var row = Row(placement);
        placement.BeginEntry(row, isOpen: true);
        row.Open = "Synthetic K";
        var changes = new List<string?>();
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Contradict();
        await roster.ReloadAsync(); // as after a pass
        Assert.DoesNotContain(nameof(PlacementRowViewModel.Suggestions), changes);
        Assert.Equal("Synthetic K", row.Open);

        row.Open = Kim; // picked from the list that was open
        placement.EndEntry(row, isOpen: true);
        Assert.True(row.OpenIsBlocked);
        Assert.False(await placement.FlushAsync());
        Assert.True((await SavedAsync()).IsEmpty);
    });

    [Fact]
    public Task A_changed_role_is_noticed_when_only_the_pause_saves_and_nothing_else_is_asked() => UiThreadPump.RunAsync(async () =>
    {
        var (placement, roster) = await OpenAsync();
        Row(placement).Open = Kim;
        await new FileAdmissionsRosterStore(_rosterStore.FilePath).ApplyEditAsync(AdmissionsRosterEdit.Between(roster.Current, roster.Current.Move("kim", AdmissionsRosterGroup.TeamLead)));
        await placement.FlushAsync();
        Assert.Contains("Admissions One needs Supervisor & Above: Synthetic Kim (Team Lead).", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(AdmissionsRosterGroup.TeamLead, roster.Current.Find(Kim)!.Group); // the screen has the newer roster now
        Assert.True((await SavedAsync()).IsEmpty);
    });

    [Fact]
    public Task An_entry_saved_before_stays_and_is_only_noted() => UiThreadPump.RunAsync(async () =>
    {
        await _store.ApplyEditAsync(new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open(One), "", Kim)]));
        Contradict();
        var (placement, _) = await OpenAsync();
        var row = Row(placement);
        Assert.False(row.OpenIsBlocked);
        Assert.StartsWith("Saved earlier — Synthetic Kim's eligibility", row.NameNote, StringComparison.Ordinal);
        Assert.True(await placement.FlushAsync());
        Assert.Equal(Kim, (await SavedAsync()).Value(PlacementField.Open(One)));
    });

    [Fact]
    public Task Copy_from_previous_saves_the_rest_when_a_name_was_refused_meanwhile() => UiThreadPump.RunAsync(async () =>
    {
        await _store.ApplyEditAsync(new PlacementDayEdit(Today.AddDays(-1),
            [new PlacementFieldEdit(PlacementField.Open(One), "", Kim), new PlacementFieldEdit(PlacementField.Close(One), "", Lee), new PlacementFieldEdit(PlacementField.Open("sales"), "", Kim)]));
        var (placement, _) = await OpenAsync();
        await placement.CopyFromPreviousCommand.ExecuteAsync(null);
        Contradict();
        Assert.False(await placement.FlushAsync());
        var saved = await SavedAsync();
        Assert.Equal((string.Empty, Lee, Kim), (saved.Value(PlacementField.Open(One)), saved.Value(PlacementField.Close(One)), saved.Value(PlacementField.Open("sales"))));
        Assert.Equal(Kim, Row(placement).Open); // what was copied stays on screen with the reason
        Assert.True(Row(placement).OpenShowsError);
    });

    [Fact]
    public Task Copy_from_previous_and_copy_week_leave_out_who_is_unresolved_and_say_so() => UiThreadPump.RunAsync(async () =>
    {
        await _store.ApplyEditAsync(new PlacementDayEdit(Today.AddDays(-1), [new PlacementFieldEdit(PlacementField.Open(One), "", Kim), new PlacementFieldEdit(PlacementField.Close(One), "", Lee)]));
        Contradict();
        var (placement, _) = await OpenAsync();
        await placement.CopyFromPreviousCommand.ExecuteAsync(null);
        Assert.Contains("Left out by the roster: Admissions One (Synthetic Kim's eligibility is unresolved).", placement.StatusMessage, StringComparison.Ordinal);
        await placement.ShowWeekCommand.ExecuteAsync(null);
        await placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);
        Assert.Contains("Synthetic Kim's eligibility is unresolved", placement.StatusMessage, StringComparison.Ordinal);
        var copied = await SavedAsync(Today.AddDays(6));
        Assert.Equal((string.Empty, Lee), (copied.Value(PlacementField.Open(One)), copied.Value(PlacementField.Close(One))));
    });

    [Fact]
    public Task Copy_week_is_checked_again_when_it_is_saved() => UiThreadPump.RunAsync(async () =>
    {
        await _store.ApplyEditAsync(new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open(One), "", Kim), new PlacementFieldEdit(PlacementField.Close(One), "", Lee)]));
        await _store.ApplyEditAsync(new PlacementDayEdit(Today.AddDays(1), [new PlacementFieldEdit(PlacementField.Open(One), "", Kim)]));
        var (placement, roster) = await OpenAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        Contradict();
        await placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);
        Assert.Equal("Copied 1 date into the week of December 14. Left out by the roster: Admissions One on 2 dates (Synthetic Kim's eligibility is unresolved).", placement.StatusMessage);
        Assert.Equal((string.Empty, Lee), ((await SavedAsync(Today.AddDays(7))).Value(PlacementField.Open(One)), (await SavedAsync(Today.AddDays(7))).Value(PlacementField.Close(One))));
        Assert.True((await SavedAsync(Today.AddDays(8))).IsEmpty);
        Assert.True(roster.Current.IsUnsettled(Kim));
    });

    [Fact]
    public Task An_import_keeps_past_dates_as_written_and_checks_today_and_later() => UiThreadPump.RunAsync(async () =>
    {
        PlacementDay Both() => new([new PlacementAssignment(One, Kim, Lee, false), new PlacementAssignment("sales", "Synthetic Nobody", "", false)], []);
        Contradict();
        var (placement, _) = await OpenAsync(new Dictionary<DateOnly, PlacementDay> { [Today.AddDays(-1)] = Both(), [Today] = Both(), [Today.AddDays(1)] = new([new PlacementAssignment(One, Kim, "", false)], []) });
        await placement.ImportCommand.ExecuteAsync(null);
        Assert.Contains("Will be left out by the roster: Admissions One on 2 dates (Synthetic Kim's eligibility is unresolved).", placement.ImportSummary, StringComparison.Ordinal); // said before it is confirmed
        await placement.ConfirmImportCommand.ExecuteAsync(null);
        Assert.StartsWith("Imported 2 dates from sheet 2026. Left out by the roster: Admissions One on 2 dates", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(Kim, (await SavedAsync(Today.AddDays(-1))).Value(PlacementField.Open(One)));
        Assert.Equal((string.Empty, Lee, "Synthetic Nobody"), ((await SavedAsync()).Value(PlacementField.Open(One)), (await SavedAsync()).Value(PlacementField.Close(One)), (await SavedAsync()).Value(PlacementField.Open("sales"))));
        Assert.True((await SavedAsync(Today.AddDays(1))).IsEmpty);
    });

    [Fact]
    public Task An_entry_kept_from_the_last_run_is_checked_too_and_stays_kept() => UiThreadPump.RunAsync(async () =>
    {
        var kept = Path.Combine(_directory, "recovery");
        using (var last = new FilePlacementRecoveryStore(kept))
        {
            await last.SaveAsync([new PlacementDayEdit(Today, [new PlacementFieldEdit(PlacementField.Open(One), "", Kim), new PlacementFieldEdit(PlacementField.Open("sales"), "", Lee)])]);
        }

        Contradict();
        using var recovery = new FilePlacementRecoveryStore(kept);
        var (placement, _) = await OpenAsync(recovery: recovery);
        Assert.Equal((string.Empty, Lee), ((await SavedAsync()).Value(PlacementField.Open(One)), (await SavedAsync()).Value(PlacementField.Open("sales"))));
        Assert.Equal(Kim, Row(placement).Open);
        Assert.True(Row(placement).OpenShowsError);
        await placement.FlushForCloseAsync();
        Assert.True(placement.IsEverythingKept);
        Assert.Contains(Directory.GetFiles(kept, "*.json", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains(Kim, StringComparison.Ordinal));
    });

    [Fact]
    public Task Once_it_is_decided_the_same_entry_is_saved() => UiThreadPump.RunAsync(async () =>
    {
        var (placement, roster) = await OpenAsync();
        Row(placement).Open = Kim;
        Contradict();
        Assert.False(await placement.FlushAsync());
        Directory.Delete(StateDirectory, recursive: true); // decided for Supervisor & Above: nothing is open any more
        await roster.ReloadAsync();
        await placement.ActivateAsync();
        Assert.True(await placement.FlushAsync());
        Assert.Equal(Kim, (await SavedAsync()).Value(PlacementField.Open(One)));
    });

    private sealed class Reader(IReadOnlyDictionary<DateOnly, PlacementDay> days) : IPlacementWorkbookReader
    {
        public Task<PlacementWorkbookReadResult> ReadAsync(string path, string? sheetName, IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementWorkbookReadResult("2026", days, [], ["2026"]));
    }

    private sealed class Picker : IPlacementWorkbookPicker
    {
        public Task<string?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("synthetic.xlsx");
    }
}
