using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40 (spec §24A.8): <see cref="IPlacementStore"/> backed by one local JSON file, <c>admissions-placement.json</c>,
/// under <see cref="AppPaths.LocalApplicationDataDirectory"/> — the same flat-file convention and atomic writer as the
/// Morning Message; no SQLite table, no migration, never in the Personal Sync folder. Every date is kept (no expiry).
/// Because the file is the only copy of that history, a file that exists but cannot be read is never replaced: saves
/// throw instead, and reads return nothing. Names are never logged. Phase 43D1: reads and whole read-change-write saves
/// take turns, so no save starts from a copy another save is replacing, and no read has the file open while it is replaced
/// (Windows refuses that). Phase 43D2A: so do two running copies of the app (<see cref="PlacementFileLock"/>), and a file
/// from a newer version is refused like a damaged one. Phase 43D4A: a save that puts a name at Admissions One asks the roster within the
/// same step, holding the roster's lock until the save is over, so no change of a role, a status or an open conflict fits in between.
/// </summary>
/// <param name="roster">Decides who may be placed at Admissions One; without it (tests, tools) nothing is refused.</param>
public sealed class FilePlacementStore(string filePath, ILogger<FilePlacementStore>? logger = null, FileAdmissionsRosterStore? roster = null) : IPlacementStore
{
    public const int CurrentVersion = 1;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "admissions-placement.json");

    private readonly PlacementJsonFile<StoreFile> _file = new(filePath, "The placement file", CurrentVersion, f => f.Version, logger);

    public string FilePath { get; } = filePath;

    public async Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        var (status, file) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        return file is not null && HasRepeatedIds(file) ? PlacementFileStatus.ConflictingIds : status;
    }

    public async Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) =>
        ToLocations(await TryReadAsync(cancellationToken).ConfigureAwait(false));

    public async Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        PlacementLocationsEditResult? result = null;
        await UpdateAsync(file =>
        {
            if (HasRepeatedIds(file))
            {
                throw new InvalidDataException("Two locations in the placement file share one id, so the locations were not changed.");
            }

            result = edit.ApplyTo(ToLocations(file));
            if (!result.Changed)
            {
                return (file, false);
            }

            // Entries the list can't show (no id or name) are kept as they are, after the others.
            var entries = result.Locations.Select(l => (LocationEntry?)new LocationEntry(l.Id, l.Name, l.IsHidden))
                .Concat((file.Locations ?? []).Where(l => !IsUsable(l)))
                .ToList();
            return (file with { Locations = entries }, true);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    private static bool IsUsable(LocationEntry? entry) => !string.IsNullOrWhiteSpace(entry?.Id) && !string.IsNullOrWhiteSpace(entry.Name);

    private static bool HasRepeatedIds(StoreFile file) =>
        (file.Locations ?? []).Where(IsUsable).GroupBy(l => l!.Id, StringComparer.Ordinal).Any(g => g.Count() > 1);

    private static IReadOnlyList<PlacementLocation> ToLocations(StoreFile? file)
    {
        var stored = file?.Locations?
            .Where(IsUsable)
            .Select(l => new PlacementLocation(l!.Id!, l.Name!.Trim(), l.IsHidden ?? false))
            .DistinctBy(l => l.Id, StringComparer.Ordinal)
            .ToArray();
        return stored is { Length: > 0 } ? stored : PlacementDefaults.Locations;
    }

    public async Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var file = await TryReadAsync(cancellationToken).ConfigureAwait(false);
        return file?.Dates is { } dates && dates.TryGetValue(Key(date), out var entry) && entry is not null
            ? ToDay(entry)
            : PlacementDay.Empty;
    }

    public async Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        PlacementEditResult? result = null;
        await UpdateAsync(async (file, held) =>
        {
            var key = Key(edit.Date);
            var saved = file.Dates is { } existing && existing.TryGetValue(key, out var entry) && entry is not null ? ToDay(entry) : PlacementDay.Empty;
            result = edit.ApplyTo(saved, edit.NeedsRoster(saved) ? await held.RosterAsync().ConfigureAwait(false) : null);
            if (!result.Changed)
            {
                return (file, false);
            }

            var dates = Copy(file.Dates);
            if (result.Day.IsEmpty)
            {
                dates.Remove(key);
            }
            else
            {
                dates[key] = ToEntry(result.Day);
            }

            return (file with { Dates = dates }, true);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    public async Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(days);
        var saved = new List<DateOnly>();
        var leftOut = new List<PlacementNameLeftOut>();
        await UpdateAsync(async (file, held) =>
        {
            var dates = Copy(file.Dates);
            foreach (var (date, given) in days.OrderBy(pair => pair.Key))
            {
                if (given.IsEmpty || (dates.TryGetValue(Key(date), out var existing) && existing is not null && !ToDay(existing).IsEmpty))
                {
                    continue;
                }

                var day = given;
                if (date >= checkedFrom && given.Assignments.Any(a => PlacementEligibility.IsRestricted(a.LocationId) && a.HasNames) && await held.RosterAsync().ConfigureAwait(false) is { } now)
                {
                    (day, var problems) = PlacementEligibility.WithoutRefused(given, now);
                    leftOut.AddRange(problems.Select(p => new PlacementNameLeftOut(date, p)));
                    if (day.IsEmpty)
                    {
                        continue;
                    }
                }

                dates[Key(date)] = ToEntry(day);
                saved.Add(date);
            }

            return (file with { Dates = dates }, saved.Count > 0);
        }, cancellationToken).ConfigureAwait(false);
        return new PlacementDaysSaved(saved, leftOut);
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

    /// <summary>Phase 43D2B: the whole file in one strict read. The contents mean nothing unless the status is Missing or Valid.</summary>
    internal async Task<(PlacementFileStatus Status, IReadOnlyList<PlacementLocation> Locations, IReadOnlyDictionary<DateOnly, PlacementDay> Days)> LoadAllAsync(CancellationToken cancellationToken)
    {
        var (status, file) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        var days = new Dictionary<DateOnly, PlacementDay>();
        foreach (var (key, entry) in file?.Dates ?? [])
        {
            if (entry is not null && TryParse(key, out var date))
            {
                days[date] = ToDay(entry);
            }
        }

        return (file is not null && HasRepeatedIds(file) ? PlacementFileStatus.ConflictingIds : status, ToLocations(file), days);
    }

    /// <summary>
    /// Phase 43D2B: writes received values in the same one-at-a-time step as any save. Each function gets what is saved at that moment
    /// and returns it changed, or the same instance for no change. Entries that aren't understood stay as they are.
    /// </summary>
    internal Task UpdateAllAsync(
        Func<IReadOnlyList<PlacementLocation>, IReadOnlyList<PlacementLocation>>? changeLocations,
        IReadOnlyCollection<DateOnly> changedDates,
        Func<DateOnly, PlacementDay, IReadOnlyList<PlacementLocation>, PlacementDay> changeDay,
        CancellationToken cancellationToken) => UpdateAsync(file =>
    {
        if (HasRepeatedIds(file))
        {
            throw new InvalidDataException("Two locations in the placement file share one id, so it was not changed.");
        }

        var saved = ToLocations(file);
        var locations = changeLocations?.Invoke(saved) ?? saved;
        var changed = !ReferenceEquals(locations, saved) && !locations.SequenceEqual(saved);
        if (changed)
        {
            file = file with { Locations = [.. locations.Select(l => (LocationEntry?)new LocationEntry(l.Id, l.Name, l.IsHidden)), .. (file.Locations ?? []).Where(l => !IsUsable(l))] };
        }

        var dates = changedDates.Count > 0 ? Copy(file.Dates) : null;
        foreach (var date in changedDates)
        {
            var day = dates!.GetValueOrDefault(Key(date)) is { } entry ? ToDay(entry) : PlacementDay.Empty;
            var updated = changeDay(date, day, locations);
            if (ReferenceEquals(updated, day))
            {
                continue;
            }

            changed = true;
            if (updated.IsEmpty)
            {
                dates!.Remove(Key(date));
            }
            else
            {
                dates![Key(date)] = ToEntry(updated);
            }
        }

        return (dates is null ? file : file with { Dates = dates }, changed);
    }, cancellationToken);

    /// <summary>Phase 43D3A: changes locations and the dates returned together, in one step and one write. Null changes nothing.</summary>
    internal async Task<bool> RearrangeAsync(
        Func<IReadOnlyList<PlacementLocation>, IReadOnlyDictionary<DateOnly, PlacementDay>, (IReadOnlyList<PlacementLocation> Locations, IReadOnlyDictionary<DateOnly, PlacementDay> Days)?> change,
        CancellationToken cancellationToken)
    {
        var done = false;
        await UpdateAsync(file =>
        {
            if (HasRepeatedIds(file))
            {
                throw new InvalidDataException("Two locations in the placement file share one id, so it was not changed.");
            }

            var days = (file.Dates ?? []).Where(d => d.Value is not null && TryParse(d.Key, out _)).ToDictionary(d => DateOnly.ParseExact(d.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture), d => ToDay(d.Value!));
            var saved = ToLocations(file);
            if (change(saved, days) is not { } changed)
            {
                return (file, false);
            }

            done = true;
            var isSame = saved.SequenceEqual(changed.Locations) && changed.Days.All(d => d.Value.SameAs(days.GetValueOrDefault(d.Key) ?? PlacementDay.Empty));
            var dates = Copy(file.Dates);
            foreach (var (date, day) in changed.Days)
            {
                if (day.IsEmpty)
                {
                    dates.Remove(Key(date));
                }
                else
                {
                    dates[Key(date)] = ToEntry(day);
                }
            }

            return (file with { Locations = [.. changed.Locations.Select(l => (LocationEntry?)new LocationEntry(l.Id, l.Name, l.IsHidden)), .. (file.Locations ?? []).Where(l => !IsUsable(l))], Dates = dates }, !isSame);
        }, cancellationToken).ConfigureAwait(false);
        return done;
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

    /// <summary>For one save: the roster, read and locked the first time it is asked for.</summary>
    private sealed class Eligibility(FileAdmissionsRosterStore? store, CancellationToken cancellationToken) : IDisposable
    {
        private (IDisposable Turn, AdmissionsRoster Roster)? _held;

        public async Task<AdmissionsRoster?> RosterAsync() =>
            store is null ? null : (_held ??= await store.HoldAsync(cancellationToken).ConfigureAwait(false)).Roster;

        public void Dispose() => _held?.Turn.Dispose();
    }

    /// <summary>A save that may ask the roster. It stays locked until this file is written.</summary>
    private async Task UpdateAsync(Func<StoreFile, Eligibility, Task<(StoreFile File, bool Changed)>> change, CancellationToken cancellationToken)
    {
        using var held = new Eligibility(roster, cancellationToken);
        await _file.UpdateAsync(async current =>
        {
            var (updated, changed) = await change(current ?? new StoreFile(CurrentVersion, null, null), held).ConfigureAwait(false);
            return changed ? updated with { Version = CurrentVersion } : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A missing file starts empty; one that can't be read stops the save (history is never replaced).</summary>
    private Task UpdateAsync(Func<StoreFile, (StoreFile File, bool Changed)> change, CancellationToken cancellationToken) =>
        _file.UpdateAsync(current =>
        {
            var (updated, changed) = change(current ?? new StoreFile(CurrentVersion, null, null));
            return changed ? updated with { Version = CurrentVersion } : null;
        }, cancellationToken);

    private async Task<StoreFile?> TryReadAsync(CancellationToken cancellationToken) =>
        (await _file.ReadAsync(cancellationToken).ConfigureAwait(false)).Content;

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

    private sealed record StoreFile(int? Version, List<LocationEntry?>? Locations, Dictionary<string, DayEntry?>? Dates);

    private sealed record LocationEntry(string? Id, string? Name, bool? IsHidden);

    private sealed record DayEntry(List<AssignmentEntry?>? Assignments, List<string?>? Breakers);

    private sealed record AssignmentEntry(string? LocationId, string? Open, string? Close, bool? IsClosed);
}
