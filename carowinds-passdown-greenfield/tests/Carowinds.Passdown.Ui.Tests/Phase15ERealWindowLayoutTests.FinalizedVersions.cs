using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>Finalized versions of other computers in the real History lists: a list answers to new rows by giving up its selection.</summary>
public partial class Phase15ERealWindowLayoutTests
{
    [Theory]
    [InlineData(1280d, 860d)]
    [InlineData(960d, 640d)]
    public async Task HistoryVersions_KeyboardChoiceMarkAndNewRows_KeepTheChoice(double width, double height)
    {
        var day = new DateOnly(2026, 10, 16);
        var screen = new FinalizedVersionReviewViewTests.Screen();
        screen.AddOwn();
        screen.AddOwn(1);
        screen.Versions.Add(FinalizedVersionReviewViewTests.Text(0, "One"), computer: Guid.NewGuid());
        screen.Versions.Add(FinalizedVersionReviewViewTests.Text(0, "Two") with { HasUnverifiedProductPricing = true }, computer: Guid.NewGuid(), pdfArrivedUtc: DateTimeOffset.MaxValue.AddDays(-2));
        var vm = await screen.OpenAsync(day);
        var window = RealizeInWindow(new HistoryView { DataContext = vm }, width, height);
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        ListBox List(string name) => window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationProperties.GetName(list) == name);
        AssertNoControlClipsHorizontally(window);

        var versions = List("Versions of this date");
        Assert.Equal(3, versions.GetVisualDescendants().OfType<ListBoxItem>().Count());
        Assert.True(versions.ContainerFromIndex(0)!.Focus());
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Settle();
        Assert.Equal(2, vm.SelectedVersion?.Review?.VersionId);
        Assert.Equal(["Two"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
        AssertNoControlClipsHorizontally(window);

        // The mark and a sync both replace the rows. The same version stays chosen, in the lists too, and the button keeps the focus.
        var mark = window.GetVisualDescendants().OfType<Button>().Single(button => (button.Content as string) == "Mark as Reviewed");
        Assert.True(mark.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle();
        Assert.True(screen.Versions.IsMarked(2));
        Assert.Equal(("Mark as Not Reviewed", true), (mark.Content as string, mark.IsFocused));
        screen.Versions.Add(FinalizedVersionReviewViewTests.Text(0, "Three"));
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate });
        Settle();
        Assert.Equal((2, 2, day), ((int?)vm.SelectedVersion?.Review?.VersionId, versions.SelectedIndex, vm.SelectedItem?.PassdownDate));
        Assert.Equal(day, (List("Finalized passdown history").SelectedItem as PassdownHistorySummaryPresentation)?.PassdownDate);

        // So do a search and a filter that keep the date in the list.
        vm.SearchText = "october 16";
        Settle();
        Assert.Equal((2, 2), ((int?)vm.SelectedVersion?.Review?.VersionId, versions.SelectedIndex));
        vm.ToggleOnlyToReviewCommand.Execute(null);
        Settle();
        vm.ToggleOnlyToReviewCommand.Execute(null);
        Settle();
        Assert.Equal((2, 2), ((int?)vm.SelectedVersion?.Review?.VersionId, versions.SelectedIndex));

        // A year that a sync adds to the choices doesn't take the chosen one away.
        vm.SearchText = string.Empty;
        vm.YearFilter = vm.YearOptions.Single(option => option.Year == 2026);
        screen.Versions.Add(FinalizedVersionReviewViewTests.Text(400), Application.Persistence.FinalizedVersionPdfState.Missing);
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate });
        Settle();
        Assert.Equal((3, 2026, 2, 2), (vm.YearOptions.Count, vm.YearFilter.Year, vm.HistoryItems.Count, versions.SelectedIndex));
        vm.ClearFiltersCommand.Execute(null);
        Settle();
        Assert.Equal((3, 2), (vm.HistoryItems.Count, versions.SelectedIndex));

        // Another date starts with its own record, and coming back does so too.
        vm.SelectedItem = vm.HistoryItems[1];
        Settle();
        Assert.True(vm.SelectedVersion?.IsRecordInHistory);
        vm.SelectedItem = vm.HistoryItems[0];
        Settle();
        Assert.True(vm.SelectedVersion?.IsRecordInHistory);
        Assert.Equal(["Synthetic own note"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
        vm.ShowOtherVersionsCommand.Execute(null);
        Settle();
        Assert.Equal(day, vm.SelectedItem?.PassdownDate);
        vm.SearchText = "no such date";
        Settle();
        Assert.Equal((null, null, false), (vm.SelectedItem, vm.SelectedDetail, vm.HasSelection));
        window.Close();
    }

    /// <summary>Stage 3A: from the quiet line in History to the list in Settings, by keyboard, at both sizes.</summary>
    [Theory]
    [InlineData(1280d, 860d)]
    [InlineData(960d, 640d)]
    public async Task FolderProblems_AreReachedAndReadByKeyboard(double width, double height)
    {
        var problems = Enumerable.Range(0, 7).Select(day => FakeHistoryFolderCheckService.Finding(day, HistoryFolderProblem.PdfUnknown)).ToArray();
        var check = new FakeHistoryFolderCheckService(FakeHistoryFolderCheckService.Report(problems)) { Next = FakeHistoryFolderCheckService.Report() with { CheckedAtUtc = DateTimeOffset.UtcNow } }; // an older result says "when last checked"
        var screen = new FinalizedVersionReviewViewTests.Screen { FolderCheck = check };
        screen.AddOwn();
        var history = await screen.OpenAsync(new DateOnly(2026, 10, 16));
        var asked = 0;
        history.FolderDetailsRequested += (_, _) => asked++;
        var window = RealizeInWindow(new HistoryView { DataContext = history }, width, height);
        AssertNoControlClipsHorizontally(window);
        var details = window.GetVisualDescendants().OfType<Button>().Where(button => (button.Content as string) == "Details" && button.IsEffectivelyVisible).ToList();
        Assert.Equal(2, details.Count); // the line above the list, and the note on the page of the date
        Assert.All(details, button => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button))));
        Press(window, details[0]);
        Assert.Equal(1, asked);
        window.Close();

        var settings = new Desktop.ViewModels.PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(),
            new FakePersonalSyncCoordinator(), uiDispatcher: new ImmediateUiDispatcher(), folderCheck: check);
        await settings.PendingLoad;
        window = RealizeInWindow(new PersonalSyncSettingsView { DataContext = settings }, width, height);
        var row = window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "HistoryFolderRow");
        settings.RequestSection("HistoryFolderRow");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var top = Avalonia.VisualExtensions.TranslatePoint(row, default, window)!.Value.Y;
        Assert.InRange(top, 0, height);
        AssertNoControlClipsHorizontally(window);
        Button Named(string content) => row.GetVisualDescendants().OfType<Button>().Single(button => (button.Content as string) == content);
        Press(window, Named("Show all 7 dates"));
        Assert.Equal(7, settings.FolderCheck!.Entries.Count);
        AssertNoControlClipsHorizontally(window);
        Press(window, Named("Check Again"));
        Assert.Equal((1, "No problems found"), (check.ManualChecks, settings.FolderCheck!.Text));
        window.Close();

        // More than a hundred dates: page by page, and at either end the keyboard goes on with the other button.
        check.Set(FakeHistoryFolderCheckService.Report([.. Enumerable.Range(0, 150).Select(day => FakeHistoryFolderCheckService.Finding(day, HistoryFolderProblem.PdfUnknown))]));
        var again = RealizeInWindow(new PersonalSyncSettingsView { DataContext = settings }, width, height);
        AssertNoControlClipsHorizontally(again);
        var (previous, next) = (again.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PreviousFolderDates"), again.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NextFolderDates"));
        Assert.Equal((true, false, true), (next.IsEffectivelyVisible, previous.IsEffectivelyEnabled, next.IsEffectivelyEnabled));
        Assert.All(new[] { previous, next }, button => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button))));
        Press(again, next);
        Assert.Equal(("101–150 of 150 dates", true), (settings.FolderCheck!.PageText, previous.IsFocused));
        Press(again, previous);
        Assert.Equal(("1–100 of 150 dates", true), (settings.FolderCheck!.PageText, next.IsFocused));
        again.Close();

        static void Press(Window window, Button button)
        {
            Assert.True(button.Focus());
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Stage 3B: from "Send All Again…" over the page to the result, by keyboard, at both sizes. The first press can't send anything.</summary>
    [Theory]
    [InlineData(1280d, 860d)]
    [InlineData(960d, 640d)]
    public async Task SendAgain_IsReachedConfirmedAndClosedByKeyboard(double width, double height)
    {
        var check = new FakeHistoryFolderCheckService(FakeHistoryFolderCheckService.Report([.. Enumerable.Range(0, 3).Select(day => FakeHistoryFolderCheckService.Finding(day, HistoryFolderProblem.PdfUnknown))]));
        var repair = new FakeHistoryFolderRepairService(FakeHistoryFolderRepairService.Plan(
            FakeHistoryFolderRepairService.Item(0, ("pdf", HistoryRepairAction.KeepThenReplace)), FakeHistoryFolderRepairService.Refused(1, HistoryRepairReason.CloudOnly))) { Kept = new KeptHistoryFilesInfo("/kept", 3, 900_000, 50L * 1024 * 1024) };
        var settings = new Desktop.ViewModels.PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(),
            new FakePersonalSyncCoordinator(), uiDispatcher: new ImmediateUiDispatcher(), folderCheck: check, folderRepair: repair, folderLauncher: repair);
        await settings.PendingLoad;
        var window = RealizeInWindow(new PersonalSyncSettingsView { DataContext = settings }, width, height);
        List<Button> Buttons() => window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
        Assert.Equal(3, Buttons().Count(button => (button.Content as string) == "Send Again…"));
        AssertNoControlClipsHorizontally(window);

        Press(Buttons().Single(button => (button.Content as string) == "Send All Again…"));
        var close = Buttons().Single(button => button.Name == "CloseSendAgain");
        Assert.True(close.IsFocused); // Enter pressed twice closes the page
        Assert.InRange(Avalonia.VisualExtensions.TranslatePoint(close, default, window)!.Value.Y, 0, height);
        AssertNoControlClipsHorizontally(window);
        Assert.Empty(repair.Confirmed);

        Press(Buttons().Single(button => (button.Content as string) == "Send 1 record"));
        Assert.Single(repair.Confirmed);
        Assert.Equal(("1 record sent again", true), (settings.FolderRepair!.Title, close.IsFocused));
        AssertNoControlClipsHorizontally(window);
        Press(close);
        Assert.Null(settings.FolderRepair);
        Assert.True(Buttons().Single(button => button.Name == "CheckFolderAgain").IsFocused);
        Press(Buttons().Single(button => (button.Content as string) == "Show Kept Files"));
        Assert.Single(repair.Opened);
        window.Close();

        void Press(Button button)
        {
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
            Assert.True(button.Focus());
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }
}
