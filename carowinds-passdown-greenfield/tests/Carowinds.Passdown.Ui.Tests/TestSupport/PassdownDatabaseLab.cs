using System.Reflection;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// The Passdown editor over the real services and one real SQLite file in a temporary folder. <see cref="StartAsync"/> again is a
/// "restart": new repositories and a new editor read the same file. Only the network check is a fake; reads and saves can be
/// held or failed through <see cref="Gate"/>.
/// </summary>
internal sealed class PassdownDatabaseLab(DateTimeOffset now) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-passdown-db-{Guid.NewGuid():N}");
    public GatedOrchestrator Online { get; } = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    internal sealed record App(AssociateViewModel ViewModel, IAssociateDraftRepository Drafts, IMonthlyErtRepository Monthly, IErtDateOverrideRepository Overrides, IErtConfigurationService Ert, Gate Gate, ISyncConflictRepository Conflicts, ManualDebounceScheduler Autosave, IOperationalNotesService Notes);

    /// <summary>Starts "the application" over the database file, creating it the first time.</summary>
    internal async Task<App> StartAsync()
    {
        var clock = new FakeClock(now);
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
        var notes = new OperationalNotesService(new SqliteOperationalNoteRepository(db), clock, tracker, unitOfWork, recorder);
        var service = new AssociatePassdownService(
            drafts, new SqliteDatedResultRepository(db), new SqliteCatalogProductRepository(db), Online,
            notes, clock,
            syncChangeTracker: tracker, effectiveErtResolver: new EffectiveErtResolver(monthly, overrides),
            unitOfWorkFactory: unitOfWork, openEditorConflictRecorder: recorder);
        var gate = new Gate();
        var ert = new ErtConfigurationService(monthly, overrides, clock, tracker, unitOfWork, recorder);
        var autosave = new ManualDebounceScheduler();
        var viewModel = new AssociateViewModel(
            GatedService.Around(service, gate), clock, autosaveDelay: autosave.Delay,
            ertConfigurationService: ert,
            templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore());
        await viewModel.PendingLoad;
        return new App(viewModel, drafts, monthly, overrides, ert, gate, conflicts, autosave, notes);
    }

    internal static async Task<AssociateDraftPayload?> StoredAsync(App app, DateOnly date) =>
        await app.Drafts.GetAsync(date) is { } record ? AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson) : null;

    /// <summary>Holds or fails the reads and saves of the Passdown service.</summary>
    public sealed class Gate
    {
        public TaskCompletionSource? BeforeRead { get; set; }
        public TaskCompletionSource? AfterRead { get; set; }
        public TaskCompletionSource? ReadReached { get; set; }
        /// <summary>Holds the end of a note change: the note is stored, the editor does not know it yet.</summary>
        public TaskCompletionSource? AfterNoteChange { get; set; }
        public TaskCompletionSource? NoteChangeReached { get; set; }
        /// <summary>Note changes fail before anything is stored.</summary>
        public bool FailNoteChanges { get; set; }
        public DateOnly? FailFor { get; set; }
        public bool FailSaves { get; set; }
    }

    /// <summary>The real service behind a <see cref="Gate"/>.</summary>
    public class GatedService : DispatchProxy
    {
        private IAssociatePassdownService _inner = null!;
        private Gate _gate = null!;

        public static IAssociatePassdownService Around(IAssociatePassdownService inner, Gate gate)
        {
            var service = Create<IAssociatePassdownService, GatedService>();
            var proxy = (GatedService)(object)service;
            (proxy._inner, proxy._gate) = (inner, gate);
            return service;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IAssociatePassdownService.LoadAssociateDateAsync) => LoadAsync((DateOnly)args![0]!),
            nameof(IAssociatePassdownService.SaveEditorDraftAsync) when _gate.FailSaves => throw new IOException("Synthetic disk problem"),
            nameof(IAssociatePassdownService.SelectOperationalNoteAsync) or nameof(IAssociatePassdownService.DeselectOperationalNoteAsync)
                or nameof(IAssociatePassdownService.ReplaceOperationalNoteWithCurrentAsync) => ChangeNoteAsync(() => (Task<AssociateWorkspace>)method.Invoke(_inner, args)!),
            _ => method.Invoke(_inner, args),
        };

        private async Task<AssociateWorkspace> ChangeNoteAsync(Func<Task<AssociateWorkspace>> change)
        {
            if (_gate.FailNoteChanges)
            {
                throw new IOException("Synthetic disk problem");
            }

            var workspace = await change();
            if (_gate.AfterNoteChange is { } after)
            {
                _gate.NoteChangeReached?.TrySetResult();
                await after.Task;
            }

            return workspace;
        }

        private async Task<AssociateWorkspace> LoadAsync(DateOnly date)
        {
            if (_gate.BeforeRead is { } before)
            {
                await before.Task;
            }

            if (_gate.FailFor == date)
            {
                throw new IOException("Synthetic read failure");
            }

            var workspace = await _inner.LoadAssociateDateAsync(date);
            if (_gate.AfterRead is { } after)
            {
                _gate.ReadReached?.TrySetResult();
                await after.Task;
            }

            return workspace;
        }
    }

    /// <summary>The network check, held until released; it finds nothing new, so only the local handling is under test.</summary>
    public sealed class GatedOrchestrator : IRefreshOrchestrator
    {
        public TaskCompletionSource Gate { get; } = new();

        public async Task<RefreshSummary> RunUserForcedRefreshAsync(DateOnly date, IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            await Gate.Task;
            return new RefreshSummary(RefreshJobType.UserForced, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 0, 0, 0, []);
        }

        public Task<RefreshSummary> RunScheduledRefreshAsync(IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RefreshSummary> RunDeepRefreshAsync(bool bypassFreshness, DateOnly? focusDate = null, IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RefreshSummary> RunComprehensiveRefreshAsync(IProgress<RefreshProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
