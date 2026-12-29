namespace Carowinds.Passdown.Application.Placement.Sync;

public enum PlacementSyncConflictKind
{
    /// <summary>One field was given different values independently (a clear is a value too).</summary>
    Values,

    /// <summary>A location was closed for a date on one computer while its names were changed on another.</summary>
    ClosedAndNames,

    /// <summary>
    /// Two roster records have the same name. Phase 43D3A: both are kept; whether they are one person is not asked or decided here. The
    /// roster itself holds a name once, so one of them waits in the records until it has another name.
    /// </summary>
    SameName,
}

/// <summary>One of the competing values. <paramref name="Computers"/> are the ones that chose it; empty text (<see cref="IsClear"/>) is an intentional clear.</summary>
/// <param name="Key">The field.</param>
/// <param name="Value">The value.</param>
/// <param name="Seen">Its version.</param>
/// <param name="Computers">The computers whose own edit this is.</param>
/// <param name="IsHere">This computer shows it now.</param>
public sealed record PlacementSyncCandidate(string Key, string Value, PlacementSyncVersion Seen, IReadOnlyList<string> Computers, bool IsHere)
{
    public bool IsClear => Value.Length == 0;
}

/// <summary>
/// Phase 43D2B (approved Phase 43C design §9): two or more choices made without knowledge of each other. Not stored separately: it
/// follows from the stored fields, so it is there after a restart, is never listed twice, and goes only when someone decides. May hold
/// names: never log it.
/// </summary>
/// <param name="Id">Stays the same while the conflict is open, on every computer.</param>
/// <param name="Token">Changes whenever the choices do. A decision made on older choices is refused.</param>
/// <param name="IsShown">These very choices were already shown to the user here.</param>
public sealed record PlacementSyncConflict(string Id, PlacementSyncConflictKind Kind, IReadOnlyList<PlacementSyncCandidate> Candidates, string Token, bool IsShown);

public enum PlacementSyncDecisionKind
{
    /// <summary><see cref="PlacementSyncConflictKind.Values"/>: the field becomes <see cref="PlacementSyncDecision.Value"/>, one of the choices or another value.</summary>
    Use,
    Closed,
    Names,
    ClosedAndNames,

    /// <summary><see cref="PlacementSyncConflictKind.SameName"/>: the record <see cref="PlacementSyncDecision.Person"/> gets the name <see cref="PlacementSyncDecision.Value"/>.</summary>
    Rename,

    /// <summary><see cref="PlacementSyncConflictKind.SameName"/>: the record <see cref="PlacementSyncDecision.Person"/> becomes inactive. The names are still equal, so the conflict stays.</summary>
    Deactivate,
}

/// <summary>An explicit decision of the user. Nothing in the engine makes one by itself.</summary>
public sealed record PlacementSyncDecision(PlacementSyncDecisionKind Kind, string Value = "", string Person = "");

public enum PlacementSyncDecisionStatus
{
    Decided,

    /// <summary>The choices changed since they were shown; nothing was decided.</summary>
    Stale,

    /// <summary>There is no such conflict (any more).</summary>
    NotFound,

    /// <summary>The decision doesn't fit the conflict, or the value can't be used there.</summary>
    Invalid,

    /// <summary>Phase 43D4A: a name in the value may not be assigned to Admissions One, or that is unresolved; nothing was decided.</summary>
    NotEligible,

    /// <summary>Nothing was decided because a pass could not run; see the pass result.</summary>
    NotPossibleNow,
}
