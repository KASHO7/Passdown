using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>RC.19 Stage 7: the daily Placement editor's layout. A partial of this run-alone class. Synthetic names only.</summary>
public partial class Phase15ERealWindowLayoutTests
{
    private static Rect InWindow(Window window, Control control) =>
        new(control.TranslatePoint(default, window) ?? throw new InvalidOperationException("not shown"), control.Bounds.Size);

    [Fact]
    public async Task Stage7_TheRosterIsBesideTheDay_AndInASmallWindowOpensOverItOnlyOnRequest()
    {
        var display = new PlacementViewModelTests.MemoryDisplayStore(previewVisible: false);
        await display.SaveAsync(PlacementDisplayPreferences.BuiltIn);
        var (placement, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(display: display);
        var window = new Window { Width = 1712, Height = 900, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var view = (PlacementView)window.Content!;
        var layout = view.FindControl<Grid>("DayLayout")!;
        var roster = view.FindControl<Border>("RosterPanelHost")!;

        Assert.True(placement.IsRosterPanelShown);
        Assert.DoesNotContain("overlay", roster.Classes);
        Assert.Equal(PlacementViewModel.DayTableMaxWidth, layout.Children[0].Bounds.Width, 1.0);
        Assert.True(roster.Bounds.Left >= layout.Children[0].Bounds.Right, "the roster covers the table");
        Assert.True(roster.Bounds.Right <= layout.Bounds.Width + 1, "the roster leaves the window");

        window.Width = 904; // the smallest window without its sidebar
        Dispatcher.UIThread.RunJobs();
        Assert.False(placement.IsRosterPanelShown);
        Assert.Equal("Show roster panel", placement.RosterPanelToggleText);

        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(placement.IsRosterPanelShown);
        Assert.Contains("overlay", roster.Classes);
        Assert.NotEmpty(placement.RosterPanel.Supervisors);
        await placement.ToggleRosterPanelCommand.ExecuteAsync(null);
        Assert.False(placement.IsRosterPanelShown);
        Assert.Equal(PlacementDisplayPreferences.BuiltIn, display.Current); // the choice for the large window stays

        window.Width = 1712;
        Dispatcher.UIThread.RunJobs();
        Assert.True(placement.IsRosterPanelShown);
        window.Close();
    }

    [Fact]
    public async Task Stage7_InTheSmallestWindow_TheHoursLineIsClearOfTheViewSwitch()
    {
        var harness = await PlacementHarness.OpenAsync();
        harness.Window.Width = 904;
        harness.Window.Height = 640;
        Dispatcher.UIThread.RunJobs();

        var hours = InWindow(harness.Window, ((PlacementView)harness.Window.Content!).FindControl<WrapPanel>("DayHours")!);
        var buttons = harness.Window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        foreach (var name in new[] { "Day", "Week", "Overview", "Insights" })
        {
            Assert.False(InWindow(harness.Window, buttons.Single(b => Equals(b.Content, name))).Intersects(hours), $"{name} touches the hours line");
        }

        var edit = InWindow(harness.Window, buttons.Single(b => Equals(b.Content, "Edit hours in Passdown…")));
        Assert.True(edit.Left >= hours.Left - 1 && edit.Right <= hours.Right + 1, "the hours link is cut off");
        Assert.Single(buttons, b => Equals(b.Content, "Copy Picture"));
        harness.Window.Close();
    }
}
