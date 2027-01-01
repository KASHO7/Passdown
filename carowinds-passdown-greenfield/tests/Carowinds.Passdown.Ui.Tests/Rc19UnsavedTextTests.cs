using Microsoft.Extensions.Logging.Abstractions;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// RC.19 Stage 2 (docs/rc19-stage2-unsaved-text.md): typed text is never lost without an answer, on a page change, a date change, closing an
/// editor, newer data arriving, or closing the app. The real shell and editors with made-up data and stand-in stores.
/// </summary>
public sealed class Rc19UnsavedTextTests
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ pages and dates

    [Theory]
    [InlineData("price", "12.3", "Price for Synthetic Ticket:")]
    [InlineData("ride time", " Ride A, Ri", "Early Ride Time:")]
    [InlineData("time", "9:4", "North Gate time:")]
    [InlineData("count", "12x", "Pre-solds:")]
    [InlineData("manual time", "1:", "Manual opening time:")]
    public Task LeavingThePage_OrTheDate_Asks_AndKeepEditingChangesNothing(string kind, string typed, string label) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync(kind, typed);
        var saves = app.Passdowns.SaveCalls.Count;

        foreach (var leave in app.WaysToLeave())
        {
            leave();
            Assert.Equal((true, label), (app.Question.IsOpen, app.Question.Label));
            Assert.Equal((AppSection.AssociatePassdown, Day1), (app.Main.SelectedSection, app.Associate.SelectedDate));
            app.Question.KeepEditingCommand.Execute(null);
            await app.Question.Pending;
            Assert.Equal((false, typed), (app.Question.IsOpen, app.Typed(kind)));
            Assert.Equal((AppSection.AssociatePassdown, Day1), (app.Main.SelectedSection, app.Associate.SelectedDate));
        }

        Assert.Equal(kind == "price", app.Associate.PriceEditor.IsOpen);
        Assert.Equal(saves, app.Passdowns.SaveCalls.Count);
        Assert.Empty(app.Rides.SaveMonthlyCalls);
    });

    [Theory]
    [InlineData("price", "12.3")]
    [InlineData("ride time", "Ride A")]
    [InlineData("time", "9:4")]
    [InlineData("count", "12x")]
    public Task DontSave_GivesItUp_StoresNothing_AndGoesOn(string kind, string typed) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync(kind, typed);
        var saves = app.Passdowns.SaveCalls.Count;

        app.Associate.NextDayCommand.Execute(null);
        app.Question.DiscardCommand.Execute(null);
        await app.Question.Pending;
        await app.Associate.PendingLoad;

        Assert.Equal((Day1.AddDays(1), false), (app.Associate.SelectedDate, app.Question.IsOpen));
        Assert.Equal(saves, app.Passdowns.SaveCalls.Count);
        Assert.Empty(app.Rides.SaveMonthlyCalls);
        Assert.Empty(app.Main.UnsavedPlaces);

        app.Associate.PreviousDayCommand.Execute(null); // nothing is left to ask about
        await app.Associate.PendingLoad;
        Assert.Equal((Day1, false), (app.Associate.SelectedDate, app.Question.IsOpen));
        if (kind == "ride time")
        {
            await app.Associate.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null); // shows what is stored
        }

        Assert.NotEqual(typed, app.Typed(kind));
    });

    [Fact]
    public Task Save_StoresAPrice_OnItsOwnDate_ThenGoesOn() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.34");
        app.Associate.NextDayCommand.Execute(null);
        app.Question.SaveCommand.Execute(null);
        await app.Question.Pending;
        await app.Associate.PendingLoad;

        Assert.Equal(Day1.AddDays(1), app.Associate.SelectedDate);
        Assert.Contains(app.Passdowns.SaveCalls, call => call.OperatingDate == Day1 && System.Text.Json.JsonSerializer.Serialize(call.Draft).Contains("12.34", StringComparison.Ordinal));
        Assert.DoesNotContain(app.Passdowns.SaveCalls, call => call.OperatingDate != Day1);
    });

    [Fact]
    public Task Save_StoresEarlyRideTime_ThenGoesOn() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("ride time", "Ride A");
        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Question.SaveCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal("Ride A", string.Join(", ", Assert.Single(app.Rides.SaveMonthlyCalls).Rides ?? []));
        Assert.Equal((AppSection.Dashboard, 0), (app.Main.SelectedSection, app.Main.UnsavedPlaces.Count));
    });

    [Fact]
    public Task APriceThatCannotBeSaved_IsNotReportedAsSaved_AndStays() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "twelve");
        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Question.SaveCommand.Execute(null);
        await app.Question.Pending;

        Assert.Equal((AppSection.AssociatePassdown, true, "twelve"), (app.Main.SelectedSection, app.Associate.PriceEditor.IsOpen, app.Associate.PriceEditor.EditText));
        Assert.False(string.IsNullOrEmpty(app.Associate.PriceEditor.ErrorText));
        Assert.Empty(app.Passdowns.SaveCalls);
    });

    [Fact]
    public Task ANoteThatCannotBeStored_StaysOnItsPage_WithItsText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Main.ShowOperationalNotesSectionCommand.Execute(null);
        app.Main.Notes.NewNoteCommand.Execute(null);
        app.Main.Notes.EditorTitle = "Synthetic note";
        app.Notes.CreateException = new IOException("synthetic");

        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Question.SaveCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((AppSection.OperationalNotes, true, "Synthetic note"), (app.Main.SelectedSection, app.Main.Notes.IsEditing, app.Main.Notes.EditorTitle));
        Assert.True(app.Main.Notes.HoldsRefusedText);
        Assert.False(string.IsNullOrEmpty(app.Main.Notes.EditorValidationMessage));
        Assert.Empty(await app.Notes.ListAsync());

        app.Notes.CreateException = null;
        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Question.SaveCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((AppSection.Dashboard, false), (app.Main.SelectedSection, app.Main.Notes.IsEditing));
        Assert.Equal("Synthetic note", Assert.Single(await app.Notes.ListAsync()).Title);
    });

    [Fact]
    public Task NothingTyped_OrTypedBack_OrSaved_IsNeverAskedAbout() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.3");
        app.Associate.PriceEditor.EditText = app.Row.PriceEditorInitialTextForTest();
        await app.TypeAsync("ride time", "Ride A");
        app.Associate.EarlyRideTimeEditor.MonthlyErtRidesText = "";
        app.Associate.PreSoldsText = "250"; // saved by itself, as ever
        app.Main.ShowOperationalNotesSectionCommand.Execute(null);
        Assert.Equal((AppSection.OperationalNotes, false), (app.Main.SelectedSection, app.Question.IsOpen));

        app.Main.Notes.NewNoteCommand.Execute(null);
        app.Main.ShowAssociateSectionCommand.Execute(null);
        Assert.Equal((AppSection.AssociatePassdown, false, false), (app.Main.SelectedSection, app.Question.IsOpen, app.Main.Notes.IsEditing));

        app.Associate.NextDayCommand.Execute(null);
        await app.Associate.PendingLoad;
        Assert.Equal((Day1.AddDays(1), false), (app.Associate.SelectedDate, app.Question.IsOpen));
        Assert.Equal(250, app.Passdowns.SaveCalls[^1].Draft.PreSolds);
    });

    [Fact]
    public Task TwoTexts_AreAskedAboutOneByOne_AndTheFirstIsKept_WhenTheSecondIs() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("ride time", "Ride A");
        await app.TypeAsync("time", "9:4");
        app.Main.ShowDashboardSectionCommand.Execute(null);
        Assert.Equal("Early Ride Time:", app.Question.Label);
        app.Question.DiscardCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(("North Gate time:", "Leave without it", false), (app.Question.Label, app.Question.DiscardText, app.Question.CanSave));
        app.Question.KeepEditingCommand.Execute(null);
        await app.Question.Pending;

        Assert.Equal((AppSection.AssociatePassdown, "Ride A", "9:4"), (app.Main.SelectedSection, app.Typed("ride time"), app.Typed("time")));
    });

    // ------------------------------------------------------------------ closing an editor

    [Fact]
    public Task ClosingAnEditor_Asks_OnlyWhenSomethingWasTyped() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var price = app.Associate.PriceEditor;
        app.Row.EditPriceCommand.Execute(null);
        price.CancelCommand.Execute(null);
        Assert.Equal((false, false), (price.IsOpen, app.Question.IsOpen));

        await app.TypeAsync("price", "12.3");
        foreach (var close in new Action[] { () => price.CancelCommand.Execute(null), () => price.IsOpen = false, price.RequestClose, () => app.Associate.ShowNotesSectionCommand.Execute(null) })
        {
            close();
            Assert.Equal((false, true), (price.IsOpen, app.Question.IsOpen));
            app.Question.KeepEditingCommand.Execute(null);
            await app.Question.Pending;
            Assert.Equal((true, "12.3", false), (price.IsOpen, price.EditText, app.Question.IsOpen));
        }

        price.CancelCommand.Execute(null);
        app.Question.DiscardCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((false, false, "$40.00"), (price.IsOpen, price.IsDirty, app.Row.EffectivePriceText));

        var rides = app.Associate.EarlyRideTimeEditor;
        await app.TypeAsync("ride time", "Ride A");
        rides.CancelErtEditorCommand.Execute(null);
        app.Question.KeepEditingCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((true, "Ride A"), (rides.IsErtEditorOpen, rides.MonthlyErtRidesText));
        rides.CancelErtEditorCommand.Execute(null);
        app.Question.DiscardCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((false, false), (rides.IsErtEditorOpen, rides.IsDirty));
    });

    [Fact]
    public Task AnOverrideThatIsNotTicked_CannotBeSaved_AndSaysSo() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var rides = app.Associate.EarlyRideTimeEditor;
        await rides.OpenErtEditorCommand.ExecuteAsync(null);
        rides.OverrideRidesText = "Ride B";
        app.Main.ShowDashboardSectionCommand.Execute(null);
        Assert.Equal((true, false, "Ride B"), (app.Question.HasProblem, app.Question.CanSave, app.Question.Text));
        app.Question.SaveCommand.Execute(null); // does nothing
        Assert.True(app.Question.IsOpen);
        app.Question.KeepEditingCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal("Ride B", rides.OverrideRidesText);
    });

    // ------------------------------------------------------------------ newer data meanwhile

    [Theory]
    [InlineData("official data")]
    [InlineData("sync")]
    [InlineData("check online")]
    public Task NewerData_WaitsForATypedPrice_AndIsShownAfterwards(string arrives) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.3");
        app.OfficialPrice = 55m;
        await (arrives switch
        {
            "sync" => app.Associate.HandleSyncLocalChangesAsync([new SyncEntityKey(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1))]),
            "check online" => app.Associate.CheckOnlineCommand.ExecuteAsync(null),
            _ => app.Associate.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day1)),
        });
        Assert.Equal((true, "12.3", "$40.00"), (app.Associate.PriceEditor.IsOpen, app.Associate.PriceEditor.EditText, app.Row.EffectivePriceText));

        app.Associate.PriceEditor.CancelCommand.Execute(null);
        app.Question.DiscardCommand.Execute(null);
        await app.Question.Pending;
        for (var i = 0; i < 20 && app.Row.EffectivePriceText != "$55.00"; i++)
        {
            await Task.Yield();
        }

        Assert.Equal("$55.00", app.Row.EffectivePriceText);
    });

    [Fact]
    public Task TextTypedWhileAnotherDateLoads_HoldsTheDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Passdowns.LoadGate = new TaskCompletionSource<bool>();
        app.Associate.NextDayCommand.Execute(null);
        app.Associate.NorthGateOverrideText = "9:4";
        app.Passdowns.LoadGate.SetResult(true);
        await app.Associate.PendingLoad;
        Assert.Equal((Day1, "9:4"), (app.Associate.SelectedDate, app.Associate.NorthGateOverrideText));
        Assert.Equal(AssociateViewModel.DateSwitchBlockedByTextMessage, app.Associate.SaveBlockedMessage);
    });

    // ------------------------------------------------------------------ closing the app

    [Theory]
    [InlineData("price")]
    [InlineData("note")]
    public Task ClosingTheApp_WarnsOnce_AndAgainAfterAWhile(string kind) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var time = new Clock();
        app.Main.Time = time;
        if (kind == "note")
        {
            app.Main.ShowOperationalNotesSectionCommand.Execute(null);
            app.Main.Notes.NewNoteCommand.Execute(null);
            app.Main.Notes.EditorTitle = "Synthetic note";
        }
        else
        {
            await app.TypeAsync("price", "12.3");
        }

        Assert.False(await app.Main.FlushPendingEditsAsync());
        Assert.True(app.Main.HoldCloseForUnsavedText());
        time.Elapsed = MainViewModel.CloseWarningLimit - TimeSpan.FromSeconds(1);
        Assert.False(app.Main.HoldCloseForUnsavedText()); // two closes in a row still end the app
        time.Elapsed = TimeSpan.FromHours(3);
        Assert.True(app.Main.HoldCloseForUnsavedText()); // a warning of hours ago does not count
        Assert.Equal(kind == "note" ? "Synthetic note" : "12.3", kind == "note" ? app.Main.Notes.EditorTitle : app.Associate.PriceEditor.EditText);
    });

    /// <summary>RC.19 Stage 3 (owner, 2026-12-31): the second close gives up only the text that was warned about, never newer text.</summary>
    [Theory]
    [InlineData("price", "12.3", "45.6")]
    [InlineData("ride time", "Ride A", "Ride A, Ride B")]
    [InlineData("time", "9:4", "9:5")]
    [InlineData("count", "12x", "13x")]
    [InlineData("manual time", "1:", "2:")]
    [InlineData("note", "Synthetic note", "Synthetic note, longer")]
    public Task ASecondClose_AfterTheTextWasChanged_WarnsAgain(string kind, string first, string later) => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        if (kind == "note")
        {
            app.Main.ShowOperationalNotesSectionCommand.Execute(null);
            app.Main.Notes.NewNoteCommand.Execute(null);
        }

        await Type(first);
        Assert.False(await app.Main.FlushPendingEditsAsync());
        Assert.True(app.Main.HoldCloseForUnsavedText());

        await Type(later);
        Assert.False(await app.Main.FlushPendingEditsAsync());
        Assert.True(app.Main.HoldCloseForUnsavedText());
        Assert.Equal(later, kind == "note" ? app.Main.Notes.EditorTitle : app.Typed(kind));
        Assert.False(app.Main.HoldCloseForUnsavedText()); // unchanged since that warning

        async Task Type(string text)
        {
            switch (kind)
            {
                case "note":
                    app.Main.Notes.EditorTitle = text;
                    break;
                case "price" when app.Associate.PriceEditor.IsOpen:
                    app.Associate.PriceEditor.EditText = text;
                    break;
                case "ride time" when app.Associate.EarlyRideTimeEditor.IsErtEditorOpen:
                    app.Associate.EarlyRideTimeEditor.MonthlyErtRidesText = text;
                    break;
                default:
                    await app.TypeAsync(kind, text);
                    break;
            }
        }
    });

    /// <summary>Stopping the background work takes up to a few seconds with the window still on screen: nothing can be typed in it then.</summary>
    [Fact]
    public Task OnceClosingIsDecided_NothingMoreCanBeTyped() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.3");
        var stopping = new TaskCompletionSource();
        var enabledWhileStopping = true;
        var ended = 0;
        var sequence = new AppShutdownSequence(
            _ => app.Main.FlushPendingEditsAsync(),
            () => { enabledWhileStopping = app.Main.IsInteractionEnabled; return stopping.Task; },
            () => Task.CompletedTask, () => Task.CompletedTask, app.Main.HoldCloseForUnsavedText, () => { }, () => ended++, NullLogger.Instance, app.Main.StopInput);

        Assert.True(sequence.OnRequested());
        await sequence.Pending;
        Assert.Equal((true, "12.3", 0), (app.Main.IsInteractionEnabled, app.Associate.PriceEditor.EditText, ended)); // warned: goes on as before

        Assert.True(sequence.OnRequested());
        for (var i = 0; i < 200 && enabledWhileStopping; i++)
        {
            await Task.Delay(5);
        }

        Assert.Equal((false, false, false, 0), (enabledWhileStopping, app.Main.IsInteractionEnabled, app.Associate.PriceEditor.IsOpen, ended));
        stopping.SetResult();
        Assert.True(await sequence.Pending);
        Assert.Equal(1, ended);
    });

    [Fact]
    public Task TextTypedWhileTheClosingSaveRuns_IsHeldAndWarnedAbout() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        Assert.True(await app.Main.FlushPendingEditsAsync());
        Assert.False(app.Main.HasTextToLose);
        await app.TypeAsync("time", "9:4"); // after the save, before the decision
        Assert.True(app.Main.HasTextToLose);
        Assert.True(app.Main.HoldCloseForUnsavedText());

        // The app's own wiring asks for this after the save, and only when it is not closing for an update.
        var wiring = File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/App.axaml.cs"));
        Assert.Contains("return saved && !mainViewModel.HasTextToLose;", wiring, StringComparison.Ordinal);
        Assert.Contains("mainViewModel.StopInput);", wiring, StringComparison.Ordinal);
    });

    // ------------------------------------------------------------------ RC.19 Stage 3: which hours apply

    [Fact]
    public Task HoursChoice_SwitchesOneAtATime_KeepsTheTypedTimes_AndShowsTheOfficialHoursBesideOthers() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var passdown = app.Associate;
        Assert.Equal((PassdownHoursSource.Official, null), (passdown.HoursSource, passdown.OfficialHoursNote));

        await passdown.UseHoursCommand.ExecuteAsync(PassdownHoursSource.Manual);
        passdown.ManualOpeningTimeText = "10:15 AM";
        passdown.ManualClosingTimeText = "7:45 PM";
        Assert.Equal((true, false, true), (passdown.ManualHoursOverrideEnabled, passdown.PrivateBuyoutEnabled, passdown.UsesManualHours));
        Assert.StartsWith("Official: ", passdown.OfficialHoursNote, StringComparison.Ordinal);

        await passdown.UseHoursCommand.ExecuteAsync(PassdownHoursSource.PrivateBuyout);
        Assert.Equal((false, true), (passdown.ManualHoursOverrideEnabled, passdown.PrivateBuyoutEnabled));

        await passdown.UseHoursCommand.ExecuteAsync(PassdownHoursSource.Official);
        Assert.Equal((false, false, null), (passdown.ManualHoursOverrideEnabled, passdown.PrivateBuyoutEnabled, passdown.OfficialHoursNote));
        Assert.Equal(("10:15 AM", "7:45 PM"), (passdown.ManualOpeningTimeText, passdown.ManualClosingTimeText));
        Assert.False(app.Question.IsOpen); // nothing would be lost
    });

    [Fact]
    public Task ADraftWithBothSwitchesOn_ShowsTheOneInUse_AndIsNotChangedByShowingIt() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Associate.ManualHoursOverrideEnabled = app.Associate.PrivateBuyoutEnabled = true; // RC.18 allowed both
        Assert.Equal(PassdownHoursSource.PrivateBuyout, app.Associate.HoursSource);
        await app.Associate.UseHoursCommand.ExecuteAsync(PassdownHoursSource.PrivateBuyout);
        Assert.True(app.Associate.ManualHoursOverrideEnabled);
    });

    [Fact]
    public Task AnInvalidManualTime_IsAskedAbout_BeforeItsFieldGoes() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("manual time", "1:");
        await app.TypeAsync("time", "9:4"); // the gate field stays on screen, so it is not part of the question

        app.Associate.UseHoursCommand.Execute(PassdownHoursSource.Official);
        Assert.Equal((true, "Manual opening time:"), (app.Question.IsOpen, app.Question.Label));
        app.Question.KeepEditingCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((PassdownHoursSource.Manual, "1:"), (app.Associate.HoursSource, app.Associate.ManualOpeningTimeText));

        app.Associate.UseHoursCommand.Execute(PassdownHoursSource.Official);
        app.Question.DiscardCommand.Execute(null);
        await app.Question.Pending;
        Assert.Equal((PassdownHoursSource.Official, "9:4"), (app.Associate.HoursSource, app.Associate.NorthGateOverrideText));
        Assert.NotEqual("1:", app.Associate.ManualOpeningTimeText);
    });

    [Fact]
    public Task UseOfficial_OnTheRow_RemovesTheChangedPrice_LikeInTheEditor() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.34");
        app.Associate.PriceEditor.SaveCommand.Execute(null);
        Assert.True(app.Row.HasOverride);
        app.Row.ResetToOfficialCommand.Execute(null);
        Assert.Equal((false, app.Row.OfficialPriceText), (app.Row.HasOverride, app.Row.EffectivePriceText));
    });

    [Fact]
    public Task ClosingTheApp_WhileTheQuestionIsOpen_KeepsTheText_AndWarns() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.TypeAsync("price", "12.3");
        app.Main.ShowDashboardSectionCommand.Execute(null);
        Assert.True(app.Question.IsOpen);
        Assert.False(await app.Main.FlushPendingEditsAsync());
        Assert.True(app.Main.HoldCloseForUnsavedText());
        await app.Question.Pending;
        Assert.Equal((false, AppSection.AssociatePassdown, "12.3"), (app.Question.IsOpen, app.Main.SelectedSection, app.Associate.PriceEditor.EditText));
        Assert.Contains(AssociateViewModel.CloseBlockedByPriceMessage, app.Associate.SaveBlockedMessage, StringComparison.Ordinal);
    });

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Elapsed.Ticks;
    }

    private sealed class Shell
    {
        public decimal OfficialPrice { get; set; } = 40m;

        public FakeAssociatePassdownService Passdowns { get; } = new();

        public FakeOperationalNotesService Notes { get; } = new();

        public FakeErtConfigurationService Rides { get; } = new();

        public AssociateViewModel Associate { get; private set; } = null!;

        public MainViewModel Main { get; private set; } = null!;

        public UnsavedQuestionViewModel Question => Main.Question;

        public ProductRowViewModel Row => Associate.ProductSections.SelectMany(s => s.Products).Single();

        public async Task StartAsync()
        {
            var clock = new FakeClock(Now);
            Passdowns.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with { EarlyRideTime = Rides.Resolve(date), Products = [Product(date)] };
            Associate = new AssociateViewModel(Passdowns, clock, ertConfigurationService: Rides, autosaveDelay: new ManualDebounceScheduler().Delay);
            await Associate.PendingLoad;
            Main = new MainViewModel(
                new OperationsDashboardViewModel(new FakeOperationsDashboardService()), new OperationsCalendarViewModel(new FakeOperationsCalendarService(), clock), Associate,
                new OperationalNotesViewModel(Notes, clock), new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
                new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator()));
            Main.ShowAssociateSectionCommand.Execute(null);
        }

        private AssociateProduct Product(DateOnly date) => new(
            AssociateProductIdentity.ForDatedProduct(SourceCategory.DatedAdmissionTickets, "RC19-1"), "Synthetic Ticket", SourceCategory.DatedAdmissionTickets,
            IsCustom: false, OfficialPrice, OfficialDisplayPrice: null, null, null, DateSpecific: true, date,
            new AssociateVerificationInfo(AssociateVerificationState.Verified, Now, null, "Verified."), IncludeOnPdf: true, null);

        public async Task TypeAsync(string kind, string typed)
        {
            switch (kind)
            {
                case "price":
                    Associate.ShowProductsSectionCommand.Execute(null);
                    Row.EditPriceCommand.Execute(null);
                    Associate.PriceEditor.EditText = typed;
                    break;
                case "ride time":
                    await Associate.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
                    Associate.EarlyRideTimeEditor.MonthlyErtRidesText = typed;
                    break;
                case "time":
                    Associate.NorthGateOverrideText = typed;
                    break;
                case "count":
                    Associate.PreSoldsText = typed;
                    break;
                case "manual time":
                    Associate.ManualHoursOverrideEnabled = true;
                    await Associate.FlushPendingAutosaveAsync();
                    Associate.ManualOpeningTimeText = typed;
                    break;
            }
        }

        public string? Typed(string kind) => kind switch
        {
            "price" => Associate.PriceEditor.EditText,
            "ride time" => Associate.EarlyRideTimeEditor.MonthlyErtRidesText,
            "time" => Associate.NorthGateOverrideText,
            "count" => Associate.PreSoldsText,
            _ => Associate.ManualOpeningTimeText,
        };

        public IEnumerable<Action> WaysToLeave() =>
        [
            () => Main.ShowDashboardSectionCommand.Execute(null), () => Main.ShowOperationsCalendarSectionCommand.Execute(null), () => Main.ShowHistorySectionCommand.Execute(null),
            () => Main.ShowMorningMessageSectionCommand.Execute(null), () => Main.ShowOperationalNotesSectionCommand.Execute(null), () => Main.ShowSettingsSectionCommand.Execute(null),
            () => Associate.NextDayCommand.Execute(null), () => Associate.PreviousDayCommand.Execute(null),
            () => Associate.SelectedDateForPicker = Day1.AddDays(3).ToDateTime(TimeOnly.MinValue),
            () => _ = Associate.GoToDateAsync(Day1.AddDays(5)),
        ];
    }

    private static async Task<Shell> OpenAsync()
    {
        var shell = new Shell();
        await shell.StartAsync();
        return shell;
    }
}

file static class RowText
{
    public static string PriceEditorInitialTextForTest(this ProductRowViewModel row) => ((IPriceEditTarget)row).PriceEditorInitialText;
}
