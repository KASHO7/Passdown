using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D3A: the one durable sign that a restore is not finished, <c>restore.json</c> in this computer's synchronization state
/// folder. It is written before the first file is replaced and removed after the last. The engine, the workflow and the ordinary
/// Placement screens all look here.
/// </summary>
internal sealed class PlacementRestoreMarker(string stateDirectory)
{
    private const int CurrentVersion = 1;

    private string Path { get; } = System.IO.Path.Combine(stateDirectory, "restore.json");

    public bool Exists => Read().Exists;

    public PlacementRestoreState State => Read() switch
    {
        (false, _) => PlacementRestoreState.None,
        (_, not null) => PlacementRestoreState.Unfinished,
        _ => PlacementRestoreState.UnfinishedUnknown,
    };

    /// <summary>A note that is there but can't be read still means unfinished.</summary>
    public (bool Exists, PlacementRestoreNote? Note) Read()
    {
        try
        {
            return (true, JsonSerializer.Deserialize<PlacementRestoreNote>(File.ReadAllText(Path), PlacementJsonFile<PlacementRestoreNote>.Options) is { Version: CurrentVersion, Backup: not null, Safety: not null } note ? note : null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (false, null);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return (true, null);
        }
    }

    public Task WriteAsync(string backup, string safety, CancellationToken cancellationToken) =>
        AtomicFileWriter.WriteTextAsync(Path, JsonSerializer.Serialize(new PlacementRestoreNote(CurrentVersion, backup, safety), PlacementJsonFile<PlacementRestoreNote>.Options), cancellationToken);

    public void Remove() => File.Delete(Path);
}

/// <param name="Safety">The backup of what was there before.</param>
internal sealed record PlacementRestoreNote(int Version, string Backup, string Safety);
