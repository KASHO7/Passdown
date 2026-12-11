using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Preferences;

/// <summary>
/// Phase 39 (spec §24.7): <see cref="IMorningMessageStore"/> backed by one local JSON file,
/// <c>morning-message-v2.json</c>, under <see cref="AppPaths.LocalApplicationDataDirectory"/> — the same flat-file
/// convention and atomic writer as the other device preferences; no SQLite table, no migration, never in the Personal
/// Sync folder. It deliberately uses a new file name: the retired Phase 29–30 Builder's
/// <c>morning-message.json</c>, <c>morning-message-content.json</c> and <c>morning-message-sync-state.json</c> are never
/// read, written or deleted. Message text is never logged. Writes are serialized so overlapping saves cannot lose data.
/// </summary>
public sealed class FileMorningMessageStore(string filePath, ILogger<FileMorningMessageStore>? logger = null) : IMorningMessageStore
{
    public const int RetainedDates = 60;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "morning-message-v2.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; } = filePath;

    public async Task<MorningMessagePreferences> LoadPreferencesAsync(CancellationToken cancellationToken = default)
    {
        var file = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var builtIn = MorningMessagePreferences.BuiltIn;
        return file?.Preferences is not { } stored
            ? builtIn
            : new MorningMessagePreferences(
                stored.Greeting ?? builtIn.Greeting,
                stored.IncludeWeather ?? builtIn.IncludeWeather,
                stored.IncludeDapPlacementHeading ?? builtIn.IncludeDapPlacementHeading,
                stored.IncludePlacement ?? builtIn.IncludePlacement);
    }

    public Task SavePreferencesAsync(MorningMessagePreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return UpdateAsync(file => file with
        {
            Preferences = new PreferencesEntry(preferences.Greeting, preferences.IncludeWeather, preferences.IncludeDapPlacementHeading, preferences.IncludePlacement),
        }, cancellationToken);
    }

    public async Task<MorningMessageContent> LoadContentAsync(DateOnly operatingDate, CancellationToken cancellationToken = default)
    {
        var file = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return file?.Dates is { } dates && dates.TryGetValue(Key(operatingDate), out var entry) && entry is not null
            ? ToContent(entry)
            : MorningMessageContent.Empty;
    }

    public Task SaveContentAsync(DateOnly operatingDate, MorningMessageContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return UpdateAsync(file =>
        {
            var dates = new Dictionary<string, ContentEntry?>(file.Dates ?? [], StringComparer.Ordinal);
            if (content.IsEmpty)
            {
                dates.Remove(Key(operatingDate));
            }
            else
            {
                dates[Key(operatingDate)] = new ContentEntry(content.DapNote, content.BreakPlan, content.Reminders, content.OdNotes);
            }

            var kept = dates
                .Where(pair => TryParse(pair.Key, out _) && pair.Value is not null)
                .OrderByDescending(pair => pair.Key, StringComparer.Ordinal)
                .Take(RetainedDates)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            return file with { Dates = kept };
        }, cancellationToken);
    }

    public async Task<(DateOnly OperatingDate, MorningMessageContent Content)?> LoadMostRecentBeforeAsync(DateOnly operatingDate, CancellationToken cancellationToken = default)
    {
        var file = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (file?.Dates is not { } dates)
        {
            return null;
        }

        foreach (var pair in dates.OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
        {
            if (TryParse(pair.Key, out var date) && date < operatingDate && pair.Value is { } entry)
            {
                var content = ToContent(entry);
                if (!content.IsEmpty)
                {
                    return (date, content);
                }
            }
        }

        return null;
    }

    private async Task UpdateAsync(Func<StoreFile, StoreFile> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await ReadAsync(cancellationToken).ConfigureAwait(false) ?? new StoreFile(null, null);
            var json = JsonSerializer.Serialize(change(current), Options);
            await AtomicFileWriter.WriteTextAsync(FilePath, json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoreFile?> ReadAsync(CancellationToken cancellationToken)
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
            // Never log the file's content (message text); only that it could not be read.
            logger?.LogWarning("Morning Message file could not be read ({ExceptionType}); using defaults.", ex.GetType().Name);
            return null;
        }
    }

    private static MorningMessageContent ToContent(ContentEntry entry) =>
        new(entry.DapNote ?? string.Empty, entry.BreakPlan ?? string.Empty, entry.Reminders ?? string.Empty, entry.OdNotes ?? string.Empty);

    private static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryParse(string key, out DateOnly date) =>
        DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>The file's shape; nullable members so a missing value falls back to its default.</summary>
    private sealed record StoreFile(PreferencesEntry? Preferences, Dictionary<string, ContentEntry?>? Dates);

    private sealed record PreferencesEntry(string? Greeting, bool? IncludeWeather, bool? IncludeDapPlacementHeading, bool? IncludePlacement = null);

    private sealed record ContentEntry(string? DapNote, string? BreakPlan, string? Reminders, string? OdNotes);
}
