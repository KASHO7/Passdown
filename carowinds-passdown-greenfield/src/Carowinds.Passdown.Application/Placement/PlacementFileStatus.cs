namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// Phase 43D2A (approved Phase 43C design, hazard H3): what reading one of the local Placement files found. Only
/// <see cref="Missing"/> and <see cref="Valid"/> allow every change; a file in any other state is left exactly as it is.
/// </summary>
public enum PlacementFileStatus
{
    /// <summary>There is no file yet: nothing has been saved.</summary>
    Missing,

    /// <summary>Read in full (it may legitimately hold nothing).</summary>
    Valid,

    /// <summary>Not the expected content: damaged, cut short or empty.</summary>
    Malformed,

    /// <summary>Written by a newer version of the app.</summary>
    UnsupportedVersion,

    /// <summary>Readable, but two entries share one id, so a change could reach the wrong one.</summary>
    ConflictingIds,

    /// <summary>It exists but can't be opened now (in use, or no permission).</summary>
    Inaccessible,
}
