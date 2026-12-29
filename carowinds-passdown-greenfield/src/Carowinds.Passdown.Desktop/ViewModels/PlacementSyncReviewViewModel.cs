using System.Collections.ObjectModel;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

public sealed partial class PlacementSyncChoiceViewModel(PlacementSyncChoice choice, Action<PlacementSyncChoiceViewModel> selected) : ObservableObject
{
    public PlacementSyncChoice Choice { get; } = choice;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
        {
            selected(this);
        }
    }
}

/// <summary>Phase 43D3: one difference to decide. Nothing is selected until the user selects it.</summary>
public sealed partial class PlacementSyncConflictViewModel : ObservableObject
{
    private readonly PlacementSyncLabels _labels;

    public PlacementSyncConflictViewModel(PlacementSyncConflict conflict, PlacementSyncLabels labels)
    {
        (Conflict, _labels) = (conflict, labels);
        Text = PlacementSyncPresentation.Describe(conflict, labels);
        Choices = [.. Text.Choices.Select(c => new PlacementSyncChoiceViewModel(c, Select))];
    }

    public PlacementSyncConflict Conflict { get; }

    public PlacementSyncConflictText Text { get; }

    public IReadOnlyList<PlacementSyncChoiceViewModel> Choices { get; }

    public PlacementSyncChoice? Selected => Choices.FirstOrDefault(c => c.IsSelected)?.Choice;

    public bool NeedsName => Selected?.Person is not null;

    /// <summary>Phase 43D3A: shown as plain text, at full contrast, once nothing can be chosen any more.</summary>
    public bool IsReadOnly => !CanChoose;

    /// <summary>The name that tells two records apart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Decision), nameof(NameProblem))]
    public partial string NewName { get; set; } = string.Empty;

    public string? NameProblem => Selected?.Person is { } person && NewName.Trim().Length > 0 ? Roster().NameProblem(NewName, person) ?? (IsSameAsNow() ? "Enter a different name." : null) : null;

    /// <summary>What would be recorded, or null while the choice isn't complete.</summary>
    public PlacementSyncDecision? Decision => Selected switch
    {
        null => null,
        { Person: { } person } => NewName.Trim().Length > 0 && NameProblem is null ? new PlacementSyncDecision(PlacementSyncDecisionKind.Rename, AdmissionsRoster.Clean(NewName), person) : null,
        var choice => choice.Decision,
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(AutomationName), nameof(IsOpen), nameof(CanChoose), nameof(IsReadOnly))]
    public partial bool IsSettled { get; set; }

    /// <summary>Settled here, but only recorded when the comparison is confirmed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(AutomationName), nameof(CanChoose), nameof(IsReadOnly))]
    public partial bool IsPrepared { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(AutomationName))]
    public partial bool IsForLater { get; set; }

    public bool IsOpen => !IsSettled;

    /// <summary>A recorded answer isn't changed here; one that is only prepared can be.</summary>
    public bool CanChoose => IsOpen || IsPrepared;

    public string StatusText => IsPrepared ? "Chosen" : IsSettled ? "Settled" : IsForLater ? "Later" : "Open";

    public string AutomationName => $"{Text.Title}, {Text.Context}, {StatusText}";

    private void Select(PlacementSyncChoiceViewModel selected)
    {
        foreach (var other in Choices.Where(c => c != selected))
        {
            other.IsSelected = false;
        }

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(NeedsName));
        OnPropertyChanged(nameof(NameProblem));
        OnPropertyChanged(nameof(Decision));
    }

    private AdmissionsRoster Roster() => new(_labels.People.Select(p => new AdmissionsRosterMember(p.Key, p.Value.Name, p.Value.Role ?? default, p.Value.IsActive ?? true)));

    private bool IsSameAsNow() => Conflict.Candidates.Any(c => AdmissionsRoster.Normalize(c.Value) == AdmissionsRoster.Normalize(NewName));
}

public sealed record PlacementSyncFilter(PlacementSyncGroup? Group, string Name);

/// <summary>
/// Phase 43D3 (approved Phase 43C design §9, §13): the review of conflicts, one at a time, each with every competing value. Used before the
/// first synchronization, where choices are kept until it is confirmed, and afterwards, where each is recorded at once. Closing or
/// "Review later" leaves a difference open; there is no choice for all of them together.
/// </summary>
public sealed partial class PlacementSyncReviewViewModel : ViewModelBase
{
    private readonly IPlacementSyncWorkflow? _workflow;
    private readonly string _folder;
    private List<PlacementSyncConflictViewModel> _all;

    /// <param name="workflow">Null in the first comparison: choices are only prepared.</param>
    public PlacementSyncReviewViewModel(IReadOnlyList<PlacementSyncConflict> conflicts, PlacementSyncLabels labels, IPlacementSyncWorkflow? workflow = null, string folder = "", IReadOnlyList<PlacementSyncPreparedDecision>? prepared = null, IReadOnlyList<PlacementSyncPlaceMerge>? samePlaces = null)
    {
        (_workflow, _folder) = (workflow, folder);
        _all = [.. Ordered(conflicts.Select(c => new PlacementSyncConflictViewModel(c, labels)))];
        foreach (var item in _all)
        {
            if (prepared?.FirstOrDefault(p => IsSame(p.Shown, item.Conflict)) is { } before)
            {
                Reselect(item, before.Decision);
            }
        }

        SameNamedPlaces = Duplicates(samePlaces ?? []);
        Filter = new PlacementSyncFilter(null, "All");
        ShowFiltered();
        Current = _all.FirstOrDefault(i => i.IsOpen) ?? _all.FirstOrDefault();
    }

    /// <summary>Raised when the user closes the review; open conflicts stay open.</summary>
    public event EventHandler? Closed;

    public bool IsPreview => _workflow is null;

    public string Title => IsPreview ? "Review conflicts before syncing" : "Review conflicts";

    public ObservableCollection<PlacementSyncConflictViewModel> Items { get; } = [];

    /// <summary>Only the kinds there are, and only when there is more than one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilters))]
    public partial IReadOnlyList<PlacementSyncFilter> Filters { get; private set; } = [];

    public bool HasFilters => Filters.Count > 2;

    [ObservableProperty]
    public partial PlacementSyncFilter Filter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(PositionText))]
    [NotifyCanExecuteChangedFor(nameof(UseSelectedCommand), nameof(ReviewLaterCommand), nameof(NextCommand), nameof(PreviousCommand))]
    public partial PlacementSyncConflictViewModel? Current { get; set; }

    public bool HasCurrent => Current is not null;

    public string PositionText => Current is null ? string.Empty : $"{Items.IndexOf(Current) + 1} of {Items.Count}";

    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseSelectedCommand))]
    public partial bool IsWorking { get; private set; }

    /// <summary>Locations with one name; both are kept.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSameNamedPlaces))]
    public partial string? SameNamedPlaces { get; private set; }

    public bool HasSameNamedPlaces => SameNamedPlaces is not null;

    public int OpenCount => _all.Count(i => i.IsOpen);

    public int SettledCount => _all.Count - OpenCount;

    public bool IsAllSettled => OpenCount == 0;

    public string ProgressText => _all.Count == 0 ? "Nothing needs review"
        : IsAllSettled ? (IsPreview ? $"A choice is made for all {_all.Count}" : $"All {_all.Count} are settled")
        : $"{PlacementSyncPresentation.Count(OpenCount, "conflict")} open · {SettledCount} {(IsPreview ? "chosen" : "settled")}";

    public string UseText => IsPreview ? "Use this choice" : "Save this choice";

    public string CloseText => IsPreview ? "Back to summary" : "Close";

    public string FooterText => IsPreview
        ? "Choices are saved when you confirm the synchronization. Anything left open can be reviewed later."
        : "Each choice is saved when you make it. Anything left open stays here, and every computer keeps its own value.";

    /// <summary>The choices made in the first comparison.</summary>
    public IReadOnlyList<PlacementSyncPreparedDecision> Prepared =>
        [.. _all.Where(i => i is { IsPrepared: true, Decision: not null }).Select(i => new PlacementSyncPreparedDecision(i.Conflict, i.Decision!))];

    internal Task PendingShown { get; private set; } = Task.CompletedTask;

    /// <summary>The same choices for the same thing, whatever their versions.</summary>
    internal static bool IsSame(PlacementSyncConflict one, PlacementSyncConflict other) =>
        one.Id == other.Id && one.Kind == other.Kind && one.Candidates.Select(c => (c.Key, c.Value)).SequenceEqual(other.Candidates.Select(c => (c.Key, c.Value)));

    partial void OnFilterChanged(PlacementSyncFilter value) => ShowFiltered();

    partial void OnCurrentChanged(PlacementSyncConflictViewModel? oldValue, PlacementSyncConflictViewModel? newValue)
    {
        oldValue?.PropertyChanged -= OnItemChanged;
        newValue?.PropertyChanged += OnItemChanged;
        if (newValue is { IsOpen: true } && _workflow is not null && !newValue.Conflict.IsShown)
        {
            PendingShown = _workflow.MarkShownAsync([(newValue.Conflict.Id, newValue.Conflict.Token)]);
        }
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlacementSyncConflictViewModel.Decision))
        {
            UseSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanUse() => !IsWorking && Current?.Decision is not null && (IsPreview || Current.IsOpen);

    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task UseSelectedAsync()
    {
        var item = Current!;
        Message = null;
        if (_workflow is null)
        {
            (item.IsPrepared, item.IsSettled, item.IsForLater) = (true, true, false);
            Moved(item);
            return;
        }

        IsWorking = true;
        try
        {
            var decision = item.Decision!;
            var result = await Task.Run(() => _workflow.DecideAsync(_folder, item.Conflict, decision));
            var isSaved = result.Status == PlacementSyncDecisionStatus.Decided && result.Pass?.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted;
            var isKnown = await RefreshAsync(item);
            Message = result.Status switch
            {
                PlacementSyncDecisionStatus.Decided when !isSaved => PlacementSyncPresentation.Problem(result.Pass!.Status).Text,
                PlacementSyncDecisionStatus.Decided when result.Pass!.Status == PlacementSyncStatus.Interrupted => "Your choice is saved. A file was in use, so the other computers get it with the next synchronization.",
                PlacementSyncDecisionStatus.Decided when result.Pass!.Held > 0 => "Your choice is saved. An entry on this computer that isn't saved yet was left alone; review it in Placement.",
                PlacementSyncDecisionStatus.Decided when decision.Kind == PlacementSyncDecisionKind.Deactivate => "That record is inactive now. The two still have the same name, so this stays open until one of them is renamed.",
                PlacementSyncDecisionStatus.Decided => null,
                PlacementSyncDecisionStatus.Stale => "The values changed since they were shown, so nothing was saved. Here are the current ones.",
                PlacementSyncDecisionStatus.NotFound => "This was already settled, here or on another computer.",
                PlacementSyncDecisionStatus.NotEligible => "Admissions One needs Supervisor & Above, and this entry has a name the roster doesn't allow there or whose eligibility is unresolved. Settle the roster conflict first, or choose another entry. Nothing was saved.",
                PlacementSyncDecisionStatus.Invalid => "That can't be saved here. Choose another value.",
                _ => PlacementSyncPresentation.Problem(result.Pass?.Status ?? PlacementSyncStatus.Busy) is var problem ? $"{problem.Title}. {problem.Text}" : null,
            };
            if (isKnown && decision.Kind != PlacementSyncDecisionKind.Deactivate && (isSaved || result.Status == PlacementSyncDecisionStatus.NotFound))
            {
                Moved(item);
            }
        }
        catch (Exception)
        {
            // Phase 43D4A: whether it was saved can't be known here; the list is read again when the review is opened again.
            Message = $"{PlacementSyncPresentation.UnexpectedProblem.Title}. Close the review and open it again to see whether your choice was saved.";
        }
        finally
        {
            IsWorking = false;
        }
    }

    private bool CanLeave() => Current?.CanChoose == true;

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void ReviewLater()
    {
        var item = Current!;
        if (item.IsPrepared)
        {
            (item.IsPrepared, item.IsSettled) = (false, false);
        }

        item.IsForLater = item.IsOpen;
        Message = null;
        Moved(item);
    }

    [RelayCommand(CanExecute = nameof(HasNext))]
    private void Next() => Current = Items[Items.IndexOf(Current!) + 1];

    private bool HasNext() => Current is not null && Items.IndexOf(Current) < Items.Count - 1;

    [RelayCommand(CanExecute = nameof(HasPrevious))]
    private void Previous() => Current = Items[Items.IndexOf(Current!) - 1];

    private bool HasPrevious() => Current is not null && Items.IndexOf(Current) > 0;

    [RelayCommand]
    private void Close() => Closed?.Invoke(this, EventArgs.Empty);

    /// <summary>To the next one that is still untouched, then to one kept for later; otherwise stays.</summary>
    private void Moved(PlacementSyncConflictViewModel from)
    {
        var start = Items.IndexOf(from);
        var after = Items.Skip(start + 1).Concat(Items.Take(Math.Max(start, 0))).Where(i => i.IsOpen).ToArray();
        Current = after.FirstOrDefault(i => !i.IsForLater) ?? (from.IsForLater ? Items.ElementAtOrDefault(start + 1) : after.FirstOrDefault()) ?? from;
        RefreshCounts();
    }

    /// <summary>Takes in the conflicts as they are now: a decision can settle one, change one or lead to a new one.</summary>
    private async Task<bool> RefreshAsync(PlacementSyncConflictViewModel item)
    {
        if (await Task.Run(() => _workflow!.GetReviewAsync()) is not { } review)
        {
            return false;
        }

        var now = review.Conflicts.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var known = new List<PlacementSyncConflictViewModel>();
        foreach (var old in _all)
        {
            if (!now.Remove(old.Conflict.Id, out var conflict))
            {
                (old.IsSettled, old.IsForLater) = (true, false);
                known.Add(old);
            }
            else if (conflict.Token == old.Conflict.Token && old.IsOpen && conflict.Kind != PlacementSyncConflictKind.SameName) // its details are in the labels
            {
                known.Add(old);
            }
            else
            {
                known.Add(new PlacementSyncConflictViewModel(conflict, review.Labels) { IsForLater = old.IsForLater });
            }
        }

        var added = now.Values.Select(c => new PlacementSyncConflictViewModel(c, review.Labels)).ToArray();
        if (added.Length > 0 || !known.SequenceEqual(_all))
        {
            var id = Current?.Conflict.Id ?? item.Conflict.Id;
            _all = [.. Ordered(known.Concat(added))];
            ShowFiltered();
            Current = _all.FirstOrDefault(i => i.Conflict.Id == id) ?? _all.FirstOrDefault();
        }

        SameNamedPlaces = Duplicates(review.SamePlaces);
        RefreshCounts();
        return true;
    }

    private void ShowFiltered()
    {
        var groups = _all.Select(i => i.Text.Group).Distinct().Order().ToArray();
        Filters = [new PlacementSyncFilter(null, "All"), .. groups.Select(g => new PlacementSyncFilter(g, PlacementSyncPresentation.GroupName(g)))];
        var current = Current;
        Items.Clear();
        foreach (var item in _all.Where(i => Filter.Group is null || i.Text.Group == Filter.Group))
        {
            Items.Add(item);
        }

        Current = current is not null && Items.Contains(current) ? current : Items.FirstOrDefault(i => i.IsOpen) ?? Items.FirstOrDefault();
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        foreach (var name in new[] { nameof(OpenCount), nameof(SettledCount), nameof(IsAllSettled), nameof(ProgressText), nameof(PositionText), nameof(Prepared) })
        {
            OnPropertyChanged(name);
        }

        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        UseSelectedCommand.NotifyCanExecuteChanged();
        ReviewLaterCommand.NotifyCanExecuteChanged();
    }

    private static void Reselect(PlacementSyncConflictViewModel item, PlacementSyncDecision decision)
    {
        if (item.Choices.FirstOrDefault(c => c.Choice.Decision == decision || (decision.Kind == PlacementSyncDecisionKind.Rename && c.Choice.Person == decision.Person)) is { } choice)
        {
            choice.IsSelected = true;
            item.NewName = decision.Kind == PlacementSyncDecisionKind.Rename ? decision.Value : string.Empty;
            (item.IsPrepared, item.IsSettled) = (true, true);
        }
    }

    /// <summary>Dates first, in order; then roster, locations and rules.</summary>
    private static IEnumerable<PlacementSyncConflictViewModel> Ordered(IEnumerable<PlacementSyncConflictViewModel> items) =>
        items.OrderBy(i => i.Text.Group).ThenBy(i => i.Text.Group == PlacementSyncGroup.Assignments ? i.Conflict.Id[..14] : string.Empty, StringComparer.Ordinal)
            .ThenBy(i => i.Text.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Conflict.Id.EndsWith("/open", StringComparison.Ordinal) ? 0 : 1).ThenBy(i => i.Conflict.Id, StringComparer.Ordinal);

    internal static string? Duplicates(IReadOnlyList<PlacementSyncPlaceMerge> samePlaces)
    {
        var names = samePlaces.Select(p => p.One.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
        return names.Length == 0 ? null : $"Different locations with the same name: {string.Join(", ", names)}. They are kept separate, each with its own history. Whether they are one location is decided on the page before this one; to tell them apart instead, rename one in Placement, under Edit locations.";
    }
}
