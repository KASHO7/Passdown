using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 43D4: Settings → Placement Sync, and the one host of <see cref="PlacementSyncViewModel"/> in the app. Independent of Personal
/// Sync. The switch never shares anything by itself: for a folder this computer hasn't confirmed, it opens the comparison, and only
/// confirming there turns synchronization on.
/// </summary>
public sealed partial class PlacementSyncSettingsViewModel : ObservableObject
{
    private readonly IPlacementSyncCoordinator _coordinator;
    private readonly ISyncFolderPicker _picker;
    private readonly Func<string, bool> _isLocalData;
    private readonly AdmissionsRosterState? _roster;
    private readonly IPlacementSyncDateIssues? _dates;
    private readonly ILogger? _logger;
    private (string Conflicts, bool IsOn) _open;
    private IDisposable? _hold;
    private bool _isShowing;

    /// <param name="isLocalData">Whether a folder holds, or is in, the app's own local data.</param>
    public PlacementSyncSettingsViewModel(
        IPlacementSyncCoordinator coordinator,
        ISyncFolderPicker picker,
        IUiDispatcher dispatcher,
        Func<string, bool>? isLocalData = null,
        AdmissionsRosterState? roster = null,
        ILogger<PlacementSyncSettingsViewModel>? logger = null,
        IPlacementSyncDateIssues? dates = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        (_isLocalData, _roster, _logger, _dates) = (isLocalData ?? (_ => false), roster, logger, dates);
        Notice = new PlacementSyncNoticeViewModel(
            () => Open(PlacementSyncOpening.Review), () => Open(PlacementSyncOpening.Setup), () => Open(PlacementSyncOpening.Backups));
        coordinator.Changed += (_, _) => dispatcher.Post(() =>
        {
            Show();
            NoteConflicts();
        });
        coordinator.Received += (_, change) => dispatcher.Post(() => PendingReceive = ReceiveAsync(change));
        Show();
        _open = Now();
    }

    /// <summary>
    /// Phase 43D4A: what is open changed, or whether it can be reviewed; raised on the interface thread, after the roster was read again. A
    /// conflict changes nothing in the local files, so <see cref="Received"/> doesn't say it.
    /// </summary>
    public event EventHandler? ConflictsChanged;

    /// <summary>Local files were changed by synchronization or a restore; raised on the interface thread, after the roster was read again.</summary>
    public event EventHandler<PlacementSyncReceivedEventArgs>? Received;

    public PlacementSyncNoticeViewModel Notice { get; }

    internal Task PendingAction { get; private set; } = Task.CompletedTask;

    internal Task PendingReceive { get; private set; } = Task.CompletedTask;

    internal Task PendingConflicts { get; private set; } = Task.CompletedTask;

    /// <summary>The switch. Shows what is in force, not what was asked for.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder), nameof(FolderNote))]
    public partial string? Folder { get; private set; }

    public bool HasFolder => Folder is not null;

    /// <summary>Picked while synchronization is off, and not compared yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderNote))]
    public partial bool IsFolderNew { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderNote))]
    public partial string? PersonalSyncFolder { get; private set; }

    [ObservableProperty]
    public partial string? SuggestedFolder { get; private set; }

    public string? FolderNote
    {
        get
        {
            string?[] notes =
            [
                IsFolderNew ? "Not compared yet. Turn Placement Sync on to compare and confirm." : null,
                Folder is not null && Folder == PersonalSyncFolder ? "Personal Sync uses the same folder. Each keeps its own files there, and turning one on or off doesn't change the other." : null,
            ];
            var text = string.Join(" ", notes.OfType<string>());
            return text.Length == 0 ? null : text;
        }
    }

    [ObservableProperty]
    public partial PlacementSyncStatusPresentation Status { get; private set; } = PlacementSyncStatusPresentation.Build(new PlacementSyncOverview(PlacementSyncActivity.Disabled, false, null));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts), nameof(ConflictText))]
    public partial int ConflictCount { get; private set; }

    public bool HasConflicts => ConflictCount > 0;

    public string ConflictText => $"{PlacementSyncPresentation.Count(ConflictCount, "synchronization conflict")} {(ConflictCount == 1 ? "needs" : "need")} review.";

    [ObservableProperty]
    public partial bool MustConfirm { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand), nameof(ChooseFolderCommand))]
    public partial bool IsBusy { get; private set; }

    public bool CanChange => !IsBusy;

    /// <summary>The comparison, review or backups, over the whole window while open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScreenOpen))]
    public partial PlacementSyncViewModel? Screen { get; private set; }

    public bool IsScreenOpen => Screen is not null;

    /// <summary>For the note beside the folder only. Nothing is taken over from Personal Sync.</summary>
    internal void NotePersonalSync(string? folder, string? suggested) => (PersonalSyncFolder, SuggestedFolder) = (string.IsNullOrWhiteSpace(folder) ? null : folder, suggested);

    /// <summary>The Placement section was opened: look for changes, though not more than once a minute.</summary>
    internal void OnPlacementOpened() => _coordinator.Request(PlacementSyncTrigger.Opened);

    private void Show()
    {
        var now = _coordinator.Current;
        _isShowing = true;
        IsEnabled = now.IsEnabled;
        _isShowing = false;
        if (now.Folder is not null && (now.IsEnabled || !IsFolderNew))
        {
            (Folder, IsFolderNew) = (now.Folder, false);
        }

        Status = PlacementSyncStatusPresentation.Build(now);
        ConflictCount = now.IsEnabled ? now.Conflicts ?? 0 : 0;
        MustConfirm = now is { IsEnabled: true, Activity: PlacementSyncActivity.ConfirmationRequired };
        Notice.Update(now);
        SyncNowCommand.NotifyCanExecuteChanged();
    }

    private (string Conflicts, bool IsOn) Now() => (_coordinator.Current.ConflictsToken ?? string.Empty, _coordinator.Current.IsEnabled);

    private void NoteConflicts()
    {
        var before = _open;
        _open = Now();
        if (_open != before)
        {
            PendingConflicts = ConflictsChangedAsync(_open.Conflicts != before.Conflicts);
        }
    }

    private async Task ConflictsChangedAsync(bool isRosterConcerned)
    {
        if (isRosterConcerned && _roster is not null)
        {
            await _roster.ReloadAsync().ConfigureAwait(true); // whose eligibility for Admissions One is open now
        }

        ConflictsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Phase 43D4A (approved design 43C §9.2): for the Morning Message screen, never for the message: what is open about this date, or null.
    /// Conflicts about other dates and about the roster don't count.
    /// </summary>
    /// <exception cref="IOException">What is recorded can't be read now.</exception>
    public async Task<string?> DescribeDateAsync(DateOnly date)
    {
        if (_dates is null || await _dates.LoadAsync(date).ConfigureAwait(true) is not { IsNone: false } open)
        {
            return null;
        }

        string?[] parts =
        [
            open.Conflicts == 0 ? null : $"{PlacementSyncPresentation.Count(open.Conflicts, "synchronization conflict")} {(open.Conflicts == 1 ? "affects" : "affect")} this date's placement.",
            open.SameNames == 0 ? null : "Two locations with entries on this date have the same name.",
            _coordinator.Current.IsEnabled ? "Review in Placement." : "Placement Sync is off. To review, turn it on in Settings.",
        ];
        return string.Join(' ', parts.OfType<string>());
    }

    private async Task ReceiveAsync(PlacementSyncReceivedEventArgs change)
    {
        if (change.ChangesSetup && _roster is not null)
        {
            await _roster.ReloadAsync().ConfigureAwait(true);
        }

        Received?.Invoke(this, change);
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (!_isShowing)
        {
            PendingAction = value ? BusyAsync(TurnOnAsync) : BusyAsync(_coordinator.DisableAsync);
        }
    }

    private async Task TurnOnAsync()
    {
        if (Folder is null && !await PickAsync().ConfigureAwait(true))
        {
            return;
        }

        // Resumes without another comparison only when this computer confirmed exactly this folder and nothing about it changed.
        switch (await _coordinator.TryEnableAsync(Folder!).ConfigureAwait(true))
        {
            case PlacementSyncEnableResult.SetupNeeded:
                Open(PlacementSyncOpening.Setup);
                break;
            case PlacementSyncEnableResult.NotSaved:
                Message = "Placement Sync isn't on: the choice couldn't be saved on this computer. Make sure it has free space, then turn it on again.";
                break;
        }
    }

    private bool CanChooseFolder() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private Task ChooseFolderAsync() => PendingAction = BusyAsync(async () =>
    {
        var before = _coordinator.Current;
        if (!await PickAsync().ConfigureAwait(true) || !before.IsEnabled || Folder == before.Folder)
        {
            return;
        }

        // The folder in use stays in use until the new one is confirmed; closing the comparison changes nothing.
        Open(PlacementSyncOpening.Setup);
    });

    private async Task<bool> PickAsync()
    {
        if (await _picker.PickFolderAsync().ConfigureAwait(true) is not { } picked)
        {
            return false;
        }

        if (_isLocalData(picked))
        {
            Message = "That folder holds this app's own data on this computer and must never be synchronized. Choose a different folder.";
            return false;
        }

        (Folder, IsFolderNew) = (picked, picked != _coordinator.Current.Folder);
        return true;
    }

    private bool CanSyncNow() => !IsBusy && _coordinator.Current is { IsEnabled: true, Activity: not (PlacementSyncActivity.RecoveryRequired or PlacementSyncActivity.ConfirmationRequired or PlacementSyncActivity.Synchronizing or PlacementSyncActivity.TurningOff) };

    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private Task SyncNowAsync() => PendingAction = BusyAsync(_coordinator.SyncNowAsync);

    [RelayCommand]
    private void ReviewConflicts() => Open(PlacementSyncOpening.Review);

    /// <summary>Compare and confirm again, or confirm a change on many dates.</summary>
    [RelayCommand]
    private void Resume() => Open(PlacementSyncOpening.Setup);

    /// <summary>Also while synchronization is off, its folder is away, or a restore isn't finished.</summary>
    [RelayCommand]
    private void OpenBackups() => Open(PlacementSyncOpening.Backups);

    private void Open(PlacementSyncOpening opening)
    {
        if (Screen is not null)
        {
            return;
        }

        var now = _coordinator.Current;
        var screen = new PlacementSyncViewModel(_coordinator.Workflow, (opening == PlacementSyncOpening.Setup ? Folder : now.Folder) ?? string.Empty);
        screen.Closed += OnClosed;
        _hold = _coordinator.Hold();
        Screen = screen;
        PendingAction = OpenAsync(screen, opening, now.ManyDatesToken);

        void OnClosed(object? sender, EventArgs e)
        {
            screen.Closed -= OnClosed;
            Screen = null;
            _hold?.Dispose();
            _hold = null;
            if (_coordinator.Current is { Folder: { } inUse } && Folder != inUse)
            {
                (Folder, IsFolderNew) = (inUse, false); // not confirmed: the folder before it is still the one
            }

            Show();
        }
    }

    private async Task OpenAsync(PlacementSyncViewModel screen, PlacementSyncOpening opening, string? manyDates)
    {
        try
        {
            await screen.OpenAsync(opening, manyDates).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger?.LogError("The Placement synchronization screen could not be opened ({ExceptionType}).", ex.GetType().Name);
            screen.CloseAfterFailure();
            Message = "That couldn't be opened. Nothing was changed. Try again.";
        }
    }

    private async Task BusyAsync(Func<Task> action)
    {
        Message = null;
        IsBusy = true;
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger?.LogError("A Placement synchronization action failed ({ExceptionType}).", ex.GetType().Name);
            Message = "That didn't work. Nothing was shared. Try again.";
        }
        finally
        {
            IsBusy = false;
            Show(); // the switch goes back when nothing was confirmed
        }
    }
}
