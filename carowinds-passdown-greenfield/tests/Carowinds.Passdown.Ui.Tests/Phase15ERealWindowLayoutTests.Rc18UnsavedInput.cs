using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// docs/updater-unsaved-text-protection.md: Restart and Install is in Settings, so the question is what is left of half-finished input when
/// Settings is on screen. The real main window with real typing (a partial of this RUN-ALONE class, so the partition is
/// unchanged). Headless is not Windows evidence. Synthetic data only.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    private static async Task<(Window Window, MainViewModel Main, FakeAssociatePassdownService Service)> Rc18WindowAsync()
    {
        var product = new AssociateProduct(
            AssociateProductIdentity.ForDatedProduct(SourceCategory.DatedAdmissionTickets, "RC18-1"), "Synthetic Ticket", SourceCategory.DatedAdmissionTickets,
            IsCustom: false, 40m, OfficialDisplayPrice: null, null, null, DateSpecific: true, FixedDate,
            new AssociateVerificationInfo(AssociateVerificationState.Verified, new DateTimeOffset(FixedDate.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero), null, "Verified."),
            IncludeOnPdf: true, null);
        var service = new FakeAssociatePassdownService { WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with { Products = [product] } };
        var associate = new AssociateViewModel(service, CreateClock(), autosaveDelay: new ManualDebounceScheduler().Delay);
        await associate.PendingLoad;
        var main = new MainViewModel(
            new OperationsDashboardViewModel(new FakeOperationsDashboardService()), new OperationsCalendarViewModel(new FakeOperationsCalendarService(), CreateClock()), associate,
            new OperationalNotesViewModel(new FakeOperationalNotesService(), CreateClock()), new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
            new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator()),
            priceHistory: null, whatsNew: null, placement: CreatePlacement());
        main.ShowAssociateSectionCommand.Execute(null);
        var window = new MainWindow { DataContext = main, Width = 1280, Height = 860 };
        window.Show();
        Rc18Settle(window);
        return (window, main, service);
    }

    private static void Rc18Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2); // a click is matched with the last drawn frame
        Dispatcher.UIThread.RunJobs();
    }

    private static void Rc18Click(Window window, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        Rc18Settle(window);
        Dispatcher.UIThread.Invoke(() => window.MouseUp(center, MouseButton.Left));
        Rc18Settle(window);
    }

    private static Button Rc18Settings(Window window) => SectionButtons(window).Single(b => ReferenceEquals(b.Command, ((MainViewModel)window.DataContext!).ShowSettingsSectionCommand));

    /// <summary>What activating the button does, by mouse or keyboard: it takes the focus and then runs its command.</summary>
    private static void Rc18OpenSettings(Window window)
    {
        var settings = Rc18Settings(window);
        settings.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.Invoke(() => settings.Command!.Execute(settings.CommandParameter)); // as in the application: what follows an answer runs on the dispatcher
        Rc18Settle(window);
    }

    [Theory]
    [InlineData("9:4", false)] // half a time: refused, kept, and the update waits for it
    [InlineData("9:45", true)] // a usable time is saved like any other
    public async Task Rc18_ATimeStillBeingTyped_IsTakenOver_WhenSettingsIsOpened(string typed, bool usable)
    {
        var (window, main, _) = await Rc18WindowAsync();
        try
        {
            var field = window.GetVisualDescendants().OfType<TextBox>().First(b => AutomationProperties.GetName(b)?.StartsWith("North Gate", StringComparison.Ordinal) == true);
            field.BringIntoView();
            Rc18Settle(window);
            field.Focus();
            window.KeyTextInput(typed);
            Rc18Settle(window);
            Assert.Null(main.Associate.NorthGateOverrideText); // only in the field so far

            Rc18OpenSettings(window);

            // RC.19 Stage 2: half a time is asked about before the page is left, and stays exactly as typed.
            Assert.Equal((usable ? AppSection.Settings : AppSection.AssociatePassdown, !usable), (main.SelectedSection, main.Question.IsOpen));
            if (!usable)
            {
                Assert.Equal(("North Gate time:", typed, false), (main.Question.Label, main.Question.Text, main.Question.CanSave));
                Assert.Equal("KeepEditingButton", (window.FocusManager!.GetFocusedElement() as Control)?.Name);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Rc18Settle(window);
                Assert.Equal((AppSection.AssociatePassdown, false, typed), (main.SelectedSection, main.Question.IsOpen, main.Associate.NorthGateOverrideText));
                Assert.Same(field, window.FocusManager!.GetFocusedElement());
                Assert.Equal(typed, field.Text);
            }

            Assert.False(string.IsNullOrEmpty(main.Associate.NorthGateOverrideText));
            Assert.Equal(usable, await main.FlushPendingEditsAsync(isForUpdate: true));
            Assert.Equal(usable ? [] : new[] { "Passdown" }, main.UnsavedPlaces);
            Assert.Equal(usable, main.Associate.NorthGateOverrideText != typed);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Rc19_ATimeStillBeingTyped_IsSeen_WhenTheWindowIsClosed()
    {
        var (window, main, _) = await Rc18WindowAsync();
        try
        {
            var field = window.GetVisualDescendants().OfType<TextBox>().First(b => AutomationProperties.GetName(b)?.StartsWith("North Gate", StringComparison.Ordinal) == true);
            field.BringIntoView();
            Rc18Settle(window);
            field.Focus();
            window.KeyTextInput("9:4");
            Rc18Settle(window);
            Assert.Null(main.Associate.NorthGateOverrideText); // only in the field so far

            ((MainWindow)window).TakeOverFocusedText();

            Assert.Equal(("9:4", "9:4"), (main.Associate.NorthGateOverrideText, field.Text));
            Assert.Equal(new[] { "Passdown" }, main.UnsavedPlaces);
            Assert.True(main.HoldCloseForUnsavedText());
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Rc18_AnOpenPriceWindow_IsAskedAbout_BeforeSettingsCanBeOpened()
    {
        var (window, main, _) = await Rc18WindowAsync();
        try
        {
            main.Associate.ShowProductsSectionCommand.Execute(null);
            Rc18Settle(window);
            var row = main.Associate.ProductSections.SelectMany(s => s.Products).Single();
            var edit = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b)?.Contains("Edit", StringComparison.Ordinal) == true && ReferenceEquals(b.DataContext, row));
            edit.Focus(NavigationMethod.Tab);
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            edit.Command?.Execute(edit.CommandParameter);
            Rc18Settle(window);
            Assert.True(main.Associate.PriceEditor.IsOpen);
            main.Associate.PriceEditor.EditText = "12.34";

            Rc18Click(window, Rc18Settings(window));

            // RC.19 Stage 2: the first click closes the small window and asks, with the price still there.
            Assert.False(main.Associate.PriceEditor.IsOpen);
            Assert.Equal((AppSection.AssociatePassdown, true, "12.34"), (main.SelectedSection, main.Question.IsOpen, main.Question.Text));
            Assert.Equal("KeepEditingButton", (window.FocusManager!.GetFocusedElement() as Control)?.Name);
            Assert.False(await main.FlushPendingEditsAsync(isForUpdate: true));

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // the safe answer is the default one
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Rc18Settle(window);
            Assert.Equal((true, "12.34", false), (main.Associate.PriceEditor.IsOpen, main.Associate.PriceEditor.EditText, main.Question.IsOpen));

            Rc18Click(window, Rc18Settings(window));
            main.Question.DiscardCommand.Execute(null);
            Rc18Settle(window);
            Assert.True(main.Question.Pending.IsCompletedSuccessfully);
            Assert.Equal(("$40.00", false), (row.EffectivePriceText, main.Associate.PriceEditor.IsDirty));

            Rc18OpenSettings(window);
            Assert.Equal(AppSection.Settings, main.SelectedSection);
            Assert.True(await main.FlushPendingEditsAsync(isForUpdate: true));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
