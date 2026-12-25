using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The three reported text-loss defects on the real service, the real Early Ride Time service and a real SQLite file
/// (docs/passdown-text-loss-fix.md). Each test ends by "restarting": a new editor over newly opened repositories reads the
/// same file, so what is asserted is what an associate would find the next day. Only the network check is a fake.
/// </summary>
public sealed class PassdownTextLossPersistenceTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateOnly Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-textloss-{Guid.NewGuid():N}");
    private readonly GatedOrchestrator _online = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed record App(AssociateViewModel ViewModel, IAssociateDraftRepository Drafts, IMonthlyErtRepository Monthly, ISyncConflictRepository Conflicts, ManualDebounceScheduler Autosave);

    /// <summary>Starts "the application" over the database file, creating it the first time.</summary>
    private async Task<App> StartAsync()
    {
        var clock = new FakeClock(Now);
        var db = new SqliteConnectionFactory(Path.Combine(_root, "passdown.db"));
        new MigrationRunner(db,
        [
            new Migration0001CreateSchemaVersionTable(), new Migration0002CreateSourceStateTable(), new Migration0003CreateDatedResultsTable(),
            new Migration0004CreateCatalogProductsTable(), new Migration0005CreateProductHistoryTable(), new Migration0006CreateAssociateDraftsTable(),
            new Migration0007CreateManagerDraftsTable(), new Migration0008CreateFinalizedPassdownsTable(), new Migration0009AddFinalizedPassdownPdfColumns(),
            new Migration0010CreateOperationalNotesTable(), new Migration0011CreateDeepRefreshStatusTable(), new Migration0012CreateSyncEntityStateTable(),
            new Migration0013CreateSyncConflictsTable(), new Migration0014CreateMonthlyErtConfigurationsTable(), new Migration0015CreateErtDateOverridesTable(),
        ], NullLogger<MigrationRunner>.Instance).Run();

        var drafts = new SqliteAssociateDraftRepository(db);
        var monthly = new SqliteMonthlyErtRepository(db);
        var overrides = new SqliteErtDateOverrideRepository(db);
        var states = new SqliteSyncEntityStateRepository(db);
        var conflicts = new SqliteSyncConflictRepository(db);
        var unitOfWork = new SqliteUnitOfWorkFactory(db);
        var tracker = new SyncChangeTracker(states, clock);
        var recorder = new OpenEditorConflictRecorder(states, conflicts, clock);
        var service = new AssociatePassdownService(
            drafts, new SqliteDatedResultRepository(db), new SqliteCatalogProductRepository(db), _online,
            new OperationalNotesService(new SqliteOperationalNoteRepository(db), clock, tracker, unitOfWork, recorder), clock,
            syncChangeTracker: tracker, effectiveErtResolver: new EffectiveErtResolver(monthly, overrides),
            unitOfWorkFactory: unitOfWork, openEditorConflictRecorder: recorder);
        var autosave = new ManualDebounceScheduler();
        var viewModel = new AssociateViewModel(
            service, clock, autosaveDelay: autosave.Delay,
            ertConfigurationService: new ErtConfigurationService(monthly, overrides, clock, tracker, unitOfWork, recorder),
            templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore());
        await viewModel.PendingLoad;
        return new App(viewModel, drafts, monthly, conflicts, autosave);
    }

    private static async Task<AssociateDraftPayload?> StoredAsync(App app, DateOnly date) =>
        await app.Drafts.GetAsync(date) is { } record ? AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson) : null;

    private static async Task TypeAndSaveAsync(App app, DateOnly date, string attendance, string note)
    {
        app.ViewModel.SelectedDate = date;
        await app.ViewModel.PendingLoad;
        app.ViewModel.ProjectedAttendanceText = attendance;
        app.ViewModel.OperationalNotesText = note;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
    }

    [Fact]
    public Task CheckOnlineThenNextDay_TheDatabaseKeepsEachDatesOwnPassdown() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day2, "2222", "Synthetic day two");
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");

        var check = app.ViewModel.CheckOnlineCommand.ExecuteAsync(null);
        app.ViewModel.SelectedDate = Day2;
        await app.ViewModel.PendingLoad;
        _online.Gate.SetResult();
        await check;
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        var two = (await StoredAsync(restarted, Day2))!;
        Assert.Equal((1111, null), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic day one"], one.OperationalNotes);
        Assert.Equal((2222, 77), (two.ProjectedAttendance, two.PreSolds));
        Assert.Equal(["Synthetic day two"], two.OperationalNotes);
        Assert.Empty(await restarted.Conflicts.ListAsync());
        restarted.ViewModel.SelectedDate = Day2;
        await restarted.ViewModel.PendingLoad;
        Assert.Equal(("2,222", "77"), (restarted.ViewModel.ProjectedAttendanceText, restarted.ViewModel.PreSoldsText));
    });

    [Fact]
    public Task TypingDuringCheckOnline_TheDatabaseHoldsTheTypedText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");

        var check = app.ViewModel.CheckOnlineCommand.ExecuteAsync(null);
        app.ViewModel.PreSoldsText = "77";
        app.ViewModel.OperationalNotesText = "Synthetic day one, longer";
        _online.Gate.SetResult();
        await check;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 77), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic day one, longer"], one.OperationalNotes);
        Assert.Empty(await restarted.Conflicts.ListAsync());
        Assert.Equal("77", restarted.ViewModel.PreSoldsText);
    });

    [Fact]
    public Task SavingEarlyRideTimeRightAfterTyping_TheDatabaseHoldsBoth() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        app.ViewModel.PreSoldsText = "77";

        await app.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);
        app.Autosave.ElapseLatest();
        await app.ViewModel.PendingAutosave;

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 77), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic Ride"], restarted.ViewModel.Workspace!.EarlyRideTime.Rides);
        Assert.Equal("77", restarted.ViewModel.PreSoldsText);
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    /// <summary>The network check, held until released; it finds nothing new, so only the local handling is under test.</summary>
    private sealed class GatedOrchestrator : IRefreshOrchestrator
    {
        public TaskCompletionSource Gate { get; } = new();

        public async Task<RefreshSummary> RunUserForcedRefreshAsync(DateOnly date, IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            await Gate.Task;
            return new RefreshSummary(RefreshJobType.UserForced, Now, Now, 0, 0, 0, 0, []);
        }

        public Task<RefreshSummary> RunScheduledRefreshAsync(IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RefreshSummary> RunDeepRefreshAsync(bool bypassFreshness, DateOnly? focusDate = null, IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RefreshSummary> RunComprehensiveRefreshAsync(IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
