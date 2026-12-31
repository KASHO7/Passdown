using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Ert;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 36C: the compact Early Ride Time editor panel of the Associate workspace (Phase 17D §3 — one panel with the
/// Monthly Default and Date Override sections, opened by Edit Attractions), extracted unchanged from
/// <see cref="AssociateViewModel"/> (docs/phase36c-ert-editor-maintainability.md).
/// </summary>
/// <remarks>
/// <para>
/// The editor owns only its own panel state: the open flag, the editable monthly/override fields, their save errors, the
/// content hashes its conditional saves are based on (Phase 18B REL-004) and the values captured when the panel was last
/// filled (its "clean" baseline). It persists through <see cref="IErtConfigurationService"/> only — Early Ride Time is not
/// part of the Passdown draft (Phase 17B), so nothing here reads, writes or autosaves the draft.
/// </para>
/// <para>
/// The panel belongs to one date, <see cref="TargetDate"/>: the date its values were read for. Its labels name that date, and
/// Save and Remove always write that date (or its month), whatever date is selected by then. A panel is opened only for the
/// workspace's selected date, read through the parent-supplied <c>currentDate</c> callback, and it closes with its date: the
/// parent closes it when another date's workspace is shown or fails to load, and a save that finishes after a date switch
/// neither refreshes the workspace nor reopens the panel. After a successful save the parent's <c>refreshWorkspaceAsync</c>
/// shows the selected date's new effective Early Ride Time; it leaves the panel open and the Passdown's own fields, unsaved
/// edits included, untouched.
/// </para>
/// </remarks>
public partial class EarlyRideTimeEditorViewModel : ObservableObject
{
    internal const string ErtSyncConflictMessage =
        "Early Ride Time was changed on another device while this editor was open. Your values are saved on this computer and the other version is kept too — choose which to keep under Personal Sync conflicts.";

    private readonly IErtConfigurationService _ertConfigurationService;
    private readonly Func<DateOnly> _currentDate;
    private readonly Func<DateOnly, Task> _refreshWorkspaceAsync;
    private readonly Action<string> _reportSyncConflict;
    private readonly ILogger? _logger;
    private readonly Action? _unsavedTextGone;

    // Phase 18B REL-004: the content hash of each persisted record this editor last loaded or saved — the expected base
    // of its next save, so a version Personal Sync changed underneath the editor is never silently overwritten.
    private string? _monthlyErtBaseHash;
    private string? _overrideBaseHash;
    private ErtEditorFields? _ertEditorLoadedFields;
    private bool _monthlySaveFailed;
    private bool _overrideSaveFailed;

    /// <summary>The panel's editable values, captured when it was (re)loaded — a panel whose current values still equal these is "clean" and may be reloaded after a sync change.</summary>
    private sealed record ErtEditorFields(bool MonthlyNoErt, string? MonthlyRides, string? MonthlyNote, bool UseOverride, bool OverrideNoErt, string? OverrideRides, string? OverrideReason);

    /// <param name="ertConfigurationService">The one ERT application service (monthly defaults and date overrides).</param>
    /// <param name="currentDate">The workspace's selected operating date, read at the moment each action starts and after each await.</param>
    /// <param name="refreshWorkspaceAsync">Shows a date's new effective Early Ride Time after a save (the parent ignores a superseded date).</param>
    /// <param name="reportSyncConflict">Shows a Personal Sync conflict message in the workspace.</param>
    /// <param name="unsavedTextGone">Optional; called when a save or Close may have left the panel without unsaved text, so what waited for it can go on.</param>
    /// <param name="logger">Optional; logs save failures with the date only, never the ride text.</param>
    public EarlyRideTimeEditorViewModel(
        IErtConfigurationService ertConfigurationService,
        Func<DateOnly> currentDate,
        Func<DateOnly, Task> refreshWorkspaceAsync,
        Action<string> reportSyncConflict,
        ILogger? logger = null,
        Action? unsavedTextGone = null)
    {
        ArgumentNullException.ThrowIfNull(ertConfigurationService);
        ArgumentNullException.ThrowIfNull(currentDate);
        ArgumentNullException.ThrowIfNull(refreshWorkspaceAsync);
        ArgumentNullException.ThrowIfNull(reportSyncConflict);

        _ertConfigurationService = ertConfigurationService;
        _currentDate = currentDate;
        _refreshWorkspaceAsync = refreshWorkspaceAsync;
        _reportSyncConflict = reportSyncConflict;
        _logger = logger;
        _unsavedTextGone = unsavedTextGone;
        Unsaved = new UnsavedEditor(DescribeUnsaved, SaveUnsavedAsync, CloseEditor, Continue: entry => Continued?.Invoke(this, entry.Text));
    }

    /// <summary>Asks before changed values are given up; set by the shell. Without one, closing gives them up.</summary>
    internal UnsavedQuestionViewModel? Question { get; set; }

    internal UnsavedEditor Unsaved { get; }

    /// <summary>The user goes on with this text after the question: the view puts the focus there.</summary>
    internal event EventHandler<string>? Continued;

    private UnsavedEntry? DescribeUnsaved()
    {
        if (!IsDirty)
        {
            return null;
        }

        var (now, before) = (CurrentErtEditorFields(), _ertEditorLoadedFields!);
        string?[] typed =
        [
            now.MonthlyRides == before.MonthlyRides ? null : now.MonthlyRides, now.MonthlyNote == before.MonthlyNote ? null : now.MonthlyNote,
            now.OverrideRides == before.OverrideRides ? null : now.OverrideRides, now.OverrideReason == before.OverrideReason ? null : now.OverrideReason,
        ];
        return new UnsavedEntry(
            "Early Ride Time",
            typed.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? "Changed",
            IsOverrideChanged && !now.UseOverride && !before.UseOverride
                ? $"\u201C{UseOverrideForDateLabel}\u201D is not ticked, so this can't be saved. Tick it, or leave without it."
                : null);
    }

    private bool IsMonthlyChanged => _ertEditorLoadedFields is { } before && CurrentErtEditorFields() is var now
        && (now.MonthlyNoErt, now.MonthlyRides, now.MonthlyNote) != (before.MonthlyNoErt, before.MonthlyRides, before.MonthlyNote);

    private bool IsOverrideChanged => _ertEditorLoadedFields is { } before && CurrentErtEditorFields() is var now
        && (now.UseOverride, now.OverrideNoErt, now.OverrideRides, now.OverrideReason) != (before.UseOverride, before.OverrideNoErt, before.OverrideRides, before.OverrideReason);

    /// <summary>What the panel's own buttons do, for the sections that were changed. False when anything is still not stored; its message is then in the panel.</summary>
    private async Task<bool> SaveUnsavedAsync()
    {
        foreach (var running in new[] { SaveMonthlyErtCommand.ExecutionTask, SaveOverrideCommand.ExecutionTask, RemoveOverrideCommand.ExecutionTask })
        {
            await (running ?? Task.CompletedTask).ConfigureAwait(true);
        }

        if (IsMonthlyChanged)
        {
            await SaveMonthlyErtCommand.ExecuteAsync(null).ConfigureAwait(true);
        }

        if (IsOverrideChanged)
        {
            await (ErtUseOverrideForDate ? SaveOverrideCommand : RemoveOverrideCommand).ExecuteAsync(null).ConfigureAwait(true);
        }

        return !IsDirty;
    }

    /// <summary>
    /// Whether the single compact Early Ride Time editor panel is open (Phase 17D §3 — replaces the Phase 17B pair of
    /// independent "Configure Monthly ERT"/"Override for this date" panels with one panel that shows the Monthly Default and
    /// Date Override sections together, opened by one compact [Edit] action). No routine ERT start time is collected
    /// anywhere in this editor (spec §1/§2/§3) — associates already know Early Ride happens 30 minutes before park open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsErtEditorOpen { get; set; }

    /// <summary>The date whose values the panel holds, and the only date (or month) its actions change; null until it is first opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetMonthLabel))]
    [NotifyPropertyChangedFor(nameof(UseOverrideForDateLabel))]
    public partial DateOnly? TargetDate { get; private set; }

    /// <summary>"September 2026" — the month Save Monthly changes.</summary>
    public string TargetMonthLabel => (TargetDate ?? _currentDate()).ToString("MMMM yyyy", PresentationCulture.UnitedStates);

    /// <summary>"Use override for Sep 19" — the date Save Override and Remove Override change (Phase 18B: formatted here in en-US, not by the machine culture).</summary>
    public string UseOverrideForDateLabel => $"Use override for {(TargetDate ?? _currentDate()).ToString("MMM d", PresentationCulture.UnitedStates)}";

    [ObservableProperty]
    public partial string? MonthlyErtRidesText { get; set; }

    /// <summary>"No ERT this month" (spec Part 7/11) — when checked, the rides field is ignored by <see cref="SaveMonthlyErtAsync"/> regardless of what it still shows, matching <see cref="ErtConfigurationService"/>'s own server-side normalization.</summary>
    [ObservableProperty]
    public partial bool MonthlyErtNoErt { get; set; }

    [ObservableProperty]
    public partial string? MonthlyErtNoteText { get; set; }

    /// <summary>Set only by an explicit Save Monthly attempt — never updated by simply typing, since Monthly ERT saves only on the explicit button press (spec Part 7).</summary>
    [ObservableProperty]
    public partial string? MonthlyErtSaveError { get; set; }

    /// <summary>"[ ] Use override for {date}" (Phase 17D §3) — reveals/enables the override rides/reason fields when checked; pre-checked on open only when a date override already exists.</summary>
    [ObservableProperty]
    public partial bool ErtUseOverrideForDate { get; set; }

    [ObservableProperty]
    public partial string? OverrideRidesText { get; set; }

    [ObservableProperty]
    public partial bool OverrideNoErt { get; set; }

    [ObservableProperty]
    public partial string? OverrideReasonText { get; set; }

    [ObservableProperty]
    public partial string? OverrideSaveError { get; set; }

    /// <summary>True while the panel is open with values that differ from what it last loaded or saved (unsaved edits the workspace must not replace).</summary>
    internal bool IsDirty =>
        IsErtEditorOpen && _ertEditorLoadedFields is { } loaded && loaded != CurrentErtEditorFields();

    /// <summary>True while the open panel holds values whose last save failed: changing the date or closing the app must not drop them silently.</summary>
    internal bool HoldsRefusedText => IsDirty && (_monthlySaveFailed || _overrideSaveFailed);

    /// <summary>What is typed here and not saved, to tell one text from another (closing asks once per text).</summary>
    internal object? UnsavedText => IsDirty ? (TargetDate, CurrentErtEditorFields()) : null;

    /// <summary>
    /// Every workspace replacement closes the panel and clears its save errors (the effective-ERT display reads the
    /// workspace; the panel re-fills itself on demand). The editable values are left as they are.
    /// </summary>
    internal void CloseForWorkspaceReplacement()
    {
        IsErtEditorOpen = false;
        MonthlyErtSaveError = null;
        OverrideSaveError = null;
    }

    [RelayCommand]
    private async Task OpenErtEditorAsync()
    {
        var date = _currentDate();
        MonthlyErtSaveError = null;
        OverrideSaveError = null;

        if (await LoadErtEditorFieldsAsync(date).ConfigureAwait(true))
        {
            IsErtEditorOpen = true;
        }
    }

    /// <summary>Fills the Early Ride Time panel from the persisted records and records their hashes as the base of the panel's next saves (Phase 18B REL-004). Returns false when superseded by a date switch, or by typing in the open panel, during the reads.</summary>
    internal async Task<bool> LoadErtEditorFieldsAsync(DateOnly date)
    {
        var fieldsBefore = CurrentErtEditorFields();
        var existingMonthly = await _ertConfigurationService.GetMonthlyAsync(date.Year, date.Month).ConfigureAwait(true);
        var existingOverride = await _ertConfigurationService.GetOverrideAsync(date).ConfigureAwait(true);
        if (date != _currentDate() || (IsErtEditorOpen && fieldsBefore != CurrentErtEditorFields()))
        {
            return false;
        }

        TargetDate = date;

        MonthlyErtNoErt = existingMonthly?.State == ErtConfigurationState.NoErt;
        MonthlyErtRidesText = existingMonthly is null ? null : string.Join(Environment.NewLine, existingMonthly.Rides);
        MonthlyErtNoteText = existingMonthly?.Note;

        ErtUseOverrideForDate = existingOverride is not null;
        OverrideNoErt = existingOverride?.State == ErtConfigurationState.NoErt;
        OverrideRidesText = existingOverride is null ? null : string.Join(Environment.NewLine, existingOverride.Rides);
        OverrideReasonText = existingOverride?.Reason;

        _monthlyErtBaseHash = IErtConfigurationService.ContentHashOf(existingMonthly);
        _overrideBaseHash = IErtConfigurationService.ContentHashOf(existingOverride);
        _ertEditorLoadedFields = CurrentErtEditorFields();
        _monthlySaveFailed = _overrideSaveFailed = false;
        return true;
    }

    [RelayCommand]
    private void CancelErtEditor()
    {
        if (Question is null)
        {
            CloseEditor();
        }
        else
        {
            _ = Question.LeaveAsync(CloseEditor, Unsaved);
        }
    }

    private void CloseEditor()
    {
        IsErtEditorOpen = false;
        MonthlyErtSaveError = null;
        OverrideSaveError = null;
        _unsavedTextGone?.Invoke();
    }

    /// <summary>
    /// Validates and saves the Monthly Default section (spec Part 7/33) — only ever runs on this explicit "Save Monthly"
    /// action, never implicitly from typing. No start time is collected or sent (Phase 17D §1). On success, reloads the
    /// workspace so the effective Early Ride Time display and every other resolver-driven display refreshes together
    /// (spec Part 4's "one authoritative resolver").
    /// </summary>
    [RelayCommand]
    private async Task SaveMonthlyErtAsync()
    {
        var date = TargetDate ?? _currentDate();
        var saved = CurrentErtEditorFields();
        var (state, rides) = BuildErtDraftFields(MonthlyErtNoErt, MonthlyErtRidesText);

        MonthlyErtSaveError = null;
        try
        {
            var result = await _ertConfigurationService.SaveMonthlyFromEditorAsync(
                new MonthlyErtDraft(date.Year, date.Month, state, StartTime: null, rides, EditorText.NullIfBlank(MonthlyErtNoteText)), _monthlyErtBaseHash).ConfigureAwait(true);
            if (HoldsValuesOf(date))
            {
                _monthlyErtBaseHash = result.ContentHash;
            }

            if (result.ConflictDetected)
            {
                _reportSyncConflict(ErtSyncConflictMessage);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to save monthly Early Ride Time for {Year}-{Month}.", date.Year, date.Month);
            MonthlyErtSaveError = SaveErrorFor(ex, date, "Could not save. Try again.");
            _monthlySaveFailed |= HoldsValuesOf(date);
            return;
        }

        _monthlySaveFailed &= !HoldsValuesOf(date);
        if (TargetDate is { } other && other != date && (other.Year, other.Month) == (date.Year, date.Month) && !IsDirty)
        {
            await LoadErtEditorFieldsAsync(other).ConfigureAwait(true); // opened for another day of this month before the save was stored.
        }

        await ShowSavedAsync(date, loaded => loaded with { MonthlyNoErt = saved.MonthlyNoErt, MonthlyRides = saved.MonthlyRides, MonthlyNote = saved.MonthlyNote }).ConfigureAwait(true);
    }

    /// <summary>Validates and saves the Date Override section (spec Part 8/9/33) — mirrors <see cref="SaveMonthlyErtAsync"/>, scoped to the selected date instead of its month. No start time is collected or sent (Phase 17D §1).</summary>
    [RelayCommand]
    private async Task SaveOverrideAsync()
    {
        var date = TargetDate ?? _currentDate();
        var saved = CurrentErtEditorFields();
        var (state, rides) = BuildErtDraftFields(OverrideNoErt, OverrideRidesText);

        OverrideSaveError = null;
        try
        {
            var result = await _ertConfigurationService.SaveOverrideFromEditorAsync(
                new ErtDateOverrideDraft(date, state, StartTime: null, rides, EditorText.NullIfBlank(OverrideReasonText)), _overrideBaseHash).ConfigureAwait(true);
            if (HoldsValuesOf(date))
            {
                _overrideBaseHash = result.ContentHash;
            }

            if (result.ConflictDetected)
            {
                _reportSyncConflict(ErtSyncConflictMessage);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to save Early Ride Time override for {OperatingDate}.", date);
            OverrideSaveError = SaveErrorFor(ex, date, "Could not save. Try again.");
            _overrideSaveFailed |= HoldsValuesOf(date);
            return;
        }

        _overrideSaveFailed &= !HoldsValuesOf(date);

        if (HoldsValuesOf(date))
        {
            ErtUseOverrideForDate = true;
        }

        await ShowSavedAsync(date, loaded => loaded with { UseOverride = true, OverrideNoErt = saved.OverrideNoErt, OverrideRides = saved.OverrideRides, OverrideReason = saved.OverrideReason }).ConfigureAwait(true);
    }

    /// <summary>Removes the selected date's override (spec Part 8/28) — the date immediately falls back to the monthly default once the workspace reloads.</summary>
    [RelayCommand]
    private async Task RemoveOverrideAsync()
    {
        var date = TargetDate ?? _currentDate();
        OverrideSaveError = null;
        try
        {
            var result = await _ertConfigurationService.RemoveOverrideFromEditorAsync(date, _overrideBaseHash).ConfigureAwait(true);
            if (HoldsValuesOf(date))
            {
                _overrideBaseHash = result.ContentHash;
            }

            if (result.ConflictDetected)
            {
                _reportSyncConflict(ErtSyncConflictMessage);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to remove Early Ride Time override for {OperatingDate}.", date);
            OverrideSaveError = SaveErrorFor(ex, date, "Could not remove. Try again.");
            return;
        }

        _overrideSaveFailed &= !HoldsValuesOf(date);

        if (HoldsValuesOf(date))
        {
            ErtUseOverrideForDate = false;
            OverrideNoErt = false;
            OverrideRidesText = null;
            OverrideReasonText = null;
        }

        await ShowSavedAsync(date, loaded => loaded with { UseOverride = false, OverrideNoErt = false, OverrideRides = "", OverrideReason = "" }).ConfigureAwait(true);
    }

    /// <summary>A failure that arrives when the panel shows another date names its own.</summary>
    private string SaveErrorFor(Exception ex, DateOnly date, string otherwise) =>
        (HoldsValuesOf(date) ? string.Empty : $"{date.ToString("MMM d", PresentationCulture.UnitedStates)}: ") + (ex is UndecidedConflictException ? ex.Message : otherwise);

    /// <summary>Whether the panel still holds <paramref name="date"/>'s values; one opened for another date meanwhile is left alone.</summary>
    private bool HoldsValuesOf(DateOnly date) => TargetDate is null || TargetDate == date;

    /// <summary>
    /// After a stored save or removal: only the saved section becomes "clean", with the values that were stored, so text in the
    /// other section, or typed during the save, stays unsaved. Then <paramref name="date"/>'s new effective Early Ride Time is shown and
    /// the shared panel kept open (Phase 17D §3, also when a reload closed it meanwhile) — unless another date was selected.
    /// </summary>
    private async Task ShowSavedAsync(DateOnly date, Func<ErtEditorFields, ErtEditorFields> withSavedSection)
    {
        if (HoldsValuesOf(date))
        {
            _ertEditorLoadedFields = withSavedSection(_ertEditorLoadedFields ?? CurrentErtEditorFields());
        }

        if (date == _currentDate())
        {
            await _refreshWorkspaceAsync(date).ConfigureAwait(true);
        }

        if (date == _currentDate() && HoldsValuesOf(date))
        {
            IsErtEditorOpen = true;
            _unsavedTextGone?.Invoke();
        }
    }

    /// <summary>
    /// Shared validate-and-shape step for both the monthly and override editors (spec Part 33, revised Phase 17D §1):
    /// <see cref="ErtConfigurationState.NoErt"/> always clears rides (mirrors <c>ErtConfigurationService</c>'s own
    /// server-side normalization); otherwise rides are parsed with the same newline-list rule as the Passdown's
    /// free-text fields (<see cref="EditorText.ParseLines"/>). No start time is collected or validated — Phase 17D
    /// removes the routine ERT time field entirely.
    /// </summary>
    private static (ErtConfigurationState State, IReadOnlyList<string> Rides) BuildErtDraftFields(bool noErt, string? ridesText) =>
        noErt ? (ErtConfigurationState.NoErt, []) : (ErtConfigurationState.Configured, EditorText.ParseLines(ridesText));

    /// <summary>A field that was typed in and emptied again equals one that was never touched.</summary>
    private ErtEditorFields CurrentErtEditorFields() =>
        new(MonthlyErtNoErt, MonthlyErtRidesText ?? "", MonthlyErtNoteText ?? "", ErtUseOverrideForDate, OverrideNoErt, OverrideRidesText ?? "", OverrideReasonText ?? "");
}
