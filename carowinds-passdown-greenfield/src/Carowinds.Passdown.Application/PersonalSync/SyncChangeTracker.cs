using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// The one hook every local save of a syncable record goes through. The save and the count that tells Personal Sync about it are one
/// database transaction: either both are stored or neither is. A count that failed after its save had been stored (Phase 16C §7 kept them
/// apart) made the editor take this computer's own text for another computer's version, and its file could go out under a number the
/// other computers had already seen.
/// </summary>
public interface ISyncChangeTracker
{
    /// <summary>Counts the change on <paramref name="unitOfWork"/>, the transaction that stores it. Call it after every other write to the record's sync state.</summary>
    Task MarkLocalChangeAsync(SyncEntityType entityType, string entityId, IUnitOfWork? unitOfWork, CancellationToken cancellationToken = default);

    /// <summary>Asks for a sync pass. Only after the commit: a pass started earlier would read the old state and wait for the same database lock.</summary>
    void RequestSync();
}

/// <inheritdoc cref="ISyncChangeTracker"/>
public sealed class SyncChangeTracker(ISyncEntityStateRepository repository, IClock clock) : ISyncChangeTracker
{
    public Task MarkLocalChangeAsync(SyncEntityType entityType, string entityId, IUnitOfWork? unitOfWork, CancellationToken cancellationToken = default) =>
        repository.CountLocalChangeAsync(entityType, entityId, clock.UtcNow, unitOfWork, cancellationToken);

    public void RequestSync()
    {
    }
}
