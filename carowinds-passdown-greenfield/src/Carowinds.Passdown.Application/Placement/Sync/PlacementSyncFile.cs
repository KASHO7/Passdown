using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>Phase 43D2B: what reading one file of the sync folder found. Anything but <see cref="Valid"/> is skipped whole, left as it is and tried again next time; it never counts as empty.</summary>
public enum PlacementSyncFileStatus
{
    Missing,
    Valid,

    /// <summary>Cut short or still arriving.</summary>
    Incomplete,

    /// <summary>Not the expected content, or changed since it was written.</summary>
    Malformed,

    /// <summary>Written by a newer version of the app.</summary>
    UnsupportedVersion,

    /// <summary>The computer named inside is missing, not well-formed, or not the one the folder belongs to.</summary>
    InvalidComputer,

    /// <summary>A field's version is missing, not well-formed or impossible.</summary>
    InvalidVersion,

    /// <summary>A field is listed twice.</summary>
    DuplicateField,

    /// <summary>A field has a name or value it can't have.</summary>
    InvalidValue,
    TooLarge,
    Inaccessible,
}

/// <summary>One published file. <paramref name="Edits"/> is the number of the computer's own latest edit in it.</summary>
public sealed record PlacementSyncFile(string Computer, string Part, long Edits, IReadOnlyDictionary<string, IReadOnlyList<PlacementSyncValue>> Fields);

/// <summary>
/// Phase 43D2B (approved design §7.1): the text of a published file, format version 1 — one month of dates, or the setup. The same
/// contents always give the same text. <c>Publication</c> is the SHA-256 of the rest of the text: it identifies the publication and shows
/// whether the file arrived whole. It is not a signature and the names inside are readable. Pure; no I/O.
/// </summary>
public static partial class PlacementSyncFileFormat
{
    public const string Format = "carowinds-admissions-placement";
    public const int FormatVersion = 1;
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxComputers = 64;
    public const int MaxValuesPerField = 64;
    private const long MaxNumber = 1L << 52;
    private const string NoPublication = "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, IndentSize = 1, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string NewComputer() => Guid.NewGuid().ToString("N");

    public static bool IsComputer(string? text) => text is not null && ComputerPattern().IsMatch(text);

    public static string Write(PlacementSyncFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var json = ToJson(writer =>
        {
            writer.WriteString("Publication", NoPublication);
            writer.WriteString("Format", Format);
            writer.WriteNumber("FormatVersion", FormatVersion);
            writer.WriteString("Computer", file.Computer);
            writer.WriteString("Part", file.Part);
            writer.WriteNumber("Edits", file.Edits);
            var fields = file.Fields.Where(f => f.Value.Count > 0).OrderBy(f => f.Key, StringComparer.Ordinal);
            if (file.Part == PlacementSyncKeys.SetupPart)
            {
                writer.WriteStartObject("Setup");
                foreach (var (key, values) in fields)
                {
                    WriteValues(writer, key, values);
                }
            }
            else
            {
                writer.WriteStartObject("Dates");
                foreach (var date in fields.GroupBy(f => f.Key[4..14]))
                {
                    writer.WriteStartObject(date.Key);
                    foreach (var (key, values) in date)
                    {
                        WriteValues(writer, key[15..], values);
                    }

                    writer.WriteEndObject();
                }
            }

            writer.WriteEndObject();
        });
        return ReplaceFirst(json, NoPublication, Hash(json));
    }

    /// <summary>This computer's file of one part: every value it knows, its own and received ones.</summary>
    public static PlacementSyncFile Create(string computer, string part, IReadOnlyDictionary<string, IReadOnlyList<PlacementSyncValue>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return new PlacementSyncFile(computer, part, fields.Values.SelectMany(v => v).Select(v => v.Seen[computer]).DefaultIfEmpty().Max(), fields);
    }

    /// <summary>The publication a whole, unchanged text belongs to, without reading the rest; null for any other text.</summary>
    public static string? PublicationOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return PublicationPattern().Match(text) is { Success: true } match && Hash(ReplaceFirst(text, match.Groups[1].Value, NoPublication)) == match.Groups[1].Value
            ? match.Groups[1].Value
            : null;
    }

    /// <summary>Reads strictly: every part of the file must be understood, or nothing of it is used.</summary>
    public static (PlacementSyncFileStatus Status, PlacementSyncFile? File) Read(string text, string expectedComputer)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.TrimEnd().EndsWith('}'))
        {
            return (PlacementSyncFileStatus.Incomplete, null);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "Format") != Format || !root.TryGetProperty("FormatVersion", out var v) || v.ValueKind != JsonValueKind.Number)
            {
                return (PlacementSyncFileStatus.Malformed, null);
            }

            if (!v.TryGetInt32(out var version) || version > FormatVersion)
            {
                return (PlacementSyncFileStatus.UnsupportedVersion, null);
            }

            if (version < 1 || Text(root, "Publication") is not { Length: 64 } publication || Hash(ReplaceFirst(text, publication, NoPublication)) != publication)
            {
                return (PlacementSyncFileStatus.Malformed, null);
            }

            if (Text(root, "Computer") is not { } computer || !IsComputer(computer) || computer != expectedComputer)
            {
                return (PlacementSyncFileStatus.InvalidComputer, null);
            }

            if (Text(root, "Part") is not { } part || !PlacementSyncKeys.IsPart(part) || !root.TryGetProperty("Edits", out var e) || !TryNumber(e, out var edits)
                || !root.TryGetProperty(part == PlacementSyncKeys.SetupPart ? "Setup" : "Dates", out var content) || content.ValueKind != JsonValueKind.Object)
            {
                return (PlacementSyncFileStatus.Malformed, null);
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!root.EnumerateObject().All(p => names.Add(p.Name)))
            {
                return (PlacementSyncFileStatus.DuplicateField, null);
            }

            var fields = new Dictionary<string, IReadOnlyList<PlacementSyncValue>>(StringComparer.Ordinal);
            if (part == PlacementSyncKeys.SetupPart)
            {
                foreach (var field in content.EnumerateObject())
                {
                    if (Add(field.Name, field.Value) is { } problem)
                    {
                        return (problem, null);
                    }
                }
            }
            else
            {
                var dates = new HashSet<string>(StringComparer.Ordinal);
                foreach (var date in content.EnumerateObject())
                {
                    if (!dates.Add(date.Name))
                    {
                        return (PlacementSyncFileStatus.DuplicateField, null);
                    }

                    if (date.Value.ValueKind != JsonValueKind.Object || !PlacementSyncKeys.TryDate(date.Name, out _))
                    {
                        return (PlacementSyncFileStatus.InvalidValue, null);
                    }

                    foreach (var field in date.Value.EnumerateObject())
                    {
                        if (Add($"day/{date.Name}/{field.Name}", field.Value) is { } problem)
                        {
                            return (problem, null);
                        }
                    }
                }
            }

            return (PlacementSyncFileStatus.Valid, new PlacementSyncFile(computer, part, edits, fields));

            PlacementSyncFileStatus? Add(string key, JsonElement element)
            {
                var status = ReadValues(key, element, out var values);
                return status is not null ? status
                    : values.SelectMany(x => x.Seen.Entries).Any(s => s.Key == computer && s.Value > edits) ? PlacementSyncFileStatus.InvalidVersion
                    : PlacementSyncKeys.PartOf(key) != part ? PlacementSyncFileStatus.InvalidValue
                    : fields.TryAdd(key, values) ? null : PlacementSyncFileStatus.DuplicateField;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (PlacementSyncFileStatus.Malformed, null);
        }
    }

    internal static string ToJson(Action<Utf8JsonWriter> content)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            content(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>One value as an object; competing values as a list.</summary>
    internal static void WriteValues(Utf8JsonWriter writer, string name, IReadOnlyList<PlacementSyncValue> values)
    {
        writer.WritePropertyName(name);
        if (values.Count != 1)
        {
            writer.WriteStartArray();
        }

        foreach (var value in values)
        {
            WriteValue(writer, value);
        }

        if (values.Count != 1)
        {
            writer.WriteEndArray();
        }
    }

    internal static void WriteValue(Utf8JsonWriter writer, PlacementSyncValue value)
    {
        writer.WriteStartObject();
        writer.WriteString("Value", value.Value);
        WriteVersion(writer, "Seen", value.Seen);
        if (value.With is { Count: > 0 } with)
        {
            writer.WriteStartObject("With");
            foreach (var (part, known) in with)
            {
                writer.WriteStartArray(part);
                foreach (var text in known)
                {
                    writer.WriteStringValue(text);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    internal static void WriteVersion(Utf8JsonWriter writer, string name, PlacementSyncVersion version)
    {
        writer.WriteStartObject(name);
        foreach (var (computer, number) in version.Entries)
        {
            writer.WriteNumber(computer, number);
        }

        writer.WriteEndObject();
    }

    /// <summary>Null when the field is valid.</summary>
    internal static PlacementSyncFileStatus? ReadValues(string key, JsonElement element, out IReadOnlyList<PlacementSyncValue> values)
    {
        var read = new List<PlacementSyncValue>();
        values = read;
        var elements = element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToArray() : [element];
        if (elements.Length is 0 or > MaxValuesPerField)
        {
            return PlacementSyncFileStatus.InvalidValue;
        }

        foreach (var item in elements)
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "Value") is not { } value || !PlacementSyncKeys.IsValid(key, value))
            {
                return PlacementSyncFileStatus.InvalidValue;
            }

            if (!item.TryGetProperty("Seen", out var s) || !TryVersion(s, out var seen))
            {
                return PlacementSyncFileStatus.InvalidVersion;
            }

            SortedDictionary<string, IReadOnlyList<string>>? with = null;
            if (item.TryGetProperty("With", out var w))
            {
                with = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                foreach (var known in w.EnumerateObject())
                {
                    if (known.Value.ValueKind != JsonValueKind.Array || known.Value.GetArrayLength() > MaxValuesPerField || known.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)
                        || !with.TryAdd(known.Name, [.. known.Value.EnumerateArray().Select(x => x.GetString()!)]))
                    {
                        return PlacementSyncFileStatus.InvalidValue;
                    }
                }
            }

            if (read.Any(r => r.Value == value))
            {
                return PlacementSyncFileStatus.DuplicateField;
            }

            read.Add(new PlacementSyncValue(value, seen, with is { Count: > 0 } ? with : null));
        }

        return null;
    }

    internal static bool TryVersion(JsonElement element, out PlacementSyncVersion version)
    {
        version = PlacementSyncVersion.None;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var entries = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var entry in element.EnumerateObject())
        {
            if (!IsComputer(entry.Name) || !TryNumber(entry.Value, out var number) || number < 1 || entries.Count == MaxComputers || !entries.TryAdd(entry.Name, number))
            {
                return false;
            }
        }

        version = PlacementSyncVersion.From(entries);
        return true;
    }

    internal static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool TryNumber(JsonElement element, out long number)
    {
        number = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out number) && number is >= 0 and <= MaxNumber;
    }

    private static string ReplaceFirst(string text, string old, string with)
    {
        var at = text.IndexOf(old, StringComparison.Ordinal);
        return at < 0 ? text : string.Concat(text.AsSpan(0, at), with, text.AsSpan(at + old.Length));
    }

    [GeneratedRegex("^\\{\\s*\"Publication\": \"([0-9a-f]{64})\"", RegexOptions.CultureInvariant)]
    private static partial Regex PublicationPattern();

    [GeneratedRegex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ComputerPattern();
}
