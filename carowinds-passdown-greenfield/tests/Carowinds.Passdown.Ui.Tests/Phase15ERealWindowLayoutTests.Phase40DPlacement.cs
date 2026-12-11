using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40D Milestone C: Placement name fields in a real (headless) window — suggestions complete the person being typed,
/// the keyboard picks one, and leaving an Admissions One field shows why an entry isn't allowed. A partial of this
/// run-alone class. Synthetic names only; headless is not Windows evidence.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    [Fact]
    public async Task RealField_SuggestsForThePersonBeingTyped_AndKeyboardPicksOne_AndLeavingCommits()
    {
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync();
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            AutoCompleteBox Field(string id, string shift) => window.GetVisualDescendants().OfType<AutoCompleteBox>()
                .First(b => b.IsEffectivelyVisible && Equals(b.Tag, shift) && b.DataContext is PlacementRowViewModel row && row.LocationId == id);

            var close = Field("access-control", "Close");
            close.Focus();
            close.GetVisualDescendants().OfType<TextBox>().First().Text = "Synthetic Rivera/Pat"; // as typed
            Dispatcher.UIThread.RunJobs();
            Assert.True(close.IsDropDownOpen);

            close.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, Source = close });
            close.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = close });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Rivera/Synthetic Patel", close.Text);

            var open = Field(PlacementEligibility.AdmissionsOneId, "Open");
            open.Focus();
            open.Text = "Synthetic Kim";
            Dispatcher.UIThread.RunJobs();
            var row = (PlacementRowViewModel)open.DataContext!;
            Assert.False(row.OpenShowsError);

            Field("guest-services", "Open").Focus(); // leaving the field is the commit boundary
            Dispatcher.UIThread.RunJobs();
            Assert.True(row.OpenShowsError);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// Phase 40D (R8): Week cells are text until focused; Tab into one gives a suggestion box, typing goes to the same row,
    /// leaving checks the entry and turns the cell back into text. Open and Close sit side by side in one date.
    /// </summary>
    [Fact]
    public async Task WeekGrid_CellsAreTextUntilFocused_SideBySide_AndLeavingCommits()
    {
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<AutoCompleteBox>(), b => b.IsEffectivelyVisible);
            PlacementNameSlot Slot(string id, string shift) => window.GetVisualDescendants().OfType<PlacementNameSlot>()
                .First(s => s.IsEffectivelyVisible && Equals(s.Tag, shift) && s.DataContext is PlacementRowViewModel row
                    && row.LocationId == id && placement.WeekDays[0].Rows.Contains(row));

            var open = Slot(PlacementEligibility.AdmissionsOneId, "Open");
            var close = Slot(PlacementEligibility.AdmissionsOneId, "Close");
            var openBox = open.TranslatePoint(new Point(0, 0), window)!.Value;
            var closeBox = close.TranslatePoint(new Point(0, 0), window)!.Value;
            Assert.Equal(openBox.Y, closeBox.Y, 1); // side by side, not stacked
            Assert.True(closeBox.X > openBox.X + open.Bounds.Width - 2);
            Assert.True(open.Bounds.Width >= PlacementViewModel.WeekMinShiftWidth - 6);

            open.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.True(open.IsEditing);
            var box = open.GetVisualDescendants().OfType<AutoCompleteBox>().Single();
            Assert.True(box.IsKeyboardFocusWithin);
            box.GetVisualDescendants().OfType<TextBox>().First().Text = "Synthetic Kim";
            Dispatcher.UIThread.RunJobs();
            var row = (PlacementRowViewModel)open.DataContext!;
            Assert.Equal("Synthetic Kim", row.Open);
            Assert.False(row.OpenShowsError);

            Slot("guest-services", "Open").Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Kim", row.Open); // turning back into text keeps what was typed
            Assert.True(row.OpenShowsError);
            Assert.False(open.IsEditing);
            Assert.Contains("notAllowed", open.Classes);

            // Two people in one shift: one per line, and the whole row grows so nothing is cut off.
            var weekRow = placement.WeekRows.First(r => r.Cells.Contains(row));
            var before = weekRow.Height;
            row.Close = "Synthetic Rivera/Synthetic Patel/Synthetic Lopez";
            Dispatcher.UIThread.RunJobs();
            Assert.True(weekRow.Height > before);
            Assert.Equal("Synthetic Rivera\nSynthetic Patel\nSynthetic Lopez", PlacementNameSlot.DisplayText(row.Close));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// Phase 40D Milestone F: stepping weeks in a real window keeps the grid's controls (the same slots, no new visuals) and
    /// shows the other week's names in them.
    /// </summary>
    [Fact]
    public async Task WeekGrid_StepKeepsTheControls_AndShowsTheOtherWeek()
    {
        var monday = new DateOnly(2026, 12, 7);
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(seed: s =>
        {
            s.Days[monday] = new PlacementDay([new PlacementAssignment(PlacementEligibility.AdmissionsOneId, "Synthetic Rivera", "", false)], []);
            s.Days[monday.AddDays(7)] = new PlacementDay([new PlacementAssignment(PlacementEligibility.AdmissionsOneId, "Synthetic Patel", "", false)], []);
        });
        await placement.ShowWeekCommand.ExecuteAsync(null);
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            PlacementNameSlot FirstA1() => window.GetVisualDescendants().OfType<PlacementNameSlot>()
                .First(s => Equals(s.Tag, "Open") && s.DataContext is PlacementRowViewModel { LocationId: PlacementEligibility.AdmissionsOneId });
            var slot = FirstA1();
            var visuals = window.GetVisualDescendants().Count();
            Assert.Equal("Synthetic Rivera", slot.Text);

            await placement.NextCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Same(slot, FirstA1());
            Assert.Equal("Synthetic Patel", slot.Text);
            Assert.Equal(visuals, window.GetVisualDescendants().Count());
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Mon 14");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
