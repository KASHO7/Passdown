using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>Phase 43D4A: the records a computer has after synchronization received contradictory values, written as the engine writes them.</summary>
internal static class OpenRosterConflict
{
    private static readonly string Here = new('a', 32);
    private static readonly string There = new('b', 32);

    /// <summary>Records exactly these fields. Several values for one field are an open conflict; the first is the one shown here.</summary>
    public static void Write(string stateDirectory, params (string Key, string[] Values)[] fields)
    {
        var state = PlacementSyncState.New() with { IsJoined = true, Parts = [.. fields.Select(f => PlacementSyncKeys.PartOf(f.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] };
        Directory.CreateDirectory(Path.Combine(stateDirectory, state.Computer));
        foreach (var part in fields.GroupBy(f => PlacementSyncKeys.PartOf(f.Key), StringComparer.Ordinal))
        {
            File.WriteAllText(Path.Combine(stateDirectory, state.Computer, part.Key + ".json"), PlacementSyncStateFormat.WritePart(part.Key, part.Select(f => KeyValuePair.Create(f.Key, Field(f.Values)))));
        }

        File.WriteAllText(Path.Combine(stateDirectory, "computer.json"), PlacementSyncStateFormat.Write(state));
    }

    public static PlacementSyncField Field(params string[] values)
    {
        var known = values.Select((v, i) => new PlacementSyncValue(v, PlacementSyncVersion.None.With(i == 0 ? Here : There, 1))).ToArray();
        return new PlacementSyncField([.. known.OrderBy(v => v.Value, StringComparer.Ordinal)], known[0]);
    }

    /// <summary>A person whose role is contradicted.</summary>
    public static (string Key, string[] Values)[] Role(AdmissionsRosterMember member) =>
    [
        (PlacementSyncKeys.Person(member.Id, "name"), [member.DisplayName]),
        (PlacementSyncKeys.Person(member.Id, "role"), [nameof(AdmissionsRosterGroup.SupervisorAndAbove), nameof(AdmissionsRosterGroup.TeamLead)]),
        (PlacementSyncKeys.Person(member.Id, "active"), [PlacementSyncKeys.Active]),
    ];
}
