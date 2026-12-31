using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40C: <see cref="IPlacementDisplayPreferenceStore"/> backed by <c>placement-display.json</c> under
/// <see cref="AppPaths.LocalApplicationDataDirectory"/> — the same flat-file convention and atomic writer as the other
/// local preference files; no SQLite, never synced. A missing or unreadable file means the built-in default.
/// </summary>
public sealed class FilePlacementDisplayPreferenceStore(string configFilePath, ILogger<FilePlacementDisplayPreferenceStore>? logger = null) : IPlacementDisplayPreferenceStore
{
    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "placement-display.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = null };

    public string ConfigFilePath { get; } = configFilePath;

    public async Task<PlacementDisplayPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ConfigFilePath))
        {
            return PlacementDisplayPreferences.BuiltIn;
        }

        try
        {
            var json = await File.ReadAllTextAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
            var file = JsonSerializer.Deserialize<PreferencesFile>(json, Options);
            return new PlacementDisplayPreferences(
                file?.IsPreviewVisible ?? PlacementDisplayPreferences.BuiltIn.IsPreviewVisible,
                file?.IsRosterPanelVisible ?? false); // a file from before the panel existed: hidden, as it was
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("Placement display preference could not be read ({ExceptionType}); using the built-in default.", ex.GetType().Name);
            return PlacementDisplayPreferences.BuiltIn;
        }
    }

    public async Task SaveAsync(PlacementDisplayPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var json = JsonSerializer.Serialize(new PreferencesFile(preferences.IsPreviewVisible, preferences.IsRosterPanelVisible), Options);
        await AtomicFileWriter.WriteTextAsync(ConfigFilePath, json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Phase 40D added <c>IsRosterPanelVisible</c>; older files without it read as hidden, and older builds ignore it.</summary>
    private sealed record PreferencesFile(bool? IsPreviewVisible, bool? IsRosterPanelVisible = null);
}
