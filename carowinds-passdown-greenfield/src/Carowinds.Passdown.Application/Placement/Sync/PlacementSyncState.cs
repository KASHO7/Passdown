using System.Text.Json;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D2B: this computer's own identity and progress. Local only; never published, packaged or taken from another computer.
/// </summary>
/// <param name="Computer">A random reference; says nothing about the computer or the person.</param>
/// <param name="Edits">The number of the latest local edit. Never goes down, is kept before anything with that number is published.</param>
/// <param name="IsJoined">The user confirmed the first comparison. Until then nothing is merged, written or published.</param>
/// <param name="Ids">Local id → shared id (<see cref="PlacementSyncIds"/>).</param>
/// <param name="Files">The local Placement files that existed at the last pass; one that is gone since is not taken for clearing.</param>
/// <param name="Parts">The parts with stored records.</param>
/// <param name="Published">Per part, the latest publications with the edit number each had, newest last.</param>
/// <param name="Read">Per file of another computer, the text last merged in full (its hash), so an unchanged file is not read again.</param>
public sealed record PlacementSyncState(
    string Computer,
    long Edits,
    bool IsJoined,
    IReadOnlyDictionary<string, string> Ids,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Parts,
    IReadOnlyDictionary<string, IReadOnlyList<PlacementSyncPublication>> Published,
    IReadOnlyDictionary<string, string> Read)
{
    public const int PublicationsKept = 20;

    private const int EarlierKept = 20;

    /// <summary>Phase 43D3: the destination the user confirmed, or null.</summary>
    public PlacementSyncJoined? Destination { get; init; }

    /// <summary>
    /// Phase 43D3A: locations the user confirmed are one, until that is in the records. Kept here first, so a stop right after confirming
    /// can't lose it. Null when there is nothing to do.
    /// </summary>
    public IReadOnlyList<PlacementSyncSamePlace>? Combining { get; init; }

    /// <summary>Phase 43D3: references this computer used before a restore or another folder, newest last. Only for telling the user whose value it is.</summary>
    public IReadOnlyList<string> Earlier { get => field ?? []; init; } = [];

    public static PlacementSyncState New(IReadOnlyDictionary<string, string>? ids = null) =>
        new(PlacementSyncFileFormat.NewComputer(), 0, false, ids ?? Empty, [], [], new Dictionary<string, IReadOnlyList<PlacementSyncPublication>>(), Empty);

    /// <summary>
    /// Phase 43D3: a new start for this computer, joined to nothing. What it published before counts as another computer's, so a value that
    /// differs is asked about and nothing older or restored can silently replace something newer.
    /// </summary>
    public PlacementSyncState StartAgain(IReadOnlyDictionary<string, string>? ids = null) => New(ids ?? Ids) with { Earlier = [.. Earlier.Append(Computer).TakeLast(EarlierKept)] };

    private static IReadOnlyDictionary<string, string> Empty { get; } = new Dictionary<string, string>();

    public PlacementSyncState WithPublication(string part, PlacementSyncPublication publication)
    {
        var kept = Published.GetValueOrDefault(part, []).Where(p => p.Hash != publication.Hash).Append(publication).TakeLast(PublicationsKept).ToArray();
        return this with { Published = new Dictionary<string, IReadOnlyList<PlacementSyncPublication>>(Published) { [part] = kept } };
    }
}

public sealed record PlacementSyncPublication(string Hash, long Edits);

/// <summary>Phase 43D2B: the text of the local state files. Strict like the published ones. Pure; no I/O.</summary>
public static class PlacementSyncStateFormat
{
    public const int Version = 1;

    public static string Write(PlacementSyncState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return JsonSerializer.Serialize(new StateFile(Version, state), Options);
    }

    public static (PlacementFileStatus Status, PlacementSyncState? State) Read(string text)
    {
        try
        {
            if (IsNewer(text))
            {
                return (PlacementFileStatus.UnsupportedVersion, null);
            }

            return JsonSerializer.Deserialize<StateFile>(text, Options) is { Version: Version, State: { Ids: not null, Files: not null, Parts: not null, Published: not null, Read: not null, Edits: >= 0 } state }
                && PlacementSyncFileFormat.IsComputer(state.Computer)
                && state.Parts.All(PlacementSyncKeys.IsPart)
                && state.Earlier.All(PlacementSyncFileFormat.IsComputer)
                && (state.Combining ?? []).All(c => c is { One: not null, Other: not null })
                && state.Destination is null or { Folder.Length: > 0, Backup: not null }
                && state.Ids.Values.Distinct(StringComparer.Ordinal).Count() == state.Ids.Count
                ? (PlacementFileStatus.Valid, state)
                : (PlacementFileStatus.Malformed, null);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return (PlacementFileStatus.Malformed, null);
        }
    }

    public static string WritePart(string part, IEnumerable<KeyValuePair<string, PlacementSyncField>> fields) => PlacementSyncFileFormat.ToJson(writer =>
    {
        writer.WriteNumber("Version", Version);
        writer.WriteString("Part", part);
        writer.WriteStartObject("Fields");
        foreach (var (key, field) in fields.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            writer.WriteStartObject(key);
            if (field.Values.Count > 0)
            {
                PlacementSyncFileFormat.WriteValues(writer, "Values", field.Values);
            }

            var index = field.Values.ToList().FindIndex(v => PlacementSyncField.Same(v, field.Shown));
            if (index >= 0)
            {
                writer.WriteNumber("Shown", index);
            }
            else if (field.Shown is { } shown)
            {
                writer.WritePropertyName("Shown");
                PlacementSyncFileFormat.WriteValue(writer, shown);
            }

            if (field.Reviewed is { } reviewed)
            {
                PlacementSyncFileFormat.WriteVersion(writer, "Reviewed", reviewed);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    });

    public static (PlacementFileStatus Status, IReadOnlyDictionary<string, PlacementSyncField>? Fields) ReadPart(string text, string part)
    {
        try
        {
            if (IsNewer(text))
            {
                return (PlacementFileStatus.UnsupportedVersion, null);
            }

            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (PlacementSyncFileFormat.Text(document.RootElement, "Part") != part)
            {
                return (PlacementFileStatus.Malformed, null);
            }

            var fields = new Dictionary<string, PlacementSyncField>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.GetProperty("Fields").EnumerateObject())
            {
                IReadOnlyList<PlacementSyncValue> values = [];
                PlacementSyncValue? shown = null;
                PlacementSyncVersion? reviewed = null;
                if (PlacementSyncKeys.PartOf(item.Name) != part
                    || (item.Value.TryGetProperty("Values", out var v) && PlacementSyncFileFormat.ReadValues(item.Name, v, out values) is not null)
                    || (item.Value.TryGetProperty("Reviewed", out var r) && !PlacementSyncFileFormat.TryVersion(r, out reviewed)))
                {
                    return (PlacementFileStatus.Malformed, null);
                }

                if (item.Value.TryGetProperty("Shown", out var s))
                {
                    if (s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var index) && index >= 0 && index < values.Count)
                    {
                        shown = values[index];
                    }
                    else if (s.ValueKind == JsonValueKind.Object && PlacementSyncFileFormat.ReadValues(item.Name, s, out var one) is null)
                    {
                        shown = one[0];
                    }
                    else
                    {
                        return (PlacementFileStatus.Malformed, null);
                    }
                }

                fields[item.Name] = new PlacementSyncField(values, shown, reviewed);
            }

            return (PlacementFileStatus.Valid, fields);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return (PlacementFileStatus.Malformed, null);
        }
    }

    private static JsonSerializerOptions Options { get; } = new() { WriteIndented = true, AllowDuplicateProperties = false };

    private static bool IsNewer(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Version", out var v)
            && v.ValueKind == JsonValueKind.Number && (!v.TryGetInt32(out var number) || number > Version);
    }

    private sealed record StateFile(int Version, PlacementSyncState State);
}
