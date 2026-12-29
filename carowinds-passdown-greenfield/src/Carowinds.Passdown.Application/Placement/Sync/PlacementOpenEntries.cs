namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D4: the entries on screen that aren't saved. The Placement screen replaces the whole set; a pass on another thread reads it.
/// </summary>
public sealed class PlacementOpenEntries : IPlacementSyncPendingEntries
{
    private volatile IReadOnlyCollection<(DateOnly Date, PlacementField Field)> _current = [];

    /// <summary>One of the entries was saved, given up or left, so a received value that waited for it can be written now.</summary>
    public event EventHandler? Released;

    public IReadOnlyCollection<(DateOnly Date, PlacementField Field)> Current => _current;

    public void Set(IReadOnlyCollection<(DateOnly Date, PlacementField Field)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var before = _current;
        if (before.Count == entries.Count && before.All(entries.Contains))
        {
            return;
        }

        _current = entries;
        if (before.Any(e => !entries.Contains(e)))
        {
            Released?.Invoke(this, EventArgs.Empty);
        }
    }
}
