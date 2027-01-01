namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// Phase 40C (spec §24A.13): how the Admissions Placement section is shown on this computer. A device preference saved
/// locally only — never synced, never in drafts, placements or release packages. Holds no names.
/// </summary>
/// <param name="IsPreviewVisible">Day view's picture preview is shown.</param>
/// <param name="IsRosterPanelVisible">Phase 40D (R9): Day view's roster panel is shown.</param>
public sealed record PlacementDisplayPreferences(bool IsPreviewVisible, bool IsRosterPanelVisible = false)
{
    /// <summary>Built-in default when nothing is saved: the picture preview is hidden and the roster is beside the day (RC.19 Stage 7).</summary>
    public static PlacementDisplayPreferences BuiltIn { get; } = new(IsPreviewVisible: false, IsRosterPanelVisible: true);
}

/// <summary>Local persistence for <see cref="PlacementDisplayPreferences"/> (one small file outside any sync folder).</summary>
public interface IPlacementDisplayPreferenceStore
{
    /// <summary>Never throws: a missing or unreadable file returns the built-in default.</summary>
    Task<PlacementDisplayPreferences> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes atomically; may throw on an I/O failure (the caller logs it).</summary>
    Task SaveAsync(PlacementDisplayPreferences preferences, CancellationToken cancellationToken = default);
}
