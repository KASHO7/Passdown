using System.Collections.ObjectModel;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40D (owner-approved 2026-12-11): Settings → Admissions Roster. Two groups (Supervisor &amp; Above, Team Leads),
/// search, add, add several at once (with a preview), rename, move between groups, deactivate and reactivate. Saved on
/// this computer only through the shared <see cref="AdmissionsRosterState"/>; a change that can't be saved is not applied.
/// Placement history is never touched by anything here.
/// </summary>
public sealed partial class AdmissionsRosterSettingsViewModel : ViewModelBase
{
    public const string SaveFailedMessage = "That change couldn't be saved on this computer, so nothing was changed.";
    public const string UnreadableMessage = "The roster file on this computer couldn't be read, so the roster can't be changed here. Placements are not affected.";

    private readonly AdmissionsRosterState _state;

    public AdmissionsRosterSettingsViewModel(AdmissionsRosterState state)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _state.Changed += (_, _) => Rebuild();
        PendingLoad = LoadAsync();
    }

    public Task PendingLoad { get; }

    /// <summary>Completes when the most recent change has been saved (tests).</summary>
    internal Task PendingSave { get; private set; } = Task.CompletedTask;

    public ObservableCollection<AdmissionsRosterMemberViewModel> Supervisors { get; } = [];

    public ObservableCollection<AdmissionsRosterMemberViewModel> TeamLeads { get; } = [];

    [ObservableProperty]
    public partial string SupervisorsHeader { get; private set; } = "Supervisor & Above";

    [ObservableProperty]
    public partial string TeamLeadsHeader { get; private set; } = "Team Leads";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoSupervisorsShown), nameof(HasNoTeamLeadsShown))]
    public partial string SummaryText { get; private set; } = "No one on the roster yet.";

    public bool HasNoSupervisorsShown => Supervisors.Count == 0;

    public bool HasNoTeamLeadsShown => TeamLeads.Count == 0;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial bool CanEdit { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    // ----- Add one -----

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewTeamLead))]
    public partial bool IsNewSupervisor { get; set; }

    public bool IsNewTeamLead
    {
        get => !IsNewSupervisor;
        set => IsNewSupervisor = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddError))]
    public partial string? AddError { get; private set; }

    public bool HasAddError => !string.IsNullOrEmpty(AddError);

    // ----- Add several -----

    [ObservableProperty]
    public partial bool IsBulkOpen { get; private set; }

    [ObservableProperty]
    public partial string BulkText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBulkTeamLead))]
    public partial bool IsBulkSupervisor { get; set; }

    public bool IsBulkTeamLead
    {
        get => !IsBulkSupervisor;
        set => IsBulkSupervisor = !value;
    }

    public ObservableCollection<AdmissionsRosterBulkLineViewModel> BulkLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBulkSummary))]
    public partial string? BulkSummary { get; private set; }

    public bool HasBulkSummary => !string.IsNullOrEmpty(BulkSummary);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveBulkCommand))]
    public partial int BulkAddCount { get; private set; }

    [ObservableProperty]
    public partial string SaveBulkText { get; private set; } = "Add to roster";

    private IReadOnlyList<AdmissionsRosterBulkLine> _bulkPreview = [];

    /// <summary>True while a name was typed here and not added or renamed yet, or its save is still running.</summary>
    internal bool HasUnsavedNames => !PendingSave.IsCompleted || !string.IsNullOrWhiteSpace(NewName) || !string.IsNullOrWhiteSpace(BulkText) || Renames().Any();

    /// <summary>Tells one set of typed names from another (closing asks once per text).</summary>
    internal string? UnsavedKey => HasUnsavedNames ? string.Join('\n', [NewName, BulkText, .. Renames().Select(r => $"{r.Id}|{r.EditName}")]) : null;

    /// <summary>Closing the app found names here that are not saved: says so, and what closing again does.</summary>
    internal void ShowCloseBlocked(string closingAgain)
    {
        SetMessage("You typed a roster name that is not saved yet. Add or rename it, or clear or cancel it. " + closingAgain, isError: true);
        _isCloseWarning = true;
    }

    private bool _isCloseWarning;

    /// <summary>The close warning goes as soon as no typed name is left: it would announce a loss that can't happen.</summary>
    internal void OnTypedNamesChanged()
    {
        if (_isCloseWarning && string.IsNullOrWhiteSpace(NewName) && string.IsNullOrWhiteSpace(BulkText) && !Renames().Any())
        {
            Message = null;
            MessageIsError = false;
            _isCloseWarning = false;
        }
    }

    partial void OnNewNameChanged(string value) => OnTypedNamesChanged();

    private IEnumerable<AdmissionsRosterMemberViewModel> Renames() => Supervisors.Concat(TeamLeads).Where(r => r.HasTypedName);

    private async Task LoadAsync()
    {
        await _state.EnsureLoadedAsync().ConfigureAwait(true);
        Rebuild();
    }

    partial void OnSearchTextChanged(string value) => Rebuild();

    partial void OnShowInactiveChanged(bool value) => Rebuild();

    partial void OnBulkTextChanged(string value)
    {
        ClearBulkPreview();
        OnTypedNamesChanged();
    }

    partial void OnIsBulkSupervisorChanged(bool value) => UpdateBulkSummary();

    /// <summary>Rebuilds both lists from the current roster, the search and Show inactive.</summary>
    private void Rebuild()
    {
        var roster = _state.Current;
        CanEdit = _state.IsReadable;
        if (!_state.IsReadable)
        {
            SetMessage(UnreadableMessage, isError: true);
        }

        var query = AdmissionsRoster.Clean(SearchText);
        // A name being typed for someone survives a change of the search or of somebody else.
        var typed = Renames().ToDictionary(r => r.Id, r => r.EditName);
        var shown = roster.Members
            .Where(m => typed.ContainsKey(m.Id) || ((ShowInactive || m.IsActive)
                && (query.Length == 0 || m.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase))))
            .ToArray();
        Fill(Supervisors, shown.Where(m => m.IsSupervisor), typed);
        Fill(TeamLeads, shown.Where(m => !m.IsSupervisor), typed);

        var supervisors = roster.Members.Count(m => m.IsActive && m.IsSupervisor);
        var teamLeads = roster.Members.Count(m => m.IsActive && !m.IsSupervisor);
        var inactive = roster.Members.Count(m => !m.IsActive);
        SupervisorsHeader = $"Supervisor & Above ({supervisors})";
        TeamLeadsHeader = $"Team Leads ({teamLeads})";
        SummaryText = roster.Members.Count == 0
            ? "No one on the roster yet."
            : $"{supervisors} Supervisor & Above · {teamLeads} Team Leads" + (inactive > 0 ? $" · {inactive} inactive" : string.Empty);
        OnPropertyChanged(nameof(HasNoSupervisorsShown));
        OnPropertyChanged(nameof(HasNoTeamLeadsShown));
    }

    private void Fill(ObservableCollection<AdmissionsRosterMemberViewModel> target, IEnumerable<AdmissionsRosterMember> members, Dictionary<string, string> typed)
    {
        target.Clear();
        foreach (var member in members)
        {
            var row = new AdmissionsRosterMemberViewModel(member, this);
            if (typed.TryGetValue(member.Id, out var name) && !string.Equals(AdmissionsRoster.Clean(name), member.DisplayName, StringComparison.Ordinal))
            {
                row.ContinueRename(name);
            }

            target.Add(row);
        }
    }

    [RelayCommand]
    private Task AddAsync()
    {
        var roster = _state.Current;
        if (roster.NameProblem(NewName) is { } problem)
        {
            AddError = problem;
            return Task.CompletedTask;
        }

        AddError = null;
        var name = AdmissionsRoster.Clean(NewName);
        var group = IsNewSupervisor ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead;
        return ApplyAsync(roster.Add(name, group), $"Added {name} to {AdmissionsRoster.GroupName(group)}.", () => NewName = string.Empty);
    }

    [RelayCommand]
    private void OpenBulk()
    {
        IsBulkOpen = true;
        IsBulkSupervisor = IsNewSupervisor;
        ClearBulkPreview();
    }

    [RelayCommand]
    private void CancelBulk()
    {
        IsBulkOpen = false;
        BulkText = string.Empty;
        ClearBulkPreview();
    }

    [RelayCommand]
    private void PreviewBulk()
    {
        _bulkPreview = _state.Current.PreviewBulk(BulkText);
        BulkLines.Clear();
        foreach (var line in _bulkPreview)
        {
            BulkLines.Add(new AdmissionsRosterBulkLineViewModel(line));
        }

        UpdateBulkSummary();
    }

    [RelayCommand(CanExecute = nameof(CanSaveBulk))]
    private Task SaveBulkAsync()
    {
        var group = IsBulkSupervisor ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead;
        var count = BulkAddCount;
        var updated = _state.Current.AddBulk(_bulkPreview, group);
        return ApplyAsync(updated, $"Added {People(count)} to {AdmissionsRoster.GroupName(group)}.", () =>
        {
            IsBulkOpen = false;
            BulkText = string.Empty;
            ClearBulkPreview();
        });
    }

    private bool CanSaveBulk() => BulkAddCount > 0;

    private void ClearBulkPreview()
    {
        _bulkPreview = [];
        BulkLines.Clear();
        UpdateBulkSummary();
    }

    private void UpdateBulkSummary()
    {
        if (_bulkPreview.Count == 0)
        {
            BulkSummary = null;
            BulkAddCount = 0;
            SaveBulkText = "Add to roster";
            return;
        }

        var count = _bulkPreview.Count(l => l.WillBeAdded);
        var parts = new List<string> { $"{count} new" };
        void Part(AdmissionsRosterBulkStatus status, string one, string many)
        {
            var n = _bulkPreview.Count(l => l.Status == status);
            if (n > 0)
            {
                parts.Add($"{n} {(n == 1 ? one : many)}");
            }
        }

        Part(AdmissionsRosterBulkStatus.AlreadyOnRoster, "already on the roster", "already on the roster");
        Part(AdmissionsRosterBulkStatus.RepeatedInList, "listed twice", "listed twice");
        Part(AdmissionsRosterBulkStatus.PossibleDuplicate, "possible duplicate", "possible duplicates");
        Part(AdmissionsRosterBulkStatus.NeedsAttention, "needs attention", "need attention");
        BulkSummary = string.Join(" · ", parts) + (count < _bulkPreview.Count ? ". Only the new names are added." : ".");
        BulkAddCount = count;
        var group = IsBulkSupervisor ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead;
        SaveBulkText = count == 0 ? "Nothing to add" : $"Add {People(count)} to {AdmissionsRoster.GroupName(group)}";
    }

    private static string People(int count) => count == 1 ? "1 person" : $"{count} people";

    // ----- Member actions (called by the rows) -----

    internal Task RenameAsync(AdmissionsRosterMemberViewModel row, string name)
    {
        var roster = _state.Current;
        if (roster.NameProblem(name, row.Id) is { } problem)
        {
            row.EditError = problem;
            return Task.CompletedTask;
        }

        var clean = AdmissionsRoster.Clean(name);
        return ApplyAsync(roster.Rename(row.Id, clean), $"Renamed to {clean}. Past placements keep the name they were saved with.");
    }

    internal Task MoveAsync(AdmissionsRosterMemberViewModel row)
    {
        var group = row.IsSupervisor ? AdmissionsRosterGroup.TeamLead : AdmissionsRosterGroup.SupervisorAndAbove;
        return ApplyAsync(_state.Current.Move(row.Id, group), $"Moved {row.Name} to {AdmissionsRoster.GroupName(group)}.");
    }

    internal Task SetActiveAsync(AdmissionsRosterMemberViewModel row, bool isActive) =>
        ApplyAsync(
            _state.Current.SetActive(row.Id, isActive),
            isActive ? $"{row.Name} is active again." : $"{row.Name} is inactive: no longer suggested for new placements. Past placements are kept.");

    private Task ApplyAsync(AdmissionsRoster updated, string done, Action? onSaved = null)
    {
        PendingSave = ApplyCoreAsync(updated, done, onSaved);
        return PendingSave;
    }

    private async Task ApplyCoreAsync(AdmissionsRoster updated, string done, Action? onSaved)
    {
        if (!CanEdit)
        {
            SetMessage(UnreadableMessage, isError: true);
            return;
        }

        if (await _state.SaveAsync(updated).ConfigureAwait(true))
        {
            onSaved?.Invoke();
            SetMessage(done, isError: false);
        }
        else
        {
            SetMessage(_state.IsReadable ? SaveFailedMessage : UnreadableMessage, isError: true);
        }
    }

    private void SetMessage(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
        _isCloseWarning = false;
    }
}

/// <summary>One person in a roster group, with their actions.</summary>
public sealed partial class AdmissionsRosterMemberViewModel : ObservableObject
{
    private readonly AdmissionsRosterSettingsViewModel _owner;

    public AdmissionsRosterMemberViewModel(AdmissionsRosterMember member, AdmissionsRosterSettingsViewModel owner)
    {
        Id = member.Id;
        Name = member.DisplayName;
        IsSupervisor = member.IsSupervisor;
        IsActive = member.IsActive;
        _owner = owner;
        EditName = member.DisplayName;
    }

    public string Id { get; }

    public string Name { get; }

    public bool IsSupervisor { get; }

    public bool IsActive { get; }

    public bool IsInactive => !IsActive;

    public string MoveText => IsSupervisor ? "Move to Team Leads" : "Promote to Supervisor & Above";

    public string ActiveText => IsActive ? "Deactivate" : "Reactivate";

    public string AutomationName =>
        $"{Name}, {(IsSupervisor ? "Supervisor & Above" : "Team Lead")}{(IsActive ? string.Empty : ", inactive")}";

    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    [ObservableProperty]
    public partial string EditName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditError))]
    public partial string? EditError { get; set; }

    public bool HasEditError => !string.IsNullOrEmpty(EditError);

    /// <summary>A name was typed for this person and not saved.</summary>
    internal bool HasTypedName => IsEditing && !string.Equals(AdmissionsRoster.Clean(EditName), Name, StringComparison.Ordinal);

    partial void OnEditNameChanged(string value)
    {
        if (IsEditing)
        {
            _owner.OnTypedNamesChanged();
        }
    }

    partial void OnIsEditingChanged(bool value)
    {
        if (!value)
        {
            _owner.OnTypedNamesChanged();
        }
    }

    internal void ContinueRename(string name)
    {
        EditName = name;
        IsEditing = true;
    }

    [RelayCommand]
    private void StartRename()
    {
        EditName = Name;
        EditError = null;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsEditing = false;
        EditError = null;
    }

    [RelayCommand]
    private Task SaveRenameAsync() => _owner.RenameAsync(this, EditName);

    [RelayCommand]
    private Task MoveAsync() => _owner.MoveAsync(this);

    [RelayCommand]
    private Task ToggleActiveAsync() => _owner.SetActiveAsync(this, !IsActive);
}

/// <summary>One pasted line in the Add several preview.</summary>
public sealed class AdmissionsRosterBulkLineViewModel(AdmissionsRosterBulkLine line)
{
    public string Name { get; } = line.Name;

    public string Note { get; } = line.Note;

    public bool WillBeAdded { get; } = line.WillBeAdded;

    public bool NeedsLook { get; } = !line.WillBeAdded;

    public string AutomationName { get; } = $"{line.Name}: {line.Note}";
}
