using System.Text.Json;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D4: <see cref="IPlacementSyncSettingsStore"/> backed by <c>placement-sync.json</c> under
/// <see cref="AppPaths.LocalApplicationDataDirectory"/>, like the other local preference files. Deliberately not part of Personal Sync's
/// <c>sync-config.json</c>: neither feature reads, infers or changes the other's choice.
/// </summary>
public sealed class FilePlacementSyncSettingsStore(string filePath, ILogger<FilePlacementSyncSettingsStore>? logger = null) : IPlacementSyncSettingsStore
{
    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "placement-sync.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = null };

    public async Task<PlacementSyncSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return PlacementSyncSettings.Off;
        }

        try
        {
            var file = JsonSerializer.Deserialize<SettingsFile>(await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false), Options);
            return file is { IsEnabled: { } isEnabled }
                ? new PlacementSyncSettings(isEnabled, string.IsNullOrWhiteSpace(file.Folder) ? null : file.Folder)
                : PlacementSyncSettings.Off with { IsUnreadable = true };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("The Placement synchronization setting could not be read ({ExceptionType}); synchronization stays off.", ex.GetType().Name);
            return PlacementSyncSettings.Off with { IsUnreadable = true };
        }
    }

    public Task SaveAsync(PlacementSyncSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return AtomicFileWriter.WriteTextAsync(filePath, JsonSerializer.Serialize(new SettingsFile(settings.IsEnabled, settings.Folder), Options), cancellationToken);
    }

    private sealed record SettingsFile(bool? IsEnabled, string? Folder);
}
