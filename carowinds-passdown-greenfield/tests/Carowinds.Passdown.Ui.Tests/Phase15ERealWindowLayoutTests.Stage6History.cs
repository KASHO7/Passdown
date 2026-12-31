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
