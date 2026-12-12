using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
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

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; } = filePath;

    public async Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return new PlacementRulesLoadResult(PlacementRuleSet.Defaults, IsReadable: true, Existed: false);
        }

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            var file = JsonSerializer.Deserialize<StoreFile>(json, Options) ?? throw new InvalidDataException("empty");
            if (file.Version is > CurrentVersion)
            {
                // A newer build wrote this file: show every location as manual and refuse to save over it.
                logger?.LogWarning("Placement rules file is from a newer version ({Version}); not changing it.", file.Version);
                return new PlacementRulesLoadResult(PlacementRuleSet.Empty, IsReadable: false, Existed: true);
            }

            return new PlacementRulesLoadResult(ToRules(file), IsReadable: true, Existed: true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or FormatException)
        {
            logger?.LogWarning("Placement rules file could not be read ({ExceptionType}).", ex.GetType().Name);
            return new PlacementRulesLoadResult(PlacementRuleSet.Empty, IsReadable: false, Existed: true);
        }
    }

    public async Task SaveAsync(PlacementRuleSet rules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(FilePath))
            {
                var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
                if (!current.IsReadable)
                {
                    throw new InvalidDataException("The placement rules file on this computer could not be read, so it was not changed.");
                }
            }

            var json = JsonSerializer.Serialize(ToFile(rules), Options);
            await AtomicFileWriter.WriteTextAsync(FilePath, json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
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
