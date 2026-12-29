namespace Carowinds.Passdown.Application.Placement;

public enum PlacementLocationConflictKind
{
    Name,

    /// <summary>The order was changed to another one meanwhile (no single location).</summary>
    Order,

    /// <summary>The location is not in the saved list.</summary>
    Missing,
}

/// <summary>Phase 43D2A: why the locations were not saved. <paramref name="Wanted"/> and <paramref name="Saved"/> are null for <see cref="PlacementLocationConflictKind.Order"/>.</summary>
public sealed record PlacementLocationConflict(PlacementLocationConflictKind Kind, PlacementLocation? Wanted, PlacementLocation? Saved);

/// <summary>Phase 43D2A: the locations as saved afterwards. With conflicts nothing was changed.</summary>
public sealed record PlacementLocationsEditResult(IReadOnlyList<PlacementLocation> Locations, bool Changed, IReadOnlyList<PlacementLocationConflict> Conflicts);

/// <summary>
/// Phase 43D2A (approved Phase 43C design, hazard H2): one save of Edit locations, as the list the editor read and the list it
/// wants. Only the differences are applied to the saved list: names, hidden choices, additions and, when the user moved
/// something, the order. All or nothing.
/// <para>Order: a moved order applies when the saved order of the same locations hasn't changed since it was read. A location
/// added meanwhile keeps its place after the location it was saved after. A location is never removed (it is hidden instead):
/// one that is in the saved list but not in the editor is always kept.</para>
/// </summary>
public sealed record PlacementLocationsEdit(IReadOnlyList<PlacementLocation> Before, IReadOnlyList<PlacementLocation> After)
{
    public PlacementLocationsEditResult ApplyTo(IReadOnlyList<PlacementLocation> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var conflicts = new List<PlacementLocationConflict>();
        var result = saved.ToList();
        foreach (var wanted in After)
        {
            var before = Find(Before, wanted.Id);
            var index = result.FindIndex(l => l.Id == wanted.Id);
            if (index < 0)
            {
                if (before is null)
                {
                    result.Add(wanted);
                }
                else if (before != wanted)
                {
                    conflicts.Add(new PlacementLocationConflict(PlacementLocationConflictKind.Missing, wanted, null));
                }

                continue;
            }

            if (before is null)
            {
                continue; // this very addition is already saved
            }

            var current = result[index];
            if (before.Name != wanted.Name && current.Name != wanted.Name)
            {
                if (current.Name == before.Name)
                {
                    result[index] = result[index] with { Name = wanted.Name };
                }
                else
                {
                    conflicts.Add(new PlacementLocationConflict(PlacementLocationConflictKind.Name, wanted, current));
                }
            }

            if (before.IsHidden != wanted.IsHidden)
            {
                result[index] = result[index] with { IsHidden = wanted.IsHidden };
            }
        }

        var order = After.Select(l => l.Id).Where(id => result.Any(l => l.Id == id)).ToArray();
        if (!order.SequenceEqual(Before.Select(l => l.Id).Where(order.Contains).Concat(order.Where(id => Find(Before, id) is null))))
        {
            // Something was moved (or an added location placed elsewhere than last).
            var shared = order.Where(id => Find(Before, id) is not null && Find(saved, id) is not null).ToArray();
            var savedOrder = saved.Select(l => l.Id).Where(shared.Contains).ToArray();
            if (!savedOrder.SequenceEqual(shared) && !savedOrder.SequenceEqual(Before.Select(l => l.Id).Where(shared.Contains)))
            {
                conflicts.Add(new PlacementLocationConflict(PlacementLocationConflictKind.Order, null, null));
            }
            else
            {
                result = Arrange(result, order);
            }
        }

        return conflicts.Count > 0
            ? new PlacementLocationsEditResult(saved, false, conflicts)
            : new PlacementLocationsEditResult(result, !result.SequenceEqual(saved), []);
    }

    /// <summary>
    /// After the user was told about <paramref name="result"/>'s conflicts: the same wishes, now replacing the saved values they
    /// were shown. Anything else that changed meanwhile keeps its old starting point, so it is still not overwritten.
    /// </summary>
    public IReadOnlyList<PlacementLocation> AcknowledgedBefore(PlacementLocationsEditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var before = Before.ToList();
        foreach (var conflict in result.Conflicts)
        {
            if (conflict.Kind == PlacementLocationConflictKind.Order)
            {
                before = Arrange(before, [.. result.Locations.Select(l => l.Id).Where(id => Find(Before, id) is not null)]);
            }
            else
            {
                var index = before.FindIndex(l => l.Id == conflict.Wanted!.Id);
                if (conflict.Saved is null)
                {
                    before.RemoveAt(index); // saving again adds it back, as the user asked
                }
                else
                {
                    before[index] = before[index] with { Name = conflict.Saved.Name };
                }
            }
        }

        return before;
    }

    /// <summary>Puts the listed locations in the given order; each other one stays after the location it followed.</summary>
    private static List<PlacementLocation> Arrange(List<PlacementLocation> locations, IReadOnlyList<string> order)
    {
        var arranged = order.Select(id => locations.First(l => l.Id == id)).ToList();
        for (var i = 0; i < locations.Count; i++)
        {
            if (!order.Contains(locations[i].Id))
            {
                arranged.Insert(i == 0 ? 0 : arranged.IndexOf(locations[i - 1]) + 1, locations[i]);
            }
        }

        return arranged;
    }

    private static PlacementLocation? Find(IReadOnlyList<PlacementLocation> list, string id) => list.FirstOrDefault(l => l.Id == id);
}
