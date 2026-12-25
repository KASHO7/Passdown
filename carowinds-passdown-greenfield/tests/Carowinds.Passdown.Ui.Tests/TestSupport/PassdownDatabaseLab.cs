using System.Reflection;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Infrastructure.PersonalSync;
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
    private readonly TickingClock _clock = new(now);
    private string DbPath => Path.Combine(_root, "passdown.db");
    public GatedOrchestrator Online { get; } = new();
    public FakeAssociatePassdownPdfExportService Pdf { get; } = new();
    public FakeClipboardService Clipboard { get; } = new();

    /// <summary>Runs SQL against the database file from outside the application, for example to make it refuse a write.</summary>
    public void Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>The Personal Sync choice "Keep This Device" / "Use Other Device" over the same file.</summary>
    public PersonalSyncConflictResolutionService Resolution()
    {
        var db = new SqliteConnectionFactory(DbPath);
        return new PersonalSyncConflictResolutionService(
            new FakePersonalSyncSettingsService(), new FileDeviceIdProvider(Path.Combine(_root, "device-id")),
            new SqliteAssociateDraftRepository(db), new SqliteOperationalNoteRepository(db), new SqliteSyncEntityStateRepository(db), new SqliteSyncConflictRepository(db),
            new SqliteUnitOfWorkFactory(db), _clock, new SqliteMonthlyErtRepository(db), new SqliteErtDateOverrideRepository(db));
    }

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
        var clock = _clock;
        var db = new SqliteConnectionFactory(DbPath);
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
            pdfExportService: Pdf, pdfSavePicker: new FakePdfSaveFilePicker(), clipboardService: Clipboard,
            templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore());
        await viewModel.PendingLoad;
        return new App(viewModel, drafts, monthly, overrides, ert, gate, conflicts, autosave, notes);
    }

    internal static async Task<AssociateDraftPayload?> StoredAsync(App app, DateOnly date) =>
        await app.Drafts.GetAsync(date) is { } record ? AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson) : null;

    /// <summary>Moves on by a millisecond at every look, as a real clock does: a note copied earlier never carries the time of a later change.</summary>
    private sealed class TickingClock(DateTimeOffset start) : IClock
    {
        private DateTimeOffset _now = start;
        public DateTimeOffset UtcNow => _now = _now.AddMilliseconds(1);
    }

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
        /// <summary>The stored Passdown cannot be read back after a failed note change, although saving would work.</summary>
        public bool FailStoredReads { get; set; }
        /// <summary>Holds that read back; <see cref="StoredReadReached"/> says that it has begun.</summary>
        public TaskCompletionSource? BeforeStoredRead { get; set; }
        public TaskCompletionSource? StoredReadReached { get; set; }
        /// <summary>How often the editor tried to write its Passdown.</summary>
        public int SaveAttempts { get; set; }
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
            nameof(IAssociatePassdownService.SaveEditorDraftAsync) => Save(() => method.Invoke(_inner, args)),
            nameof(IAssociatePassdownService.ReadStoredDraftAsync) when _gate.FailStoredReads => throw new IOException("Synthetic read failure"),
            nameof(IAssociatePassdownService.ReadStoredDraftAsync) when _gate.BeforeStoredRead is { } hold => ReadStoredAsync((DateOnly)args![0]!, hold),
            nameof(IAssociatePassdownService.SelectOperationalNoteAsync) or nameof(IAssociatePassdownService.DeselectOperationalNoteAsync)
                or nameof(IAssociatePassdownService.ReplaceOperationalNoteWithCurrentAsync) => ChangeNoteAsync(() => (Task<AssociateWorkspace>)method.Invoke(_inner, args)!),
            _ => method.Invoke(_inner, args),
        };

        private async Task<AssociateStoredDraft?> ReadStoredAsync(DateOnly date, TaskCompletionSource hold)
        {
            _gate.StoredReadReached?.TrySetResult();
            await hold.Task;
            return await _inner.ReadStoredDraftAsync(date);
        }

        private object? Save(Func<object?> save)
        {
            _gate.SaveAttempts++;
            return _gate.FailSaves ? throw new IOException("Synthetic disk problem") : save();
        }

        private async Task<AssociateWorkspace> ChangeNoteAsync(Func<Task<AssociateWorkspace>> change)
        {
            if (_gate.FailNoteChanges)
            {
                throw new IOException("Synthetic disk problem");
            }

            AssociateWorkspace workspace;
            try
            {
                workspace = await change();
            }
            catch when (_gate.AfterNoteChange is not null)
            {
                _gate.NoteChangeReached?.TrySetResult();
                await _gate.AfterNoteChange.Task; // the change has failed; the editor does not know it yet.
                throw;
            }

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
