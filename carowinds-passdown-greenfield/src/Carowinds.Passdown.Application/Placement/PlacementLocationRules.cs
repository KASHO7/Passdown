using System.Globalization;

namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40C (spec §24A.10): how a location's normal operating status is decided.</summary>
public enum PlacementRuleKind
{
    /// <summary>No automatic status: the user assigns names or closes the location.</summary>
    Manual,

    /// <summary>Operates whenever the park operates (public, manual hours or private buyout); closed when the park is confirmed closed.</summary>
    FollowsPark,

    /// <summary>Like <see cref="FollowsPark"/>, but only on the chosen weekdays.</summary>
    Weekdays,

    /// <summary>Operates inside configured date ranges, each with its own weekdays.</summary>
    Seasonal,

    /// <summary>Closed with no end date until the user changes the rule. Different from hiding the location.</summary>
    ClosedUntilReopened,
}

/// <summary>
/// Phase 40C: one seasonal date range. <see cref="End"/> null means open-ended (still operating, last day not known).
/// An empty <see cref="Weekdays"/> means every day of the week.
/// </summary>
public sealed record PlacementSeason(DateOnly Start, DateOnly? End, IReadOnlyList<DayOfWeek> Weekdays)
{
    public bool Contains(DateOnly date) => date >= Start && (End is null || date <= End.Value);

    public bool OperatesOn(DayOfWeek day) => Weekdays.Count == 0 || Weekdays.Contains(day);
}

/// <summary>
/// Phase 40C: a location's operating rule. <see cref="Weekdays"/> applies to <see cref="PlacementRuleKind.Weekdays"/>;
/// <see cref="Seasons"/> to <see cref="PlacementRuleKind.Seasonal"/>. <see cref="RequiresParkOperating"/> (Weekdays and
/// Seasonal) closes the location on dates the park is confirmed closed.
/// </summary>
public sealed record PlacementLocationRule(
    PlacementRuleKind Kind,
    IReadOnlyList<DayOfWeek> Weekdays,
    IReadOnlyList<PlacementSeason> Seasons,
    bool RequiresParkOperating = true)
{
    public static PlacementLocationRule Manual { get; } = new(PlacementRuleKind.Manual, [], []);

    public static PlacementLocationRule FollowsPark { get; } = new(PlacementRuleKind.FollowsPark, [], []);

    public static PlacementLocationRule ClosedUntilReopened { get; } = new(PlacementRuleKind.ClosedUntilReopened, [], []);

    public static PlacementLocationRule SeasonalWithoutDates { get; } = new(PlacementRuleKind.Seasonal, [], []);

    /// <summary>Value equality over contents (records compare lists by reference).</summary>
    public bool SameAs(PlacementLocationRule other) =>
        other is not null
        && Kind == other.Kind
        && RequiresParkOperating == other.RequiresParkOperating
        && Weekdays.Order().SequenceEqual(other.Weekdays.Order())
        && Seasons.Count == other.Seasons.Count
        && Seasons.Zip(other.Seasons).All(pair =>
            pair.First.Start == pair.Second.Start
            && pair.First.End == pair.Second.End
            && pair.First.Weekdays.Order().SequenceEqual(pair.Second.Weekdays.Order()));
}

/// <summary>
/// Phase 40C (spec §24A.12, history): a rule in effect from <see cref="EffectiveFrom"/> until the next version. Changing
/// a rule adds a version, so earlier dates keep the status they had.
/// </summary>
public sealed record PlacementRuleVersion(DateOnly EffectiveFrom, PlacementLocationRule Rule);

/// <summary>Phase 40C (spec §24A.11): what a manual exception does.</summary>
public enum PlacementExceptionState
{
    /// <summary>Use the location's rule (cancels a wider exception for these dates).</summary>
    Follow,
    Open,
    Closed,
}

/// <summary>
/// Phase 40C (spec §24A.11): a manual exception for one location on one date (<see cref="From"/> equals
/// <see cref="To"/>) or a date range.
/// </summary>
public sealed record PlacementLocationException(
    string Id,
    string LocationId,
    DateOnly From,
    DateOnly To,
    PlacementExceptionState State,
    DateTimeOffset CreatedAt)
{
    public bool IsSingleDate => From == To;

    public bool Covers(DateOnly date) => date >= From && date <= To;

    public int DayCount => To.DayNumber - From.DayNumber + 1;
}

/// <summary>Phase 40C: one location's stored colour and rule history (keyed by the stable location id).</summary>
public sealed record PlacementLocationSettings(string LocationId, string? ColorHex, IReadOnlyList<PlacementRuleVersion> Versions)
{
    /// <summary>The rule in effect on <paramref name="date"/>: the latest version starting on or before it; Manual before any version.</summary>
    public PlacementLocationRule RuleOn(DateOnly date) =>
        Versions.Where(v => v.EffectiveFrom <= date).OrderBy(v => v.EffectiveFrom).LastOrDefault()?.Rule
        ?? PlacementLocationRule.Manual;
}

/// <summary>
/// Phase 40C (spec §24A.10–12): every location's operating rules, colours and manual exceptions. Stored apart from the
/// placements themselves (<see cref="IPlacementRulesStore"/>).
/// </summary>
public sealed record PlacementRuleSet(IReadOnlyList<PlacementLocationSettings> Locations, IReadOnlyList<PlacementLocationException> Exceptions)
{
    public static PlacementRuleSet Empty { get; } = new([], []);

    /// <summary>
    /// The rules a new installation starts with (owner decision 2026-12-11): Access Control, Guest Services and Toll Plaza
    /// follow the park; Waterpark Gate is seasonal with no season dates yet (nothing invented); everything else is manual.
    /// They apply from the start of history, because a status never changes a saved name.
    /// </summary>
    public static PlacementRuleSet Defaults { get; } = new(
        [
            Initial("access-control", PlacementLocationRule.FollowsPark),
            Initial("guest-services", PlacementLocationRule.FollowsPark),
            Initial("toll-plaza", PlacementLocationRule.FollowsPark),
            Initial("waterpark-gate", PlacementLocationRule.SeasonalWithoutDates),
        ],
        []);

    public PlacementLocationSettings? For(string locationId) =>
        Locations.FirstOrDefault(l => string.Equals(l.LocationId, locationId, StringComparison.Ordinal));

    public PlacementLocationRule RuleOn(string locationId, DateOnly date) => For(locationId)?.RuleOn(date) ?? PlacementLocationRule.Manual;

    /// <summary>
    /// Sets <paramref name="locationId"/>'s rule from <paramref name="effectiveFrom"/> on. Earlier versions are kept, so
    /// earlier dates keep their status; a version starting on or after <paramref name="effectiveFrom"/> is replaced.
    /// Returns this set unchanged when the rule already in effect is the same.
    /// </summary>
    public PlacementRuleSet WithRule(string locationId, PlacementLocationRule rule, DateOnly effectiveFrom)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var existing = For(locationId);
        if (existing is not null && existing.RuleOn(effectiveFrom).SameAs(rule)
            && !existing.Versions.Any(v => v.EffectiveFrom > effectiveFrom))
        {
            return this;
        }

        var versions = (existing?.Versions ?? [])
            .Where(v => v.EffectiveFrom < effectiveFrom)
            .Append(new PlacementRuleVersion(effectiveFrom, rule))
            .OrderBy(v => v.EffectiveFrom)
            .ToArray();
        return WithSettings(new PlacementLocationSettings(locationId, existing?.ColorHex, versions));
    }

    public PlacementRuleSet WithColor(string locationId, string colorHex)
    {
        var existing = For(locationId);
        return WithSettings(new PlacementLocationSettings(locationId, colorHex, existing?.Versions ?? []));
    }

    public PlacementRuleSet WithException(PlacementLocationException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.To < exception.From)
        {
            throw new ArgumentException("An exception cannot end before it starts.", nameof(exception));
        }

        return this with { Exceptions = Exceptions.Where(e => e.Id != exception.Id).Append(exception).ToArray() };
    }

    public PlacementRuleSet WithoutException(string exceptionId) =>
        this with { Exceptions = Exceptions.Where(e => e.Id != exceptionId).ToArray() };

    /// <summary>The id of a new exception. Phase 43D2A: random, like <see cref="PlacementDefaults.NewLocationId"/>.</summary>
    public static string NewExceptionId() => $"x{Guid.NewGuid():N}";

    /// <summary>Phase 43D2A: this set with one location's colour and rule history as they are in <paramref name="other"/>.</summary>
    public PlacementRuleSet WithLocationFrom(PlacementRuleSet other, string locationId)
    {
        ArgumentNullException.ThrowIfNull(other);
        return WithSettings(other.For(locationId) ?? new PlacementLocationSettings(locationId, null, []));
    }

    /// <summary>Phase 43D2B: this set with one location's colour and whole rule history replaced.</summary>
    public PlacementRuleSet WithLocation(PlacementLocationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return WithSettings(settings);
    }

    private PlacementRuleSet WithSettings(PlacementLocationSettings settings) => this with
    {
        Locations = Locations.Any(l => l.LocationId == settings.LocationId)
            ? Locations.Select(l => l.LocationId == settings.LocationId ? settings : l).ToArray()
            : Locations.Append(settings).ToArray(),
    };

    private static PlacementLocationSettings Initial(string id, PlacementLocationRule rule) =>
        new(id, null, [new PlacementRuleVersion(DateOnly.MinValue, rule)]);
}

/// <summary>Phase 40C: a location's operating status on one date.</summary>
public enum PlacementLocationStatus
{
    /// <summary>No automatic status (manual rule, or a seasonal rule with no dates yet).</summary>
    Manual,

    Operating,

    Closed,

    /// <summary>The rule depends on the park and the park's hours are not known.</summary>
    Unknown,
}

/// <summary>Phase 40C: what decided a location's status.</summary>
public enum PlacementStatusSource
{
    Rule,

    /// <summary>The date's own Closed choice saved with the placement (the long-standing per-date Closed tick).</summary>
    DateClosed,

    DateException,

    RangeException,
}

/// <summary>Phase 40C: a location's status on a date and the reason, in words, for showing to the user.</summary>
public sealed record PlacementLocationState(PlacementLocationStatus Status, PlacementStatusSource Source, string Reason, PlacementLocationException? Exception = null)
{
    public bool IsClosed => Status == PlacementLocationStatus.Closed;

    /// <summary>Closed by a rule or exception rather than by the date's own Closed choice.</summary>
    public bool IsAutomaticallyClosed => IsClosed && Source != PlacementStatusSource.DateClosed;

    /// <summary>Open because of the rule (not an exception).</summary>
    public bool IsOpenByRule => Status == PlacementLocationStatus.Operating && Source == PlacementStatusSource.Rule;
}

/// <summary>
/// Phase 40C (spec §24A.11): decides a location's status on a date. Pure; no I/O. Precedence:
/// 1. the date's own Closed choice saved with its placement, or a single-date exception;
/// 2. a date-range exception — when several cover the date, the shortest wins, then the most recently created;
/// 3. the location's rule in effect on that date, which may use the park's effective status as an input.
/// A Follow exception skips the levels above it and uses the rule. Statuses never add, change or remove names.
/// </summary>
public static class PlacementLocationRuleEvaluator
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    public static PlacementLocationState Evaluate(
        string locationId,
        DateOnly date,
        PlacementParkDay park,
        PlacementRuleSet rules,
        bool closedOnDate = false)
    {
        ArgumentNullException.ThrowIfNull(park);
        ArgumentNullException.ThrowIfNull(rules);

        if (closedOnDate)
        {
            return new PlacementLocationState(PlacementLocationStatus.Closed, PlacementStatusSource.DateClosed, "Closed for this date");
        }

        var covering = rules.Exceptions
            .Where(e => string.Equals(e.LocationId, locationId, StringComparison.Ordinal) && e.Covers(date))
            .ToArray();

        var single = covering.Where(e => e.IsSingleDate).OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id, StringComparer.Ordinal).FirstOrDefault();
        if (single is not null)
        {
            return single.State switch
            {
                PlacementExceptionState.Open => new PlacementLocationState(PlacementLocationStatus.Operating, PlacementStatusSource.DateException, "Open for this date (exception)", single),
                PlacementExceptionState.Closed => new PlacementLocationState(PlacementLocationStatus.Closed, PlacementStatusSource.DateException, "Closed for this date (exception)", single),
                _ => EvaluateRule(rules.RuleOn(locationId, date), date, park),
            };
        }

        var range = covering
            .Where(e => !e.IsSingleDate)
            .OrderBy(e => e.DayCount)
            .ThenByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (range is not null && range.State != PlacementExceptionState.Follow)
        {
            var span = $"{Short(range.From)} – {Short(range.To)}";
            return range.State == PlacementExceptionState.Open
                ? new PlacementLocationState(PlacementLocationStatus.Operating, PlacementStatusSource.RangeException, $"Open {span} (exception)", range)
                : new PlacementLocationState(PlacementLocationStatus.Closed, PlacementStatusSource.RangeException, $"Closed {span} (exception)", range);
        }

        return EvaluateRule(rules.RuleOn(locationId, date), date, park);
    }

    /// <summary>The rule alone (level 3).</summary>
    public static PlacementLocationState EvaluateRule(PlacementLocationRule rule, DateOnly date, PlacementParkDay park)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(park);
        switch (rule.Kind)
        {
            case PlacementRuleKind.ClosedUntilReopened:
                return Rule(PlacementLocationStatus.Closed, "Closed until reopened");

            case PlacementRuleKind.FollowsPark:
                return WithPark(park, "Open with the park");

            case PlacementRuleKind.Weekdays:
                if (rule.Weekdays.Count > 0 && !rule.Weekdays.Contains(date.DayOfWeek))
                {
                    return Rule(PlacementLocationStatus.Closed, $"Closed on {Plural(date.DayOfWeek)}");
                }

                return rule.RequiresParkOperating ? WithPark(park, "Open with the park") : Rule(PlacementLocationStatus.Operating, $"Open on {Plural(date.DayOfWeek)}");

            case PlacementRuleKind.Seasonal:
                if (rule.Seasons.Count == 0)
                {
                    return Rule(PlacementLocationStatus.Manual, "Seasonal — no season dates set");
                }

                var season = rule.Seasons.Where(s => s.Contains(date)).OrderByDescending(s => s.Start).FirstOrDefault();
                if (season is null)
                {
                    var next = rule.Seasons.Where(s => s.Start > date).OrderBy(s => s.Start).FirstOrDefault();
                    var last = rule.Seasons.Where(s => s.End is { } end && end < date).OrderByDescending(s => s.End).FirstOrDefault();
                    var reason = next is not null
                        ? $"Closed for the season — reopens {Short(next.Start)}"
                        : last?.End is { } lastDay
                            ? $"Closed for the season — last day was {Short(lastDay)}"
                            : "Closed for the season";
                    return Rule(PlacementLocationStatus.Closed, reason);
                }

                if (!season.OperatesOn(date.DayOfWeek))
                {
                    return Rule(PlacementLocationStatus.Closed, $"Closed on {Plural(date.DayOfWeek)} this season");
                }

                return rule.RequiresParkOperating ? WithPark(park, "Open — in season") : Rule(PlacementLocationStatus.Operating, "Open — in season");

            default:
                return Rule(PlacementLocationStatus.Manual, string.Empty);
        }
    }

    private static PlacementLocationState WithPark(PlacementParkDay park, string openReason) => park.Status switch
    {
        PlacementParkStatus.Operating => Rule(
            PlacementLocationStatus.Operating,
            park.IsPrivateBuyout ? openReason + " (private buyout)" : openReason),
        PlacementParkStatus.Closed => Rule(PlacementLocationStatus.Closed, "Closed — park closed"),
        _ => Rule(PlacementLocationStatus.Unknown, "Depends on park hours, which aren't known yet"),
    };

    private static PlacementLocationState Rule(PlacementLocationStatus status, string reason) =>
        new(status, PlacementStatusSource.Rule, reason);

    private static string Short(DateOnly date) => date.ToString("MMM d", UnitedStates);

    private static string Plural(DayOfWeek day) => UnitedStates.DateTimeFormat.GetDayName(day) + "s";
}

/// <summary>
/// Phase 40C (spec §24A.12): local storage for location rules, colours and exceptions — a separate file beside the
/// placements, so an earlier build (which rewrites the placement file from its own format) never drops them.
/// </summary>
public interface IPlacementRulesStore
{
    /// <summary>
    /// Never throws. No file returns <see cref="PlacementRuleSet.Defaults"/>. A file that exists but cannot be read
    /// returns <see cref="PlacementRuleSet.Empty"/> (every location manual) with <c>IsReadable</c> false, and saves are
    /// then refused so the file is never replaced.
    /// </summary>
    Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 43D2A: makes only the edit's own changes to the rules as saved at that moment (the defaults when there is no file),
    /// or none of them when one runs into a newer change. Throws on an I/O failure, and refuses a file that can't be read or
    /// whose ids are not unique.
    /// </summary>
    Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default);
}

/// <summary>Phase 40C: what <see cref="IPlacementRulesStore.LoadAsync"/> found.</summary>
public sealed record PlacementRulesLoadResult(PlacementRuleSet Rules, bool IsReadable, bool Existed)
{
    /// <summary>Phase 43D2A: the exact state of the file.</summary>
    public PlacementFileStatus Status { get; init; } = !IsReadable ? PlacementFileStatus.Malformed : Existed ? PlacementFileStatus.Valid : PlacementFileStatus.Missing;
}
