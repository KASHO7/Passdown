using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D3: the comparison, review and restore screens in a real (headless) window. A partial of this run-alone class. Synthetic names
/// only; headless is not Windows evidence.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    /// <summary>
    /// The services do real file work, so continuations must come back to this thread, and the test itself must end on it: these tests are
    /// synchronous and drain the dispatcher, like the app's own loop.
    /// </summary>
    private static void WithSyncScreen(string scenario, double width, double height, Func<PlacementSyncLab, PlacementSyncViewModel, Window, Task> test)
    {
        Assert.True(Dispatcher.UIThread.CheckAccess());
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
        try
        {
            UiThreadPump.RunAsync(() => RunSyncScreenAsync(scenario, width, height, test)).GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private static async Task RunSyncScreenAsync(string scenario, double width, double height, Func<PlacementSyncLab, PlacementSyncViewModel, Window, Task> test)
    {
        using var lab = await PlacementSyncLab.CreateAsync(scenario);
        var screen = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
        var window = RealizeInWindow(new PlacementSyncView { DataContext = screen }, width, height);
        try
        {
            await screen.LoadCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            await test(lab, screen, window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static T Shown<T>(Window window, string name)
        where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    [Theory]
    [InlineData(1280, 860)]
    [InlineData(960, 640)]
    public void SyncScreens_FitAndEveryControlHasAName(double width, double height) => WithSyncScreen("Joined", width, height, async (_, screen, window) =>
    {
        Check();
        await screen.ReviewCommand.ExecuteAsync(null);
        Check();
        Assert.True(Shown<Button>(window, "UseButton").Bounds.Width > 0);
        screen.Review!.CloseCommand.Execute(null);
        await screen.ShowBackupsCommand.ExecuteAsync(null);
        Check();
        screen.ChooseBackupCommand.Execute(screen.Backups[0]);
        Check();

        void Check()
        {
            Dispatcher.UIThread.RunJobs();
            // Only what is shown: the shared check also measures buttons that were shown once and are now hidden.
            foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                var bounds = AbsoluteBounds(button, window);
                Assert.True(bounds.Width > 0 && bounds.Left >= 0 && bounds.Right <= window.ClientSize.Width + 1.0, $"'{button.Content}' ({button.Name}) is clipped at {bounds}.");
            }

            foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c is Button or RadioButton or CheckBox or ComboBox or TextBox or ListBox && c.TemplatedParent is null))
            {
                var name = AutomationProperties.GetName(control) ?? (control as ContentControl)?.Content as string;
                Assert.False(string.IsNullOrWhiteSpace(name), $"{control.GetType().Name} '{control.Name}' has no accessible name.");
            }
        }
    });

    [Fact]
    public void SyncReview_WorksWithTheKeyboard() => WithSyncScreen("Joined", 1280, 860, async (_, screen, window) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var review = screen.Review!;
        Assert.IsType<ListBoxItem>(window.FocusManager!.GetFocusedElement()); // the list, on the shown conflict
        var first = review.Current;
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.NotSame(first, review.Current);

        Assert.False(Shown<Button>(window, "UseButton").IsEffectivelyEnabled);
        var radio = window.GetVisualDescendants().OfType<RadioButton>().First(r => r.IsEffectivelyVisible);
        for (var i = 0; i < 4 && !ReferenceEquals(window.FocusManager.GetFocusedElement(), radio); i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Same(radio, window.FocusManager.GetFocusedElement());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(review.Current!.Choices[0].IsSelected);
        Assert.True(Shown<Button>(window, "UseButton").IsEffectivelyEnabled);
    });

    [Fact]
    public void SyncRestoreQuestion_FocusesCancel_AndEscapeAnswersNo() => WithSyncScreen("Joined", 960, 640, async (_, screen, window) =>
    {
        await screen.ShowBackupsCommand.ExecuteAsync(null);
        screen.ChooseBackupCommand.Execute(screen.Backups[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(Shown<Button>(window, "KeepButton"), window.FocusManager!.GetFocusedElement());
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.IsConfirmingRestore);
    });

    // Phase 43D3A

    private static void AssertInside(Window window, params string[] names)
    {
        Dispatcher.UIThread.RunJobs();
        foreach (var name in names)
        {
            var control = window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name && c.IsEffectivelyVisible);
            var bounds = AbsoluteBounds(control, window);
            Assert.True(
                bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= window.ClientSize.Width + 1 && bounds.Bottom <= window.ClientSize.Height + 1,
                $"'{name}' is not completely in view at {bounds}.");
        }
    }

    /// <summary>The warning and both choices are in view without scrolling, whatever the size and the length of the name.</summary>
    [Theory]
    [InlineData("PlacesJoined", 1280, 860)]
    [InlineData("PlacesJoined", 960, 640)]
    [InlineData("LongNames", 1280, 860)]
    [InlineData("LongNames", 960, 640)]
    public void SyncCombine_KeepsTheWarningAndChoicesInView(string scenario, double width, double height) => WithSyncScreen(scenario, width, height, (_, screen, window) =>
    {
        screen.ReviewCombineCommand.Execute(screen.SamePlaces[0]);
        AssertInside(window, "CombineTitle", "CombineWarning", "SeparateChoice", "OneChoice", "CombineCancelButton", "CombineSaveButton");
        Assert.True(Shown<ScrollViewer>(window, "CombineScroll").Bounds.Height >= 120);
        Assert.Same(Shown<TextBlock>(window, "CombineTitle"), window.FocusManager!.GetFocusedElement());
        Assert.False(Shown<RadioButton>(window, "SeparateChoice").IsChecked);
        Assert.False(Shown<RadioButton>(window, "OneChoice").IsChecked);
        Assert.False(Shown<Button>(window, "CombineSaveButton").IsEffectivelyEnabled);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(screen.IsCombining);
        return Task.CompletedTask;
    });

    [Fact]
    public void SyncCombine_WorksWithTheKeyboard() => WithSyncScreen("PlacesJoined", 960, 640, (_, screen, window) =>
    {
        screen.ReviewCombineCommand.Execute(screen.SamePlaces[0]);
        Dispatcher.UIThread.RunJobs();
        var separate = Shown<RadioButton>(window, "SeparateChoice");
        for (var i = 0; i < 6 && !ReferenceEquals(window.FocusManager!.GetFocusedElement(), separate); i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Same(separate, window.FocusManager!.GetFocusedElement());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.CombineCandidate!.IsSeparate);
        Assert.Equal("Keep separate", Shown<Button>(window, "CombineSaveButton").Content);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1280, 860)]
    [InlineData(960, 640)]
    public void SyncPreview_ShowsWhatMattersBeforeConfirming(double width, double height) => WithSyncScreen("Places", width, height, (_, _, window) =>
    {
        AssertInside(window, "ConfirmNote");
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1280, 860)]
    [InlineData(960, 640)]
    public void SyncReview_LongNamesAndManyConflicts_StayUsable(double width, double height) => WithSyncScreen("LongNames", width, height, async (_, screen, window) =>
    {
        var place = screen.SamePlaces[0];
        screen.ReviewCombineCommand.Execute(place);
        place.IsOne = true;
        await screen.SaveCombineCommand.ExecuteAsync(null);
        await screen.ReviewCommand.ExecuteAsync(null);
        AssertInside(window, "UseButton");
        Assert.True(screen.Review!.Items.Count >= 120); // 60 at a built-in location, the rest at the combined one with the long name
        screen.Review.Current = screen.Review.Items.Last(i => i.Text.Title == place.Name);
        AssertInside(window, "UseButton");
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Contains("Synthetic", StringComparison.Ordinal) == true))
        {
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, text.TextWrapping);
            Assert.True(AbsoluteBounds(text, window).Right <= window.ClientSize.Width + 1, $"'{text.Text}' is cut off.");
        }
    });

    [Fact]
    public void SyncReview_TheNewNameFieldComesIntoView() => WithSyncScreen("Joined", 960, 640, async (_, screen, window) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        screen.Review!.Current = screen.Review.Items.Single(i => i.Text.Group == PlacementSyncGroup.Roster);
        Dispatcher.UIThread.RunJobs();
        screen.Review.Current.Choices[0].IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var (field, scroll) = (AbsoluteBounds(Shown<TextBox>(window, "NewNameBox"), window), AbsoluteBounds(Shown<ScrollViewer>(window, "DetailScroll"), window));
        Assert.True(field.Top >= scroll.Top && field.Bottom <= scroll.Bottom, $"The field is at {field}, outside {scroll}.");
    });

    [Fact]
    public void SyncReview_SettledValues_AreReadableText_NotDisabledControls() => WithSyncScreen("Conflicts", 1280, 860, async (_, screen, window) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        screen.Review!.CloseCommand.Execute(null);
        await screen.ConfirmCommand.ExecuteAsync(null);
        await screen.ReviewCommand.ExecuteAsync(null);
        var item = screen.Review!.Items[0];
        screen.Review.Current = item;
        item.Choices[0].IsSelected = true;
        await screen.Review.UseSelectedCommand.ExecuteAsync(null);
        screen.Review.Current = item;
        Dispatcher.UIThread.RunJobs();
        var settled = Shown<ItemsControl>(window, "SettledChoices");
        Assert.DoesNotContain(settled.GetVisualDescendants().OfType<RadioButton>(), r => r.IsEffectivelyVisible);
        Assert.All(settled.GetVisualDescendants().OfType<TextBlock>(), t => Assert.True(t.IsEffectivelyEnabled));
        Assert.Contains(settled.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Your choice");
    });

    [Theory]
    [InlineData(1280, 860)]
    [InlineData(960, 640)]
    public void Placement_WithAnUnfinishedRestore_ShowsOnlyTheExplanationAndTheAction(double width, double height) => WithSyncScreen("InterruptedRestore", width, height, async (lab, _, sync) =>
    {
        sync.Hide();
        var placement = new PlacementViewModel(lab.Here.Placement, null, null, null, null, () => PlacementSyncLab.Day, rulesStore: lab.Here.Rules, restore: lab.Here.Recovery);
        var window = RealizeInWindow(new PlacementView { DataContext = placement }, width, height);
        try
        {
            await placement.ActivateAsync();
            AssertInside(window, "RestorePanel", "FinishRestoreButton");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.StartsWith("Synthetic", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), c => c.IsEffectivelyVisible && c is TextBox or AutoCompleteBox);
            await placement.FinishRestoreCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(placement.IsRestoreUnfinished);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), c => c.Name == "RestorePanel" && c.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
