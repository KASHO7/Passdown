namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D3A: which locations the owner said are one place (<see cref="PlacementSyncKeys.SameAs"/>). A decision only ever says "the
/// same", so decisions made without knowledge of each other all hold together; none is picked or dropped. The canonical identity is the
/// lowest id, so it is the same on every computer that knows the same decisions, and there can be no cycle. Original ids stay as they are.
/// </summary>
public sealed class PlacementSyncPlaces
{
    private readonly Dictionary<string, string[]> _members = new(StringComparer.Ordinal);

    public PlacementSyncPlaces(IEnumerable<(string One, string Other)> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        foreach (var (one, other) in links)
        {
            var all = Members(one).Concat(Members(other)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            foreach (var id in all)
            {
                _members[id] = all;
            }
        }
    }

    public bool Any => _members.Count > 0;

    /// <summary>Each combined location: its original ids, the canonical one first.</summary>
    public IEnumerable<IReadOnlyList<string>> Groups => _members.Where(m => m.Value[0] == m.Key).Select(m => m.Value).OrderBy(m => m[0], StringComparer.Ordinal);

    public bool IsCombined(string id) => _members.ContainsKey(id);

    /// <summary>The original ids of the location this id belongs to, the canonical one first.</summary>
    public IReadOnlyList<string> Members(string id) => _members.TryGetValue(id, out var all) ? all : [id];

    public string Canonical(string id) => Members(id)[0];

    public bool AreOne(string one, string other) => Canonical(one) == Canonical(other);

    /// <summary>The same field of the canonical location: the one name a combined location's field has on every computer.</summary>
    public string CanonicalKey(string key) => Any && PlacementSyncKeys.PlaceOf(key) is { } place && IsCombined(place) ? PlacementSyncKeys.WithPlace(key, Canonical(place)) : key;
}

/// <summary>Phase 43D3A: what one location holds, as the user sees it before two are combined. May hold names: never log it.</summary>
/// <param name="Id">Its canonical id. Never shown.</param>
/// <param name="Computers">Where it was added.</param>
/// <param name="Assignments">Opening and Closing names.</param>
public sealed record PlacementSyncPlaceHistory(
    string Id, string Name, bool IsHidden, IReadOnlyList<string> Computers, int Dates, int Assignments, DateOnly? First, DateOnly? Last, bool HasRule, int DateChoices);

/// <summary>Phase 43D3A: two locations with one name that could be one place, and exactly what combining them would do. Making it changes nothing.</summary>
/// <param name="Token">Changes whenever anything in either location does. A confirmation of something older is refused.</param>
/// <param name="Together">The combined location.</param>
/// <param name="SharedDates">Dates both have names or a Closed choice for.</param>
/// <param name="SameEntries">Entries that are equal on both sides and count once.</param>
/// <param name="Conflicts">The conflicts combining would add. Nothing decides them but the user, before or after.</param>
public sealed record PlacementSyncPlaceMerge(
    string Token, PlacementSyncPlaceHistory One, PlacementSyncPlaceHistory Other, PlacementSyncPlaceHistory Together, int SharedDates, int SameEntries, IReadOnlyList<PlacementSyncConflict> Conflicts)
{
    public PlacementSyncSamePlace Pair => new(One.Id, Other.Id, One.Name);
}

/// <summary>
/// Phase 43D3A: this computer has several originals of one combined location in its own files; they become one row there. Only the local
/// files: every original stays under its own id in the records and in the folder.
/// </summary>
/// <param name="Row">The original whose row stays.</param>
/// <param name="Others">The originals whose rows go.</param>
/// <param name="Expected">Everything these originals have in the local files. With any difference nothing is moved.</param>
/// <param name="Values">What the one row gets; a field that isn't here is empty.</param>
public sealed record PlacementSyncCombine(string Row, IReadOnlyList<string> Others, IReadOnlyDictionary<string, string> Expected, IReadOnlyDictionary<string, string> Values);
