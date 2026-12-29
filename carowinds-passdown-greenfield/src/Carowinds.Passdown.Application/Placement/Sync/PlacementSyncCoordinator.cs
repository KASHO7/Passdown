using Carowinds.Passdown.Application.Time;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>Phase 43D4: what the user is told. None of them says that another computer, or the cloud service, has anything.</summary>
public enum PlacementSyncActivity
{
    Disabled,

    /// <summary>Phase 43D4A: off from now on; the choice is being saved, or a step that had already begun is finishing.</summary>
    TurningOff,

    /// <summary>On, but no folder is known.</summary>
    SetupRequired,

    /// <summary>On; nothing was synchronized since the app started.</summary>
    Ready,
    Synchronizing,

    /// <summary>This computer's files and the folder here agree.</summary>
    LocalComplete,
    ChangesWaiting,
    DestinationUnavailable,
    ConfirmationRequired,
    ConflictsNeedReview,

    /// <summary>A restore must be finished first.</summary>
    RecoveryRequired,
    Interrupted,
    Failed,
}

public enum PlacementSyncTrigger
{
    Startup,
    Opened,
    LocalChange,
    Periodic,
    Retry,
    Manual,
    Closing,
}

/// <summary>Phase 43D4A: what came of turning on.</summary>
public enum PlacementSyncEnableResult
{
    Enabled,

    /// <summary>The folder must be compared (or finished) first; nothing was changed.</summary>
    SetupNeeded,

    /// <summary>The choice could not be saved, so it is not on; nothing was changed.</summary>
    NotSaved,
}

/// <param name="Conflicts">Open conflicts, or null when not known yet.</param>
/// <param name="LastStatus">How the last pass ended, or null.</param>
/// <param name="ManyDatesToken">A pass waits for the user to confirm a change on many dates.</param>
/// <param name="SkippedFiles">Files in the folder the last pass couldn't use, without this computer's own that it wrote again.</param>
/// <param name="IsUpdateNeeded">One of them is from a newer version of the app.</param>
/// <param name="IsSettingUnreadable">The saved choice could not be read, so synchronization is off.</param>
/// <param name="IsSettingUnsaved">The choice could not be saved, so it is not in force after a restart (or, for turning on, not at all). Turning off is tried again by itself.</param>
/// <param name="IsOffSaved">With <see cref="PlacementSyncActivity.TurningOff"/>: the choice is saved, only the step that had begun isn't over.</param>
/// <param name="ConflictsToken">Phase 43D4A: changes whenever what is open does, even if nothing was written locally. Null until a pass said it.</param>
public sealed record PlacementSyncOverview(
    PlacementSyncActivity Activity,
    bool IsEnabled,
    string? Folder,
    int? Conflicts = null,
    bool HasWaitingChanges = false,
    DateTimeOffset? LastCompletedUtc = null,
    PlacementSyncStatus? LastStatus = null,
    string? ManyDatesToken = null,
    int SkippedFiles = 0,
    bool IsSettingUnreadable = false,
    bool IsSettingUnsaved = false,
    bool IsOffSaved = false,
    string? ConflictsToken = null,
    bool IsUpdateNeeded = false);

/// <summary>Local files were changed by a pass or a restore, so what is on screen may be old.</summary>
/// <param name="Fields">The fields, or null when anything may have changed.</param>
public sealed class PlacementSyncReceivedEventArgs(IReadOnlyList<string>? fields) : EventArgs
{
    public IReadOnlyList<string>? Fields { get; } = fields;

    /// <summary>The dates with a change, or null for all.</summary>
    public IReadOnlySet<DateOnly>? Dates { get; } = fields?
        .Where(f => f.StartsWith("day/", StringComparison.Ordinal))
        .Select(f => DateOnly.ParseExact(f.AsSpan(4, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();

    /// <summary>Locations, rules, or the roster changed.</summary>
    public bool ChangesSetup { get; } = fields is null || fields.Any(f => !f.StartsWith("day/", StringComparison.Ordinal));
}

/// <summary>Phase 43D4: decides when Placement synchronizes, and is the only way the app does.</summary>
public interface IPlacementSyncCoordinator
{
    PlacementSyncOverview Current { get; }

    /// <summary>May be raised on any thread, never between <see cref="StopAsync"/> and a new <see cref="StartAsync"/>.</summary>
    event EventHandler? Changed;

    /// <summary>May be raised on any thread, never between <see cref="StopAsync"/> and a new <see cref="StartAsync"/>, which says what was missed.</summary>
    event EventHandler<PlacementSyncReceivedEventArgs>? Received;

    /// <summary>
    /// The comparison, confirmation, review and restore steps, taking turns with the passes of this coordinator. A confirmed (or finished)
    /// first synchronization turns Placement synchronization on for that folder; a restore turns it off. Decisions are refused while it is off.
    /// </summary>
    IPlacementSyncWorkflow Workflow { get; }

    /// <summary>
    /// Reads the setting and, only when it says so, begins. Never blocks; failures leave synchronization off. Also goes on after
    /// <see cref="StopAsync"/> when the app stays open after all (an update that was postponed), with the choice as it was then.
    /// </summary>
    Task StartAsync();

    void Request(PlacementSyncTrigger trigger);

    /// <summary>One whole pass that begins now, after one that is running.</summary>
    Task SyncNowAsync();

    /// <summary>
    /// Turns on for a folder that this computer already confirmed, without comparing again. Otherwise nothing is changed.
    /// </summary>
    Task<PlacementSyncEnableResult> TryEnableAsync(string folder);

    /// <summary>
    /// Stops the passes, including one that is running. Placements, conflicts, backups and the folder stay as they are. Phase 43D4A: the
    /// choice is saved at once, before waiting for a step that can't stop yet; the task ends when nothing is running any more.
    /// </summary>
    Task DisableAsync();

    /// <summary>While held (a setup or review screen is open) no pass starts by itself; one that was due runs on release.</summary>
    IDisposable Hold();

    /// <summary>The app closes: one last pass if saved changes are waiting, within <paramref name="limit"/>. What isn't finished is at the next start.</summary>
    Task StopAsync(TimeSpan limit);
}

/// <inheritdoc cref="IPlacementSyncCoordinator"/>
public sealed partial class PlacementSyncCoordinator : IPlacementSyncCoordinator
{
    /// <summary>After the last save (approved Phase 43C design §9; the same as Personal Sync's).</summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan PeriodicInterval = TimeSpan.FromMinutes(5);

    /// <summary>Longest the closing app waits for Placement.</summary>
    public static readonly TimeSpan ClosingLimit = TimeSpan.FromSeconds(2);

    /// <summary>Opening Placement asks for a pass, but not more often than this.</summary>
    internal static readonly TimeSpan OpenedInterval = TimeSpan.FromMinutes(1);

    /// <summary>After these, the periodic pass is the next attempt.</summary>
    internal static readonly IReadOnlyList<TimeSpan> Retries = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)];

    private readonly IPlacementSyncWorkflow _workflow;
    private readonly IPlacementSyncSettingsStore _settingsStore;
    private readonly IPlacementRestoreRecovery _restore;
    private readonly IClock _clock;
    private readonly ILogger<PlacementSyncCoordinator>? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>One write of the setting at a time; never held while waiting for the turn.</summary>
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly Lock _lock = new();

    private PlacementSyncSettings _settings = PlacementSyncSettings.Off;
    private PlacementSyncOverview _current = new(PlacementSyncActivity.Disabled, false, null);

    /// <summary>Ends when synchronization is turned off or the app closes: every timer and pass.</summary>
    private CancellationTokenSource? _active;
    private CancellationTokenSource? _quiet;
    private CancellationTokenSource? _retry;

    /// <summary>"Off" could not be saved: it is tried again.</summary>
    private CancellationTokenSource? _saveRetry;
    private PlacementSyncPassResult? _last;
    private DateTimeOffset? _lastCompleted;
    private DateTimeOffset? _lastAttempt;
    private int? _conflicts;
    private string? _conflictsToken;
    private long _saves;
    private long _savesDone;
    private bool _isInterrupted;
    private bool _isRunning;
    private bool _isDue;
    private bool _isUnsaved;
    private int _turningOff;
    private bool _isOffSaved;
    private int _holds;
    private int _failures;
    private bool _isStopped;
    private bool _isLoaded;

    /// <summary>Local files were changed after <see cref="StopAsync"/> began, when nobody was told.</summary>
    private bool _isReceivedUnsaid;

    /// <param name="delay">For tests: time passes when they say so.</param>
    public PlacementSyncCoordinator(
        IPlacementSyncWorkflow workflow,
        IPlacementSyncSettingsStore settings,
        IPlacementRestoreRecovery restore,
        PlacementLocalChanges changes,
        PlacementOpenEntries entries,
        IClock clock,
        ILogger<PlacementSyncCoordinator>? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(entries);
        (_workflow, _settingsStore, _restore, _clock, _logger, _delay) = (workflow, settings, restore, clock, logger, delay ?? Task.Delay);
        Workflow = new TurnTakingWorkflow(this);
        changes.Saved += (_, _) =>
        {
            lock (_lock)
            {
                _saves++;
            }

            Publish();
            Request(PlacementSyncTrigger.LocalChange);
        };
        entries.Released += (_, _) =>
        {
            if (_last is { Held: > 0 })
            {
                Request(PlacementSyncTrigger.LocalChange);
            }
        };
    }

    public event EventHandler? Changed;

    public event EventHandler<PlacementSyncReceivedEventArgs>? Received;

    public IPlacementSyncWorkflow Workflow { get; }

    public PlacementSyncOverview Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public async Task StartAsync()
    {
        if (TryGoOn())
        {
            return;
        }

        var settings = await _settingsStore.LoadAsync().ConfigureAwait(false);
        if (settings.IsEnabled && _restore.Check() != PlacementRestoreState.None)
        {
            // A restore turns synchronization off; the app stopped before that was noted.
            settings = settings with { IsEnabled = false };
            lock (_lock)
            {
                _settings = settings;
            }

            await SaveOffAsync().ConfigureAwait(false);
        }

        lock (_lock)
        {
            if (_isStopped || _active is not null)
            {
                return;
            }

            (_settings, _isLoaded) = (settings, true);
        }

        _logger?.LogInformation("Placement synchronization is {State} at startup (setting readable: {Readable}).", settings.IsEnabled ? "on" : "off", !settings.IsUnreadable);
        Begin(PlacementSyncTrigger.Startup);
        Publish();
    }

    /// <summary>After <see cref="StopAsync"/>: the user's choice in memory counts, because "off" may not have been saved.</summary>
    private bool TryGoOn()
    {
        bool mustSaveOff;
        bool isUnsaid;
        lock (_lock)
        {
            if (!_isStopped)
            {
                return false;
            }

            _isStopped = false;
            if (!_isLoaded)
            {
                return false; // stopped before it had begun
            }

            mustSaveOff = _isUnsaved && !_settings.IsEnabled;
            (isUnsaid, _isReceivedUnsaid) = (_isReceivedUnsaid, false);
        }

        _logger?.LogInformation("Placement synchronization goes on; the app stays open.");
        if (mustSaveOff)
        {
            _ = SaveOffAndSayAsync();
        }

        Begin(PlacementSyncTrigger.Startup);
        Publish();
        Changed?.Invoke(this, EventArgs.Empty); // what changed meanwhile was recorded without a word
        if (isUnsaid)
        {
            RaiseReceived(null);
        }

        return true;

        async Task SaveOffAndSayAsync()
        {
            await SaveOffAsync().ConfigureAwait(false);
            Publish();
        }
    }

    public void Request(PlacementSyncTrigger trigger)
    {
        CancellationToken active;
        lock (_lock)
        {
            if (_active is null || _isStopped)
            {
                return;
            }

            active = _active.Token;
            if (trigger == PlacementSyncTrigger.Opened && _clock.UtcNow - _lastAttempt < OpenedInterval)
            {
                return;
            }
        }

        _ = trigger == PlacementSyncTrigger.LocalChange ? AfterQuietAsync(active) : TriggerAsync(trigger);
    }

    public async Task SyncNowAsync()
    {
        lock (_lock)
        {
            if (_active is null || _isStopped)
            {
                return;
            }

            _quiet?.Cancel();
            _retry?.Cancel();
            _failures = 0;
        }

        await InTurnAsync(() => PassAsync(PlacementSyncTrigger.Manual)).ConfigureAwait(false);
    }

    public Task<PlacementSyncEnableResult> TryEnableAsync(string folder) => InTurnAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(folder) || _restore.Check() != PlacementRestoreState.None)
        {
            return PlacementSyncEnableResult.SetupNeeded;
        }

        var found = await Task.Run(() => _workflow.LookAsync(folder)).ConfigureAwait(false);
        return found is not { Status: PlacementSyncStatus.Completed, IsJoined: true, Unfinished: PlacementSyncUnfinished.None, Destination.Status: PlacementSyncDestinationStatus.Confirmed }
            ? PlacementSyncEnableResult.SetupNeeded
            : await TurnOnAsync(folder, found.Conflicts).ConfigureAwait(false) ? PlacementSyncEnableResult.Enabled : PlacementSyncEnableResult.NotSaved;
    }, PlacementSyncTrigger.Startup);

    public async Task DisableAsync()
    {
        End();
        bool wasOn;
        lock (_lock)
        {
            wasOn = _settings.IsEnabled || _isUnsaved;
            _settings = new PlacementSyncSettings(false, _settings.Folder);
            (_turningOff, _isOffSaved) = (_turningOff + 1, false);
        }

        Publish();
        try
        {
            // Saved first: what is running may take as long as the system keeps its file, and the app may close meanwhile.
            if (wasOn)
            {
                await SaveOffAsync().ConfigureAwait(false);
                _logger?.LogInformation("Placement synchronization was turned off by the user.");
            }

            lock (_lock)
            {
                _isOffSaved = !_isUnsaved;
            }

            Publish();
            // Then what was running stops, so nothing is written once this returns.
            await InTurnAsync(() => TurnOffAsync("by the user")).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                _turningOff--;
            }

            Publish();
        }
    }

    public IDisposable Hold()
    {
        lock (_lock)
        {
            _holds++;
        }

        return new Release(() =>
        {
            lock (_lock)
            {
                _holds--;
            }

            RunDue();
        });
    }

    public async Task StopAsync(TimeSpan limit)
    {
        CancellationTokenSource? active;
        bool isWanted;
        lock (_lock)
        {
            if (_isStopped)
            {
                return;
            }

            _isStopped = true;
            (active, _active) = (_active, null);
            _quiet?.Cancel();
            _retry?.Cancel();
            _saveRetry?.Cancel();
            isWanted = active is not null && (_isRunning || HasWaiting());
        }

        if (active is null)
        {
            // Off, or never on. Only the choice itself may still have to be saved.
            var saving = FinishSavingAsync();
            if (!saving.IsCompleted)
            {
                using var timer = new CancellationTokenSource();
                await Task.WhenAny(saving, _delay(limit, timer.Token)).ConfigureAwait(false);
                await timer.CancelAsync().ConfigureAwait(false);
            }

            return;
        }

        if (isWanted)
        {
            using var timer = new CancellationTokenSource();
            var work = Task.Run(() => LastPassAsync(active.Token));
            // A little is kept back for a pass to notice that it must stop. One that can't (the system is busy with its file) is left:
            // every file is replaced whole, and the next start finishes the pass.
            var grace = limit / 10;
            if (await Task.WhenAny(work, _delay(limit - grace, timer.Token)).ConfigureAwait(false) != work)
            {
                await active.CancelAsync().ConfigureAwait(false);
                var stopped = await Task.WhenAny(work, _delay(grace, timer.Token)).ConfigureAwait(false) == work;
                _logger?.LogInformation("Placement synchronization did not finish before closing (stopped in time: {Stopped}); the next start continues it.", stopped);
            }

            await timer.CancelAsync().ConfigureAwait(false);
        }

        await active.CancelAsync().ConfigureAwait(false);
    }

    private async Task FinishSavingAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        _saving.Release();
        PlacementSyncSettings wanted;
        lock (_lock)
        {
            if (!_isUnsaved || _settings.IsEnabled)
            {
                return;
            }

            wanted = _settings;
        }

        await TrySaveAsync(wanted).ConfigureAwait(false);
    }

    private async Task LastPassAsync(CancellationToken stop)
    {
        try
        {
            await _turn.WaitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            bool isNeeded;
            lock (_lock)
            {
                isNeeded = HasWaiting();
            }

            if (isNeeded && _restore.Check() == PlacementRestoreState.None)
            {
                await PassAsync(PlacementSyncTrigger.Closing, stop).ConfigureAwait(false);
            }
        }
        finally
        {
            _turn.Release();
            RunDue(); // only when the app stayed open and this pass was still in the way
        }
    }

    /// <summary>Timers and passes, only when the setting is on.</summary>
    private void Begin(PlacementSyncTrigger? first)
    {
        CancellationToken active;
        lock (_lock)
        {
            if (_isStopped || _active is not null || !_settings.IsEnabled || _settings.Folder is null)
            {
                return;
            }

            _active = new CancellationTokenSource();
            _failures = 0;
            active = _active.Token;
        }

        _ = PeriodicAsync(active);
        if (first is { } trigger)
        {
            _ = TriggerAsync(trigger);
        }
    }

    private void End()
    {
        CancellationTokenSource? active;
        lock (_lock)
        {
            (active, _active) = (_active, null);
            _quiet?.Cancel();
            _retry?.Cancel();
            _isDue = false;
        }

        active?.Cancel();
    }

    private async Task PeriodicAsync(CancellationToken active)
    {
        while (await PassedAsync(PeriodicInterval, active).ConfigureAwait(false))
        {
            await TriggerAsync(PlacementSyncTrigger.Periodic).ConfigureAwait(false);
        }
    }

    private async Task AfterQuietAsync(CancellationToken active)
    {
        CancellationToken quiet;
        lock (_lock)
        {
            _quiet?.Cancel();
            _quiet = CancellationTokenSource.CreateLinkedTokenSource(active);
            quiet = _quiet.Token;
        }

        if (await PassedAsync(QuietTime, quiet).ConfigureAwait(false))
        {
            await TriggerAsync(PlacementSyncTrigger.LocalChange).ConfigureAwait(false);
        }
    }

    private async Task RetryAsync(TimeSpan wait, CancellationToken stop)
    {
        if (await PassedAsync(wait, stop).ConfigureAwait(false))
        {
            await TriggerAsync(PlacementSyncTrigger.Retry).ConfigureAwait(false);
        }
    }

    private async Task<bool> PassedAsync(TimeSpan wait, CancellationToken stop)
    {
        try
        {
            await _delay(wait, stop).ConfigureAwait(false);
            return !stop.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Every automatic pass comes through here. Never two at a time: whatever is asked for meanwhile becomes one more pass.</summary>
    private async Task TriggerAsync(PlacementSyncTrigger trigger)
    {
        lock (_lock)
        {
            if (_active is null || _isStopped)
            {
                return;
            }

            _isDue = true;
            if (_holds > 0)
            {
                return;
            }
        }

        if (!await _turn.WaitAsync(0).ConfigureAwait(false))
        {
            return; // whoever has the turn runs it afterwards
        }

        try
        {
            lock (_lock)
            {
                if (!_isDue || _holds > 0)
                {
                    return;
                }

                _isDue = false;
            }

            await PassAsync(trigger).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
            RunDue();
        }
    }

    private void RunDue()
    {
        lock (_lock)
        {
            if (!_isDue || _holds > 0 || _active is null || _isStopped)
            {
                return;
            }
        }

        _ = TriggerAsync(PlacementSyncTrigger.LocalChange);
    }

    /// <param name="stop">Only ends the waiting; the action has its own.</param>
    private async Task<T> InTurnAsync<T>(Func<Task<T>> action, PlacementSyncTrigger? thenIfOn = null, CancellationToken stop = default)
    {
        await _turn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
            if (thenIfOn is { } trigger)
            {
                _ = TriggerAsync(trigger);
            }

            RunDue();
        }
    }

    private Task InTurnAsync(Func<Task> action) => InTurnAsync(async () =>
    {
        await action().ConfigureAwait(false);
        return true;
    });

    /// <summary>One pass; the caller has the turn.</summary>
    private async Task PassAsync(PlacementSyncTrigger trigger, CancellationToken? stop = null)
    {
        // Another running copy of the app may have turned it off (or confirmed another folder) since.
        var saved = await _settingsStore.LoadAsync().ConfigureAwait(false);
        if (saved is { IsUnreadable: false } and not { IsEnabled: true, Folder: not null })
        {
            End();
            lock (_lock)
            {
                _settings = saved;
            }

            Publish();
            return;
        }

        string folder;
        long saves;
        CancellationToken token;
        lock (_lock)
        {
            if (!saved.IsUnreadable && _settings.IsEnabled)
            {
                _settings = saved;
            }

            if (stop is null && (_active is null || _isStopped) || _settings.Folder is null)
            {
                return;
            }

            (folder, saves, token) = (_settings.Folder, _saves, stop ?? _active!.Token);
            (_isRunning, _isDue, _lastAttempt) = (true, false, _clock.UtcNow);
            _retry?.Cancel();
        }

        Publish();
        try
        {
            var result = await Task.Run(() => _workflow.FinishAsync(folder, cancellationToken: token), CancellationToken.None).ConfigureAwait(false);
            await NoteAsync(result, folder, saves, trigger).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger?.LogInformation("Placement synchronization was stopped ({Trigger}); a later pass continues it.", trigger);
            lock (_lock)
            {
                (_isRunning, _isInterrupted) = (false, true);
            }

            Publish();
            RaiseReceived(null); // it may have written some local fields
        }
        catch (Exception ex)
        {
            // The engine reports file problems as results; anything else must not end the app or the schedule.
            _logger?.LogError("Placement synchronization failed ({Trigger}, {ExceptionType}).", trigger, ex.GetType().Name);
            await NoteAsync(new PlacementSyncPassResult(PlacementSyncStatus.Interrupted), folder, saves, trigger).ConfigureAwait(false);
            RaiseReceived(null);
        }
    }

    private async Task NoteAsync(PlacementSyncPassResult result, string folder, long saves, PlacementSyncTrigger trigger)
    {
        var isDone = result.Status == PlacementSyncStatus.Completed;
        int? conflicts = isDone || result.Status == PlacementSyncStatus.Interrupted ? result.Conflicts : null;
        if (conflicts is null && _conflicts is null)
        {
            conflicts = await CountConflictsAsync(folder).ConfigureAwait(false);
        }

        lock (_lock)
        {
            (_isRunning, _last) = (false, result);
            _conflicts = conflicts ?? _conflicts;
            _conflictsToken = isDone || result.Status == PlacementSyncStatus.Interrupted ? result.ConflictsToken : _conflictsToken;
            if (isDone)
            {
                (_savesDone, _lastCompleted, _failures, _isInterrupted) = (saves, _clock.UtcNow, 0, false);
            }
            else
            {
                _isInterrupted |= result.Status == PlacementSyncStatus.Interrupted;
                if (IsTemporary(result.Status) && _active is { } active && !_isStopped && _failures < Retries.Count)
                {
                    _retry?.Cancel();
                    _retry = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
                    _ = RetryAsync(Retries[_failures++], _retry.Token);
                }
            }
        }

        _logger?.LogInformation(
            "Placement synchronization ({Trigger}): {Status}, received {Received}, published {Published}, held {Held}, conflicts {Conflicts}, skipped files {Skipped}, blocked files {Blocked}.",
            trigger, result.Status, result.Received, result.Published, result.Held, result.Conflicts, result.Skipped.Count, result.Blocked.Count);
        foreach (var blocked in result.Blocked)
        {
            _logger?.LogWarning("A Placement file for synchronization could not be written: first error {Error}, second way tried {SecondWay}, second error {SecondError}.",
                blocked.Error, blocked.IsSecondWayTried, blocked.SecondError);
        }

        Publish();
        if (result.ChangedFields.Count > 0)
        {
            RaiseReceived(result.ChangedFields);
        }
    }

    private async Task<int?> CountConflictsAsync(string folder)
    {
        try
        {
            return (await Task.Run(() => _workflow.LookAsync(folder)).ConfigureAwait(false)).Conflicts;
        }
        catch (Exception ex)
        {
            // Only a number for the status. A failure here must not leave a pass that is over looking as if it were running.
            _logger?.LogWarning("The Placement synchronization conflicts could not be counted ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Waiting can help; everything else needs the user.</summary>
    private static bool IsTemporary(PlacementSyncStatus status) => status is PlacementSyncStatus.Busy or PlacementSyncStatus.FolderUnavailable
        or PlacementSyncStatus.FolderUnreadable or PlacementSyncStatus.Interrupted or PlacementSyncStatus.BackupFailed or PlacementSyncStatus.LocalFileUnreadable or PlacementSyncStatus.StateUnreadable;

    /// <summary>The caller has the turn. False: the choice could not be saved, or was turned off meanwhile, so it isn't on.</summary>
    private async Task<bool> TurnOnAsync(string folder, int? conflicts)
    {
        // What the file already says needs no writing, so a file that can't be written now doesn't matter then.
        if (await _settingsStore.LoadAsync().ConfigureAwait(false) is not { IsEnabled: true, IsUnreadable: false } saved || saved.Folder != folder)
        {
            saved = null;
        }

        if (saved is null && !await TrySaveAsync(new PlacementSyncSettings(true, folder)).ConfigureAwait(false))
        {
            Publish();
            return false;
        }

        lock (_lock)
        {
            if (_turningOff > 0)
            {
                return false;
            }

            if (_settings.Folder != folder)
            {
                (_last, _lastCompleted) = (null, null);
            }

            _settings = new PlacementSyncSettings(true, folder);
            (_conflicts, _isUnsaved) = (conflicts, false);
            _saveRetry?.Cancel();
        }

        _logger?.LogInformation("Placement synchronization was turned on.");
        Begin(null);
        Publish();
        return true;
    }

    /// <summary>The caller has the turn.</summary>
    private async Task TurnOffAsync(string why)
    {
        End();
        bool mustSave;
        lock (_lock)
        {
            mustSave = _settings.IsEnabled || _isUnsaved;
            _settings = new PlacementSyncSettings(false, _settings.Folder);
        }

        if (mustSave)
        {
            await SaveOffAsync().ConfigureAwait(false);
            _logger?.LogInformation("Placement synchronization was turned off {Why}.", why);
        }

        Publish();
    }

    /// <summary>
    /// Saves "off", which is already in force. When that fails no pass runs until the app closes, and saving is tried again after each of
    /// <see cref="Retries"/> and once more when it closes. If all of them fail, the file still says on: only a saved choice survives a restart.
    /// </summary>
    private async Task SaveOffAsync()
    {
        PlacementSyncSettings off;
        lock (_lock)
        {
            off = _settings;
            _saveRetry?.Cancel();
        }

        if (off.IsEnabled || await TrySaveAsync(off).ConfigureAwait(false))
        {
            return;
        }

        CancellationToken stop;
        lock (_lock)
        {
            if (_isStopped)
            {
                return;
            }

            _saveRetry = new CancellationTokenSource();
            stop = _saveRetry.Token;
        }

        _ = SaveOffAgainAsync(off, stop);
    }

    private async Task SaveOffAgainAsync(PlacementSyncSettings off, CancellationToken stop)
    {
        foreach (var wait in Retries)
        {
            if (!await PassedAsync(wait, stop).ConfigureAwait(false))
            {
                return;
            }

            if (await TrySaveAsync(off).ConfigureAwait(false))
            {
                Publish();
                return;
            }
        }
    }

    /// <summary>False when it could not be saved, or when the other choice was made meanwhile (which then is the one to save).</summary>
    private async Task<bool> TrySaveAsync(PlacementSyncSettings settings)
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (settings.IsEnabled ? _turningOff > 0 : _settings.IsEnabled)
                {
                    return false;
                }
            }

            var isSaved = true;
            try
            {
                await _settingsStore.SaveAsync(settings).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                isSaved = false;
                _logger?.LogWarning("The Placement synchronization setting could not be saved ({ExceptionType}).", ex.GetType().Name);
            }

            lock (_lock)
            {
                _isUnsaved = !isSaved;
            }

            return isSaved;
        }
        finally
        {
            _saving.Release();
        }
    }

    private bool HasWaiting() => _saves != _savesDone || _isInterrupted;

    private void Publish()
    {
        lock (_lock)
        {
            var isOn = _settings.IsEnabled;
            var now = new PlacementSyncOverview(
                Activity(), isOn, _settings.Folder, _conflicts, isOn && HasWaiting(), _lastCompleted, _last?.Status,
                isOn ? _last?.ManyDatesToken : null, _last?.Skipped.Count ?? 0, _settings.IsUnreadable, _isUnsaved, _turningOff > 0 && !isOn && _isOffSaved, _conflictsToken,
                _last?.Skipped.Any(s => s.Status == PlacementSyncFileStatus.UnsupportedVersion) == true);
            if (now == _current)
            {
                return;
            }

            _current = now;
            if (_isStopped)
            {
                return;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private PlacementSyncActivity Activity()
    {
        if (_restore.Check() != PlacementRestoreState.None)
        {
            return PlacementSyncActivity.RecoveryRequired;
        }

        if (!_settings.IsEnabled)
        {
            return _turningOff > 0 ? PlacementSyncActivity.TurningOff : PlacementSyncActivity.Disabled;
        }

        if (_settings.Folder is null)
        {
            return PlacementSyncActivity.SetupRequired;
        }

        if (_isRunning)
        {
            return PlacementSyncActivity.Synchronizing;
        }

        return _last?.Status switch
        {
            null => _conflicts > 0 ? PlacementSyncActivity.ConflictsNeedReview : PlacementSyncActivity.Ready,
            PlacementSyncStatus.Completed => _conflicts > 0 ? PlacementSyncActivity.ConflictsNeedReview : HasWaiting() ? PlacementSyncActivity.ChangesWaiting : PlacementSyncActivity.LocalComplete,
            PlacementSyncStatus.FolderUnavailable or PlacementSyncStatus.FolderUnreadable => PlacementSyncActivity.DestinationUnavailable,
            PlacementSyncStatus.NotJoined or PlacementSyncStatus.NewReference or PlacementSyncStatus.OtherFolder or PlacementSyncStatus.ManyDates or PlacementSyncStatus.ComparisonChanged => PlacementSyncActivity.ConfirmationRequired,
            PlacementSyncStatus.Interrupted => PlacementSyncActivity.Interrupted,
            PlacementSyncStatus.Busy => PlacementSyncActivity.ChangesWaiting,
            PlacementSyncStatus.RestoreUnfinished => PlacementSyncActivity.RecoveryRequired,
            _ => PlacementSyncActivity.Failed,
        };
    }

    private void RaiseReceived(IReadOnlyList<string>? fields)
    {
        lock (_lock)
        {
            if (_isStopped)
            {
                _isReceivedUnsaid = true;
                return;
            }
        }

        Received?.Invoke(this, new PlacementSyncReceivedEventArgs(fields));
    }

    private sealed class Release(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
