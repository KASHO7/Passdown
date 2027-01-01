using System.Text.Json;
using Carowinds.Passdown.Application.Diagnostics;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// The Settings / Personal Sync screen (Phase 16B §4/§14, Phase 16C §25/§26, Phase 16D §27): On/Off, the
/// configured folder, a Choose Folder action, a small status line, a manual "Sync Now" action with a
/// simple result line, and (16D) a minimal conflict summary/review surface — "Review Conflicts" opens a
/// list, selecting one shows a local-vs-remote comparison with explicit Keep This Device/Use Other
/// Device/Accept Deletion actions. All conflict logic lives in <see cref="IPersonalSyncConflictResolutionService"/>;
/// this type only coordinates what the user sees and which action they picked (spec §19). Deliberately
/// still no last-sync-time or automatic/background cadence — those remain 16F. Loads eagerly in its
/// constructor, mirroring <see cref="OperationsDashboardViewModel"/>'s own fire-and-forget-with-awaitable-handle
/// pattern so a test can await <see cref="PendingLoad"/> instead of racing it.
/// </summary>
public partial class PersonalSyncSettingsViewModel : ViewModelBase
{
    private readonly IPersonalSyncSettingsService _service;
    private readonly ISyncFolderPicker _folderPicker;
    private readonly IPersonalSyncConflictResolutionService _conflictService;
    private readonly IPersonalSyncCoordinator _coordinator;
    private readonly IFinalizedVersionReviewService? _versionReviews;
    private readonly IHistoryFolderCheckService? _folderCheck;
    private readonly IClock? _clock;
    private readonly ILogger<PersonalSyncSettingsViewModel>? _logger;

    private Task _pendingLoad = Task.CompletedTask;

    /// <summary>Phase 18D "About this build": which exact copy is running (support/stale-copy troubleshooting).</summary>
    public BuildIdentity Build { get; }

    /// <summary>Phase 21B: Settings → Diagnostics (Export Diagnostics moved here from the Associate toolbar).</summary>
    public DiagnosticsExportViewModel Diagnostics { get; }

    /// <summary>Phase 23C: Settings → Appearance (System / Light / Dark, local to this computer).</summary>
    public AppearanceSettingsViewModel Appearance { get; }

    /// <summary>Phase 31D: Settings → Passdown Preferences (default Include in Passdown sections, local to this computer).</summary>
    public PassdownPreferencesSettingsViewModel PassdownPreferences { get; }

    /// <summary>Phase 32: Settings → Calendar ("Show Pass Perks on Calendar"); the same instance the Calendar listens to.</summary>
    public CalendarDisplaySettingsViewModel CalendarDisplay { get; }

    /// <summary>
    /// Phase 37D: Passdown Defaults → "Include Weather Outlook by default" — the same shared instance the Passdown's
    /// Weather Outlook checkbox uses, so both always show one saved value.
    /// </summary>
    public PassdownWeatherOutlookSettingsViewModel WeatherOutlook { get; }

    /// <summary>Phase 40D: Settings → Admissions Roster (Supervisor &amp; Above and Team Leads), local to this computer.</summary>
    public AdmissionsRosterSettingsViewModel AdmissionsRoster { get; }

    /// <summary>Phase 43D4: Settings → Placement Sync. Its own switch, folder and status; null where there is no Placement synchronization (tests).</summary>
    public PlacementSyncSettingsViewModel? PlacementSync { get; }

    public bool HasPlacementSync => PlacementSync is not null;

    partial void OnSyncRootPathChanged(string? value) => PlacementSync?.NotePersonalSync(value, FirstSuggestedRoot);

    partial void OnSuggestedRootsChanged(IReadOnlyList<string> value) => PlacementSync?.NotePersonalSync(SyncRootPath, FirstSuggestedRoot);

    /// <summary>
    /// Phase 40D: asks the Settings page to scroll to one of its groups (by the group's name in the view), e.g. when
    /// Placement's roster panel opens "Edit roster in Settings…". Presentation only; nothing is read or saved.
    /// </summary>
    public event EventHandler<string>? SectionRequested;

    public void RequestSection(string sectionName) => SectionRequested?.Invoke(this, sectionName);

    /// <summary>Phase 23D: Settings → Application Updates, and About this build → What's New.</summary>
    public ApplicationUpdatesViewModel Updates { get; }

    public string BuildProductName => Build.ProductName;

    /// <summary>"0.1.0-rc.1 (096bc4a)" — the release version plus the source commit it was built from.</summary>
    public string BuildVersionText => Build.DisplayVersion;

    /// <summary>
    /// The running executable's folder and file, with the Windows profile prefix shown as
    /// <c>%USERPROFILE%</c> so the user name is never displayed — the rest of the path is intact, which
    /// is what tells the current release folder apart from an older portable copy.
    /// </summary>
    public string BuildExecutablePathText =>
        Build.ExecutablePath is { } path ? DiagnosticPathRedactor.Redact(path, []) : "Unknown";
    private bool _isApplyingSnapshot;

    [ObservableProperty]
    public partial bool PersonalSyncEnabled { get; set; }

    [ObservableProperty]
    public partial string? SyncRootPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusPresentation))]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    public partial PersonalSyncStatus Status { get; set; } = PersonalSyncStatus.Off;

    [ObservableProperty]
    public partial string? StatusDetail { get; set; }

    /// <summary>Why the sync is paused, and with it which choice is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestoreIdentity))]
    [NotifyPropertyChangedFor(nameof(CanDecideIdentity))]
    public partial SyncFolderPause FolderPause { get; set; }

    public bool CanRestoreIdentity => FolderPause == SyncFolderPause.IdentityCanBeRestored;

    public bool CanDecideIdentity => FolderPause == SyncFolderPause.OtherIdentity;

    /// <summary>The identity on screen: a choice is about this one and no other.</summary>
    private Guid? _foundIdentity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestedRoots))]
    [NotifyPropertyChangedFor(nameof(FirstSuggestedRoot))]
    public partial IReadOnlyList<string> SuggestedRoots { get; set; } = [];

    [ObservableProperty]
    public partial Guid DeviceId { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(UseFolderAgainCommand))]
    [NotifyCanExecuteChangedFor(nameof(SameFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DifferentFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? SyncResultSummary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    [NotifyPropertyChangedFor(nameof(ConflictStatusText))]
    public partial int ConflictCount { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<SyncConflictSummary> Conflicts { get; set; } = [];

    [ObservableProperty]
    public partial bool IsReviewingConflicts { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(KeepLocalCommand))]
    [NotifyCanExecuteChangedFor(nameof(UseRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(AcceptDeletionCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveEditedErtRidesCommand))]
    public partial ConflictDetailPresentation? SelectedConflictDetail { get; set; }

    [ObservableProperty]
    public partial string? ConflictActionMessage { get; set; }

    /// <summary>The conflict on screen: when it was found, and both versions as they were shown.</summary>
    private (DateTimeOffset DetectedAtUtc, string Versions) _openedConflict;

    /// <summary>
    /// Reads the waiting conflicts again when Settings is shown and after every sync: a refused save sends the user to
    /// "Review Conflicts", which is only there while a conflict is counted.
    /// </summary>
    internal void ShowCurrentConflicts() => PendingConflictRefresh = RefreshAsync();

    internal Task PendingConflictRefresh { get; private set; } = Task.CompletedTask;

    private async Task RefreshAsync()
    {
        try
        {
            await RefreshConflictsAsync().ConfigureAwait(true);
            await ShowStoredSettingsAsync().ConfigureAwait(true); // another window may have changed them
            if (_changeFailure == NotCertain)
            {
                ShowChangeFailure(null); // now it is: the screen shows what is stored
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read the Personal Sync settings or conflicts.");
        }

        await RefreshFinalizedReviewAsync().ConfigureAwait(true);
        await RefreshFolderCheckAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// The finalized versions of other computers to review, counted from what is stored and not from a sync: the same with Personal Sync off.
    /// Null when none is kept.
    /// </summary>
    [ObservableProperty]
    public partial FinalizedReviewCountPresentation? FinalizedReview { get; set; }

    /// <summary>The shell shows History; nothing is selected, searched or filtered there by this.</summary>
    public event EventHandler? OpenHistoryRequested;

    [RelayCommand]
    private void OpenHistory() => OpenHistoryRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>On its own, so that no failure of the conflicts or settings hides this count, and the other way round.</summary>
    private async Task RefreshFinalizedReviewAsync()
    {
        if (_versionReviews is null)
        {
            return;
        }

        try
        {
            FinalizedReview = FinalizedReviewCountPresentation.Build(await _versionReviews.GetOverviewAsync().ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read the finalized versions of other computers.");
            FinalizedReview = FinalizedReviewCountPresentation.Unknown;
        }
    }

    /// <summary>The finalized files in the sync folder: the last result of the check, never a look at the folder itself. Null until it is known.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckFolderAgainCommand), nameof(PreviousFolderDatesCommand), nameof(NextFolderDatesCommand), nameof(SendAllAgainCommand), nameof(SendDateAgainCommand))]
    public partial HistoryFolderCheckPresentation? FolderCheck { get; set; }

    private bool _showAllFolderDates;

    private int _folderDatesPage;

    internal Task PendingFolderRefresh { get; private set; } = Task.CompletedTask;

    private async Task RefreshFolderCheckAsync()
    {
        if (_folderCheck is not null)
        {
            FolderCheck = HistoryFolderCheckPresentation.Build(await _folderCheck.GetReportAsync().ConfigureAwait(true), _clock?.UtcNow ?? DateTimeOffset.UtcNow, _showAllFolderDates, _folderDatesPage); // never throws
            if (_folderRepair is null)
            {
                FolderCheck = FolderCheck with { CanSendAgain = false };
            }

            _folderDatesPage = FolderCheck.Page; // the list may have become shorter
        }
    }

    /// <summary>Looks at the folder again without a sync. Nothing in it is changed or downloaded.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckFolderAgain))]
    private Task CheckFolderAgainAsync() => _folderCheck!.CheckNowAsync();

    private bool CanCheckFolderAgain() => !IsSendingAgain && FolderCheck?.CanCheck == true;

    [RelayCommand]
    private Task ToggleAllFolderDatesAsync()
    {
        _showAllFolderDates = !_showAllFolderDates;
        return ShowFolderDatesAsync(page: 0);
    }

    [RelayCommand(CanExecute = nameof(HasPreviousFolderDates))]
    private Task PreviousFolderDatesAsync() => ShowFolderDatesAsync(_folderDatesPage - 1);

    [RelayCommand(CanExecute = nameof(HasNextFolderDates))]
    private Task NextFolderDatesAsync() => ShowFolderDatesAsync(_folderDatesPage + 1);

    private bool HasPreviousFolderDates() => FolderCheck?.HasPreviousPage == true;

    private bool HasNextFolderDates() => FolderCheck?.HasNextPage == true;

    private Task ShowFolderDatesAsync(int page)
    {
        _folderDatesPage = page;
        return PendingFolderRefresh = RefreshFolderCheckAsync();
    }

    /// <summary>Counts the user's own changes: what was read before the latest one says nothing about it and is not shown.</summary>
    private int _latestChange;

    private async Task<PersonalSyncSettingsSnapshot> ShowStoredSettingsAsync()
    {
        var change = _latestChange;
        var stored = await _service.LoadAsync().ConfigureAwait(true);
        if (change == _latestChange)
        {
            Apply(stored);
        }

        return stored;
    }

    /// <summary>The message about the last choice that failed. It goes away with the next choice that is stored.</summary>
    private string? _changeFailure;

    private const string NotCertain = "It is not certain whether the Personal Sync setting was stored. Open Settings again to check it.";

    /// <summary>
    /// Stores one choice of the user. The screen then shows what is stored, also after a failure, and the message goes by that: a choice can
    /// have been stored although a later step failed.
    /// </summary>
    private async Task ChangeAsync(Func<Task<PersonalSyncSettingsSnapshot>> store, Func<PersonalSyncSettingsSnapshot, bool> isStored, string failure)
    {
        var change = ++_latestChange;
        IsBusy = true;
        try
        {
            var stored = await store().ConfigureAwait(true);
            if (change == _latestChange)
            {
                _latestChange++; // whatever was read while this was being stored is older
                Apply(stored);
                ShowChangeFailure(null);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to store a Personal Sync setting.");
            string? message;
            try
            {
                message = isStored(await ShowStoredSettingsAsync().ConfigureAwait(true)) ? null : failure;
            }
            catch (Exception again)
            {
                _logger?.LogWarning(again, "Failed to read the Personal Sync settings.");
                message = NotCertain;
            }

            if (change == _latestChange)
            {
                ShowChangeFailure(message);
            }
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshFolderCheckAsync().ConfigureAwait(true); // a result of the earlier folder goes away at once
    }

    private void ShowChangeFailure(string? message)
    {
        if (message is not null || SyncResultSummary == _changeFailure)
        {
            SyncResultSummary = message; // the result of a sync stays
        }

        _changeFailure = message;
    }

    public bool HasConflicts => ConflictCount > 0;

    public string ConflictStatusText => PersonalSyncConflictStatusPresentation.Format(ConflictCount);

    /// <summary>Phase 16F §12: the automatic-sync status — layered on top of <see cref="Status"/>/<see cref="StatusPresentation"/>, never replacing it. Kept current for the lifetime of this (single, app-session-long — see <see cref="MainViewModel"/>) instance via <see cref="IPersonalSyncCoordinator.StatusChanged"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationStatusPresentation))]
    [NotifyPropertyChangedFor(nameof(LastSyncedText))]
    public partial PersonalSyncAutomationSnapshot AutomationStatus { get; set; } = PersonalSyncAutomationSnapshot.Initial;

    public PersonalSyncAutomationStatusPresentation AutomationStatusPresentation => PersonalSyncAutomationStatusPresentation.Build(AutomationStatus);

    public string? LastSyncedText => PersonalSyncAutomationStatusPresentation.BuildLastSyncedText(AutomationStatus.LastSuccessfulSyncUtc);

    public PersonalSyncSettingsViewModel(
        IPersonalSyncSettingsService service,
        ISyncFolderPicker folderPicker,
        IPersonalSyncConflictResolutionService conflictService,
        IPersonalSyncCoordinator coordinator,
        ILogger<PersonalSyncSettingsViewModel>? logger = null,
        BuildIdentity? buildIdentity = null,
        DiagnosticsExportViewModel? diagnostics = null,
        AppearanceSettingsViewModel? appearance = null,
        ApplicationUpdatesViewModel? updates = null,
        PassdownPreferencesSettingsViewModel? passdownPreferences = null,
        CalendarDisplaySettingsViewModel? calendarDisplay = null,
        IUiDispatcher? uiDispatcher = null,
        PassdownWeatherOutlookSettingsViewModel? weatherOutlook = null,
        AdmissionsRosterSettingsViewModel? admissionsRoster = null,
        IFinalizedVersionReviewService? versionReviews = null,
        IHistoryFolderCheckService? folderCheck = null,
        IClock? clock = null,
        IHistoryFolderRepairService? folderRepair = null,
        ILocalFolderLauncher? folderLauncher = null,
        PlacementSyncSettingsViewModel? placementSync = null)
    {
        PlacementSync = placementSync;
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(folderPicker);
        ArgumentNullException.ThrowIfNull(conflictService);
        ArgumentNullException.ThrowIfNull(coordinator);

        _service = service;
        _folderPicker = folderPicker;
        _conflictService = conflictService;
        _coordinator = coordinator;
        _versionReviews = versionReviews;
        _folderCheck = folderCheck;
        _clock = clock;
        _folderRepair = folderRepair;
        _folderLauncher = folderLauncher;
        _logger = logger;
        Build = buildIdentity ?? BuildIdentity.Current();
        Diagnostics = diagnostics ?? new DiagnosticsExportViewModel();
        Appearance = appearance ?? new AppearanceSettingsViewModel();
        PassdownPreferences = passdownPreferences ?? new PassdownPreferencesSettingsViewModel();
        CalendarDisplay = calendarDisplay ?? new CalendarDisplaySettingsViewModel();
        WeatherOutlook = weatherOutlook ?? new PassdownWeatherOutlookSettingsViewModel();
        AdmissionsRoster = admissionsRoster ?? new AdmissionsRosterSettingsViewModel(new Services.AdmissionsRosterState());
        Updates = updates ?? new ApplicationUpdatesViewModel(installedVersion: Build.Version);

        AutomationStatus = coordinator.CurrentStatus;
        // This ViewModel is resolved exactly once for the app's session (MainViewModel's own
        // constructor parameter, itself resolved once in App.axaml.cs) — so this subscription lives
        // exactly as long as _coordinator does, never leaking across repeated Settings navigations.
        // A periodic/retry-triggered pass raises this from a background thread pool thread (there is
        // no user-initiated UI-thread call on that path to preserve), so the property update is
        // marshalled onto the UI thread rather than assumed to already be there.
        // Phase 36C: through the injected seam (AvaloniaUiDispatcher in the app, the same Dispatcher.UIThread.Post).
        var dispatcher = uiDispatcher ?? new AvaloniaUiDispatcher();
        coordinator.StatusChanged += (_, snapshot) => dispatcher.Post(() =>
        {
            AutomationStatus = snapshot;
            if (!snapshot.IsSyncRunning)
            {
                ShowCurrentConflicts();
            }
        });
        if (folderCheck is not null)
        {
            folderCheck.Changed += (_, _) => dispatcher.Post(() => PendingFolderRefresh = RefreshFolderCheckAsync());
        }

        _pendingLoad = LoadAsync();
    }

    /// <summary>The in-flight (or most recently finished) load/save, so a test can await it deterministically instead of racing the constructor's fire-and-forget load.</summary>
    public Task PendingLoad => _pendingLoad;

    public PersonalSyncStatusPresentation StatusPresentation => PersonalSyncStatusPresentation.Build(Status);

    public bool HasSuggestedRoots => SuggestedRoots.Count > 0;

    public string? FirstSuggestedRoot => SuggestedRoots.Count > 0 ? SuggestedRoots[0] : null;

    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await ShowStoredSettingsAsync().ConfigureAwait(true);
            await RefreshConflictsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load Personal Sync settings.");
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshFinalizedReviewAsync().ConfigureAwait(true);
        await RefreshFolderCheckAsync().ConfigureAwait(true);
        await RefreshKeptFilesAsync().ConfigureAwait(true);
    }

    /// <summary>Bound two-way to the On/Off control; a user-driven toggle persists immediately. Guarded against re-entrancy: <see cref="Apply"/> setting this same property while replaying a loaded snapshot must never itself trigger a second save.</summary>
    partial void OnPersonalSyncEnabledChanged(bool value)
    {
        if (_isApplyingSnapshot)
        {
            return;
        }

        _pendingLoad = SetEnabledAsync(value);
    }

    private Task SetEnabledAsync(bool enabled)
    {
        var folder = SyncRootPath; // a settings file that can't be read looks like "off, no folder"; that is not a stored choice
        return ChangeAsync(
            () => _service.SetEnabledAsync(enabled),
            stored => stored.PersonalSyncEnabled == enabled && stored.SyncRootPath == folder,
            enabled ? "Personal Sync could not be switched on. Please try again." : "Personal Sync could not be switched off, so it may still be on. Please try again.");
    }

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private async Task ChooseFolderAsync()
    {
        var picked = await _folderPicker.PickFolderAsync().ConfigureAwait(true);
        if (picked is null)
        {
            return;
        }

        await ChangeAsync(() => _service.SetSyncRootAsync(picked), stored => stored.SyncRootPath == picked, "The folder could not be changed. Please try again.").ConfigureAwait(true);
    }

    private bool CanChooseFolder() => !IsBusy;

    /// <summary>Puts back the identity this computer knows for the folder. Nothing else changes; the next sync goes on where it stopped.</summary>
    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private Task UseFolderAgainAsync() => CanRestoreIdentity && SyncRootPath is { } folder
        ? ChangeAsync(() => _service.RestoreIdentityAsync(folder), stored => stored.Pause != SyncFolderPause.IdentityCanBeRestored, "The sync folder could not be restored. Sync stays paused. Please try again.")
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private Task SameFolderAsync() => DecideIdentityAsync(isSameFolder: true);

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private Task DifferentFolderAsync() => DecideIdentityAsync(isSameFolder: false);

    private Task DecideIdentityAsync(bool isSameFolder) => CanDecideIdentity && SyncRootPath is { } folder && _foundIdentity is { } found
        ? ChangeAsync(() => _service.DecideIdentityAsync(folder, found, isSameFolder), stored => stored.Pause != SyncFolderPause.OtherIdentity, "Your choice could not be stored. Sync stays paused. Please try again.")
        : Task.CompletedTask;

    /// <summary>
    /// Phase 16C §25/§26, Phase 16F §27: the manual trigger — routed through <see cref="IPersonalSyncCoordinator.SyncNowAsync"/>
    /// rather than calling <see cref="Carowinds.Passdown.Application.PersonalSync.IPersonalSyncService"/>
    /// directly, so a click bypasses any pending debounce and still respects the coordinator's overlap
    /// protection (never runs in parallel with an automatic pass). Only meaningful once the
    /// folder/manifest are actually <see cref="PersonalSyncStatus.Ready"/>; the underlying service
    /// itself already no-ops safely otherwise, but disabling the button avoids a confusing "nothing
    /// happened" click.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private async Task SyncNowAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _coordinator.SyncNowAsync().ConfigureAwait(true);
            SyncResultSummary = PersonalSyncResultPresentation.Format(result);
            await ShowStoredSettingsAsync().ConfigureAwait(true);
            // Sync Now must never block on, or be blocked by, unrelated records (§26) — an unresolved
            // conflict from a prior pass simply keeps showing here, alongside this pass's own results.
            await RefreshConflictsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to run a Personal Sync pass.");
            SyncResultSummary = "Sync failed unexpectedly. See the log for details.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSyncNow() => !IsBusy && Status == PersonalSyncStatus.Ready;

    // ----- Phase 16D: conflict review and resolution -----

    [RelayCommand]
    private async Task ReviewConflictsAsync()
    {
        await RefreshConflictsAsync().ConfigureAwait(true);
        IsReviewingConflicts = true;
    }

    /// <summary>
    /// RC.19: opens the review from anywhere in the app; a single conflict is opened at once. A comparison already on screen stays as it is.
    /// Returns the part of the page to scroll to.
    /// </summary>
    internal async Task<string> ShowConflictsToDecideAsync()
    {
        try
        {
            await ReviewConflictsAsync().ConfigureAwait(true);
            if (SelectedConflictDetail is null && Conflicts is [var only])
            {
                await OpenConflictAsync(only).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read the Personal Sync conflicts.");
        }

        return SelectedConflictDetail is not null ? "ConflictDetail" : IsReviewingConflicts ? "ConflictList" : "ConflictCallout";
    }

    [RelayCommand]
    private void CloseConflicts()
    {
        IsReviewingConflicts = false;
        SelectedConflictDetail = null;
        ConflictActionMessage = null;
    }

    [RelayCommand]
    private async Task OpenConflictAsync(SyncConflictSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ConflictActionMessage = null;

        try
        {
            var (detail, versions) = await LoadConflictAsync(summary).ConfigureAwait(true);
            _openedConflict = (summary.DetectedAtUtc, versions);
            SelectedConflictDetail = detail;
            if (summary.EntityType is SyncEntityType.MonthlyErt or SyncEntityType.ErtDateOverride)
            {
                // Phase 31B: ERT conflicts open with a side-by-side comparison and an editable ride list.
                EditedErtRidesText = detail?.Ert is { } ert ? string.Join(Environment.NewLine, ert.SuggestedMergedRides) : null;
                ErtBaseIsThisDevice = detail?.Ert?.Local is not null;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load a Personal Sync conflict's detail.");
            ConflictActionMessage = "Could not load this conflict's details. See the log for details.";
        }
    }

    private async Task<(ConflictDetailPresentation? Detail, string Versions)> LoadConflictAsync(SyncConflictSummary summary)
    {
        if (summary.EntityType == SyncEntityType.AssociateDraft)
        {
            return SyncEntityIdentity.TryParseDraftId(summary.EntityId, out var operatingDate)
                && await _conflictService.GetDraftConflictDetailAsync(operatingDate).ConfigureAwait(true) is { } draft
                ? (ConflictDetailPresentation.ForDraft(summary, draft), JsonSerializer.Serialize(new { draft.Local, draft.Remote }))
                : (null, string.Empty);
        }

        if (summary.EntityType is SyncEntityType.MonthlyErt or SyncEntityType.ErtDateOverride)
        {
            return await _conflictService.GetErtConflictDetailAsync(summary.EntityType, summary.EntityId).ConfigureAwait(true) is { } ert
                ? (ConflictDetailPresentation.ForErt(summary, ert), JsonSerializer.Serialize(new { ert.Local, ert.Remote }))
                : (null, string.Empty);
        }

        return SyncEntityIdentity.TryParseNoteId(summary.EntityId, out var noteId)
            && await _conflictService.GetNoteConflictDetailAsync(noteId).ConfigureAwait(true) is { } note
            ? (ConflictDetailPresentation.ForNote(summary, note), JsonSerializer.Serialize(new { note.Local, note.Remote }))
            : (null, string.Empty);
    }

    [RelayCommand]
    private void CloseConflictDetail()
    {
        SelectedConflictDetail = null;
        ConflictActionMessage = null;
    }

    /// <summary>Phase 31B: the editable final ERT ride list for the open conflict, one ride per line.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditedErtRidesCommand))]
    public partial string? EditedErtRidesText { get; set; }

    /// <summary>Phase 31B: keep this device's start time/state/note with the edited rides (else the other device's).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErtBaseIsOtherDevice))]
    public partial bool ErtBaseIsThisDevice { get; set; } = true;

    public bool ErtBaseIsOtherDevice
    {
        get => !ErtBaseIsThisDevice;
        set => ErtBaseIsThisDevice = !value;
    }

    /// <summary>Phase 31B: resets the editable list to this device's rides followed by the other device's additional rides.</summary>
    [RelayCommand]
    private void UseMergedErtRides()
    {
        if (SelectedConflictDetail?.Ert is { } ert)
        {
            EditedErtRidesText = string.Join(Environment.NewLine, ert.SuggestedMergedRides);
        }
    }

    /// <summary>Phase 31B: "Save Edited Rides" — the edited list becomes the resolved Early Ride Time and syncs normally.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveEditedErtRides))]
    private Task SaveEditedErtRidesAsync()
    {
        var rides = (EditedErtRidesText ?? string.Empty)
            .Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var resolution = new ErtConflictEditedResolution(ErtBaseIsThisDevice ? ErtResolutionBase.ThisDevice : ErtResolutionBase.OtherDevice, rides);
        return ResolveSelectedConflictAsync((type, id, token) => _conflictService.ResolveWithEditedErtRidesAsync(type, id, resolution, token));
    }

    private bool CanSaveEditedErtRides() => SelectedConflictDetail is { IsErtConflict: true, CanEditErtRides: true };

    /// <summary>"Keep This Device" (spec §7/§15).</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedConflict))]
    private Task KeepLocalAsync() => ResolveSelectedConflictAsync(_conflictService.ResolveKeepLocalAsync);

    /// <summary>"Use Other Device" (spec §8) — disabled entirely for a remote-deletion conflict (§15's "do not call this Use Other Device" wording), enforced again at the service layer.</summary>
    [RelayCommand(CanExecute = nameof(CanUseRemote))]
    private Task UseRemoteAsync() => ResolveSelectedConflictAsync(_conflictService.ResolveUseRemoteAsync);

    /// <summary>"Accept Deletion" (spec §15) — only offered for an actual remote-deletion conflict.</summary>
    [RelayCommand(CanExecute = nameof(CanAcceptDeletion))]
    private Task AcceptDeletionAsync() => ResolveSelectedConflictAsync(_conflictService.ResolveAcceptDeletionAsync);

    private bool HasSelectedConflict() => SelectedConflictDetail is not null;

    private bool CanUseRemote() => SelectedConflictDetail is { IsRemoteDeletion: false };

    private bool CanAcceptDeletion() => SelectedConflictDetail is { IsRemoteDeletion: true };

    private async Task ResolveSelectedConflictAsync(Func<SyncEntityType, string, CancellationToken, Task<ConflictResolutionResult>> resolve)
    {
        var selected = SelectedConflictDetail;
        if (selected is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // A decision is about the two versions on screen. A pass may have found another one since, or the item was saved again here.
            var waiting = (await _conflictService.GetConflictsAsync().ConfigureAwait(true))
                .FirstOrDefault(conflict => conflict.EntityType == selected.EntityType && conflict.EntityId == selected.EntityId);
            if (waiting is not null && _openedConflict != (waiting.DetectedAtUtc, (await LoadConflictAsync(waiting).ConfigureAwait(true)).Versions))
            {
                var typedRides = selected.Ert is { } shown && EditedErtRidesText != string.Join(Environment.NewLine, shown.SuggestedMergedRides) ? EditedErtRidesText : null;
                var basedOnThisDevice = ErtBaseIsThisDevice;
                await OpenConflictAsync(waiting).ConfigureAwait(true);
                if (typedRides is not null)
                {
                    (EditedErtRidesText, ErtBaseIsThisDevice) = (typedRides, basedOnThisDevice);
                }

                ConflictActionMessage = "One of the versions changed while this was open. Nothing was decided. The current versions are shown now; please choose again."
                    + (typedRides is null ? string.Empty : " The ride list you edited is kept.");
                return;
            }

            var result = await resolve(selected.EntityType, selected.EntityId, default).ConfigureAwait(true);
            if (result.Outcome is ConflictResolutionOutcome.Resolved or ConflictResolutionOutcome.NoConflictFound)
            {
                SelectedConflictDetail = null;
                ConflictActionMessage = null;
                await RefreshConflictsAsync().ConfigureAwait(true);
            }
            else
            {
                ConflictActionMessage = result.Message;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to resolve a Personal Sync conflict.");
            ConflictActionMessage = "Something went wrong resolving this conflict. See the log for details.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshConflictsAsync()
    {
        var conflicts = await _conflictService.GetConflictsAsync().ConfigureAwait(true);
        if (!conflicts.SequenceEqual(Conflicts))
        {
            Conflicts = conflicts; // only then: replacing the rows takes the keyboard focus away from them.
        }

        ConflictCount = conflicts.Count;
    }

    private void Apply(PersonalSyncSettingsSnapshot snapshot)
    {
        _isApplyingSnapshot = true;
        try
        {
            PersonalSyncEnabled = snapshot.PersonalSyncEnabled;
            SyncRootPath = snapshot.SyncRootPath;
            Status = snapshot.Status;
            StatusDetail = snapshot.StatusDetail;
            FolderPause = snapshot.Pause;
            _foundIdentity = snapshot.SyncSpaceId;
            SuggestedRoots = snapshot.SuggestedRoots;
            DeviceId = snapshot.DeviceId;
        }
        finally
        {
            _isApplyingSnapshot = false;
        }
    }
}
