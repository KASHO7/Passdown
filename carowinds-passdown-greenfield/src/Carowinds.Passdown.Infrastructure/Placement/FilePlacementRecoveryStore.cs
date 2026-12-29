using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D2A: <see cref="IPlacementRecoveryStore"/> as one small file per run of the app,
/// <c>placement-unsaved-&lt;run&gt;.json</c>, beside the placement files. It exists only while something typed is not saved.
/// One file per run means a damaged file or a second running copy never gets in the way of keeping this run's entries. A run
/// holds a lock while its file exists, so another copy leaves it alone until that run has ended. May hold names: local
/// only, never in the Personal Sync folder, a package or the log.
/// </summary>
public sealed class FilePlacementRecoveryStore(string directory, ILogger<FilePlacementRecoveryStore>? logger = null) : IPlacementRecoveryStore, IDisposable
{
    public const int CurrentVersion = 1;

    public const string FilePattern = "placement-unsaved-*.json";

    public static string DefaultDirectory { get; } = AppPaths.LocalApplicationDataDirectory;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, FileStream> _takenOver = [];
    private FileStream? _own;

    public string FilePath { get; } = Path.Combine(directory, $"placement-unsaved-{Guid.NewGuid():N}.json");

    public async Task<PlacementRecoveryLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var edits = new List<PlacementDayEdit>();
            var unreadable = 0;
            foreach (var path in Files())
            {
                if (path == FilePath || _takenOver.ContainsKey(path) || PlacementFileLock.TryAcquire(path) is not { } turn)
                {
                    continue; // this run's own, or a copy that is still running
                }

                if (await ReadAsync(path, cancellationToken).ConfigureAwait(false) is { } found)
                {
                    edits.AddRange(found);
                    _takenOver[path] = turn;
                }
                else
                {
                    unreadable++;
                    turn.Dispose();
                }
            }

            return new PlacementRecoveryLoadResult(edits, unreadable);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(IReadOnlyList<PlacementDayEdit> edits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edits);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (edits.Count > 0)
            {
                _own ??= PlacementFileLock.TryAcquire(FilePath);
                var file = new StoreFile(CurrentVersion, [.. edits.Select(ToEntry)]);
                await AtomicFileWriter.WriteTextAsync(FilePath, JsonSerializer.Serialize(file, PlacementJsonFile<StoreFile>.Options), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                Remove(FilePath, _own);
                _own = null;
            }

            // Only now, with everything still unsaved kept in this run's file, do the earlier runs' files go.
            foreach (var (path, turn) in _takenOver)
            {
                Remove(path, turn);
            }

            _takenOver.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _own?.Dispose();
        foreach (var turn in _takenOver.Values)
        {
            turn.Dispose();
        }

        _takenOver.Clear();
    }

    /// <summary>
    /// Phase 43D2B: every kept entry of every run, without taking any file over: received values must not replace these fields. An
    /// unreadable file is skipped; its entries are still safe, because saving one checks the value it replaces.
    /// </summary>
    internal async Task<IReadOnlyList<PlacementDayEdit>> PeekAsync(CancellationToken cancellationToken)
    {
        var edits = new List<PlacementDayEdit>();
        foreach (var path in Files())
        {
            edits.AddRange(await ReadAsync(path, cancellationToken).ConfigureAwait(false) ?? []);
        }

        return edits;
    }

    private IEnumerable<string> Files()
    {
        try
        {
            return Directory.Exists(directory) ? Directory.GetFiles(directory, FilePattern).Order(StringComparer.Ordinal).ToArray() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("Unsaved placement entries could not be looked for ({ExceptionType}).", ex.GetType().Name);
            return [];
        }
    }

    /// <summary>Every entry, or null when any part of the file isn't understood: it is then kept, not half used.</summary>
    internal async Task<IReadOnlyList<PlacementDayEdit>?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var file = JsonSerializer.Deserialize<StoreFile>(json, PlacementJsonFile<StoreFile>.Options);
            if (file is { Version: CurrentVersion, Entries: { } entries })
            {
                return [.. entries.Select(ToEdit)];
            }

            logger?.LogWarning("An unsaved placement entries file has an unsupported version or no entries; keeping it.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            logger?.LogWarning("An unsaved placement entries file could not be read ({ExceptionType}); keeping it.", ex.GetType().Name);
        }

        return null;
    }

    private void Remove(string path, FileStream? turn)
    {
        try
        {
            File.Delete(path);
            turn?.Dispose();
            File.Delete(PlacementFileLock.PathFor(path));
        }
        catch (DirectoryNotFoundException)
        {
            turn?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Harmless: an entry that is already saved is recognized as such next time.
            logger?.LogWarning("A finished unsaved-entries file could not be removed ({ExceptionType}).", ex.GetType().Name);
            turn?.Dispose();
        }
    }

    private static Entry? ToEntry(PlacementDayEdit edit) => new(
        edit.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        edit.IsAllOrNothing,
        [.. edit.Fields.Select(f => new FieldEntry(
            f.Field.Kind.ToString(),
            f.Field.Kind == PlacementFieldKind.Breaker ? null : f.Field.LocationId,
            f.Field.Kind == PlacementFieldKind.Breaker ? f.Field.Slot : null,
            f.Expected,
            f.Value))]);

    private static PlacementDayEdit ToEdit(Entry? entry)
    {
        if (entry is not { AllOrNothing: { } allOrNothing, Fields: { Count: > 0 } fields }
            || !DateOnly.TryParseExact(entry.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new InvalidDataException("Entry not understood.");
        }

        var edit = new PlacementDayEdit(date, [.. fields.Select(ToField)], allOrNothing);
        return edit.Fields.Select(f => f.Field).Distinct().Count() == edit.Fields.Count
            ? edit
            : throw new InvalidDataException("A field is listed twice.");
    }

    private static PlacementFieldEdit ToField(FieldEntry? entry)
    {
        if (entry is not { Expected: { } expected, Value: { } value })
        {
            throw new InvalidDataException("Field not understood.");
        }

        var field = entry.Kind switch
        {
            nameof(PlacementFieldKind.Open) when !string.IsNullOrWhiteSpace(entry.LocationId) => PlacementField.Open(entry.LocationId),
            nameof(PlacementFieldKind.Close) when !string.IsNullOrWhiteSpace(entry.LocationId) => PlacementField.Close(entry.LocationId),
            nameof(PlacementFieldKind.Closed) when !string.IsNullOrWhiteSpace(entry.LocationId) => PlacementField.Closed(entry.LocationId),
            nameof(PlacementFieldKind.Breaker) when entry.Slot is >= 0 and < PlacementDay.BreakerSlotCount => PlacementField.Breaker(entry.Slot.Value),
            _ => throw new InvalidDataException("Field not understood."),
        };
        return new PlacementFieldEdit(field, expected, value);
    }

    private sealed record StoreFile(int? Version, List<Entry?>? Entries);

    private sealed record Entry(string? Date, bool? AllOrNothing, List<FieldEntry?>? Fields);

    private sealed record FieldEntry(string? Kind, string? LocationId, int? Slot, string? Expected, string? Value);
}
