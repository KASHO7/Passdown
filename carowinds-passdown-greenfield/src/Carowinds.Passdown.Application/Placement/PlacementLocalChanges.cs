namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// Phase 43D4: tells that a user's change to Placement, its rules or the roster was saved on this computer. Raised by the stores the
/// screens use, only after a save that changed something; typing, a refused or a failed save raise nothing. What synchronization itself
/// writes goes past these, so it never triggers itself.
/// </summary>
public sealed class PlacementLocalChanges
{
    /// <summary>May be raised on any thread.</summary>
    public event EventHandler? Saved;

    internal void Raise() => Saved?.Invoke(this, EventArgs.Empty);
}

/// <summary>Phase 43D4: <see cref="IPlacementStore"/> for the screens; see <see cref="PlacementLocalChanges"/>.</summary>
public sealed class NotifyingPlacementStore(IPlacementStore store, PlacementLocalChanges changes) : IPlacementStore
{
    public Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default) => store.CheckAsync(cancellationToken);

    public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) => store.LoadLocationsAsync(cancellationToken);

    public async Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default)
    {
        var result = await store.ApplyLocationsEditAsync(edit, cancellationToken).ConfigureAwait(false);
        if (result.Changed)
        {
            changes.Raise();
        }

        return result;
    }

    public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) => store.LoadDayAsync(date, cancellationToken);

    public async Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
    {
        var result = await store.ApplyEditAsync(edit, cancellationToken).ConfigureAwait(false);
        if (result.Changed)
        {
            changes.Raise();
        }

        return result;
    }

    public async Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default)
    {
        var saved = await store.SaveDaysIfEmptyAsync(days, checkedFrom, cancellationToken).ConfigureAwait(false);
        if (saved.Dates.Count > 0)
        {
            changes.Raise();
        }

        return saved;
    }

    public Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default) => store.LoadRangeAsync(from, to, cancellationToken);

    public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) => store.LoadMostRecentBeforeAsync(date, cancellationToken);

    public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default) => store.LoadKnownNamesAsync(cancellationToken);
}

/// <summary>Phase 43D4: <see cref="IPlacementRulesStore"/> for the screens; see <see cref="PlacementLocalChanges"/>.</summary>
public sealed class NotifyingPlacementRulesStore(IPlacementRulesStore store, PlacementLocalChanges changes) : IPlacementRulesStore
{
    public Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default) => store.LoadAsync(cancellationToken);

    public async Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default)
    {
        var result = await store.ApplyEditAsync(edit, cancellationToken).ConfigureAwait(false);
        if (result.Changed)
        {
            changes.Raise();
        }

        return result;
    }
}

/// <summary>Phase 43D4: <see cref="IAdmissionsRosterStore"/> for the screens; see <see cref="PlacementLocalChanges"/>.</summary>
public sealed class NotifyingAdmissionsRosterStore(IAdmissionsRosterStore store, PlacementLocalChanges changes) : IAdmissionsRosterStore
{
    public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default) => store.LoadAsync(cancellationToken);

    public async Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default)
    {
        var result = await store.ApplyEditAsync(edit, cancellationToken).ConfigureAwait(false);
        if (result.Changed)
        {
            changes.Raise();
        }

        return result;
    }
}
