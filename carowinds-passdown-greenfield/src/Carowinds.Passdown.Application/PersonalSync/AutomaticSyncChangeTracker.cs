using Carowinds.Passdown.Application.Persistence;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// Decorates the plain <see cref="SyncChangeTracker"/> with the one save-triggered automatic-sync hook (Phase 16F §4): once a save is
/// committed, a debounced sync pass is requested, without any service or ViewModel owning a timer. The request is fire-and-forget and
/// never delays or can fail the save it follows.
/// </summary>
public sealed class AutomaticSyncChangeTracker(ISyncChangeTracker inner, IPersonalSyncCoordinator coordinator) : ISyncChangeTracker
{
    public Task MarkLocalChangeAsync(SyncEntityType entityType, string entityId, IUnitOfWork? unitOfWork, CancellationToken cancellationToken = default) =>
        inner.MarkLocalChangeAsync(entityType, entityId, unitOfWork, cancellationToken);

    public void RequestSync() => coordinator.RequestSync(SyncTriggerReason.LocalChange);
}
