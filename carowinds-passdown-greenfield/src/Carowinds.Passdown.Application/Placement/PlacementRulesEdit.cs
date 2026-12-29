namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 43D2A: one intended change to the location rules file.</summary>
public abstract record PlacementRuleChange;

/// <summary>A location's operating rule from a date on. <paramref name="Expected"/> is the rule history the editor read.</summary>
public sealed record PlacementLocationRuleChange(string LocationId, IReadOnlyList<PlacementRuleVersion> Expected, PlacementLocationRule Rule, DateOnly EffectiveFrom) : PlacementRuleChange;

/// <summary>Stores the colour a location shows, only if it has none stored. Never replaces one.</summary>
public sealed record PlacementMissingColorChange(string LocationId, string ColorHex) : PlacementRuleChange;

/// <summary>
/// The choice for one location on one date: replaces the single-date exceptions with the ids <paramref name="ExpectedIds"/> by
/// <paramref name="Exception"/>, or by nothing when null.
/// </summary>
public sealed record PlacementDateChoiceChange(string LocationId, DateOnly Date, IReadOnlyList<string> ExpectedIds, PlacementLocationException? Exception) : PlacementRuleChange;

public sealed record PlacementAddExceptionChange(PlacementLocationException Exception) : PlacementRuleChange;

/// <summary>An exception is never edited, only added and removed, so removing one that is already gone needs nothing.</summary>
public sealed record PlacementRemoveExceptionChange(string ExceptionId) : PlacementRuleChange;

/// <summary>Phase 43D2A: the rules as saved afterwards. With conflicts (the changes that ran into a newer one) nothing was changed.</summary>
public sealed record PlacementRulesEditResult(PlacementRuleSet Rules, bool Changed, IReadOnlyList<PlacementRuleChange> Conflicts);

/// <summary>
/// Phase 43D2A (approved Phase 43C design, hazard H2): one action on the location rules — never the whole rule set. Applied to
/// the rules as saved at that moment; all or nothing. What the rules mean is decided where it always was
/// (<see cref="PlacementRuleSet"/>, <see cref="PlacementLocationRuleEvaluator"/>).
/// </summary>
public sealed record PlacementRulesEdit(IReadOnlyList<PlacementRuleChange> Changes)
{
    public PlacementRulesEditResult ApplyTo(PlacementRuleSet saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var rules = saved;
        var conflicts = new List<PlacementRuleChange>();
        foreach (var change in Changes)
        {
            switch (change)
            {
                case PlacementLocationRuleChange rule:
                    var updated = rules.WithRule(rule.LocationId, rule.Rule, rule.EffectiveFrom);
                    if (ReferenceEquals(updated, rules))
                    {
                        break; // already that rule from that date on
                    }

                    if (SameHistory(rules.For(rule.LocationId)?.Versions ?? [], rule.Expected))
                    {
                        rules = updated;
                    }
                    else
                    {
                        conflicts.Add(change);
                    }

                    break;

                case PlacementMissingColorChange color:
                    if (rules.For(color.LocationId)?.ColorHex is null)
                    {
                        rules = rules.WithColor(color.LocationId, color.ColorHex);
                    }

                    break;

                case PlacementDateChoiceChange choice:
                    var current = rules.Exceptions.Where(e => e.LocationId == choice.LocationId && e.IsSingleDate && e.From == choice.Date).ToArray();
                    if (current.Select(e => e.Id).Order(StringComparer.Ordinal).SequenceEqual(choice.ExpectedIds.Order(StringComparer.Ordinal)))
                    {
                        rules = current.Aggregate(rules, (r, e) => r.WithoutException(e.Id));
                        rules = choice.Exception is { } added ? rules.WithException(added) : rules;
                    }
                    else if (choice.Exception is null ? current.Length > 0 : current.Length != 1 || current[0].State != choice.Exception.State)
                    {
                        conflicts.Add(change); // a different choice was made for this date meanwhile
                    }

                    break;

                case PlacementAddExceptionChange add:
                    if (rules.Exceptions.All(e => e.Id != add.Exception.Id))
                    {
                        rules = rules.WithException(add.Exception);
                    }

                    break;

                case PlacementRemoveExceptionChange remove:
                    if (rules.Exceptions.Any(e => e.Id == remove.ExceptionId))
                    {
                        rules = rules.WithoutException(remove.ExceptionId);
                    }

                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(saved), change, "Unknown change.");
            }
        }

        return conflicts.Count > 0
            ? new PlacementRulesEditResult(saved, false, conflicts)
            : new PlacementRulesEditResult(rules, !ReferenceEquals(rules, saved), []);
    }

    private static bool SameHistory(IReadOnlyList<PlacementRuleVersion> one, IReadOnlyList<PlacementRuleVersion> other) =>
        one.Count == other.Count && one.Zip(other).All(p => p.First.EffectiveFrom == p.Second.EffectiveFrom && p.First.Rule.SameAs(p.Second.Rule));
}
