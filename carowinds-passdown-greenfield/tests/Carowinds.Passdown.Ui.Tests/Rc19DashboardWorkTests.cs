using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// RC.19 Stage 4 (docs/rc19-stage4-dashboard-morning-message.md): today's work on the Dashboard, and the way from the Morning Message to Placement
/// and back. The real shell with made-up data and stand-in stores.
/// </summary>
public sealed class Rc19DashboardWorkTests
{
    private static readonly DateOnly Today = FakeOperationsDashboardService.DefaultDate;
    private static readonly DateOnly Later = Today.AddDays(3);
    private static readonly DateTimeOffset Now = new(Today.ToDateTime(new TimeOnly(13, 12)), TimeSpan.Zero); // 9:12 AM ET

    private static DashboardPlacementStatus Placed(int open, string[] missing, string[]? single = null, bool started = true) =>
        new(new PlacementDayProgress(open, missing, single ?? [], started, IsParkClosed: false));

    private static OperationsDashboardSnapshot Snapshot(DashboardPassdownStatus status = DashboardPassdownStatus.DraftInProgress, DashboardParkStatus? park = null)
    {
        var snapshot = FakeOperationsDashboardService.DefaultSnapshot(Today);
        return snapshot with
        {
            PassdownStatus = new DashboardPassdownStatusSummary(status, null, null),
            ParkStatus = park is { } p ? snapshot.ParkStatus with { Status = p } : snapshot.ParkStatus,
        };
    }

    private static (bool Placement, bool Message, bool Passdown) Next(DashboardDayWork work) => (work.IsPlacementNext, work.IsMessageNext, work.IsPassdownNext);

    // ------------------------------------------------------------------ what is said

    [Fact]
    public void TheNextOne_FollowsTheDay_AndIsNeverTwo()
    {
        var copied = new MorningMessageCopyState(Today, Now, HasChanged: false);
        var done = Placed(3, []);
        Assert.Equal((true, false, false), Next(DashboardDayWork.Build(true, Placed(3, ["Synthetic Gate"]), copied, Snapshot())));
        Assert.Equal((false, true, false), Next(DashboardDayWork.Build(true, done, null, Snapshot())));
        Assert.Equal((false, false, true), Next(DashboardDayWork.Build(true, done, copied, Snapshot())));
        Assert.Equal((false, false, true), Next(DashboardDayWork.Build(true, done, copied with { HasChanged = true }, Snapshot()))); // said, not pushed
        Assert.Equal((false, false, false), Next(DashboardDayWork.Build(true, Placed(3, ["Synthetic Gate"]), null, Snapshot(DashboardPassdownStatus.Finalized))));
        Assert.Equal((false, false, true), Next(DashboardDayWork.Build(true, Placed(3, ["Synthetic Gate"]), null, Snapshot(park: DashboardParkStatus.Closed))));
        Assert.Equal((false, false, false), Next(DashboardDayWork.Build(true, null, null, Snapshot()))); // still being read
        Assert.Equal((false, true, false), Next(DashboardDayWork.Build(false, null, null, Snapshot())));
    }

    [Fact]
    public void TheWords_SayWhatIsKnown_AndNoMore()
    {
        var work = DashboardDayWork.Build(true, Placed(9, ["Gate A", "Gate B"], ["Gate C"]), new MorningMessageCopyState(Today, Now, true), Snapshot());
        Assert.Equal("7 of 9 open locations have names", work.PlacementText);
        Assert.Equal("Still to enter: Gate A, Gate B\nOne name only: Gate C", work.PlacementDetail);
        Assert.Equal("Copied 9:12 AM ET, changed since", work.MessageText);

        var nothing = DashboardDayWork.Build(true, Placed(0, [], started: false), null, Snapshot());
        Assert.Equal(("No names yet", "Not copied since the app was opened"), (nothing.PlacementText, nothing.MessageText));

        var unreadable = DashboardDayWork.Build(true, new DashboardPlacementStatus(null, "Synthetic reason."), null, Snapshot());
        Assert.Equal(("Synthetic reason.", null, false), (unreadable.PlacementText, unreadable.PlacementDetail, unreadable.IsPlacementNext));
    }

    [Fact]
    public Task AnUnreadablePlacementFile_IsSaid_NotShownAsNothingPlaced() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(store => store.Status = PlacementFileStatus.Malformed);
        app.Main.ShowDashboardSectionCommand.Execute(null);
        await app.Main.Dashboard.PendingDayWork;
        Assert.Contains("couldn't be read", app.Main.Dashboard.DayWork!.PlacementText, StringComparison.Ordinal);
    });

    // ------------------------------------------------------------------ the Dashboard's own ways

    [Fact]
    public Task OpenPlacement_AndOpenMorningMessage_ShowToday_WhateverWasOpenBefore() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.Associate.GoToDateAsync(Later);
        await app.Associate.PendingLoad;
        await app.ShowPlacementAsync();
        await app.Placement.ShowWeekCommand.ExecuteAsync(null);
        await app.Placement.NextCommand.ExecuteAsync(null);

        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Main.Dashboard.OpenPlacementCommand.Execute(null);
        await app.Main.PendingPlacementTransition;
        Assert.Equal((AppSection.Placement, Today, true, false), (app.Main.SelectedSection, app.Placement.Date, app.Placement.IsDayMode, app.Placement.CanReturnToMessage));

        app.Main.ShowDashboardSectionCommand.Execute(null);
        app.Main.Dashboard.OpenMorningMessageCommand.Execute(null);
        await app.MessageOpenAsync();
        Assert.Equal((AppSection.MorningMessage, Today), (app.Main.SelectedSection, app.Associate.SelectedDate));
        Assert.Contains("August 26, 2026", app.Message.OperatingDateText, StringComparison.Ordinal);
    });

    // ------------------------------------------------------------------ message -> Placement -> message

    [Fact]
    public Task EditPlacement_OpensTheMessagesDate_AndBackShowsTheNewName_WithTheUnfinishedText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(store => store.Days[Later] = new PlacementDay([new PlacementAssignment("toll-plaza", "A. Alpha", "B. Bravo", false)], []));
        await app.Associate.GoToDateAsync(Later);
        await app.OpenMessageAsync();
        app.Message.Reminders = "- half a sent"; // not saved yet
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        app.Message.Reminders = "- half a sentence";
        var before = app.Message.PlacementPicturePng;

        await app.Message.EditPlacementCommand.ExecuteAsync(null);
        await app.Main.PendingPlacementTransition;
        Assert.Equal((AppSection.Placement, Later, true, true), (app.Main.SelectedSection, app.Placement.Date, app.Placement.IsDayMode, app.Placement.CanReturnToMessage));

        app.Row("toll-plaza").Open = "C. Charlie";
        await app.Placement.ReturnToMessageCommand.ExecuteAsync(null);
        await app.MessageOpenAsync();

        Assert.Equal((AppSection.MorningMessage, Later), (app.Main.SelectedSection, app.Associate.SelectedDate));
        Assert.Equal("C. Charlie", app.Store.Days[Later].For("toll-plaza")!.Open);
        Assert.False(before!.AsSpan().SequenceEqual(app.Message.PlacementPicturePng));
        Assert.Equal("- half a sentence", app.Message.Reminders);
        Assert.Equal("Copied 9:12 AM ET, changed since", app.Message.CopyStateText);
        Assert.False(app.Placement.CanReturnToMessage);
        Assert.False(app.Store.Days.ContainsKey(Today));
    });

    [Fact]
    public Task Back_ReturnsToTheMessagesDate_EvenAfterLookingAtAnotherDay() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.Associate.GoToDateAsync(Later);
        await app.OpenMessageAsync();
        await app.Message.EditPlacementCommand.ExecuteAsync(null);
        await app.Main.PendingPlacementTransition;
        await app.Placement.NextCommand.ExecuteAsync(null);
        Assert.Equal(Later.AddDays(1), app.Placement.Date);
        await app.Placement.ReturnToMessageCommand.ExecuteAsync(null);
        await app.MessageOpenAsync();
        Assert.Equal((AppSection.MorningMessage, Later), (app.Main.SelectedSection, app.Associate.SelectedDate));
    });

    [Fact]
    public Task AnEntryThatCannotBeSaved_KeepsPlacementOpen_AndItsName() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.OpenMessageAsync();
        await app.Message.EditPlacementCommand.ExecuteAsync(null);
        await app.Main.PendingPlacementTransition;
        app.Row("toll-plaza").Open = "C. Charlie";
        app.Store.FailSavesWith = new IOException("synthetic");

        await app.Placement.ReturnToMessageCommand.ExecuteAsync(null);
        Assert.Equal((AppSection.Placement, "C. Charlie", true), (app.Main.SelectedSection, app.Row("toll-plaza").Open, app.Placement.CanReturnToMessage));
        Assert.True(app.Placement.HasStatusMessage);

        app.Store.FailSavesWith = null;
        await app.Placement.ReturnToMessageCommand.ExecuteAsync(null);
        await app.MessageOpenAsync();
        Assert.Equal((AppSection.MorningMessage, "C. Charlie"), (app.Main.SelectedSection, app.Store.Days[Today].For("toll-plaza")!.Open));
    });

    [Fact]
    public Task MessageTextThatCannotBeSaved_StaysOnItsPage() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.OpenMessageAsync();
        app.Messages.Fails = true;
        app.Message.OdNotes = "- unfinished";
        await app.Message.EditPlacementCommand.ExecuteAsync(null);
        Assert.Equal((AppSection.MorningMessage, true, "- unfinished"), (app.Main.SelectedSection, app.Message.IsOpen, app.Message.OdNotes));
        Assert.True(app.Message.StatusIsError);
    });

    [Fact]
    public Task TheBackLink_IsOnlyThere_AfterEditPlacement() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.OpenMessageAsync();
        await app.Message.EditPlacementCommand.ExecuteAsync(null);
        app.Main.ShowOperationsCalendarSectionCommand.Execute(null);
        await app.ShowPlacementAsync();
        Assert.False(app.Placement.CanReturnToMessage);
    });

    // ------------------------------------------------------------------ copied, and changed since

    [Fact]
    public Task Copied_IsRemembered_AndSaysWhenTheMessageWouldReadDifferently() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(store => store.Days[Today] = new PlacementDay([new PlacementAssignment("toll-plaza", "A. Alpha", "B. Bravo", false)], []));
        await app.OpenMessageAsync();
        Assert.Null(app.Message.CopyStateText);
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        Assert.Null(app.Message.CopyStateText); // the status line says it
        Assert.Equal(new MorningMessageCopyState(Today, Now, false), app.Message.CopyState);

        async Task<string> OnTheDashboardAsync()
        {
            app.Main.ShowOperationsCalendarSectionCommand.Execute(null); // read again whenever the page is shown
            app.Main.ShowDashboardSectionCommand.Execute(null);
            await app.Main.Dashboard.PendingDayWork;
            return app.Main.Dashboard.DayWork!.MessageText;
        }

        Assert.Equal("Copied 9:12 AM ET", await OnTheDashboardAsync());
        app.Store.Days[Today] = new PlacementDay([new PlacementAssignment("toll-plaza", "C. Charlie", "B. Bravo", false)], []);
        Assert.Equal("Copied 9:12 AM ET, changed since", await OnTheDashboardAsync());

        await app.OpenMessageAsync();
        await app.Message.CopyPlainTextCommand.ExecuteAsync(null);
        Assert.Equal("Copied 9:12 AM ET", await OnTheDashboardAsync());
        app.Store.Days[Today] = new PlacementDay([new PlacementAssignment("toll-plaza", "D. Delta", "B. Bravo", false)], []);
        Assert.Equal("Copied 9:12 AM ET", await OnTheDashboardAsync()); // plain text has no placement picture

        await app.Associate.GoToDateAsync(Later); // today's Passdown is no longer loaded: nothing is claimed about changes
        await app.Associate.PendingLoad;
        app.Store.Days.Remove(Today);
        Assert.Equal("Copied 9:12 AM ET", await OnTheDashboardAsync());
        await app.OpenMessageAsync();
        Assert.Null(app.Message.CopyState); // another date's message
    });

    [Fact]
    public Task ALeftOverCopiedStatus_GivesWay_WhenTheTextChanges_AndTheOutputIsUntouched() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        await app.OpenMessageAsync();
        app.Message.Reminders = "- first";
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        var (html, plain) = Assert.Single(app.Writer.Writes);
        Assert.Contains("first", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Copied", html + plain, StringComparison.Ordinal);

        app.Message.Reminders = "- second";
        Assert.Equal((false, "Copied 9:12 AM ET, changed since"), (app.Message.HasStatusMessage, app.Message.CopyStateText));
        app.Message.Reminders = "- first";
        Assert.Equal("Copied 9:12 AM ET", app.Message.CopyStateText);
    });

    // ------------------------------------------------------------------

    private sealed class MessageStore : IMorningMessageStore
    {
        private readonly InMemoryMorningMessageStore _inner = new();

        public bool Fails { get; set; }

        public Task<MorningMessagePreferences> LoadPreferencesAsync(CancellationToken cancellationToken = default) => _inner.LoadPreferencesAsync(cancellationToken);

        public Task SavePreferencesAsync(MorningMessagePreferences preferences, CancellationToken cancellationToken = default) => _inner.SavePreferencesAsync(preferences, cancellationToken);

        public Task<(DateOnly OperatingDate, MorningMessageContent Content)?> LoadMostRecentBeforeAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) => _inner.LoadMostRecentBeforeAsync(operatingDate, cancellationToken);

        public Task<MorningMessageContent> LoadContentAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) => _inner.LoadContentAsync(operatingDate, cancellationToken);

        public Task SaveContentAsync(DateOnly operatingDate, MorningMessageContent content, CancellationToken cancellationToken = default) =>
            Fails ? throw new IOException("synthetic") : _inner.SaveContentAsync(operatingDate, content, cancellationToken);
    }

    private sealed record Shell(MainViewModel Main, PlacementViewModelTests.InMemoryPlacementStore Store, MessageStore Messages, PlacementViewModelTests.FakeFormattedWriter Writer)
    {
        public AssociateViewModel Associate => Main.Associate;

        public PlacementViewModel Placement => Main.Placement!;

        public MorningMessageViewModel Message => Main.Associate.MorningMessage;

        public PlacementRowViewModel Row(string id) => Placement.DayEditor!.Rows.Single(r => r.LocationId == id);

        public async Task OpenMessageAsync()
        {
            await Associate.PendingLoad;
            Main.ShowMorningMessageSectionCommand.Execute(null);
            await MessageOpenAsync();
        }

        public async Task MessageOpenAsync()
        {
            await Associate.PendingLoad;
            await Main.PendingMorningMessage;
            Assert.True(Message.IsOpen);
        }

        public Task ShowPlacementAsync()
        {
            Main.ShowPlacementSectionCommand.Execute(null);
            return Main.PendingPlacementTransition;
        }
    }

    private static async Task<Shell> OpenAsync(Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null)
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        seed?.Invoke(store);
        var messages = new MessageStore();
        var writer = new PlacementViewModelTests.FakeFormattedWriter();
        var clock = new FakeClock(Now);
        var delay = new ManualDebounceScheduler().Delay;
        var associate = new AssociateViewModel(
            new FakeAssociatePassdownService(), clock, autosaveDelay: delay, clipboardService: new FakeClipboardService(), morningMessageStore: messages, formattedClipboardWriter: writer, placementStore: store);
        await associate.PendingLoad;
        var placement = new PlacementViewModel(
            store, new PlacementViewModelTests.FakeCopier(), null, null,
            _ => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(new Dictionary<DateOnly, PlacementParkDay>()),
            () => Today, delay: delay, renderPng: _ => [1], displayStore: new PlacementViewModelTests.MemoryDisplayStore(previewVisible: false));
        var main = new MainViewModel(
            new OperationsDashboardViewModel(new FakeOperationsDashboardService(), placementStatus: new PlacementDayStatusReader(store)),
            new OperationsCalendarViewModel(new FakeOperationsCalendarService(), clock), associate, new OperationalNotesViewModel(new FakeOperationalNotesService(), clock),
            new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
            new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator()), priceHistory: null, whatsNew: null,
            placement: placement);
        await main.Dashboard.PendingLoad;
        return new Shell(main, store, messages, writer);
    }
}
