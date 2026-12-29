using System.Security.Cryptography;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>What bounds one check (owner decision of 2026-12-26; starting values).</summary>
public sealed record HistoryFolderCheckLimits
{
    public long BytesPerCheck { get; init; } = 50L * 1024 * 1024;

    public TimeSpan BetweenAutomaticChecks { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Settings and the start of a sync wait <see cref="SyncTransferGate.WaitLimit"/> for a turn; a file that takes longer than this gives it back. A listing may take twice as long.</summary>
    public TimeSpan PerFile { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Slow files that end a check. The rest has its turn with the next one.</summary>
    public int SlowFiles { get; init; } = 5;

    /// <summary>While another instance checks: how often this one looks whether it has ended, to show its result, and for how long.</summary>
    public (TimeSpan Every, TimeSpan AtMost) WhileCheckedElsewhere { get; init; } = (TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
}

/// <summary>
/// Runs the check of the finalized files in the sync folder (docs/finalized-history-preservation.md, Stage 3A). For each file it takes the same
/// turn as a transfer, so a change of the settings takes effect before the next file; it waits while a sync runs. One instance for the app, and
/// one check at a time on the computer (<see cref="HistoryFolderCheckStore.TryLock"/>).
/// </summary>
public sealed class HistoryFolderCheckService(
    ISyncConfigurationStore configurationStore,
    SyncTransferGate gate,
    IDeviceIdProvider deviceIdProvider,
    IFinalizedPassdownRepository records,
    IFinalizedPassdownVersionRepository versions,
    ISyncEntityStateRepository states,
    IClock clock,
    HistoryFolderCheckStore store,
    ILogger<HistoryFolderCheckService>? logger = null,
    IHistoryFolderReader? folderReader = null,
    HistoryFolderCheckLimits? checkLimits = null,
    Func<long>? uptimeMs = null) : IHistoryFolderCheckService
{
    private static readonly TimeSpan SetUpAnewIsShownFor = TimeSpan.FromDays(30);

    private readonly IHistoryFolderReader _reader = folderReader ?? new HistoryFolderReader();
    private readonly HistoryFolderCheckLimits _limits = checkLimits ?? new HistoryFolderCheckLimits();
    private readonly Func<long> _uptime = uptimeMs ?? (() => Environment.TickCount64);
    private readonly SemaphoreSlim _oneCheck = new(1, 1);
    private volatile CancellationTokenSource _closing = new();
    private readonly Lock _lock = new();

    private HistoryFolderMemory? _memory;
    private HistoryFolderMemoryProblem _memoryProblem;
    private bool _isLoaded;
    private HistoryFolderCheckState? _failure;
    private string? _failedFolder;

    /// <summary>A number, because the next sync can begin before the end of the last one has been told.</summary>
    private int _runningSyncs;
    private volatile bool _isRunning;
    private volatile bool _isCheckedElsewhere;
    private long? _lastSecondLookMs;
    private long? _lastTriedMs;

    /// <summary>A read the system hasn't come back from. Until it does, no other one is started; the folder can still be listed.</summary>
    private Task? _hangingRead;

    private Task? _hangingListing;

    public event EventHandler? Changed;

    /// <summary>The check started last, for tests.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>What the last check read, for tests and measurements.</summary>
    internal (int Files, long Bytes) LastRead { get; private set; }

    public async Task<HistoryFolderReport> GetReportAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!configuration.PersonalSyncEnabled || string.IsNullOrWhiteSpace(configuration.SyncRootPath))
            {
                return new HistoryFolderReport(HistoryFolderCheckState.Off);
            }

            await Task.Run(LoadOnce, cancellationToken).ConfigureAwait(false);
            lock (_lock)
            {
                var isThisFolder = _memory?.FolderPath == configuration.SyncRootPath && _memory!.SyncSpaceId == configuration.LastKnownSyncSpaceId;
                var last = isThisFolder ? _memory!.Report : null;
                var failure = _failedFolder == configuration.SyncRootPath ? _failure : null;
                return (last ?? new HistoryFolderReport(HistoryFolderCheckState.NotCheckedYet)) with
                {
                    State = failure ?? last?.State ?? HistoryFolderCheckState.NotCheckedYet,
                    MemoryProblem = _memoryProblem,
                    IsRunning = _isRunning,
                    IsRecoveryPending = configuration.RecoverUntilUtc is not null,
                    DatesHeld = configuration.RecoverDates ?? [],
                    IsCheckedElsewhere = _isCheckedElsewhere,
                    SetUpAnewAtUtc = isThisFolder && _memory!.SetUpAnewAtUtc is { } day && clock.UtcNow - day < SetUpAnewIsShownFor ? day : null,
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "The result of the sync folder check could not be read.");
            return new HistoryFolderReport(HistoryFolderCheckState.Failed);
        }
    }

    public Task CheckNowAsync() => Running = Task.Run(() => CheckAsync(isManual: true, onlySecondLook: false));

    public Task CheckAfterRepairAsync() => Running = Task.Run(() => CheckAsync(isManual: true, onlySecondLook: false, waitsForRunning: true));

    public void SyncStarting() => Interlocked.Increment(ref _runningSyncs);

    public void SyncEnded(PersonalSyncOutcome? outcome)
    {
        Interlocked.Decrement(ref _runningSyncs);
        if (_closing.IsCancellationRequested || _isRunning)
        {
            return;
        }

        if (outcome is PersonalSyncOutcome.FolderUnavailable or PersonalSyncOutcome.ConfigurationError or PersonalSyncOutcome.Paused)
        {
            Running = Task.Run(NoteUnavailableAsync);
        }
        else if (outcome == PersonalSyncOutcome.Completed)
        {
            Running = Task.Run(CheckIfDueAsync);
        }
    }

    public void Stop() => _closing.Cancel();

    public void Start()
    {
        if (_closing.IsCancellationRequested)
        {
            _closing = new CancellationTokenSource();
        }
    }

    private async Task NoteUnavailableAsync()
    {
        try
        {
            _lastTriedMs = null; // the sync noticed it; when a sync works again, the check needn't wait
            Fail(HistoryFolderCheckState.FolderUnavailable, (await configurationStore.LoadAsync().ConfigureAwait(false)).SyncRootPath);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "The state of the sync folder could not be noted.");
        }
    }

    private async Task CheckIfDueAsync()
    {
        bool isDue, isSecondLookDue;
        try
        {
            var configuration = await configurationStore.LoadAsync(_closing.Token).ConfigureAwait(false);
            lock (_lock)
            {
                Load(); // another window may have checked within the hour
                var now = _uptime();
                var isKnown = _memory?.Report is not null && _memory.FolderPath == configuration.SyncRootPath && _memory.SyncSpaceId == configuration.LastKnownSyncSpaceId;
                isDue = _failure is not null && _failedFolder == configuration.SyncRootPath ? HasWaited(_lastTriedMs) : !isKnown || HasWaited(_memory!.CheckedUptimeMs);
                isSecondLookDue = isKnown && !isDue && _failure is null && _memory!.Report!.WaitingDateCount > 0 && _memory.Suspicions.Values.Any(seen => !seen.IsConfirmed && HistoryFolderRules.HasPassed(HistoryFolderRules.SecondLookAfter, seen.FirstUptimeMs, now))
                    && (_lastSecondLookMs is not { } last || now - last >= HistoryFolderRules.SecondLookAfter.TotalMilliseconds);
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "The check of the sync folder could not be started.");
            return;
        }

        bool HasWaited(long? sinceMs) => sinceMs is not { } since || _uptime() < since || _uptime() - since >= _limits.BetweenAutomaticChecks.TotalMilliseconds;

        if (isDue || isSecondLookDue)
        {
            await CheckAsync(isManual: false, onlySecondLook: !isDue).ConfigureAwait(false);
        }
    }

    /// <summary>The report on screen is of the folder chosen when it was made; so is the reason why there is no newer one.</summary>
    private void Fail(HistoryFolderCheckState state, string? folder)
    {
        lock (_lock)
        {
            (_failure, _failedFolder) = (state, folder);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void LoadOnce()
    {
        lock (_lock)
        {
            if (!_isLoaded)
            {
                Load();
            }
        }
    }

    /// <summary>Read again for every check: another window of the app may have checked meanwhile. What this one knows serves when the file can't.</summary>
    private void Load()
    {
        var read = store.Load(out var problem);
        _isLoaded = true;
        if (read is not null && _memory is { } own && own.FolderPath == read.FolderPath && own.SyncSpaceId == read.SyncSpaceId
            && own.CheckNumber > read.CheckNumber && own.Report?.CheckedAtUtc >= read.Report?.CheckedAtUtc)
        {
            return; // the last result couldn't be saved, and this is an older one
        }

        if (read is not null)
        {
            (_memory, _memoryProblem) = (read, HistoryFolderMemoryProblem.None);
        }
        else if (problem != HistoryFolderMemoryProblem.None)
        {
            _memoryProblem = problem;
        }
    }

    private async Task CheckAsync(bool isManual, bool onlySecondLook, bool waitsForRunning = false)
    {
        try
        {
            if (!await _oneCheck.WaitAsync(waitsForRunning ? Timeout.Infinite : 0, _closing.Token).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        string? root = null;
        _isRunning = true;
        IDisposable? oneOnThisComputer = null;
        try
        {
            oneOnThisComputer = store.TryLock(out var isBusy);
            _isCheckedElsewhere = isBusy;
            Changed?.Invoke(this, EventArgs.Empty);
            if (isBusy)
            {
                await ShowResultOfOtherAsync().ConfigureAwait(false);
                return;
            }

            _lastTriedMs = _uptime();
            var configuration = await configurationStore.LoadAsync(_closing.Token).ConfigureAwait(false);
            root = configuration.SyncRootPath;
            if (configuration.PersonalSyncEnabled && !string.IsNullOrWhiteSpace(root))
            {
                await CheckFolderAsync(root, isManual, onlySecondLook).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SyncSettingsChangedException)
        {
            // Closing, or another folder or none: what was found belongs to the earlier choice and is thrown away.
        }
        catch (Exception ex) when (ex is FolderNotReadableException)
        {
            logger?.LogInformation("The sync folder could not be checked: {Reason}", ex.InnerException?.GetType().Name ?? ex.Message);
            Fail(HistoryFolderCheckState.FolderUnavailable, root);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "The check of the sync folder failed.");
            Fail(HistoryFolderCheckState.Failed, root);
        }
        finally
        {
            oneOnThisComputer?.Dispose();
            _isRunning = false;
            _oneCheck.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Doesn't check: waits for the other instance's result and shows it. Nothing of this one is stored, so nothing newer can be replaced.</summary>
    private async Task ShowResultOfOtherAsync()
    {
        for (var waited = TimeSpan.Zero; waited < _limits.WhileCheckedElsewhere.AtMost; waited += _limits.WhileCheckedElsewhere.Every)
        {
            await Task.Delay(_limits.WhileCheckedElsewhere.Every, _closing.Token).ConfigureAwait(false);
            using var ended = store.TryLock(out var isBusy);
            if (!isBusy)
            {
                lock (_lock)
                {
                    var before = _memory?.Report?.CheckedAtUtc;
                    Load();
                    if (_memory?.Report?.CheckedAtUtc != before)
                    {
                        _failure = null; // otherwise the other one had no result either
                    }
                }

                _isCheckedElsewhere = false;
                return;
            }
        }
    }

    private async Task CheckFolderAsync(string root, bool isManual, bool onlySecondLook)
    {
        var listing = await ListAsync(root).ConfigureAwait(false);
        HistoryFolderMemory memory;
        lock (_lock)
        {
            Load();
            memory = CopyFor(root, listing.SyncSpaceId);
        }

        var known = await ReadKnownAsync().ConfigureAwait(false);
        var isFirstCheck = memory.CheckNumber++ == 0;
        HistoryFolderRules.NotePresence(memory, listing.Files, isFirstCheck ? new Dictionary<string, HistoryExchange>() : known.Exchanged, isFirstCheck);
        var readNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var isAllRead = await ReadFilesAsync(root, listing.Files, memory, known, readNow, isManual, onlySecondLook).ConfigureAwait(false);
        logger?.LogDebug("The check of the sync folder read {Files} files ({Bytes} bytes); everything due was read: {IsAllRead}.", LastRead.Files, LastRead.Bytes, isAllRead);

        // The folder is listed again: a sync can have written meanwhile, and only what is missing now is missing. What was exchanged is read
        // before that: the sync notes it after writing, so its files must be in this listing.
        var exchanged = (await ReadKnownAsync().ConfigureAwait(false)).Exchanged;
        var after = await ListAsync(root).ConfigureAwait(false);
        if (after.SyncSpaceId != listing.SyncSpaceId)
        {
            throw new SyncSettingsChangedException();
        }

        known = await ReadKnownAsync().ConfigureAwait(false);
        var now = clock.UtcNow;
        HistoryFolderRules.NotePresence(memory, after.Files, exchanged, isFirstCheck);
        ForgetContentOfMissingPdfs(memory, after.Files);
        memory.Report = HistoryFolderRules.Evaluate(memory, after.Files, known, readNow, now, _uptime()) with { UnknownNames = after.UnknownNames };
        if (onlySecondLook)
        {
            _lastSecondLookMs = _uptime();
        }
        else
        {
            memory.CheckedUptimeMs = _uptime();
        }

        using (await gate.EnterAsync(root, _closing.Token).ConfigureAwait(false))
        {
            // Another choice of folder in the meantime throws the result away.
        }

        var isSaved = await store.SaveAsync(memory).ConfigureAwait(false);
        lock (_lock)
        {
            _memory = memory;
            _failure = null;
            _memoryProblem = isSaved ? HistoryFolderMemoryProblem.None : HistoryFolderMemoryProblem.NotSaved;
        }
    }

    /// <summary>What is remembered of this folder. Another path or identity is another folder, of which nothing is known.</summary>
    private HistoryFolderMemory CopyFor(string root, Guid syncSpaceId)
    {
        if (_memory is { } last && last.FolderPath == root && last.SyncSpaceId == syncSpaceId)
        {
            return new HistoryFolderMemory
            {
                FolderPath = root,
                SyncSpaceId = syncSpaceId,
                SetUpAnewAtUtc = last.SetUpAnewAtUtc,
                CheckNumber = last.CheckNumber,
                CheckedUptimeMs = last.CheckedUptimeMs,
                Files = new Dictionary<string, HistoryFileMemory>(last.Files, StringComparer.OrdinalIgnoreCase),
                NotFoundAtFirst = new HashSet<string>(last.NotFoundAtFirst, StringComparer.OrdinalIgnoreCase),
                Suspicions = new Dictionary<string, HistoryFolderSuspicion>(last.Suspicions, StringComparer.OrdinalIgnoreCase),
            };
        }

        return new HistoryFolderMemory { FolderPath = root, SyncSpaceId = syncSpaceId, SetUpAnewAtUtc = _memory?.FolderPath == root ? clock.UtcNow : null };
    }

    private async Task<HistoryFolderListing> ListAsync(string root)
    {
        HistoryFolderListing? listing;
        try
        {
            listing = await TakeTurnAsync(root, _ => _reader.List(root), isListing: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if ((await configurationStore.LoadAsync(_closing.Token).ConfigureAwait(false)).LastKnownSyncSpaceId is null)
            {
                _lastTriedMs = null; // never synced: there is no manifest yet
            }

            throw new FolderNotReadableException(ex);
        }

        var configuration = await configurationStore.LoadAsync(_closing.Token).ConfigureAwait(false);
        if (listing is null)
        {
            throw new FolderNotReadableException(null); // too slow
        }

        if (listing.SyncSpaceId == Guid.Empty || listing.SyncSpaceId != configuration.LastKnownSyncSpaceId)
        {
            _lastTriedMs = null; // the sync doesn't know this folder yet; once it does, the check needn't wait
            throw new FolderNotReadableException(null);
        }

        return listing;
    }

    private async Task<HistoryFolderKnown> ReadKnownAsync()
    {
        var own = await records.ListForSyncAsync(_closing.Token).ConfigureAwait(false);
        var kept = await versions.ListAsync(_closing.Token).ConfigureAwait(false);
        var synced = (await states.ListByTypeAsync(SyncEntityType.FinalizedPassdown, _closing.Token).ConfigureAwait(false)).ToDictionary(state => state.EntityId);
        var thisComputer = deviceIdProvider.GetOrCreateDeviceId();
        var exchanged = new Dictionary<string, HistoryExchange>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in own)
        {
            if (record.Identity is { } identity && synced.GetValueOrDefault(SyncEntityIdentity.ForFinalizedPassdown(record.Id)) is { ConflictState: SyncConflictState.None } state
                && state.SyncedContentHash == record.ContentHash)
            {
                exchanged[HistoryFolderRules.StemOf(identity)] = new HistoryExchange(state.LastRemoteDeviceId == thisComputer ? null : state.LastRemoteDeviceId, WithPdf: true);
            }
        }

        // A kept version came from a folder, but only its conflict says that it was this one: that has no computer's number any more once another
        // folder was chosen. Without a conflict (only its text could be kept) nothing says so, and only a listing shows that its file was here.
        foreach (var version in kept)
        {
            var state = synced.GetValueOrDefault(SyncEntityIdentity.ForFinalizedPassdown(version.Identity.RecordId));
            if (state is { ConflictState: SyncConflictState.Conflicting, ConflictRemoteDeviceId: { } from } && from != Guid.Empty)
            {
                exchanged.TryAdd(HistoryFolderRules.StemOf(version.Identity), new HistoryExchange(version.PublishedByDeviceId == thisComputer ? null : version.PublishedByDeviceId, version.PdfState == FinalizedVersionPdfState.Kept));
            }
        }

        return new HistoryFolderKnown(thisComputer, own.Select(record => record.Identity).OfType<FinalizedVersionIdentity>().ToList(), kept, exchanged)
        {
            RecoveredCount = own.Count(record => synced.GetValueOrDefault(SyncEntityIdentity.ForFinalizedPassdown(record.Id))?.LastRemoteDeviceId == thisComputer),
        };
    }

    /// <summary>
    /// Reads what is due, the file tried longest ago first. Second looks get at most half of the bytes, unless nothing else needs them, so that
    /// files that keep changing or looking wrong can't keep the others from their turn. Returns false if something due was left.
    /// </summary>
    private async Task<bool> ReadFilesAsync(
        string root, IReadOnlyList<HistoryFolderFile> files, HistoryFolderMemory memory, HistoryFolderKnown known, HashSet<string> readNow, bool isManual, bool onlySecondLook)
    {
        LastRead = default;
        var left = _limits.BytesPerCheck;
        var slow = 0;
        var isAllRead = true;
        var ordinary = onlySecondLook ? [] : Oldest(files.Where(file => IsDue(memory.Files.GetValueOrDefault(file.Name), file)));

        // One that needs more than half a check alone goes first when its time has come; otherwise it never would.
        if (ordinary.FirstOrDefault() is { } first && first.Size > left / 2)
        {
            await ReadAsync([first], left).ConfigureAwait(false);
        }

        await ReadAsync(SecondLooks(), left / 2).ConfigureAwait(false);
        await ReadAsync(ordinary, left).ConfigureAwait(false);
        await ReadAsync(SecondLooks(), onlySecondLook ? 0 : left).ConfigureAwait(false); // also what this check has only now found to be wrong
        return isAllRead;

        List<HistoryFolderFile> Oldest(IEnumerable<HistoryFolderFile> some) => some
            .Where(file => !file.IsCloudOnly)
            .OrderBy(file => memory.Files.GetValueOrDefault(file.Name)?.LastTried ?? 0)
            .ThenByDescending(file => HistoryFolderRules.IsRecord(file.Name)) // a PDF can only be judged by its record
            .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase) // the latest dates first
            .ToList();

        List<HistoryFolderFile> SecondLooks()
        {
            var names = HistoryFolderRules.FilesToLookAtAgain(memory, files, known, clock.UtcNow, _uptime(), alsoConfirmed: isManual).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Oldest(files.Where(file => names.Contains(file.Name)));
        }

        bool IsDue(HistoryFileMemory? remembered, HistoryFolderFile file) =>
            !HistoryFolderRules.IsCurrent(remembered, file, clock.UtcNow) || HistoryFolderRules.IsDueAgain(file.Name, remembered!, clock.UtcNow);

        async Task ReadAsync(IReadOnlyList<HistoryFolderFile> some, long most)
        {
            foreach (var file in some)
            {
                if (readNow.Contains(file.Name) || memory.Files.GetValueOrDefault(file.Name)?.LastTried == memory.CheckNumber)
                {
                    continue; // once per check
                }

                if (file.Size > (HistoryFolderRules.IsRecord(file.Name) ? SyncFileReader.MaxJsonFileBytes : _limits.BytesPerCheck))
                {
                    Note(file, HistoryFileUnchecked.TooLarge);
                    continue;
                }

                if (file.Size > most || file.Size > left || slow >= _limits.SlowFiles || _hangingRead is { IsCompleted: false })
                {
                    isAllRead = false;
                    continue;
                }

                var look = await TakeTurnAsync(root, stop => _reader.Look(root, file, stop)).ConfigureAwait(false)
                    ?? new HistoryFileLook(null, HistoryFileUnchecked.TooSlow, file.Size); // how much it reads in the end isn't known
                (left, most) = (left - look.BytesRead, most - look.BytesRead);
                LastRead = (LastRead.Files + 1, LastRead.Bytes + look.BytesRead);
                slow += look.Unchecked == HistoryFileUnchecked.TooSlow ? 1 : 0;
                if (look.Read is not { } read)
                {
                    Note(file, look.Unchecked!.Value);
                    continue;
                }

                memory.Files[file.Name] = read with
                {
                    ReadAtUtc = clock.UtcNow, LastTried = memory.CheckNumber,
                    BeginningOf = await FindOriginalAsync(file.Name, read, known).ConfigureAwait(false),
                };
                readNow.Add(file.Name);
            }
        }

        void Note(HistoryFolderFile file, HistoryFileUnchecked reason)
        {
            var before = memory.Files.GetValueOrDefault(file.Name) ?? new HistoryFileMemory();
            memory.Files[file.Name] = before with
            {
                Unchecked = reason, LastTried = memory.CheckNumber, UncheckedSinceUtc = before.Unchecked == reason ? before.UncheckedSinceUtc : clock.UtcNow,
            };
        }
    }

    /// <summary>
    /// Does one thing with the folder, in the turn of a transfer and while no sync runs. Null if it took longer than allowed. If the system
    /// doesn't come back at all, nothing more of this kind is started until it does.
    /// </summary>
    private async Task<T?> TakeTurnAsync<T>(string root, Func<CancellationToken, T> action, bool isListing = false)
        where T : class
    {
        while (Volatile.Read(ref _runningSyncs) > 0)
        {
            await Task.Delay(100, _closing.Token).ConfigureAwait(false);
        }

        if ((isListing ? _hangingListing : _hangingRead) is { IsCompleted: false })
        {
            return null;
        }

        using var turn = await gate.EnterAsync(root, _closing.Token).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var stop = limit.Token;
        var running = Task.Run(() => action(stop), CancellationToken.None);
        if (await Task.WhenAny(running, Task.Delay(isListing ? 2 * _limits.PerFile : _limits.PerFile, _closing.Token)).ConfigureAwait(false) != running)
        {
            await limit.CancelAsync().ConfigureAwait(false);
            if (await Task.WhenAny(running, Task.Delay(TimeSpan.FromMilliseconds(100))).ConfigureAwait(false) != running)
            {
                var ended = running.ContinueWith(task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                if (isListing)
                {
                    _hangingListing = ended;
                }
                else
                {
                    _hangingRead = ended;
                }

                _closing.Token.ThrowIfCancellationRequested();
                return null;
            }
        }

        _closing.Token.ThrowIfCancellationRequested();
        return await running.ConfigureAwait(false);
    }

    /// <summary>The checksum of the PDF this record should have, if the file is exactly its beginning. Only this computer's own copy can show that.</summary>
    private async Task<string?> FindOriginalAsync(string name, HistoryFileMemory read, HistoryFolderKnown known)
    {
        if (HistoryFolderRules.IsRecord(name) || read.Size == 0 || !SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(name), out var date, out var id))
        {
            return null;
        }

        var own = known.Records.FirstOrDefault(record => record.RecordId == id && record.PassdownDate == date);
        if (own is not null && read.Size < own.PdfSizeBytes && IsBeginning((await records.GetByIdAsync(id, _closing.Token).ConfigureAwait(false))?.PdfBytes))
        {
            return own.PdfSha256;
        }

        foreach (var version in known.Versions.Where(version => version.Identity.RecordId == id && version.Identity.PassdownDate == date && version.PdfState == FinalizedVersionPdfState.Kept))
        {
            if (read.Size < version.Identity.PdfSizeBytes && IsBeginning((await versions.GetAsync(version.VersionId, _closing.Token).ConfigureAwait(false))?.PdfBytes))
            {
                return version.Identity.PdfSha256;
            }
        }

        return null;

        bool IsBeginning(byte[]? original) => original?.Length > read.Size && Convert.ToHexStringLower(SHA256.HashData(original.AsSpan(0, (int)read.Size))) == read.Sha256;
    }

    /// <summary>That a file was here is never forgotten. What a PDF contained is: one that comes back is read again.</summary>
    private static void ForgetContentOfMissingPdfs(HistoryFolderMemory memory, IReadOnlyList<HistoryFolderFile> files)
    {
        var names = files.Select(file => file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in memory.Files.Keys.Where(name => !names.Contains(name) && !HistoryFolderRules.IsRecord(name)).ToList())
        {
            memory.Files[name] = new HistoryFileMemory { WasHere = true };
        }
    }

    /// <summary>The folder can't be read, or isn't the one the sync knows: nothing is said about its files.</summary>
    private sealed class FolderNotReadableException(Exception? cause) : Exception("The sync folder can't be read.", cause);
}
