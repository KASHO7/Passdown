using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40D Milestone F: Week and Day refill the editors and rows already on screen instead of re-creating them. These
/// pin down that refilling shows exactly the new date's placement, saves nothing on its own, recomputes per-date state
/// (warnings, headers, row heights) and still rebuilds when the locations change. Synthetic names only.
/// </summary>
public sealed class Phase40DPlacementReuseTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private const string AdmissionsOne = PlacementEligibility.AdmissionsOneId;

    private static PlacementDay Day(string a1Open, string accessClose = "", string breaker = "") =>
        new([new PlacementAssignment(AdmissionsOne, a1Open, "", false), new PlacementAssignment("access-control", "", accessClose, false)],
            [breaker, "", "", ""]);

    [Fact]
    public async Task WeekStep_RefillsTheSameGrid_WithTheOtherWeeksNames_AndSavesNothing()
    {
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync(seed: s =>
        {
            s.Days[Monday] = Day("Synthetic Rivera", breaker: "Synthetic Kim");
            s.Days[Monday.AddDays(7)] = Day("Synthetic Patel", accessClose: "Synthetic Kim/Synthetic Dale/Synthetic Rivera");
        });
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var built = placement.WeekLayoutsBuilt;
        var rows = placement.WeekRows.ToArray();
        var monday = placement.WeekDays[0];
        var a1 = rows.First(r => r.Cells[0].LocationId == AdmissionsOne);
        var access = rows.First(r => r.Cells[0].LocationId == "access-control");
        var heightBefore = access.Height;
        store.SavedDates.Clear();

        await placement.NextCommand.ExecuteAsync(null);

        Assert.Equal(built, placement.WeekLayoutsBuilt);           // no rebuild
        Assert.Equal(rows, placement.WeekRows);                    // the same row objects
        Assert.Same(monday, placement.WeekDays[0]);
        Assert.Equal(Monday.AddDays(7), monday.Date);
        Assert.Equal("Mon 14", monday.ShortDateText);
        Assert.Equal("Synthetic Patel", a1.Cells[0].Open);
        Assert.Equal("", a1.Cells[1].Open);
        Assert.Equal("", placement.WeekDays[0].Breakers[0].Name);
        Assert.Contains("Mon", a1.Cells[0].OpenAutomationName, StringComparison.Ordinal);
        Assert.Contains("December 14", a1.Cells[0].OpenAutomationName, StringComparison.Ordinal);
        Assert.True(access.Height > heightBefore);                 // three people: the row grew
        Assert.Empty(store.SavedDates);
        Assert.All(placement.WeekDays, d => Assert.False(d.IsDirty));

        await placement.PreviousCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Rivera", a1.Cells[0].Open);
        Assert.Equal("Synthetic Kim", placement.WeekDays[0].Breakers[0].Name);
        Assert.Equal(heightBefore, access.Height);
        Assert.Empty(store.SavedDates);
    }

    [Fact]
    public async Task WeekStep_RecomputesTodayAndSavedConflictsPerDate()
    {
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(seed: s =>
        {
            s.Days[Monday] = Day("Synthetic Kim");               // past: shown as saved
            s.Days[Monday.AddDays(7)] = Day("Synthetic Kim");    // future: flagged
        });
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var cell = placement.WeekDays[0].Rows.Single(r => r.LocationId == AdmissionsOne);
        Assert.False(cell.OpenShowsWarning);
        Assert.True(placement.WeekDays[3].IsToday);

        await placement.NextCommand.ExecuteAsync(null);
        Assert.Same(cell, placement.WeekDays[0].Rows.Single(r => r.LocationId == AdmissionsOne));
        Assert.True(cell.OpenShowsWarning);
        Assert.All(placement.WeekDays, d => Assert.False(d.IsToday));
    }

    [Fact]
    public async Task WeekStep_RebuildsWhenTheLocationsChange()
    {
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync(seed: s =>
        {
            var hidden = s.Locations.First(l => l.Id == "sales") with { IsHidden = true };
            s.Locations = s.Locations.Select(l => l.Id == "sales" ? hidden : l).ToArray();
            s.Days[Monday.AddDays(7)] = new PlacementDay([new PlacementAssignment("sales", "Synthetic Evans", "", false)], []);
        });
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var built = placement.WeekLayoutsBuilt;
        Assert.DoesNotContain(placement.WeekRows, r => r.Cells[0].LocationId == "sales");

        await placement.NextCommand.ExecuteAsync(null); // a hidden location with names this week is shown
        Assert.Equal(built + 1, placement.WeekLayoutsBuilt);
        Assert.Contains(placement.WeekRows, r => r.Cells[0].LocationId == "sales" && r.IsHiddenLocation);
        Assert.All(placement.WeekRows, r => Assert.Equal(placement.WeekDays.Count, r.Cells.Count));
        Assert.All(placement.WeekRows.Select((r, i) => (r, i)), p => Assert.Same(placement.WeekDays[0].Rows[p.i], p.r.Cells[0]));
    }

    [Fact]
    public async Task DayStep_RefillsTheSameRows_AndSavesNothing()
    {
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync(seed: s =>
        {
            s.Days[Today] = Day("Synthetic Rivera");
            s.Days[Today.AddDays(1)] = Day("", breaker: "Synthetic Kim");
        });
        var editor = placement.DayEditor!;
        var row = editor.Rows.Single(r => r.LocationId == AdmissionsOne);
        store.SavedDates.Clear();

        await placement.NextCommand.ExecuteAsync(null);

        Assert.Same(editor, placement.DayEditor);
        Assert.Same(row, editor.Rows.Single(r => r.LocationId == AdmissionsOne));
        Assert.Equal(Today.AddDays(1), editor.Date);
        Assert.Equal("", row.Open);
        Assert.Equal("Synthetic Kim", editor.Breakers[0].Name);
        Assert.Empty(store.SavedDates);

        row.Open = "Synthetic Patel"; // typing on the refilled row saves to the new date
        Assert.True(await placement.FlushAsync());
        Assert.Equal([Today.AddDays(1)], store.SavedDates);
        Assert.Equal("Synthetic Rivera", store.Days[Today].For(AdmissionsOne)!.Open);
    }
}
