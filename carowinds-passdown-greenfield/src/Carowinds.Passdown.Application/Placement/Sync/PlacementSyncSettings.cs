namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D4: whether this computer synchronizes Admissions Placement, and with which folder. Independent of Personal Sync in both
/// directions, and off until the user turns it on here. This computer only: never synchronized, never published.
/// </summary>
/// <param name="Folder">The folder the user last confirmed. Kept while off, so turning on again can go on from there.</param>
public sealed record PlacementSyncSettings(bool IsEnabled, string? Folder)
{
    public static PlacementSyncSettings Off { get; } = new(false, null);

    /// <summary>The saved choice exists but could not be read, so it counts as off. Never taken for a yes.</summary>
    public bool IsUnreadable { get; init; }
}

public interface IPlacementSyncSettingsStore
{
    /// <summary>Never throws. Nothing saved, or anything that can't be read completely, is <see cref="PlacementSyncSettings.Off"/>.</summary>
    Task<PlacementSyncSettings> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Throws when it can't be saved; what was saved before is then still there.</summary>
    Task SaveAsync(PlacementSyncSettings settings, CancellationToken cancellationToken = default);
}
