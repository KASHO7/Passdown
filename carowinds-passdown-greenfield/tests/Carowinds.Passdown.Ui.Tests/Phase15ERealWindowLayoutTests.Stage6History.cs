using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>RC.19 Stage 6: History's sections in a real window, at both sizes.</summary>
public partial class Phase15ERealWindowLayoutTests
{
    [Fact]
    public async Task PerkMonths_CloseAndOpen_ByClickAndByKeyboard()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        lookup.Perks = FakeOfficialHistoryLookup.PerksOfTwoMonths;
        var official = await Stage6HistoryTests.Shown(lookup, HistorySection.PassPerks);
        var window = RealizeInWindow(new HistoryView { DataContext = Stage6HistoryTests.History(official) }, 960, 640);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "OfficialList");
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        void Click(int index)
        {
            var row = list.ContainerFromIndex(index)!;
            var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Settle();
        }

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Settle();
        }

        Assert.Equal("December 2026. 2 perks", AutomationProperties.GetName(list.ContainerFromIndex(0)!));
        Click(0);
        Assert.Equal((3, "Collapsed"), (official.ListItems.Count, AutomationProperties.GetItemStatus(list.ContainerFromIndex(0)!)));
        Click(0); // at once: a quick second click opens it again
        Assert.Equal((5, "Expanded"), (official.ListItems.Count, AutomationProperties.GetItemStatus(list.ContainerFromIndex(0)!)));
        Click(1);
        Assert.Equal((5, "Synthetic Free Cocoa"), (official.ListItems.Count, official.SelectedRow!.TitleText));

        Press(PhysicalKey.ArrowUp);
        Assert.True(official.SelectedRow!.IsHeading);
        Assert.Equal("Synthetic Free Cocoa", official.Offer!.Title); // the page stays
        Press(PhysicalKey.Enter);
        Assert.Equal(3, official.ListItems.Count);
        Press(PhysicalKey.ArrowRight);
        Assert.Equal(5, official.ListItems.Count);
        Press(PhysicalKey.ArrowLeft);
        Assert.Equal(3, official.ListItems.Count);
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.ArrowDown);
        Assert.Equal("Synthetic Free Churro", official.Offer!.Title);
        AssertNoControlClipsHorizontally(window);
        window.Close();
    }

    [Theory]
    [InlineData(1280d, 860d)]
    [InlineData(904d, 640d)] // the smallest window without its narrow sidebar
    public async Task HistorySections_ShowOneAtATime_ReachableByKeyboard(double width, double height)
    {
        var official = await Stage6HistoryTests.Shown(FakeOfficialHistoryLookup.WithRecords(), HistorySection.Deals);
        var window = RealizeInWindow(new HistoryView { DataContext = Stage6HistoryTests.History(official) }, width, height);
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        T Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

        Assert.True(Named<TextBox>("OfficialSearchBox").IsEffectivelyVisible);
        Assert.Equal("Search deals", AutomationProperties.GetName(Named<TextBox>("OfficialSearchBox")));
        Assert.False(Named<TextBox>("HistorySearchBox").IsEffectivelyVisible);
        Assert.True(Named<StackPanel>("OfferPage").IsVisible);
        Assert.False(Named<StackPanel>("HoursPage").IsVisible);
        AssertNoControlClipsHorizontally(window);

        Assert.True(Named<ListBox>("OfficialList").ContainerFromIndex(0)!.Focus());
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Settle();
        Assert.Equal("Synthetic Mug Monday", official.Offer!.Title);

        official.SearchText = "parking";
        Settle();
        Assert.True(Named<TextBlock>("EmptyAnswer").IsEffectivelyVisible);
        Assert.False(Named<TextBlock>("Coverage").IsEffectivelyVisible);

        var hours = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Changed hours");
        Assert.True(hours.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        official.SearchText = string.Empty;
        Settle();
        Assert.True(Named<StackPanel>("HoursPage").IsVisible);
        AssertNoControlClipsHorizontally(window);

        official.ShowCommand.Execute(HistorySection.Passdowns);
        Settle();
        Assert.False(Named<TextBox>("OfficialSearchBox").IsEffectivelyVisible);
        Assert.True(Named<TextBox>("HistorySearchBox").IsEffectivelyVisible);
        window.Close();
    }
}
