using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40C (spec §24A.12): <see cref="IPlacementRulesStore"/> backed by <c>admissions-placement-rules.json</c>, beside
/// <c>admissions-placement.json</c> under <see cref="AppPaths.LocalApplicationDataDirectory"/>. It is a separate file on
/// purpose: the placement file keeps its version 1 format unchanged, and an earlier build — which rewrites that file from
/// its own record type — never touches (and so never drops) the rules. Same safety rules as the placement store: atomic
/// writes, serialized saves, and a file that exists but cannot be read is never replaced. Holds no names.
/// </summary>
public sealed class FilePlacementRulesStore(string filePath, ILogger<FilePlacementRulesStore>? logger = null) : IPlacementRulesStore
{
    public const int CurrentVersion = 1;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "admissions-placement-rules.json");

    private readonly PlacementJsonFile<StoreFile> _file = new(filePath, "The placement rules file", CurrentVersion, f => f.Version, logger);

    public string FilePath { get; } = filePath;

    public async Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var (status, file) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        return status switch
        {
            PlacementFileStatus.Missing => new PlacementRulesLoadResult(PlacementRuleSet.Defaults, IsReadable: true, Existed: false),
            PlacementFileStatus.Valid => new PlacementRulesLoadResult(ToRules(file!), IsReadable: true, Existed: true)
            {
                Status = HasRepeatedIds(file!) ? PlacementFileStatus.ConflictingIds : PlacementFileStatus.Valid,
            },
            _ => new PlacementRulesLoadResult(PlacementRuleSet.Empty, IsReadable: false, Existed: true) { Status = status },
        };
    }

    public async Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        PlacementRulesEditResult? result = null;
        await _file.UpdateAsync(file =>
        {
            if (file is not null && HasRepeatedIds(file))
            {
                throw new InvalidDataException("Two entries in the placement rules file share one id, so it was not changed.");
            }

            var saved = file is null ? PlacementRuleSet.Defaults : ToRules(file);
            result = edit.ApplyTo(saved);
            return result.Changed ? Merge(file, saved, result.Rules) : null;
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    /// <summary>Phase 43D2B: writes received values in the same one-at-a-time step as any save; returning the same instance changes nothing.</summary>
    internal Task UpdateAsync(Func<PlacementRuleSet, PlacementRuleSet> change, CancellationToken cancellationToken) => _file.UpdateAsync(file =>
    {
        if (file is not null && HasRepeatedIds(file))
        {
            throw new InvalidDataException("Two entries in the placement rules file share one id, so it was not changed.");
        }

        var saved = file is null ? PlacementRuleSet.Defaults : ToRules(file);
        var updated = change(saved);
        return ReferenceEquals(updated, saved) ? null : Merge(file, saved, updated);
    }, cancellationToken);

    private static bool HasRepeatedIds(StoreFile file) =>
        (file.Locations ?? []).Select(l => l?.LocationId).Where(id => !string.IsNullOrWhiteSpace(id)).GroupBy(id => id, StringComparer.Ordinal).Any(g => g.Count() > 1)
        || (file.Exceptions ?? []).Select(e => e?.Id).Where(id => !string.IsNullOrWhiteSpace(id)).GroupBy(id => id, StringComparer.Ordinal).Any(g => g.Count() > 1);

    /// <summary>
    /// The new content: what the edit changed is written, every other entry stays exactly as it was read, including one that
    /// isn't understood (it is ignored when reading, but not this edit's to delete). An edit only adds and removes exceptions, but
    /// combining two locations moves one's date ranges to the other, under the same ids.
    /// </summary>
    private static StoreFile Merge(StoreFile? file, PlacementRuleSet before, PlacementRuleSet after)
    {
        var written = ToFile(after);
        if (file is null)
        {
            return written;
        }

        var locations = written.Locations!.Select(l => ReferenceEquals(before.For(l!.LocationId!), after.For(l.LocationId!))
            ? (file.Locations ?? []).First(o => o?.LocationId == l.LocationId)
            : l);
        var known = before.Exceptions.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var now = after.Exceptions.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var exceptions = written.Exceptions!.Select(e => known.GetValueOrDefault(e!.Id!) == now[e.Id!] ? file.Exceptions!.First(o => o?.Id == e.Id) : e);
        return new StoreFile(
            CurrentVersion,
            [.. locations, .. (file.Locations ?? []).Where(l => string.IsNullOrWhiteSpace(l?.LocationId))],
            [.. exceptions, .. (file.Exceptions ?? []).Where(e => e?.Id is null || !known.ContainsKey(e.Id))]);
    }

    private static PlacementRuleSet ToRules(StoreFile file)
    {
        var locations = (file.Locations ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l?.LocationId))
            .DistinctBy(l => l!.LocationId, StringComparer.Ordinal)
            .Select(l => new PlacementLocationSettings(
                l!.LocationId!,
                IsColor(l.Color) ? l.Color : null,
                (l.Rules ?? [])
                    .Where(v => v is not null)
                    .Select(v => new PlacementRuleVersion(ParseDate(v!.EffectiveFrom) ?? DateOnly.MinValue, ToRule(v)))
                    .OrderBy(v => v.EffectiveFrom)
                    .ToArray()))
            .ToArray();

        var exceptions = (file.Exceptions ?? [])
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Id) && !string.IsNullOrWhiteSpace(e.LocationId)
                && ParseDate(e.From) is not null && ParseDate(e.To) is { } to && to >= ParseDate(e.From)!.Value)
            .DistinctBy(e => e!.Id, StringComparer.Ordinal)
            .Select(e => new PlacementLocationException(
                e!.Id!,
                e.LocationId!,
                ParseDate(e.From)!.Value,
                ParseDate(e.To)!.Value,
                Enum.TryParse<PlacementExceptionState>(e.State, out var state) ? state : PlacementExceptionState.Follow,
                e.CreatedAt ?? DateTimeOffset.MinValue))
            .ToArray();

        return new PlacementRuleSet(locations, exceptions);
    }

    private static PlacementLocationRule ToRule(RuleEntry entry) => new(
        Enum.TryParse<PlacementRuleKind>(entry.Kind, out var kind) ? kind : PlacementRuleKind.Manual,
        Days(entry.Weekdays),
        (entry.Seasons ?? [])
            .Where(s => s is not null && ParseDate(s.Start) is not null)
            .Select(s => new PlacementSeason(ParseDate(s!.Start)!.Value, ParseDate(s.End), Days(s.Weekdays)))
            .OrderBy(s => s.Start)
            .ToArray(),
        entry.RequiresParkOperating ?? true);

    private static StoreFile ToFile(PlacementRuleSet rules) => new(
        CurrentVersion,
        rules.Locations
            .Select(l => (LocationEntry?)new LocationEntry(
                l.LocationId,
                l.ColorHex,
                l.Versions.Select(v => (RuleEntry?)new RuleEntry(
                    v.EffectiveFrom == DateOnly.MinValue ? null : Format(v.EffectiveFrom),
                    v.Rule.Kind.ToString(),
                    v.Rule.Weekdays.Order().Select(d => (string?)d.ToString()).ToList(),
                    v.Rule.Seasons.Select(s => (SeasonEntry?)new SeasonEntry(Format(s.Start), s.End is { } end ? Format(end) : null, s.Weekdays.Order().Select(d => (string?)d.ToString()).ToList())).ToList(),
                    v.Rule.RequiresParkOperating)).ToList()))
            .ToList(),
        rules.Exceptions
            .OrderBy(e => e.From)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => (ExceptionEntry?)new ExceptionEntry(e.Id, e.LocationId, Format(e.From), Format(e.To), e.State.ToString(), e.CreatedAt))
            .ToList());

    private static IReadOnlyList<DayOfWeek> Days(List<string?>? values) =>
        (values ?? []).Select(v => Enum.TryParse<DayOfWeek>(v, out var day) ? (DayOfWeek?)day : null)
            .Where(d => d is not null)
            .Select(d => d!.Value)
            .Distinct()
            .Order()
            .ToArray();

    private static bool IsColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private sealed record StoreFile(int? Version, List<LocationEntry?>? Locations, List<ExceptionEntry?>? Exceptions);

    /// <summary>EffectiveFrom null means "from the start of history".</summary>
    private sealed record RuleEntry(string? EffectiveFrom, string? Kind, List<string?>? Weekdays, List<SeasonEntry?>? Seasons, bool? RequiresParkOperating);

    private sealed record SeasonEntry(string? Start, string? End, List<string?>? Weekdays);

    private sealed record LocationEntry(string? LocationId, string? Color, List<RuleEntry?>? Rules);

    private sealed record ExceptionEntry(string? Id, string? LocationId, string? From, string? To, string? State, DateTimeOffset? CreatedAt);
}
