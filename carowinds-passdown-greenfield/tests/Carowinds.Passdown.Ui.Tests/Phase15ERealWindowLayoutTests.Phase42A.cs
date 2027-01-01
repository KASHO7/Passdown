using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 42A (docs/phase42a-focused-ux-corrections.md), realized in headless windows (a partial of this RUN-ALONE class,
/// so the deterministic partition is unchanged): UX-02 the Dashboard draws a Daily Feature formula in the theme's
/// secondary text colour inside its card, Light and Dark; UX-03 a failure line on any screen (Placement, Morning
/// Message, Passdown) is the theme's error colour; UX-05 a Week cell with names on a closed location shows
/// "Closed · assigned" under the names without covering them, and a clean closure doesn't. Headless is not Windows
/// rendering evidence. Synthetic data only.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    private const string Phase42AMathFeature = @"If Fury drops \(325\) ft, how long is the free fall? \(t = \sqrt{\frac{2h}{g}}\)";

    private static IBrush Phase42ABrush(string key, ThemeVariant variant)
    {
        Assert.True(Avalonia.Application.Current!.TryGetResource(key, variant, out var value), key);
        return Assert.IsAssignableFrom<IBrush>(value);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task Phase42A_DashboardDailyFeatureMath_IsFormatted_InTheCard_InTheThemeColour(string theme)
    {
        Assert.True(DailyFeatureSummaryText.WaitForRenderer(TimeSpan.FromSeconds(30))); // stays on the test's UI thread
        var variant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var service = new FakeOperationsDashboardService { SnapshotFactory = date => FullDashboard(date) with { DailyFeatureText = Phase42AMathFeature } };
        Phase23BDashboardShowsFixtures.Apply(service, Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy));
        var viewModel = new OperationsDashboardViewModel(service);
        var window = RealizeInWindow(new DashboardView { DataContext = viewModel }, 1280, 860);
        try
        {
            await viewModel.PendingLoad;
            window.RequestedThemeVariant = variant;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var summary = window.GetVisualDescendants().OfType<DailyFeatureSummaryText>().Single();
            Assert.True(summary.IsShowingMath);
            Assert.True(summary.MathView.IsEffectivelyVisible);
            Assert.True(summary.MathView.Bounds.Height > 0 && summary.MathView.Bounds.Width > 0);
            Assert.Equal(Phase42ABrush("PassdownTextSecondaryBrush", variant).ToString(), summary.MathView.Foreground?.ToString());
            Assert.Equal(13, summary.MathView.FontSize); // supporting text since RC.19 (11.5 before)

            // Inside its metric column: never past the card's edge, and no taller than the plain text's two lines would be with formulas.
            var card = summary.GetVisualAncestors().OfType<StackPanel>().First(panel => Avalonia.Automation.AutomationProperties.GetName(panel) == "Daily feature");
            var inCard = summary.TranslatePoint(new Point(summary.Bounds.Width, summary.Bounds.Height), card)!.Value;
            Assert.True(inCard.X <= card.Bounds.Width + 0.5, $"summary {summary.Bounds} past its column {card.Bounds}");
            Assert.InRange(summary.MathView.Bounds.Height, 10, 80);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Phase42A_CopyErrorLine_IsTheErrorColour_OnEveryScreen(string theme)
    {
        var variant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var failure = new TextBlock { Text = "Couldn't copy to the clipboard. Try again.", Classes = { "copyError" } };
        var success = new TextBlock { Text = "Copied.", Classes = { "muted" } };
        var window = RealizeInWindow(new StackPanel { Children = { failure, success } }, 600, 200);
        try
        {
            window.RequestedThemeVariant = variant;
            Dispatcher.UIThread.RunJobs();

            // The style now comes from the app-wide Themes/PassdownStyles.axaml, so a screen without its own copy of it
            // (Placement, Morning Message) gets the same colour as Passdown.
            Assert.Equal(Phase42ABrush("PassdownErrorBrush", variant).ToString(), failure.Foreground?.ToString());
            Assert.Equal(Phase42ABrush("PassdownTextSecondaryBrush", variant).ToString(), success.Foreground?.ToString());
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Phase42A_PlacementSaveFailure_StatusLine_IsTheErrorColour()
    {
        var (placement, store, _, _) = await Phase40DPlacementRosterTests.CreateAsync();
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            store.FailSavesWith = new InvalidDataException("unreadable");
            placement.DayEditor!.Rows.First(row => row.IsEditable).Open = "Synthetic Error";
            Assert.False(await placement.FlushAsync());
            Dispatcher.UIThread.RunJobs();

            Assert.True(placement.StatusIsError);
            var line = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("copyError") && t.IsEffectivelyVisible && t.Text == placement.StatusMessage);
            Assert.Equal(Phase42ABrush("PassdownErrorBrush", ThemeVariant.Light).ToString(), line.Foreground?.ToString());
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Phase42A_WeekConflict_ShowsClosedAssigned_UnderTheNames_AndCleanClosuresDont()
    {
        var placement = await Phase42AUxCorrectionsTests.ConflictWeekAsync();
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var labels = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("weekConflict")).ToList();
            var shown = labels.Where(t => t.IsEffectivelyVisible).ToList();
            var label = Assert.Single(shown);
            Assert.Equal("Closed · assigned", label.Text);
            var cell = (PlacementRowViewModel)label.DataContext!;
            Assert.Equal("toll-plaza", cell.LocationId);
            Assert.Equal(cell.ConflictAutomationName, Avalonia.Automation.AutomationProperties.GetName(label));

            // Under the names, never over them; the cell keeps its amber background as a second cue.
            var border = label.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("weekDateCell"));
            Assert.Contains("conflict", border.Classes);
            var slots = border.GetVisualDescendants().OfType<PlacementNameSlot>().Where(s => s.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(slots);
            var labelTop = label.TranslatePoint(default, border)!.Value.Y;
            foreach (var slot in slots)
            {
                var slotBottom = slot.TranslatePoint(new Point(0, slot.Bounds.Height), border)!.Value.Y;
                Assert.True(labelTop >= slotBottom - 0.5, $"label at {labelTop} overlaps a name field ending at {slotBottom}");
            }

            Assert.True(label.TranslatePoint(new Point(0, label.Bounds.Height), border)!.Value.Y <= border.Bounds.Height + 0.5);

            // A clean closure (no names) has no label.
            Assert.DoesNotContain(labels.Where(t => t.IsEffectivelyVisible), t => ((PlacementRowViewModel)t.DataContext!).LocationId == "access-control");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
