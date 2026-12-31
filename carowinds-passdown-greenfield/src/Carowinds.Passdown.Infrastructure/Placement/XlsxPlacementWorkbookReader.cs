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
/// Breaker / Float) and may be missing; every row after that with a date in column A is read. RC.19 Stage 9: a location's
/// columns end where the next heading begins, and whatever has names but no place here is reported, never dropped silently.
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
            return Interpret(cells, locations, YearPattern().IsMatch(chosen.Trim()) ? chosen.Trim() : null) with { SheetName = chosen, AvailableSheets = yearSheets.Length > 0 ? yearSheets : [.. sheets.Keys] };
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger?.LogWarning("Placement workbook could not be read ({ExceptionType}).", ex.GetType().Name);
            throw ex is InvalidDataException ? ex : new InvalidDataException("This file couldn't be read as an Excel workbook (.xlsx).", ex);
        }
    }

    private sealed record LocationColumns(string LocationId, string Heading, int? Open, int? Close);

    /// <summary>Turns the sheet's cells into dated placements. The sheet names are the caller's.</summary>
    private static PlacementWorkbookReadResult Interpret(IReadOnlyDictionary<(int Row, int Column), string> cells, IReadOnlyList<PlacementLocation> locations, string? sheetYear)
    {
        // Without an Open/Close row the dates start directly under the headings.
        var firstRow = cells.TryGetValue((2, 1), out var second) && TryParseDate(second, sheetYear, out _) ? 2 : 3;
        var labels = cells.Where(c => c.Key.Row == 2 && firstRow == 3).ToDictionary(c => c.Key.Column, c => PlacementLocationMatcher.Normalize(c.Value));
        var header = cells.Where(c => c.Key.Row == 1 && c.Key.Column > 1 && PlacementLocationMatcher.Normalize(c.Value).Length > 0)
            .OrderBy(c => c.Key.Column).Select(c => (c.Key.Column, Text: c.Value.Trim())).ToArray();
        var lastColumn = cells.Keys.Select(k => k.Column).DefaultIfEmpty(1).Max();

        var found = new List<LocationColumns>();
        var breakers = new Dictionary<int, int>(); // column → slot
        var ignored = new HashSet<int> { 1 };
        var unmatched = new List<string>();
        var headings = new Dictionary<int, string>();
        for (var i = 0; i < header.Length; i++)
        {
            var (column, text) = header[i];
            var key = PlacementLocationMatcher.Normalize(text);
            var location = PlacementLocationMatcher.Match(text, locations);

            // The name written over both columns, instead of over merged ones, is one heading.
            while (location is not null && i + 1 < header.Length && header[i + 1].Column == header[i].Column + 1
                && PlacementLocationMatcher.Match(header[i + 1].Text, locations)?.Id == location.Id)
            {
                i++;
            }

            var end = i + 1 < header.Length ? header[i + 1].Column - 1 : lastColumn;
            for (var c = column; c <= end; c++)
            {
                headings[c] = text;
            }

            if (key.All(char.IsDigit) && location is null || key is "date" or "hours" or "opday")
            {
                ignored.UnionWith(Enumerable.Range(column, Math.Max(0, end - column + 1)));
            }
            else if (BreakerHeaders.Contains(key))
            {
                for (var c = column; c <= end && c < column + PlacementDay.BreakerSlotCount; c++)
                {
                    breakers[c] = labels.GetValueOrDefault(c) switch { "am1" or "am" => 0, "am2" => 1, "pm1" or "pm" => 2, "pm2" => 3, _ => c - column };
                }
            }
            else if (location is not null && found.All(l => l.LocationId != location.Id))
            {
                found.Add(ColumnsOf(location.Id, text, column, end, labels));
            }
            else
            {
                unmatched.Add(text);
            }
        }

        var days = new Dictionary<DateOnly, PlacementDay>();
        var dated = new HashSet<int>();
        var seen = new HashSet<DateOnly>();
        var repeated = new SortedSet<DateOnly>();
        var withoutDate = new List<int>();
        var used = found.SelectMany(l => new[] { l.Open, l.Close }).OfType<int>().Concat(breakers.Keys).ToHashSet();
        foreach (var row in cells.Keys.Select(k => k.Row).Where(r => r >= firstRow).Distinct().Order())
        {
            string At(int? column) => column is { } c ? Clean(cells.GetValueOrDefault((row, c))) : string.Empty;

            if (!cells.TryGetValue((row, 1), out var dateText) || !TryParseDate(dateText, sheetYear, out var date))
            {
                if (used.Any(c => At(c) is { Length: > 0 } text && !IsClosedWord(text)))
                {
                    withoutDate.Add(row);
                }

                continue;
            }

            dated.Add(row);
            if (!seen.Add(date))
            {
                repeated.Add(date);
            }

            var assignments = new List<PlacementAssignment>();
            foreach (var location in found)
            {
                var (open, close) = (At(location.Open), At(location.Close));
                var openClosed = IsClosedWord(open);
                var closeClosed = IsClosedWord(close);
                if ((openClosed || open.Length == 0) && (closeClosed || close.Length == 0) && (openClosed || closeClosed))
                {
                    assignments.Add(new PlacementAssignment(location.LocationId, string.Empty, string.Empty, IsClosed: true));
                }
                else if (open.Length > 0 || close.Length > 0)
                {
                    assignments.Add(new PlacementAssignment(location.LocationId, openClosed ? string.Empty : open, closeClosed ? string.Empty : close, IsClosed: false));
                }
            }

            var slots = new string[PlacementDay.BreakerSlotCount];
            foreach (var (column, slot) in breakers)
            {
                slots[slot] = IsClosedWord(At(column)) ? string.Empty : At(column);
            }

            var day = new PlacementDay(assignments, slots);

            // A row with only "Closed" everywhere (a closed park day) is not a placement worth importing.
            if (day.Assignments.Any(a => a.HasNames) || day.Breakers.Any(b => b.Length > 0))
            {
                days[date] = day;
            }
        }

        var skipped = cells.Where(c => dated.Contains(c.Key.Row) && !used.Contains(c.Key.Column) && !ignored.Contains(c.Key.Column) && Clean(c.Value) is { Length: > 0 } text && !IsClosedWord(text))
            .GroupBy(c => c.Key.Column).OrderBy(g => g.Key)
            .Select(g => new PlacementWorkbookSkippedColumn(ColumnName(g.Key), headings.GetValueOrDefault(g.Key, string.Empty), g.Count())).ToArray();
        int Dates(Func<PlacementDay, bool> has) => days.Values.Count(has);
        return new PlacementWorkbookReadResult(string.Empty, days, unmatched, [])
        {
            Locations = [.. found.Select(l => new PlacementWorkbookLocation(l.LocationId, l.Heading,
                l.Open is { } open ? ColumnName(open) : null, l.Close is { } close ? ColumnName(close) : null,
                Dates(d => d.For(l.LocationId) is { Open.Length: > 0 }), Dates(d => d.For(l.LocationId) is { Close.Length: > 0 })))],
            BreakerColumns = breakers.Count == 0 ? null : breakers.Count == 1 ? ColumnName(breakers.Keys.Min()) : $"{ColumnName(breakers.Keys.Min())}–{ColumnName(breakers.Keys.Max())}",
            BreakerDates = Dates(d => d.Breakers.Any(b => b.Length > 0)),
            SkippedColumns = skipped,
            RowsWithoutDate = withoutDate,
            RepeatedDates = [.. repeated],
        };
    }

    /// <summary>The columns labelled Open and Close under a heading; without labels the first is Open and the next, if it has no heading of its own, Close.</summary>
    private static LocationColumns ColumnsOf(string locationId, string heading, int column, int end, Dictionary<int, string> labels)
    {
        int? Labelled(params string[] words) => Enumerable.Range(column, end - column + 1).Where(c => words.Contains(labels.GetValueOrDefault(c))).Select(c => (int?)c).FirstOrDefault();
        var close = Labelled("close", "closing");
        int? open = Labelled("open", "opening") ?? (close == column ? null : column);
        if (close is null && open < end && !labels.ContainsKey(open.Value + 1))
        {
            close = open + 1;
        }

        return new LocationColumns(locationId, heading, open, close);
    }

    private static string ColumnName(int number)
    {
        var name = string.Empty;
        for (; number > 0; number = (number - 1) / 26)
        {
            name = (char)('A' + ((number - 1) % 26)) + name;
        }

        return name;
    }

    private static bool TryParseDate(string text, string? sheetYear, out DateOnly date)
    {
        date = default;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 20000 and < 80000)
        {
            date = DateOnly.FromDateTime(DateTime.FromOADate(Math.Floor(serial)));
            return true;
        }

        // "December 12" belongs to the sheet's year, not to the year it is read in. A weekday that doesn't fit is no date.
        var full = YearInDate().IsMatch(text) || sheetYear is null ? text : $"{text.Trim().TrimEnd(',')}{(text.Contains('/', StringComparison.Ordinal) ? "/" : ", ")}{sheetYear}";
        return DateOnly.TryParse(full, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out date);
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

    [GeneratedRegex(@"\d{4}|\d+[/\-.]\d+[/\-.]\d+|\d+-\p{L}+-\d+")]
    private static partial Regex YearInDate();

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex YearPattern();
}
