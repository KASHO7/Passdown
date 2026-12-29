using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D4A: looks at what synchronization has recorded on this computer, without the engine and without changing or repairing anything.
/// It needs no folder and works while synchronization is off. Files are replaced whole, so no read sees half of one.
/// </summary>
/// <param name="stateDirectory">The engine's state directory.</param>
public sealed class PlacementSyncRecordReader(string stateDirectory)
{
    /// <summary>
    /// This computer's state and the records of the given parts. Null when nothing was ever confirmed here, or when the files are damaged or
    /// from a newer version: then nothing is known from them, and synchronization reports or repairs that itself.
    /// </summary>
    /// <exception cref="IOException">A file is there but can't be opened now.</exception>
    public async Task<(PlacementSyncState State, IReadOnlyDictionary<string, PlacementSyncField> Fields)?> ReadAsync(IReadOnlyCollection<string> parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        for (var again = false; ; again = true)
        {
            if (await TextAsync(Path.Combine(stateDirectory, "computer.json"), cancellationToken).ConfigureAwait(false) is not { } text
                || PlacementSyncStateFormat.Read(text).State is not { IsJoined: true } state)
            {
                return null;
            }

            var fields = new Dictionary<string, PlacementSyncField>(StringComparer.Ordinal);
            var isMissing = false;
            foreach (var part in parts.Where(state.Parts.Contains))
            {
                var found = await TextAsync(Path.Combine(stateDirectory, state.Computer, part + ".json"), cancellationToken).ConfigureAwait(false);
                isMissing |= found is null;
                if (found is not null && PlacementSyncStateFormat.ReadPart(found, part).Fields is { } read)
                {
                    foreach (var (key, field) in read)
                    {
                        fields[key] = field;
                    }
                }
            }

            if (!isMissing || again)
            {
                return (state, fields); // missing twice: not a new start that came between, but a file that is gone
            }
        }
    }

    /// <summary>The names whose eligibility for Admissions One is open.</summary>
    internal async Task<IReadOnlySet<string>> UnsettledAsync(AdmissionsRoster roster, CancellationToken cancellationToken) =>
        await ReadAsync([PlacementSyncKeys.SetupPart], cancellationToken).ConfigureAwait(false) is var (_, fields) ? PlacementSyncEligibility.Unsettled(fields, roster) : new HashSet<string>();

    private static async Task<string?> TextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("A file of Placement synchronization can't be opened now.", ex);
        }
    }
}
