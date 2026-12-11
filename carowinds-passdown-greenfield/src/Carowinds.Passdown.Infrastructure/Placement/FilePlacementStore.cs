using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40 (spec §24A.8): <see cref="IPlacementStore"/> backed by one local JSON file, <c>admissions-placement.json</c>,
/// under <see cref="AppPaths.LocalApplicationDataDirectory"/> — the same flat-file convention and atomic writer as the
/// Morning Message; no SQLite table, no migration, never in the Personal Sync folder. Every date is kept (no expiry).
/// Because the file is the only copy of that history, a file that exists but cannot be read is never replaced: saves
/// throw instead, and reads return nothing. Names are never logged. Writes are serialized.
/// </summary>
public sealed class FilePlacementStore(string filePath, ILogger<FilePlacementStore>? logger = null) : IPlacementStore
{
    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "admissions-placement.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; } = filePath;

    public async Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        var stored = file?.Locations?
            .Where(l => !string.IsNullOrWhiteSpace(l?.Id) && !string.IsNullOrWhiteSpace(l?.Name))
            .Select(l => new PlacementLocation(l!.Id!, l.Name!.Trim(), l.IsHidden ?? false))
            .DistinctBy(l => l.Id, StringComparer.Ordinal)
            .ToArray();
        return stored is { Length: > 0 } ? stored : PlacementDefaults.Locations;
    }

    public Task SaveLocationsAsync(IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(locations);
        return UpdateAsync(file =>
        {
            var entries = locations.Select(l => new LocationEntry(l.Id, l.Name, l.IsHidden)).ToList();
            return (file with { Locations = entries }, true);
        }, cancellationToken);
    }

    public async Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        return file?.Dates is { } dates && dates.TryGetValue(Key(date), out var entry) && entry is not null
            ? ToDay(entry)
            : PlacementDay.Empty;
    }

    public Task SaveDayAsync(DateOnly date, PlacementDay day, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(day);
        return UpdateAsync(file =>
        {
            var dates = Copy(file.Dates);
            if (day.IsEmpty)
            {
                dates.Remove(Key(date));
            }
            else
            {
                dates[Key(date)] = ToEntry(day);
            }

            return (file with { Dates = dates }, true);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<DateOnly>> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(days);
        var saved = new List<DateOnly>();
        await UpdateAsync(file =>
        {
            var dates = Copy(file.Dates);
            foreach (var (date, day) in days.OrderBy(pair => pair.Key))
            {
                if (day.IsEmpty || (dates.TryGetValue(Key(date), out var existing) && existing is not null && !ToDay(existing).IsEmpty))
                {
                    continue;
                }

                dates[Key(date)] = ToEntry(day);
                saved.Add(date);
            }

            return (file with { Dates = dates }, saved.Count > 0);
        }, cancellationToken).ConfigureAwait(false);
        return saved;
    }

    public async Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<DateOnly, PlacementDay>();
        foreach (var (key, entry) in file?.Dates ?? [])
        {
            if (entry is not null && TryParse(key, out var date) && date >= from && date <= to)
            {
                var day = ToDay(entry);
                if (!day.IsEmpty)
                {
                    result[date] = day;
                }
            }
        }

        return result;
    }

    public async Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (key, entry) in (file?.Dates ?? []).OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
        {
            if (entry is not null && TryParse(key, out var found) && found < date)
            {
                var day = ToDay(entry);
                if (!day.IsEmpty)
                {
                    return (found, day);
                }
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var spelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (file?.Dates ?? []).Values)
        {
            if (entry is null)
            {
                continue;
            }

            var day = ToDay(entry);
            foreach (var name in day.Assignments.Where(a => !a.IsClosed).SelectMany(a => new[] { a.Open, a.Close }).Concat(day.Breakers))
            {
                foreach (var part in SplitNames(name))
                {
                    counts[part] = counts.GetValueOrDefault(part) + 1;
                    spelling.TryAdd(part, part);
                }
            }
        }

        return counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => spelling[pair.Key])
            .ToArray();
    }

    /// <summary>"A. Lopez/M. Hunt" is two people; "Closed" and "None" are not names.</summary>
    internal static IEnumerable<string> SplitNames(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield break;
        }

        foreach (var part in value.Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 1
                && !part.Equals("Closed", StringComparison.OrdinalIgnoreCase)
                && !part.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                yield return part;
            }
        }
    }

    private async Task UpdateAsync(Func<StoreFile, (StoreFile File, bool Changed)> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await ReadForUpdateAsync(cancellationToken).ConfigureAwait(false);
            var (updated, changed) = change(current);
            if (!changed)
            {
                return;
            }

            var json = JsonSerializer.Serialize(updated with { Version = 1 }, Options);
            await AtomicFileWriter.WriteTextAsync(FilePath, json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A missing file starts empty; an existing file that cannot be read stops the save (history is never replaced).</summary>
    private async Task<StoreFile> ReadForUpdateAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return new StoreFile(1, null, null);
        }

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<StoreFile>(json, Options) ?? throw new InvalidDataException("Placement file is empty.");
        }
        catch (JsonException ex)
        {
            logger?.LogError("Placement file could not be read ({ExceptionType}); not saving over it.", ex.GetType().Name);
            throw new InvalidDataException("The placement file on this computer could not be read, so it was not changed.", ex);
        }
    }

    private async Task<StoreFile?> TryReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<StoreFile>(json, Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("Placement file could not be read ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    private static Dictionary<string, DayEntry?> Copy(Dictionary<string, DayEntry?>? dates) =>
        new(dates ?? [], StringComparer.Ordinal);

    private static PlacementDay ToDay(DayEntry entry) => new(
        (entry.Assignments ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a?.LocationId))
            .Select(a => new PlacementAssignment(a!.LocationId!, a.Open ?? string.Empty, a.Close ?? string.Empty, a.IsClosed ?? false))
            .ToArray(),
        entry.Breakers?.Select(b => b ?? string.Empty).ToArray() ?? []);

    private static DayEntry ToEntry(PlacementDay day) => new(
        day.Assignments.Select(a => (AssignmentEntry?)new AssignmentEntry(a.LocationId, a.Open.Trim(), a.Close.Trim(), a.IsClosed)).ToList(),
        day.Breakers.Select(b => (string?)b).ToList());

    private static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryParse(string key, out DateOnly date) =>
        DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private sealed record StoreFile(int? Version, List<LocationEntry>? Locations, Dictionary<string, DayEntry?>? Dates);

    private sealed record LocationEntry(string? Id, string? Name, bool? IsHidden);

    private sealed record DayEntry(List<AssignmentEntry?>? Assignments, List<string?>? Breakers);

    private sealed record AssignmentEntry(string? LocationId, string? Open, string? Close, bool? IsClosed);
}
