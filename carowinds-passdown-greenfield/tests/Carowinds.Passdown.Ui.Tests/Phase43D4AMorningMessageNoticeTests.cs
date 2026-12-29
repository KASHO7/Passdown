using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4A (approved design 43C §9.2, owner decision 5): the Morning Message says what is open about its own date, wired as the app
/// wires it, over a simulated computer's real files and the real coordinator. Synthetic names; no cloud service.
/// </summary>
public sealed class Phase43D4AMorningMessageNoticeTests
{
    private static readonly DateOnly Day = PlacementSyncLab.Day;
    private const string UsesSaved = " The placement picture uses the values saved on this computer.";

    private sealed class App : IAsyncDisposable
    {
        private App(PlacementSyncLab lab)
        {
            Lab = lab;
            Coordinator = new PlacementSyncCoordinator(
                lab.Here.Workflow, new FilePlacementSyncSettingsStore(Path.Combine(lab.Here.Local, "placement-sync.json")), lab.Here.Recovery,
                Changes, new PlacementOpenEntries(), new FakeClock(Now), delay: (_, token) => Task.Delay(Timeout.Infinite, token));
            Roster = new AdmissionsRosterState(lab.Here.Roster);
            Sync = new PlacementSyncSettingsViewModel(
                Coordinator, new FakeSyncFolderPicker(), new ImmediateUiDispatcher(), roster: Roster, dates: new PlacementSyncDateIssueReader(lab.Here.Records, lab.Here.Placement));
            Service = new FakeAssociatePassdownService();
            Associate = new AssociateViewModel(Service, new FakeClock(Now), placementStore: lab.Here.Placement, formattedClipboardWriter: Writer);
            Main = new MainViewModel(
                new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
                new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(Now)),
                Associate,
                new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(Now)),
                new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()),
                new PersonalSyncSettingsViewModel(
                    new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator(), placementSync: Sync));
        }

        private static DateTimeOffset Now => new(Day.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero);

        public PlacementSyncLab Lab { get; }

        public PlacementLocalChanges Changes { get; } = new();

        public PlacementSyncCoordinator Coordinator { get; }

        public AdmissionsRosterState Roster { get; }

        public PlacementSyncSettingsViewModel Sync { get; }

        public FakeAssociatePassdownService Service { get; }

        public PlacementViewModelTests.FakeFormattedWriter Writer { get; } = new();

        public AssociateViewModel Associate { get; }

        public MainViewModel Main { get; }

        public MorningMessageViewModel Message => Associate.MorningMessage;

        /// <summary>The one notice about placement, or null.</summary>
        public string? Notice => Message.Notices.SingleOrDefault(n => n.Contains("ynchroniz", StringComparison.Ordinal) || n.Contains("Placement", StringComparison.Ordinal));

        public static async Task<App> StartAsync(string scenario, bool isOn = true, Func<PlacementSyncLab, Task>? before = null)
        {
            var lab = await PlacementSyncLab.CreateAsync(scenario);
            await (before?.Invoke(lab) ?? Task.CompletedTask);
            await new FilePlacementSyncSettingsStore(Path.Combine(lab.Here.Local, "placement-sync.json")).SaveAsync(new PlacementSyncSettings(isOn, lab.Folder));
            var app = new App(lab);
            await app.Coordinator.StartAsync();
            await app.Roster.EnsureLoadedAsync();
            await app.Associate.PendingLoad;
            if (isOn)
            {
                await app.SyncAsync();
            }

            return app;
        }

        public async Task SyncAsync()
        {
            await Coordinator.SyncNowAsync();
            await Sync.PendingReceive;
            await Sync.PendingConflicts;
            await Message.PendingPlacementRefresh;
        }

        public async Task OpenAsync(DateOnly date)
        {
            if (Associate.SelectedDate != date)
            {
                Associate.SelectedDate = date;
                await Associate.PendingLoad;
            }

            await Associate.OpenMorningMessageCommand.ExecuteAsync(null);
            Assert.True(Message.IsOpen);
        }

        public async ValueTask DisposeAsync()
        {
            await Coordinator.StopAsync(TimeSpan.Zero);
            Lab.Dispose();
        }
    }

    [Fact]
    public Task Only_the_open_dates_own_conflicts_are_said_and_never_copied() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("Joined");
        Assert.True(app.Coordinator.Current.Conflicts > 2); // names, dates, a rule and the roster
        await app.Lab.Here.SetAsync(Day.AddDays(10), PlacementField.Open("sales"), "Synthetic Kim");

        await app.OpenAsync(Day.AddDays(1));
        Assert.StartsWith("2 synchronization conflicts affect this date's placement. Review in Placement.", app.Notice, StringComparison.Ordinal); // the name, and the rule from Day on
        await app.Message.CloseCommand.ExecuteAsync(null);

        await app.OpenAsync(Day.AddDays(-1)); // before that rule: nothing of it is about this date
        Assert.Null(app.Notice);
        Assert.True(app.Coordinator.Current.Conflicts > 2);
        await app.Message.CloseCommand.ExecuteAsync(null);

        await app.OpenAsync(Day);
        Assert.EndsWith(UsesSaved, app.Notice, StringComparison.Ordinal);
        Assert.True(app.Message.ShowPlacementPicture);
        var picture = app.Message.PlacementPicturePng!;
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        var (html, plain) = Assert.Single(app.Writer.Writes);
        foreach (var text in new[] { html, plain, app.Message.PreviewText, string.Concat(app.Message.PreviewRuns.Select(r => r.Text)) })
        {
            Assert.DoesNotContain("synchroniz", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("conflict", text, StringComparison.OrdinalIgnoreCase);
        }

        app.Message.PlacementNote = null; // the picture is the same with and without anything open
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        Assert.Equal(picture, app.Message.PlacementPicturePng);
        Assert.Equal(html, app.Writer.Writes[1].Html);
    });

    [Fact]
    public Task A_roster_conflict_alone_is_not_said_there_but_stays_in_Placement() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("NoConflicts", before: lab => lab.Here.JoinAsync());
        await ContradictRosterAsync(app);
        Assert.True(app.Coordinator.Current.Conflicts > 0);
        Assert.True(app.Sync.Notice.IsShown);
        Assert.True(app.Roster.Current.IsUnsettled("Synthetic Morgan")); // the screens know it without a restart
        await app.OpenAsync(Day);
        Assert.Null(app.Notice);
    });

    [Fact]
    public Task A_conflict_that_arrives_or_is_decided_while_the_message_is_open_is_followed_and_typing_stays() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("NoConflicts", before: lab => lab.Here.JoinAsync());
        await app.OpenAsync(Day);
        Assert.Null(app.Notice);
        app.Message.Reminders = "- Synthetic reminder";
        var saved = app.Service.SaveCalls.Count;

        var other = app.Lab.Others[0];
        await other.SetAsync(Day, PlacementField.Breaker(0), "Synthetic Hayes");
        await app.Lab.Here.SetAsync(Day, PlacementField.Breaker(0), "Synthetic Avery");
        await other.FinishAsync();
        app.Lab.FolderArrives(other);
        await app.SyncAsync(); // writes nothing locally: this computer keeps showing its own name
        Assert.Equal("1 synchronization conflict affects this date's placement. Review in Placement." + UsesSaved, app.Notice);
        Assert.Equal("- Synthetic reminder", app.Message.Reminders);
        Assert.True(app.Message.IsOpen);

        var conflict = Assert.Single((await app.Coordinator.Workflow.GetReviewAsync())!.Conflicts);
        Assert.Equal(PlacementSyncDecisionStatus.Decided, (await app.Coordinator.Workflow.DecideAsync(app.Lab.Folder, conflict, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic Avery"))).Status);
        await app.Sync.PendingConflicts;
        await app.Message.PendingPlacementRefresh;
        Assert.Null(app.Notice);
        Assert.Equal("- Synthetic reminder", app.Message.Reminders);
        Assert.Equal(saved, app.Service.SaveCalls.Count);
    });

    [Fact]
    public Task While_off_a_conflict_that_is_still_there_is_said_with_the_way_to_review_it() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("Joined", isOn: false);
        await app.OpenAsync(Day.AddDays(1));
        Assert.StartsWith("2 synchronization conflicts affect this date's placement. Placement Sync is off. To review, turn it on in Settings.", app.Notice, StringComparison.Ordinal);
        await app.Message.CloseCommand.ExecuteAsync(null);
        await app.OpenAsync(Day.AddDays(-1));
        Assert.Null(app.Notice);
    });

    [Fact]
    public Task Turning_off_while_the_message_is_open_changes_only_how_to_review() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("Joined");
        await app.OpenAsync(Day);
        Assert.Contains("Review in Placement.", app.Notice, StringComparison.Ordinal);
        await app.Coordinator.DisableAsync();
        await app.Sync.PendingConflicts;
        await app.Message.PendingPlacementRefresh;
        Assert.Contains("Placement Sync is off. To review, turn it on in Settings.", app.Notice, StringComparison.Ordinal);
    });

    [Fact]
    public Task Without_the_picture_in_the_message_nothing_is_said_and_unreadable_records_never_stop_it() => UiThreadPump.RunAsync(async () =>
    {
        await using var app = await App.StartAsync("Joined");
        await app.OpenAsync(Day);
        app.Message.IncludePlacement = false;
        Assert.Null(app.Notice);
        app.Message.IncludePlacement = true;
        var known = app.Notice;
        Assert.NotNull(known);
        app.Message.PlacementNote = _ => throw new IOException("synthetic");
        app.Message.RefreshPlacementNote();
        await app.Message.PendingPlacementRefresh;
        Assert.Equal(known, app.Notice); // as last known, never the whole history's count
        await app.Message.CopyFormattedCommand.ExecuteAsync(null);
        Assert.Single(app.Writer.Writes);
    });

    private static async Task ContradictRosterAsync(App app)
    {
        var other = app.Lab.Others[0];
        await other.EditRosterAsync(r => r.Add("Synthetic Morgan", AdmissionsRosterGroup.TeamLead));
        await app.Lab.Here.EditRosterAsync(r => r.Add("Synthetic Morgan", AdmissionsRosterGroup.SupervisorAndAbove));
        await other.FinishAsync();
        app.Lab.FolderArrives(other);
        await app.SyncAsync();
    }
}
