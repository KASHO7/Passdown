using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40D: what Placement's name fields need to know about people — the roster (from the shared in-memory copy) and
/// names used before — kept by <see cref="PlacementViewModel"/> and handed to every day editor. Suggestion lists are built
/// once when the roster or the known names change, never while typing, and nothing here reads the disk.
/// </summary>
public sealed class PlacementNameContext
{
    private AdmissionsRoster _roster = AdmissionsRoster.Empty;
    private IReadOnlyList<string> _knownNames = [];

    /// <param name="enforced">False where no roster is available (tests, fixtures): no checks, every field suggests every known name.</param>
    public PlacementNameContext(bool enforced, DateOnly today)
    {
        IsEnforced = enforced;
        Today = today;
        Rebuild();
    }

    public bool IsEnforced { get; }

    public DateOnly Today { get; set; }

    public AdmissionsRoster Roster => _roster;

    /// <summary>Suggestions for Admissions One: active Supervisor &amp; Above.</summary>
    public IReadOnlyList<string> Supervisors { get; private set; } = [];

    /// <summary>Suggestions everywhere else: the active roster first, then names used before (inactive members left out).</summary>
    public IReadOnlyList<string> Everyone { get; private set; } = [];

    public void Update(AdmissionsRoster? roster = null, IReadOnlyList<string>? knownNames = null)
    {
        _roster = roster ?? _roster;
        _knownNames = knownNames ?? _knownNames;
        Rebuild();
    }

    public IReadOnlyList<string> SuggestionsFor(string? locationId) =>
        IsEnforced && PlacementEligibility.IsRestricted(locationId) ? Supervisors : Everyone;

    public PlacementNameCheck Check(string? locationId, string? text) =>
        IsEnforced ? PlacementEligibility.Check(locationId, text, _roster) : PlacementNameCheck.Fine;

    /// <summary>
    /// R6: a saved Admissions One entry that fails today's rule is shown as a conflict on today and later dates, and only
    /// once the roster has a Supervisor &amp; Above (before that there is nothing to compare against); past dates are left as they are.
    /// </summary>
    public bool FlagsSavedEntriesOn(DateOnly date) => IsEnforced && date >= Today && _roster.HasActiveSupervisor;

    private void Rebuild()
    {
        if (!IsEnforced)
        {
            Supervisors = _knownNames;
            Everyone = _knownNames;
            return;
        }

        Supervisors = PlacementEligibility.Suggestions(restricted: true, _roster, _knownNames);
        Everyone = PlacementEligibility.Suggestions(restricted: false, _roster, _knownNames);
    }
}
