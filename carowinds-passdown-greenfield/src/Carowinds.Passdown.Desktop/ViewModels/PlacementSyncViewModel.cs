using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

public enum PlacementSyncStage
{
    Working,
    Problem,
    Preview,
    Review,

    /// <summary>The first synchronization is done, or was done before.</summary>
    Connected,
    Unfinished,
    UnfinishedRestore,
    Backups,
}

/// <summary>Phase 43D4: what the user opened the screen for.</summary>
public enum PlacementSyncOpening
{
    Setup,
    Review,

    /// <summary>The backups alone: possible without a folder, without a connection and while synchronization is off.</summary>
    Backups,
}

public sealed record PlacementSyncSummaryRow(string Label, string Value, string? Note = null);

public sealed record PlacementSyncDetailRow(string Where, string Value);

public sealed record PlacementSyncDetailGroup(string Title, IReadOnlyList<PlacementSyncDetailRow> Rows, string? More);

/// <param name="showsSeconds">When another backup was made in the same minute.</param>
public sealed class PlacementSyncBackupViewModel(PlacementSyncBackup backup, bool showsSeconds = false)
{
    public PlacementSyncBackup Backup { get; } = backup;

    public string Title { get; } = backup.Created == default ? "Time not known"
        : EasternTimeZone.ConvertFromUtc(backup.Created).ToString(showsSeconds ? "dddd, MMMM d, yyyy 'at' h:mm:ss tt 'ET'" : "dddd, MMMM d, yyyy 'at' h:mm tt 'ET'", PresentationCulture.UnitedStates);

    public string Reason { get; } = PlacementSyncPresentation.BackupReasonText(backup.Reason);

    public string StateText { get; } = backup.IsUsable ? "Usable" : IsCopy(backup) ? "Copy" : "Damaged";

    public string Contents { get; } = backup.IsUsable
        ? $"{PlacementSyncPresentation.Count(backup.Dates, "date")}, {PlacementSyncPresentation.Count(backup.People, "person", "people")}, {PlacementSyncPresentation.Count(backup.Locations, "location")}"
        : IsCopy(backup) ? "The files as they were, not checked for restoring." : "Damaged — cannot be restored.";

    /// <summary>Why it stays whatever its age, or null.</summary>
    public string? KeptText { get; } = backup.IsNeeded ? "Kept until the unfinished synchronization or restore is done" : null;

    public string AutomationName => Backup.IsUsable ? $"Restore the backup of {Title}" : IsCopy(Backup) ? $"The copy of {Title} cannot be restored" : $"The backup of {Title} is damaged and cannot be restored";

    private static bool IsCopy(PlacementSyncBackup backup) => backup.Reason == PlacementBackupReason.Preserved;

    public static IReadOnlyList<PlacementSyncBackupViewModel> From(IReadOnlyList<PlacementSyncBackup> backups)
    {
        var minutes = backups.GroupBy(Minute).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. backups.Select(b => new PlacementSyncBackupViewModel(b, minutes.Contains(Minute(b))))];

        static long Minute(PlacementSyncBackup b) => b.Created.UtcTicks / TimeSpan.TicksPerMinute;
    }
}

/// <summary>
/// Phase 43D3 (approved Phase 43C design §8, §13): the first synchronization of Admissions Placement as the user sees it — compare,
/// review, confirm, finish, restore. Nothing changes until Confirm or Restore is pressed. Opened only from Settings → Placement Sync and
/// the notice in Placement (Phase 43D4, <see cref="PlacementSyncSettingsViewModel"/>). File work runs off the interface thread.
/// </summary>
public sealed partial class PlacementSyncViewModel(IPlacementSyncWorkflow workflow, string folder) : ViewModelBase
{
    /// <summary>Longest list behind "Show details"; the counts above it are always complete.</summary>
    internal const int DetailRows = 200;

    private readonly IPlacementSyncWorkflow _workflow = workflow;
    private IReadOnlyList<PlacementSyncPreparedDecision> _decisions = [];
    private PlacementSyncPreview? _preview;
    private string? _manyDates;
    private PlacementSyncStage _before;
    private bool _isBackupsOnly;

    /// <summary>Phase 43D4A: a step that only reads is running. It can be left at any time; a step that changes something can't.</summary>
    private CancellationTokenSource? _reading;
    private bool _isClosed;

    /// <summary>Raised when the user cancels or closes.</summary>
    public event EventHandler? Closed;

    public string Folder { get; } = folder;

    public bool ShowsFolder => Folder.Length > 0 && !_isBackupsOnly;

    /// <summary>What leaves the backups: back to the screen before, or the whole screen.</summary>
    public string LeaveBackupsText => _isBackupsOnly ? "Close" : "Back";

    /// <summary>Not a first synchronization, but a later one that would replace names on many dates.</summary>
    public bool IsManyDates => _manyDates is not null;

    public string UnfinishedTitle => IsManyDates ? "Many dates would change" : "The first synchronization isn't finished";

    public string UnfinishedText => IsManyDates
        ? "Synchronizing would replace names on more than 20 dates, on this computer or in the sync folder. Nothing was changed yet. If you expected this, for example after copying weeks or importing, continue. Otherwise close this and look at Placement first."
        : "You confirmed it, and it was interrupted. Finishing continues where it stopped; nothing is added twice. The backup from before it is still on this computer.";

    public string FinishText => IsManyDates ? "Continue and change these dates" : "Finish synchronizing";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking), nameof(IsProblem), nameof(IsPreview), nameof(IsReview), nameof(IsConnected), nameof(IsUnfinished), nameof(IsUnfinishedRestore), nameof(ShowsCheckResult), nameof(IsBackups), nameof(IsNotReview), nameof(ShowsSamePlaces))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(CancelCommand), nameof(ReviewCommand))]
    public partial PlacementSyncStage Stage { get; private set; } = PlacementSyncStage.Working;

    public bool IsWorking => Stage == PlacementSyncStage.Working;

    public bool IsProblem => Stage == PlacementSyncStage.Problem;

    public bool IsPreview => Stage == PlacementSyncStage.Preview;

    public bool IsReview => Stage == PlacementSyncStage.Review;

    public bool IsNotReview => !IsReview;

    public bool IsConnected => Stage == PlacementSyncStage.Connected;

    public bool IsUnfinished => Stage == PlacementSyncStage.Unfinished;

    public bool IsUnfinishedRestore => Stage == PlacementSyncStage.UnfinishedRestore;

    public bool IsBackups => Stage == PlacementSyncStage.Backups;

    [ObservableProperty]
    public partial string WorkingText { get; private set; } = "Comparing…";

    [ObservableProperty]
    public partial string? ProblemTitle { get; private set; }

    [ObservableProperty]
    public partial string? ProblemText { get; private set; }

    /// <summary>Why the user is asked again, or what just happened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    public bool HasNotice => Notice is not null;

    // The preview

    [ObservableProperty]
    public partial string? DestinationText { get; private set; }

    [ObservableProperty]
    public partial string? HereText { get; private set; }

    [ObservableProperty]
    public partial string? HereDates { get; private set; }

    [ObservableProperty]
    public partial string? ThereText { get; private set; }

    [ObservableProperty]
    public partial string? ThereDates { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PlacementSyncSummaryRow> Summary { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PlacementSyncDetailGroup> Details { get; private set; } = [];

    public bool HasDetails => _preview?.Comparison is { } c && c.AddedHere.Count + c.AddedThere.Count > 0;

    /// <summary>Built when first opened: a history can have thousands of entries.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsText))]
    public partial bool ShowsDetails { get; set; }

    public string DetailsText => ShowsDetails ? "Hide details" : "Show details";

    [ObservableProperty]
    public partial IReadOnlyList<string> Cautions { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts), nameof(ConflictText))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand))]
    public partial int ConflictCount { get; private set; }

    public bool HasConflicts => ConflictCount > 0;

    public int PreparedCount => _decisions.Count;

    public string ConflictText => ConflictCount == 0 ? "No conflicts need review."
        : PreparedCount == ConflictCount ? $"A choice is made for {(ConflictCount == 1 ? "the one conflict" : $"all {ConflictCount} conflicts")}."
        : $"{PlacementSyncPresentation.Count(ConflictCount - PreparedCount, "conflict")} can be reviewed now or later. Until then each computer keeps its own value.";

    // Connected

    [ObservableProperty]
    public partial string? ConnectedText { get; private set; }

    // Review and backups

    [ObservableProperty]
    public partial PlacementSyncReviewViewModel? Review { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PlacementSyncBackupViewModel> Backups { get; private set; } = [];

    public bool HasNoBackups => Backups.Count == 0;

    /// <summary>The backup the user is asked about before it is restored.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRestore))]
    public partial PlacementSyncBackupViewModel? RestoreCandidate { get; private set; }

    public bool IsConfirmingRestore => RestoreCandidate is not null;

    [ObservableProperty]
    public partial bool MustRestartRestore { get; private set; }

    public bool CanFinishRestore => !_restoreUnknown && !MustCheckCurrent;

    public bool MustChooseBackup => _restoreUnknown && !MustCheckCurrent;

    /// <summary>Phase 43D4A: a restore isn't finished, and no backup can finish it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinishRestore), nameof(MustChooseBackup))]
    public partial bool MustCheckCurrent { get; private set; }

    /// <summary>What the check found, or null before it. Finishing is offered only when it says so.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckText), nameof(CanKeepCurrent), nameof(CheckAction), nameof(HasChecked), nameof(ShowsCheckResult))]
    public partial PlacementCurrentDataPresentation? CheckResult { get; private set; }

    public string CheckText => CheckResult is null
        ? "No usable backup is available. A previous restoration did not finish. The application can preserve and check the Placement files currently on this computer. A copy of everything is made first; checking changes nothing else."
        : "No usable backup is available, and a previous restoration did not finish.";

    public string CheckAction => CheckResult is null ? "Check current Placement data" : "Check again";

    public bool HasChecked => CheckResult is not null;

    public bool ShowsCheckResult => IsUnfinishedRestore && HasChecked;

    public bool CanKeepCurrent => CheckResult is { CanKeep: true };

    private bool _restoreUnknown;
    private string? _checked;

    [RelayCommand]
    private Task CheckCurrentAsync() => GuardAsync(async () =>
    {
        Notice = null;
        Work("Copying and checking the Placement files…");
        var found = await Task.Run(() => _workflow.CheckCurrentDataAsync());
        if (found.Status is PlacementCurrentDataStatus.BackupAvailable or PlacementCurrentDataStatus.NothingToFinish)
        {
            await ShowAsync(); // there is another way now
            return;
        }

        _checked = found.Status == PlacementCurrentDataStatus.Ready ? found.Token : null;
        CheckResult = PlacementCurrentDataPresentation.From(found);
        Stage = PlacementSyncStage.UnfinishedRestore;
    });

    /// <summary>The user read what was found and confirms exactly that.</summary>
    [RelayCommand]
    private Task KeepCurrentAsync() => GuardAsync(async () =>
    {
        if (_checked is not { } confirmed)
        {
            return;
        }

        Work("Finishing…");
        var status = await Task.Run(() => _workflow.KeepCurrentDataAsync(confirmed));
        Notice = status switch
        {
            PlacementRestoreStatus.CurrentKept => "The Placement data on this computer is in use again, unchanged, and Placement Sync is off. The sync folder and your other computers weren't changed. Placement Sync starts again only if you compare and confirm. Personal Sync isn't affected.",
            PlacementRestoreStatus.ChangedMeanwhile => "Something changed since the check, so nothing was finished. Check again.",
            PlacementRestoreStatus.NothingToFinish => null,
            PlacementRestoreStatus.Busy => PlacementSyncPresentation.Problem(PlacementSyncStatus.Busy).Text,
            _ => "A file was in use or couldn't be written, so this isn't finished yet. Nothing was lost. Check again.",
        };
        await ShowAsync();
    });

    /// <summary>Looks at the folder and this computer, then shows what is needed. Changes nothing.</summary>
    [RelayCommand]
    public Task LoadAsync() => GuardAsync(async () =>
    {
        Notice = null;
        await ShowAsync();
    });

    /// <summary>Opens at what the user asked for, or at what has to be finished first.</summary>
    /// <param name="manyDates">A pass waits for this to be confirmed.</param>
    internal Task OpenAsync(PlacementSyncOpening opening, string? manyDates = null) => GuardAsync(async () =>
    {
        _isBackupsOnly = opening == PlacementSyncOpening.Backups;
        OnPropertyChanged(nameof(ShowsFolder));
        OnPropertyChanged(nameof(LeaveBackupsText));
        SetManyDates(opening == PlacementSyncOpening.Setup ? manyDates : null);
        await ShowAsync();
        if (opening == PlacementSyncOpening.Review && IsConnected && HasConflicts)
        {
            await ShowReviewAsync();
        }
    }, isOpening: true);

    /// <summary>The screen can't go on; nothing was changed by it.</summary>
    internal void CloseAfterFailure() => Close();

    private void Close()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        _reading?.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Phase 43D4A: whatever goes wrong, the screen never keeps saying that it is working. What comes back after it was closed is ignored:
    /// opening it again looks at the folder and this computer afresh.
    /// </summary>
    /// <param name="isOpening">The host closes a screen that never opened, and says so.</param>
    private async Task GuardAsync(Func<Task> step, bool isOpening = false)
    {
        try
        {
            await step();
        }
        catch (OperationCanceledException) when (_isClosed)
        {
        }
        catch (Exception) when (!isOpening || _isClosed)
        {
            if (!_isClosed)
            {
                RestoreCandidate = null;
                (ProblemTitle, ProblemText) = PlacementSyncPresentation.UnexpectedProblem;
                Stage = PlacementSyncStage.Problem;
            }
        }
    }

    private async Task<T> ReadAsync<T>(string text, Func<CancellationToken, Task<T>> read)
    {
        using var reading = new CancellationTokenSource();
        _reading = reading;
        try
        {
            Work(text);
            var found = await Task.Run(() => read(reading.Token));
            reading.Token.ThrowIfCancellationRequested();
            return found;
        }
        finally
        {
            _reading = null;
            CancelCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanLeaveWork));
        }
    }

    /// <summary>What is running only looks, so the screen can be closed without waiting for it.</summary>
    public bool CanLeaveWork => IsWorking && _reading is not null;

    private void SetManyDates(string? token)
    {
        _manyDates = token;
        OnPropertyChanged(nameof(IsManyDates));
        OnPropertyChanged(nameof(UnfinishedTitle));
        OnPropertyChanged(nameof(UnfinishedText));
        OnPropertyChanged(nameof(FinishText));
    }

    private async Task ShowAsync()
    {
        var found = await ReadAsync(
            _isBackupsOnly ? "Looking for backups…" : "Comparing this computer with the sync folder…", stop => _workflow.LookAsync(_isBackupsOnly ? string.Empty : Folder, stop));
        if (found.Unfinished is PlacementSyncUnfinished.Restore or PlacementSyncUnfinished.RestoreUnknown)
        {
            _restoreUnknown = found.Unfinished == PlacementSyncUnfinished.RestoreUnknown;
            (_checked, CheckResult, MustCheckCurrent) = (null, null, found.HasNoUsableBackup);
            OnPropertyChanged(nameof(CanFinishRestore));
            OnPropertyChanged(nameof(MustChooseBackup));
            Stage = PlacementSyncStage.UnfinishedRestore;
            return;
        }

        if (_isBackupsOnly)
        {
            await ListBackupsAsync();
            return;
        }

        if (found.Status != PlacementSyncStatus.Completed)
        {
            Fail(found.Status);
            return;
        }

        if (found.IsJoined && found.Destination.Status == PlacementSyncDestinationStatus.Confirmed)
        {
            ConflictCount = found.Conflicts ?? 0;
            if (found.Unfinished == PlacementSyncUnfinished.FirstSync || IsManyDates)
            {
                Stage = PlacementSyncStage.Unfinished;
                return;
            }

            ConnectedText ??= "This computer and this folder were already combined.";
            await LoadSamePlacesAsync();
            Stage = PlacementSyncStage.Connected;
            return;
        }

        await CompareAsync([]);
    }

    private async Task CompareAsync(IReadOnlyList<PlacementSyncSamePlace> samePlaces)
    {
        const string comparing = "Comparing this computer with the sync folder…";
        var preview = await ReadAsync(comparing, stop => _workflow.CompareAsync(Folder, samePlaces, stop));
        if (preview.Status == PlacementSyncStatus.ComparisonChanged && samePlaces.Count > 0)
        {
            preview = await ReadAsync(comparing, stop => _workflow.CompareAsync(Folder, cancellationToken: stop)); // a location that was said to be one is gone
        }

        if (preview.Comparison is not { } comparison)
        {
            Fail(preview.Status);
            return;
        }

        _preview = preview;
        _decisions = [.. _decisions.Where(d => comparison.Conflicts.Any(c => PlacementSyncReviewViewModel.IsSame(c, d.Shown)))];
        Fill(preview, comparison);
        Stage = PlacementSyncStage.Preview;
    }

    private void Fill(PlacementSyncPreview preview, PlacementSyncComparison comparison)
    {
        DestinationText = preview.Destination.Status switch
        {
            PlacementSyncDestinationStatus.Empty => "This folder has no Placement data yet. This computer's data will be the first.",
            PlacementSyncDestinationStatus.HasPlacements => $"This folder has Placement data from {PlacementSyncPresentation.Count(Math.Max(1, comparison.Labels?.Others.Count ?? 1), "computer")}.",
            PlacementSyncDestinationStatus.Copy => "This is a copy of the folder you confirmed before, which is still in its own place. Confirm only if you want to use the copy from now on.",
            PlacementSyncDestinationStatus.Unverified => "This folder has the same identity as the one you confirmed before, but it is in another place and the original can't be checked. It may be a copy. Confirm only if this is the folder you want to use from now on.",
            PlacementSyncDestinationStatus.Reset => "This is the folder you confirmed before, but its Placement data or its identity is gone. If OneDrive is still catching up, check again later instead.",
            _ => "This is a different folder than the one you confirmed before. The earlier folder is left as it is.",
        };
        (HereText, HereDates) = Amounts(comparison.Here);
        (ThereText, ThereDates) = Amounts(comparison.There);
        Summary =
        [
            new PlacementSyncSummaryRow("Already the same", PlacementSyncPresentation.Count(comparison.Equal, "entry", "entries")),
            new PlacementSyncSummaryRow("Added to this computer", Added(comparison.AddedHere), comparison.NamesAddedToExistingDates == 0 ? null
                : $"Includes {PlacementSyncPresentation.Count(comparison.NamesAddedToExistingDates, "name")} in blank places on dates you already have. Older data can't show whether a blank was cleared on purpose."),
            new PlacementSyncSummaryRow("Added to the sync folder", Added(comparison.AddedThere)),
            new PlacementSyncSummaryRow("Conflicts", comparison.Conflicts.Count == 0 ? "None" : PlacementSyncPresentation.Count(comparison.Conflicts.Count, "conflict"), comparison.Conflicts.Count == 0 ? null : "Never decided for you"),
        ];
        var cautions = new List<string>();
        if (comparison.Skipped.Count > 0)
        {
            var newer = comparison.Skipped.Count(s => s.Status == PlacementSyncFileStatus.UnsupportedVersion);
            cautions.Add($"{PlacementSyncPresentation.Count(comparison.Skipped.Count, "file")} in the folder couldn't be used and {(comparison.Skipped.Count == 1 ? "isn't" : "aren't")} included. {(newer > 0 ? "Another computer uses a newer version; update this one." : "It may still be downloading; checking again later can help.")} Nothing is deleted.");
        }

        if (comparison.Unsaved > 0)
        {
            cautions.Add($"{PlacementSyncPresentation.Count(comparison.Unsaved, "entry", "entries")} on this computer {(comparison.Unsaved == 1 ? "isn't" : "aren't")} saved yet. {(comparison.Unsaved == 1 ? "It is" : "They are")} kept, not shared and not replaced. Review {(comparison.Unsaved == 1 ? "it" : "them")} in Placement.");
        }

        if (comparison.Waiting > 0)
        {
            cautions.Add($"{PlacementSyncPresentation.Count(comparison.Waiting, "entry waits", "entries wait")} for a location that hasn't arrived yet. {(comparison.Waiting == 1 ? "It appears" : "They appear")} when it does.");
        }

        if (comparison.NotShared > 0)
        {
            cautions.Add($"{PlacementSyncPresentation.Count(comparison.NotShared, "entry", "entries")} on this computer can't be shared as written and {(comparison.NotShared == 1 ? "stays" : "stay")} here only.");
        }

        Cautions = cautions;
        SamePlaces = [.. comparison.SamePlaces.Select(p => new PlacementCombineViewModel(p, comparison.Labels!))];
        ChosenPlaces = [.. preview.SamePlaces.Select(p => new PlacementCombineChosen(p))];
        ConflictCount = comparison.Conflicts.Count;
        Details = ShowsDetails ? BuildDetails(comparison) : [];
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(PreparedCount));
        OnPropertyChanged(nameof(ConflictText));
    }

    partial void OnShowsDetailsChanged(bool value)
    {
        if (value && Details.Count == 0 && _preview?.Comparison is { } comparison)
        {
            Details = BuildDetails(comparison);
        }
    }

    private static (string Text, string Dates) Amounts(PlacementSyncAmounts amounts) => (
        amounts is { Dates: 0, People: 0, Locations: 0 } ? "No Placement data yet"
            : $"{PlacementSyncPresentation.Count(amounts.Dates, "date")}, {PlacementSyncPresentation.Count(amounts.People, "person", "people")}, {PlacementSyncPresentation.Count(amounts.Locations, "location")}",
        amounts is { First: { } first, Last: { } last } ? (first == last ? PlacementSyncPresentation.ShortDate(first) : $"{PlacementSyncPresentation.ShortDate(first)} – {PlacementSyncPresentation.ShortDate(last)}") : "No dates");

    private static string Added(IReadOnlyList<PlacementSyncAddition> added)
    {
        var people = added.Count(a => a.Key.StartsWith("person/", StringComparison.Ordinal) && a.Key.EndsWith("/name", StringComparison.Ordinal));
        var places = added.Count(a => a.Key.StartsWith("place/", StringComparison.Ordinal) && a.Key.EndsWith("/name", StringComparison.Ordinal));
        var rules = added.Count(a => PlacementSyncPresentation.GroupOf(a.Key) == PlacementSyncGroup.Rules);
        var assignments = added.Count(a => a.Key.StartsWith("day/", StringComparison.Ordinal));
        var dates = added.Where(a => a.Key.StartsWith("day/", StringComparison.Ordinal)).Select(a => a.Key[4..14]).Distinct(StringComparer.Ordinal).Count();
        var parts = new[]
        {
            assignments > 0 ? $"{PlacementSyncPresentation.Count(assignments, "assignment")} on {PlacementSyncPresentation.Count(dates, "date")}" : null,
            people > 0 ? PlacementSyncPresentation.Count(people, "person", "people") : null,
            places > 0 ? PlacementSyncPresentation.Count(places, "location") : null,
            rules > 0 ? PlacementSyncPresentation.Count(rules, "operating rule") : null,
        }.OfType<string>().ToArray();
        return parts.Length > 0 ? string.Join(", ", parts) : added.Count > 0 ? PlacementSyncPresentation.Count(added.Count, "setting") : "Nothing";
    }

    private static PlacementSyncDetailGroup[] BuildDetails(PlacementSyncComparison comparison)
    {
        return [.. new[] { Group("Added to this computer", comparison.AddedHere), Group("Added to the sync folder", comparison.AddedThere) }.Where(g => g.Rows.Count > 0)];

        PlacementSyncDetailGroup Group(string title, IReadOnlyList<PlacementSyncAddition> all)
        {
            var shown = all.Where(a => a.Key != PlacementSyncKeys.Order && !a.Key.EndsWith("/color", StringComparison.Ordinal)).ToArray();
            var rows = shown.Take(DetailRows).Select(a =>
            {
                var (where, field, date) = PlacementSyncPresentation.Describe(a.Key, a.Value, comparison.Labels!);
                return new PlacementSyncDetailRow($"{(date is { } d ? PlacementSyncPresentation.ShortDate(d) + " · " : string.Empty)}{where} · {field}", string.Join("; ", PlacementSyncPresentation.ValueLines(a.Key, a.Value)));
            }).ToArray();
            return new PlacementSyncDetailGroup(title, rows, shown.Length > DetailRows ? $"and {shown.Length - DetailRows:N0} more" : null);
        }
    }

    private bool CanReview() => Stage is PlacementSyncStage.Preview or PlacementSyncStage.Connected && ConflictCount > 0;

    [RelayCommand(CanExecute = nameof(CanReview))]
    private Task ReviewAsync() => GuardAsync(ShowReviewAsync);

    private async Task ShowReviewAsync()
    {
        var before = Stage;
        PlacementSyncReviewViewModel? review;
        if (before == PlacementSyncStage.Preview)
        {
            review = new PlacementSyncReviewViewModel(_preview!.Comparison!.Conflicts, _preview.Comparison.Labels!, prepared: _decisions, samePlaces: _preview.Comparison.SamePlaces);
        }
        else
        {
            review = await ReadAsync("Opening the conflicts…", _workflow.GetReviewAsync) is { } found ? new PlacementSyncReviewViewModel(found.Conflicts, found.Labels, _workflow, Folder, samePlaces: found.SamePlaces) : null;
        }

        if (review is null)
        {
            Fail(PlacementSyncStatus.StateUnreadable);
            return;
        }

        review.Closed += OnReviewClosed;
        Review = review;
        Stage = PlacementSyncStage.Review;

        void OnReviewClosed(object? sender, EventArgs e)
        {
            review.Closed -= OnReviewClosed;
            if (before == PlacementSyncStage.Preview)
            {
                _decisions = review.Prepared;
            }
            else
            {
                ConflictCount = review.OpenCount;
            }

            Review = null;
            Stage = before;
            OnPropertyChanged(nameof(PreparedCount));
            OnPropertyChanged(nameof(ConflictText));
        }
    }

    private bool CanConfirm() => Stage == PlacementSyncStage.Preview;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmAsync() => GuardAsync(async () =>
    {
        var combines = _preview!.SamePlaces.Count > 0;
        Work("Checking that nothing changed…");
        var progress = new Progress<PlacementSyncStep>(step => WorkingText = step switch
        {
            PlacementSyncStep.BackingUp => "Saving a backup on this computer…",
            PlacementSyncStep.Combining => "Combining…",
            PlacementSyncStep.Deciding => "Saving your choices…",
            _ => "Checking that nothing changed…",
        });
        var result = await Task.Run(() => _workflow.ConfirmAsync(_preview, _decisions, progress));
        if (result.Status == PlacementSyncStatus.ComparisonChanged)
        {
            Notice = "The data changed since it was compared, so nothing was combined. This is the new comparison. Check it and confirm again."
                + (combines ? " Locations you chose to combine are separate again; look at them once more." : string.Empty);
            await CompareAsync([]);
            return;
        }

        if (result.Backup is null || result.Pass is not { } pass || result.Status == PlacementSyncStatus.SettingNotSaved)
        {
            Fail(result.Status);
            return;
        }

        _decisions = [];
        await LoadSamePlacesAsync();
        Finished(pass, result.NotDecided);
    });

    private void Finished(PlacementSyncPassResult pass, int notDecided = 0)
    {
        SetManyDates(pass.ManyDatesToken);
        ConflictCount = pass.Conflicts;
        if (pass.Status != PlacementSyncStatus.Completed)
        {
            var (title, text) = PlacementSyncPresentation.Problem(pass.Status);
            Notice = IsManyDates ? null : $"{title}. {text}"; // the panel itself says it
            Stage = PlacementSyncStage.Unfinished;
            return;
        }

        Notice = notDecided > 0 ? $"{PlacementSyncPresentation.Count(notDecided, "choice")} couldn't be used because the values had changed or the roster doesn't allow a name. Review {(notDecided == 1 ? "it" : "them")} again." : null;
        ConnectedText = $"{(pass.Received > 0 ? $"{PlacementSyncPresentation.Count(pass.Received, "entry was", "entries were")} added or updated on this computer." : "Nothing had to change on this computer.")} "
            + "This computer's data is saved in the sync folder here. OneDrive or your cloud service still has to send it to your other computers."
            + (pass.Held > 0 ? " An entry that isn't saved yet was left alone; review it in Placement." : string.Empty);
        Stage = PlacementSyncStage.Connected;
    }

    /// <summary>Continues what was confirmed before; with many dates, confirms exactly the change that was described.</summary>
    [RelayCommand]
    private Task FinishAsync() => GuardAsync(async () =>
    {
        Work(IsManyDates ? "Synchronizing…" : "Finishing the first synchronization…");
        var pass = await Task.Run(() => _workflow.FinishAsync(Folder, _manyDates));
        if (pass.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted or PlacementSyncStatus.ManyDates)
        {
            await LoadSamePlacesAsync();
            Finished(pass);
        }
        else
        {
            Fail(pass.Status);
        }
    });

    [RelayCommand]
    private Task ShowBackupsAsync() => GuardAsync(ListBackupsAsync);

    private async Task ListBackupsAsync()
    {
        _before = Stage;
        Backups = PlacementSyncBackupViewModel.From(await ReadAsync("Looking for backups…", _workflow.ListBackupsAsync));
        OnPropertyChanged(nameof(HasNoBackups));
        RestoreCandidate = null;
        Stage = PlacementSyncStage.Backups;
    }

    [RelayCommand]
    private void CloseBackups()
    {
        if (_isBackupsOnly && _before == PlacementSyncStage.Working)
        {
            Close();
        }
        else
        {
            Stage = _before;
        }
    }

    [RelayCommand]
    private void ChooseBackup(PlacementSyncBackupViewModel backup) => RestoreCandidate = backup.Backup.IsUsable ? backup : null;

    [RelayCommand]
    private void CancelRestore() => RestoreCandidate = null;

    [RelayCommand]
    private Task RestoreAsync() => GuardAsync(async () =>
    {
        if (RestoreCandidate is not { } chosen)
        {
            return;
        }

        Work("Restoring…");
        await RestoredAsync(await Task.Run(() => _workflow.RestoreAsync(chosen.Backup.Id)));
    });

    [RelayCommand]
    private Task FinishRestoreAsync() => GuardAsync(async () =>
    {
        Work("Restoring…");
        var startAgain = MustRestartRestore;
        await RestoredAsync(await Task.Run(() => _workflow.FinishRestoreAsync(startAgain)));
    });

    private async Task RestoredAsync(PlacementRestoreStatus status)
    {
        RestoreCandidate = null;
        MustRestartRestore = status == PlacementRestoreStatus.ChangedMeanwhile;
        _decisions = [];
        ConnectedText = null;
        Notice = status switch
        {
            PlacementRestoreStatus.Restored or PlacementRestoreStatus.NothingToFinish => "The backup is restored and synchronization is off. The sync folder and your other computers weren't changed. Synchronization starts again only if you compare and confirm. Personal Sync isn't affected. Locations that were combined for all computers are then combined here again.",
            PlacementRestoreStatus.ChangedMeanwhile => "Placement was changed after the restore was interrupted. Restoring again replaces those changes too; they are saved in a backup first.",
            PlacementRestoreStatus.Interrupted => "A file was in use or couldn't be written. The restore isn't finished yet; synchronization is off until it is.",
            PlacementRestoreStatus.BackupUnusable => "That backup is incomplete or was changed, so nothing was restored from it.",
            PlacementRestoreStatus.BackupFailed => "What is there now couldn't be backed up first, so nothing was restored.",
            _ => PlacementSyncPresentation.Problem(status == PlacementRestoreStatus.Busy ? PlacementSyncStatus.Busy : PlacementSyncStatus.StateUnreadable).Text,
        };
        await ShowAsync();
    }

    private bool CanCancel() => !IsWorking || CanLeaveWork;

    /// <summary>Closes without changing anything; open conflicts stay open.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => Close();

    /// <summary>Escape: one step back. Not while working, and not in the review, where a choice may be half made.</summary>
    [RelayCommand]
    private void Leave()
    {
        if (IsBackups)
        {
            CloseBackups();
        }
        else if (CanCancel() && !IsReview)
        {
            Cancel();
        }
    }

    private void Work(string text)
    {
        WorkingText = text;
        Stage = PlacementSyncStage.Working;
        CancelCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanLeaveWork));
    }

    private void Fail(PlacementSyncStatus status)
    {
        (ProblemTitle, ProblemText) = PlacementSyncPresentation.Problem(status);
        Stage = PlacementSyncStage.Problem;
    }
}
