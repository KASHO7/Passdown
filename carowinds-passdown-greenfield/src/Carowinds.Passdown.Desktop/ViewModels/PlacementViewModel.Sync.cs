using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 43D4: Placement while synchronization changes its files. What changed is read again and shown in place; the view, the date, the
/// filter and the selection stay. Whatever the user is entering comes first: its text, its open suggestions and the keyboard focus are
/// never touched, and a newer saved value for it goes through the same question as any other newer value (Phase 43D1).
/// </summary>
public sealed partial class PlacementViewModel
{
    private readonly PlacementOpenEntries? _openEntries;
    private readonly SemaphoreSlim _takingIn = new(1, 1);

    /// <summary>The section is the one on screen. When it is opened again everything is read again anyway.</summary>
    private bool _isShown;

    /// <summary>The name field with the keyboard focus: a row or a Breaker / Float slot.</summary>
    private object? _focused;
    private PlacementFieldKind _focusedKind;

    /// <summary>Something received isn't shown yet, because an entry, an open editor or an import comes first.</summary>
    private bool _isWaiting;

    /// <summary>Completes when the most recent received change is on screen, or waits (tests).</summary>
    internal Task PendingReceive { get; private set; } = Task.CompletedTask;

    internal bool IsReceivedWaiting => _isWaiting;

    /// <summary>What to review, as one quiet line; see <see cref="PlacementSyncNoticeViewModel"/>. Null where there is no synchronization.</summary>
    [ObservableProperty]
    public partial PlacementSyncNoticeViewModel? SyncNotice { get; set; }

    /// <summary>A pass (or a restore) changed local files. Call on the interface thread.</summary>
    public void Receive(PlacementSyncReceivedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if ((_activated || IsRestoreUnfinished) && !IsRestoring)
        {
            PendingReceive = ReceiveAsync(change);
        }
    }

    private async Task ReceiveAsync(PlacementSyncReceivedEventArgs change)
    {
        var wasBlocked = IsRestoreUnfinished;
        if (change.Fields is null && (CheckRestore() || wasBlocked))
        {
            if (!IsRestoreUnfinished && _isShown)
            {
                await ActivateAsync().ConfigureAwait(true); // restored completely, from the backups page
            }

            return;
        }

        if (_isShown)
        {
            await TakeInAsync(change.Dates, change.ChangesSetup).ConfigureAwait(true);
        }
        else
        {
            _isWaiting = true; // a name that couldn't be saved can keep the old view when the section is opened again
        }
    }

    /// <summary>The focus is in a name field (<paramref name="isOpen"/>: which shift; not used for Breaker / Float).</summary>
    public void BeginEntry(object field, bool isOpen)
    {
        EndEntry(_focused, _focusedKind == PlacementFieldKind.Open);
        (_focused, _focusedKind) = (field, isOpen ? PlacementFieldKind.Open : PlacementFieldKind.Close);
        Hold(field, true);
        ShareOpenEntries();
    }

    /// <summary>The focus left that field.</summary>
    public void EndEntry(object? field, bool isOpen)
    {
        // The focus may already be in the row's other field.
        if (field is null || !ReferenceEquals(field, _focused) || (field is PlacementRowViewModel && isOpen != (_focusedKind == PlacementFieldKind.Open)))
        {
            return;
        }

        _focused = null;
        Hold(field, false);
        ShareOpenEntries();

        // With an entry still to be saved, the focus may only have gone into the field's suggestion list, and a pick there is about to
        // land in this row. What waits is taken in once that is saved (see the end of a save), never under the pick.
        if (!_editors.Any(e => e.IsDirty || e.HasUnsavedEntries))
        {
            TakeInWaiting();
        }
    }

    private static void Hold(object field, bool holds)
    {
        if (field is PlacementRowViewModel row)
        {
            row.HoldsSuggestions = holds;
        }
        else if (field is PlacementBreakerViewModel breaker)
        {
            breaker.HoldsSuggestions = holds;
        }
    }

    private (PlacementDayEditor Editor, PlacementField Field)? Focused()
    {
        foreach (var editor in _editors)
        {
            if (_focused is PlacementRowViewModel row && editor.Rows.Contains(row))
            {
                return (editor, _focusedKind == PlacementFieldKind.Open ? PlacementField.Open(row.LocationId) : PlacementField.Close(row.LocationId));
            }

            if (_focused is PlacementBreakerViewModel breaker && editor.Breakers.IndexOf(breaker) is >= 0 and var slot)
            {
                return (editor, PlacementField.Breaker(slot));
            }
        }

        return null;
    }

    /// <summary>Tells synchronization which fields are being worked on, so a received value for one of them waits instead of being written.</summary>
    private void ShareOpenEntries()
    {
        if (_openEntries is null)
        {
            return;
        }

        var entries = new HashSet<(DateOnly, PlacementField)>(_editors.Where(e => e.HasUnsavedEntries).SelectMany(e => e.UnsavedFields().Select(f => (e.Date, f))));
        if (Focused() is { } focused)
        {
            entries.Add((focused.Editor.Date, focused.Field));
        }

        _openEntries.Set(entries);
    }

    partial void OnIsEditingLocationsChanged(bool value) => TakeInWaiting();

    partial void OnIsImportingChanged(bool value) => TakeInWaiting();

    partial void OnRangeRowChanged(PlacementRowViewModel? value) => TakeInWaiting();

    private void TakeInWaiting()
    {
        if (_isWaiting && _isShown)
        {
            PendingReceive = TakeInAsync(null, true);
        }
    }

    /// <param name="dates">The dates that changed, or null for any.</param>
    /// <param name="setup">Locations, rules or the roster changed. The roster itself is read by the sender of <see cref="Receive"/>.</param>
    private async Task TakeInAsync(IReadOnlySet<DateOnly>? dates, bool setup)
    {
        await _takingIn.WaitAsync().ConfigureAwait(true);
        try
        {
            if (!_isShown)
            {
                _isWaiting = true;
                return;
            }

            if (CheckRestore())
            {
                return;
            }

            if (IsEditingLocations || IsImporting || IsEditingRange)
            {
                _isWaiting = true; // Edit locations compares what it saves with what is saved then; nothing under it changes before
                return;
            }

            (dates, setup) = _isWaiting ? (null, true) : (dates, setup);
            _isWaiting = false;
            if (setup)
            {
                var locations = await _store.LoadLocationsAsync().ConfigureAwait(true);
                var rules = _rulesStore is null ? null : await _rulesStore.LoadAsync().ConfigureAwait(true);
                if (IsEditingLocations || IsImporting || IsEditingRange)
                {
                    _isWaiting = true;
                    return;
                }

                _locations = _locations.SequenceEqual(locations) ? _locations : locations;
                if (rules is { IsReadable: true })
                {
                    _rules = rules.Rules;
                }
            }

            if (Mode is PlacementViewMode.Overview or PlacementViewMode.Insights)
            {
                await RefreshSavedAsync().ConfigureAwait(true);
            }
            else
            {
                await RefreshEditorsAsync(dates, setup).ConfigureAwait(true);
            }

            (_locationsShown, _rulesShown) = (_locations, _rules);
            KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
            RefreshNames();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _isWaiting = true; // what is shown stays; the next change, save or visit reads again
            _logger?.LogWarning("Received placement changes could not be shown yet ({ExceptionType}).", ex.GetType().Name);
        }
        finally
        {
            _takingIn.Release();
        }
    }

    private async Task RefreshSavedAsync()
    {
        var generation = _loadGeneration;
        var saved = await _store.LoadRangeAsync(DateOnly.MinValue, DateOnly.MaxValue).ConfigureAwait(true);
        if (generation != _loadGeneration)
        {
            return;
        }

        if (Mode == PlacementViewMode.Overview)
        {
            await Overview.UpdateAsync(saved, _locations, _rules).ConfigureAwait(true);
        }
        else if (Mode == PlacementViewMode.Insights)
        {
            ShowInsights(saved);
        }
    }

    private async Task RefreshEditorsAsync(IReadOnlySet<DateOnly>? dates, bool setup)
    {
        // In turn with saving: a date read before a save must not be shown after it.
        await _saving.WaitAsync().ConfigureAwait(true);
        try
        {
            var generation = _loadGeneration;
            PlacementDayEditor[] editors = [.. _editors];
            if (editors.Length == 0 || (!setup && dates is not null && !editors.Any(e => dates.Contains(e.Date))))
            {
                return;
            }

            var days = await _store.LoadRangeAsync(editors[0].Date, editors[^1].Date).ConfigureAwait(true);
            if (generation != _loadGeneration || !editors.SequenceEqual(_editors))
            {
                return; // another date or view is being read, which reads all of this
            }

            var shown = ShownLocations(days.Values);
            var colors = Colors();
            var fits = editors.All(e => e.Shows(shown, colors));
            if (!fits && Focused() is null && !editors.Any(e => e.HasUnsavedEntries || e.IsDirty))
            {
                // Other locations, names, colours or order: the rows are laid out again, which is only done while nothing is being entered.
                foreach (var editor in editors)
                {
                    editor.Load(shown, colors, days.GetValueOrDefault(editor.Date) ?? PlacementDay.Empty, _rules);
                }

                _weekLocations = shown;
                ShowRefreshed();
                return;
            }

            _isWaiting |= !fits;
            var focused = Focused();
            foreach (var editor in editors)
            {
                if (setup)
                {
                    editor.ApplyRules(_rules);
                }

                _isWaiting |= editor.Follow(days.GetValueOrDefault(editor.Date) ?? PlacementDay.Empty, focused?.Editor == editor ? focused.Value.Field : null).IsWaiting;
            }

            ShowRefreshed();
        }
        finally
        {
            _saving.Release();
        }
    }

    private void ShowRefreshed()
    {
        RefreshDuplicateWarning();
        if (DayEditor is null)
        {
            if (Focused() is null)
            {
                LayOutWeek(); // a date that was hidden as closed and empty may have names now
            }
            else
            {
                RefreshWeekSummary();
                _isWaiting = true;
            }
        }
        else
        {
            ApplyFilter();
            RefreshDaySummary();
            RefreshRosterPanel();
            SchedulePreview(immediate: true);
        }
    }
}
