using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40 (spec §24A.7): reads one year's sheet of the Admissions placement workbook straight from the <c>.xlsx</c>
/// package (a ZIP of XML parts) with no spreadsheet library. The file is opened read-only and never written. Only stored
/// cell values are read; formulas are not evaluated. DTDs are refused and part sizes are capped. Cell text (names) is
/// never logged.
/// <para>
/// Layout it expects (the yearly sheets of the workbook): row 1 holds the date header in column A and each location's
/// name above its Open column, with Close immediately to its right; row 2 holds Open/Close (and AM 1 … PM 2 under
/// Breaker / Float); data starts on row 3 with an Excel date in column A.
/// </para>
/// </summary>
public sealed partial class XlsxPlacementWorkbookReader(ILogger<XlsxPlacementWorkbookReader>? logger = null) : IPlacementWorkbookReader
{
    private const long MaxPartBytes = 64L * 1024 * 1024;
    private const string MainNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static readonly string[] BreakerHeaders = ["breakerfloat", "breaker", "float", "breakers"];

    public Task<PlacementWorkbookReadResult> ReadAsync(
        string path,
        string? sheetName,
        IReadOnlyList<PlacementLocation> locations,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(locations);
        return Task.Run(() => Read(path, sheetName, locations, cancellationToken), cancellationToken);
    }

    private PlacementWorkbookReadResult Read(string path, string? sheetName, IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var sheets = ReadSheetList(zip);
            var yearSheets = sheets.Keys.Where(name => YearPattern().IsMatch(name.Trim())).OrderByDescending(name => name.Trim(), StringComparer.Ordinal).ToArray();
            var chosen = sheetName ?? yearSheets.FirstOrDefault()
                ?? throw new InvalidDataException("The workbook has no sheet named after a year (for example 2026).");
            if (!sheets.TryGetValue(chosen, out var sheetPart))
            {
                throw new InvalidDataException($"The workbook has no sheet named \"{chosen}\".");
            }

            var sharedStrings = ReadSharedStrings(zip);
            var cells = ReadCells(zip, sheetPart, sharedStrings, cancellationToken);
            var (days, unmatched) = Interpret(cells, locations);
            return new PlacementWorkbookReadResult(chosen, days, unmatched, yearSheets.Length > 0 ? yearSheets : [.. sheets.Keys]);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("Placement workbook could not be read ({ExceptionType}).", ex.GetType().Name);
            throw ex is InvalidDataException ? ex : new InvalidDataException("This file couldn't be read as an Excel workbook (.xlsx).", ex);
        }
    }

    /// <summary>Turns the sheet's cells into dated placements. Internal for tests.</summary>
    internal static (IReadOnlyDictionary<DateOnly, PlacementDay> Days, IReadOnlyList<string> Unmatched) Interpret(
        IReadOnlyDictionary<(int Row, int Column), string> cells,
        IReadOnlyList<PlacementLocation> locations)
    {
        var header = cells.Where(c => c.Key.Row == 1).OrderBy(c => c.Key.Column).ToArray();
        var subHeader = cells.Where(c => c.Key.Row == 2).ToDictionary(c => c.Key.Column, c => PlacementLocationMatcher.Normalize(c.Value));

        var locationColumns = new List<(string LocationId, int OpenColumn)>();
        var breakerColumns = new List<int>();
        var unmatched = new List<string>();
        foreach (var ((_, column), text) in header)
        {
            var key = PlacementLocationMatcher.Normalize(text);
            if (key.Length == 0 || column == 1 || key.All(char.IsDigit) || key is "date" or "hours" or "opday")
            {
                continue;
            }

            if (BreakerHeaders.Contains(key))
            {
                for (var c = column; c < column + PlacementDay.BreakerSlotCount; c++)
                {
                    breakerColumns.Add(c);
                }

                continue;
            }

            if (PlacementLocationMatcher.Match(text, locations) is { } location
                && locationColumns.All(l => l.LocationId != location.Id))
            {
                locationColumns.Add((location.Id, column));
            }
            else
            {
                unmatched.Add(text.Trim());
            }
        }

        var days = new Dictionary<DateOnly, PlacementDay>();
        foreach (var row in cells.Keys.Select(k => k.Row).Where(r => r >= 3).Distinct().Order())
        {
            if (!cells.TryGetValue((row, 1), out var dateText) || !TryParseDate(dateText, out var date))
            {
                continue;
            }

            var assignments = new List<PlacementAssignment>();
            foreach (var (locationId, openColumn) in locationColumns)
            {
                var closeColumn = openColumn + 1;
                if (subHeader.TryGetValue(closeColumn, out var closeLabel) && closeLabel.Length > 0 && closeLabel != "close")
                {
                    closeColumn = -1; // a single-column location: no Close name
                }

                var open = Clean(cells.GetValueOrDefault((row, openColumn)));
                var close = closeColumn > 0 ? Clean(cells.GetValueOrDefault((row, closeColumn))) : string.Empty;
                var openClosed = IsClosedWord(open);
                var closeClosed = IsClosedWord(close);
                if ((openClosed || open.Length == 0) && (closeClosed || close.Length == 0) && (openClosed || closeClosed))
                {
                    assignments.Add(new PlacementAssignment(locationId, string.Empty, string.Empty, IsClosed: true));
                }
                else if (open.Length > 0 || close.Length > 0)
                {
                    assignments.Add(new PlacementAssignment(locationId, openClosed ? string.Empty : open, closeClosed ? string.Empty : close, IsClosed: false));
                }
            }

            var breakers = breakerColumns.Select(c => Clean(cells.GetValueOrDefault((row, c)))).Select(b => IsClosedWord(b) ? string.Empty : b).ToArray();
            var day = new PlacementDay(assignments, breakers);

            // A row with only "Closed" everywhere (a closed park day) is not a placement worth importing.
            if (!day.IsEmpty && (day.Assignments.Any(a => a.HasNames) || day.Breakers.Any(b => b.Length > 0)))
            {
                days[date] = day;
            }
        }

        return (days, unmatched);
    }

    private static bool TryParseDate(string text, out DateOnly date)
    {
        date = default;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 20000 and < 80000)
        {
            date = DateOnly.FromDateTime(DateTime.FromOADate(Math.Floor(serial)));
            return true;
        }

        return DateOnly.TryParse(text, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out date);
    }

    private static string Clean(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        return text is "None" or "none" or "---" or "-" or "0" ? string.Empty : text;
    }

    private static bool IsClosedWord(string value) => value.Equals("Closed", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ReadSheetList(ZipArchive zip)
    {
        var relationships = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = OpenPart(zip, "xl/_rels/workbook.xml.rels"))
        {
            while (reader.Read())
            {
                if (reader is { NodeType: XmlNodeType.Element, LocalName: "Relationship" }
                    && reader.GetAttribute("Id") is { } id && reader.GetAttribute("Target") is { } target)
                {
                    var part = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
                    relationships[id] = part;
                }
            }
        }

        var sheets = new Dictionary<string, string>(StringComparer.Ordinal);
        using var workbook = OpenPart(zip, "xl/workbook.xml");
        while (workbook.Read())
        {
            if (workbook is { NodeType: XmlNodeType.Element, LocalName: "sheet", NamespaceURI: MainNamespace }
                && workbook.GetAttribute("name") is { } name
                && workbook.GetAttribute("id", RelationshipNamespace) is { } rid
                && relationships.TryGetValue(rid, out var part))
            {
                sheets[name] = part;
            }
        }

        return sheets;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var strings = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is null)
        {
            return strings;
        }

        using var reader = OpenPart(zip, "xl/sharedStrings.xml");
        while (reader.Read())
        {
            if (reader is { NodeType: XmlNodeType.Element, LocalName: "si" })
            {
                strings.Add(ReadTextRuns(reader));
            }
        }

        return strings;
    }

    /// <summary>Concatenates every &lt;t&gt; under the current element (rich text runs), skipping phonetic hints.</summary>
    private static string ReadTextRuns(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            return string.Empty;
        }

        var depth = reader.Depth;
        var text = new System.Text.StringBuilder();
        while (reader.Read() && reader.Depth > depth)
        {
            if (reader is { NodeType: XmlNodeType.Element, LocalName: "rPh" })
            {
                reader.Skip();
                if (reader.Depth <= depth)
                {
                    break;
                }
            }

            if (reader is { NodeType: XmlNodeType.Element, LocalName: "t" } && !reader.IsEmptyElement)
            {
                text.Append(reader.ReadElementContentAsString());
                if (reader.Depth <= depth)
                {
                    break;
                }
            }
        }

        return text.ToString();
    }

    private static Dictionary<(int Row, int Column), string> ReadCells(ZipArchive zip, string part, List<string> sharedStrings, CancellationToken cancellationToken)
    {
        var cells = new Dictionary<(int, int), string>();
        using var reader = OpenPart(zip, part);
        while (reader.Read())
        {
            if (reader is not { NodeType: XmlNodeType.Element, LocalName: "c" })
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var reference = reader.GetAttribute("r");
            var type = reader.GetAttribute("t");
            if (reference is null || !TryParseReference(reference, out var row, out var column) || reader.IsEmptyElement)
            {
                continue;
            }

            string? value = null;
            var depth = reader.Depth;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader is { NodeType: XmlNodeType.Element, LocalName: "v" } && !reader.IsEmptyElement)
                {
                    value = reader.ReadElementContentAsString();
                }
                else if (reader is { NodeType: XmlNodeType.Element, LocalName: "is" })
                {
                    value = ReadTextRuns(reader);
                }

                if (reader.Depth <= depth)
                {
                    break;
                }
            }

            if (value is null)
            {
                continue;
            }

            if (type == "s")
            {
                value = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < sharedStrings.Count
                    ? sharedStrings[index]
                    : null;
            }
            else if (type == "e")
            {
                value = null; // #REF! and other errors are not names
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                cells[(row, column)] = value;
            }
        }

        return cells;
    }

    private static bool TryParseReference(string reference, out int row, out int column)
    {
        row = 0;
        column = 0;
        var i = 0;
        while (i < reference.Length && char.IsAsciiLetter(reference[i]))
        {
            column = (column * 26) + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            i++;
        }

        return i > 0 && int.TryParse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out row);
    }

    private static XmlReader OpenPart(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException("This file is not an Excel workbook (.xlsx).");
        if (entry.Length > MaxPartBytes)
        {
            throw new InvalidDataException("This workbook is too large to import.");
        }

        return XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = false,
            CloseInput = true,
        });
    }

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex YearPattern();
}
