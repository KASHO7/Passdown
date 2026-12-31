using System.IO.Compression;
using System.Text;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Clipboard;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 40 (spec §24A.7–§24A.8): the local placement store, the workbook import and the picture payload. Synthetic names only.</summary>
public sealed class PlacementInfrastructureTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 12, 12);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-placement-tests-{Guid.NewGuid():N}");

    public PlacementInfrastructureTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string FilePath => Path.Combine(_directory, "admissions-placement.json");

    private FilePlacementStore NewStore() => new(FilePath);

    private static PlacementDay Day(string open, string close = "") =>
        new([new PlacementAssignment("admissions-one", open, close, false)], ["F. Float", "", "", ""]);

    [Fact]
    public async Task MissingFile_ReturnsDefaults_AndNeverWrites()
    {
        var store = NewStore();

        Assert.Equal(PlacementDefaults.Locations, await store.LoadLocationsAsync());
        Assert.True((await store.LoadDayAsync(Date)).IsEmpty);
        Assert.Null(await store.LoadMostRecentBeforeAsync(Date));
        Assert.Empty(await store.LoadKnownNamesAsync());
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task SaveAndLoad_RoundTrips_AndKeepsEveryDate()
    {
        var store = NewStore();
        for (var i = 0; i < 400; i++)
        {
            await store.SaveDayAsync(Date.AddDays(-i), Day($"P. Person{i}"));
        }

        var reread = NewStore();
        Assert.True((await reread.LoadDayAsync(Date)).SameAs(Day("P. Person0")));
        Assert.True((await reread.LoadDayAsync(Date.AddDays(-399))).SameAs(Day("P. Person399"))); // no expiry
        Assert.Equal(400, (await reread.LoadRangeAsync(Date.AddDays(-500), Date)).Count);
    }

    [Fact]
    public async Task SavingEmpty_RemovesOnlyThatDate()
    {
        var store = NewStore();
        await store.SaveDayAsync(Date, Day("A. One"));
        await store.SaveDayAsync(Date.AddDays(1), Day("B. Two"));

        await store.SaveDayAsync(Date, PlacementDay.Empty);

        Assert.True((await store.LoadDayAsync(Date)).IsEmpty);
        Assert.False((await store.LoadDayAsync(Date.AddDays(1))).IsEmpty);
    }

    [Fact]
    public async Task UnreadableFile_IsNeverReplaced()
    {
        await File.WriteAllTextAsync(FilePath, "{ not json");
        var store = NewStore();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveDayAsync(Date, Day("A. One")));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveLocationsAsync(PlacementDefaults.Locations));
        Assert.Equal("{ not json", await File.ReadAllTextAsync(FilePath));
        Assert.True((await store.LoadDayAsync(Date)).IsEmpty);
    }

    [Fact]
    public async Task SaveDaysIfEmpty_NeverOverwrites()
    {
        var store = NewStore();
        await store.SaveDayAsync(Date, Day("Kept"));

        var saved = await store.SaveDaysIfEmptyAsync(new Dictionary<DateOnly, PlacementDay>
        {
            [Date] = Day("Replacement"),
            [Date.AddDays(1)] = Day("New"),
            [Date.AddDays(2)] = PlacementDay.Empty,
        });

        Assert.Equal([Date.AddDays(1)], saved.Dates);
        Assert.Equal("Kept", (await store.LoadDayAsync(Date)).Assignments[0].Open);
        Assert.Equal("New", (await store.LoadDayAsync(Date.AddDays(1))).Assignments[0].Open);
    }

    [Fact]
    public async Task MostRecentBefore_SkipsLaterDates()
    {
        var store = NewStore();
        await store.SaveDayAsync(Date.AddDays(-3), Day("Earlier"));
        await store.SaveDayAsync(Date.AddDays(-1), Day("Latest"));
        await store.SaveDayAsync(Date.AddDays(2), Day("Future"));

        var found = await store.LoadMostRecentBeforeAsync(Date);

        Assert.Equal(Date.AddDays(-1), found?.Date);
        Assert.Equal("Latest", found?.Day.Assignments[0].Open);
    }

    [Fact]
    public async Task KnownNames_SplitShared_SkipClosed_MostUsedFirst()
    {
        var store = NewStore();
        await store.SaveDayAsync(Date, new PlacementDay(
            [
                new PlacementAssignment("admissions-one", "A. Alpha", "B. Bravo/C. Charlie", false),
                new PlacementAssignment("access-control", "B. Bravo", "Closed", false),
            ], ["None", "", "", ""]));

        Assert.Equal(["B. Bravo", "A. Alpha", "C. Charlie"], await store.LoadKnownNamesAsync());
    }

    [Fact]
    public async Task Locations_RoundTrip_WithHiddenFlag()
    {
        var store = NewStore();
        var locations = PlacementDefaults.Locations.Take(2).Append(new PlacementLocation("custom-1", "Scarowinds", IsHidden: true)).ToArray();

        await store.SaveLocationsAsync(locations);

        // Phase 43D2A: a location the saving screen didn't list is kept (there is no removing, only hiding).
        var stored = await NewStore().LoadLocationsAsync();
        Assert.Equal(locations, stored.Where(locations.Contains));
        Assert.Equal(PlacementDefaults.Locations.Append(locations[^1]).OrderBy(l => l.Id), stored.OrderBy(l => l.Id));
    }

    [Fact]
    public async Task Workbook_YearSheet_IsReadIntoPlacements()
    {
        var path = WriteWorkbook(new Dictionary<string, string[][]>
        {
            ["Combined Placement"] = [["ignored"]],
            ["2025"] = [["Date"]],
            ["2026"] =
            [
                ["Date", "Hours", "Op Day", "Admissions One", "", "Access Control", "", "Waterpark Gate", "", "Breaker / Float", "", "", "", "Festival of Music"],
                ["", "", "", "Open", "Close", "Open", "Close", "Open", "Close", "AM 1", "AM 2", "PM 1", "PM 2"],
                ["46368", "12:00 - 20:00", "170", "A. Alpha", "B. Bravo", "C. Charlie/D. Delta", "Closed", "Closed", "Closed", "F. Float", "None", "", "G. Golf"],
                ["46369", "Closed", "", "Closed", "Closed", "", "", "Closed", "Closed"],
                ["", "", "", "A. Alpha"],
            ],
        });

        var result = await new XlsxPlacementWorkbookReader().ReadAsync(path, null, PlacementDefaults.Locations);

        Assert.Equal("2026", result.SheetName);
        Assert.Equal(["2026", "2025"], result.AvailableSheets);
        Assert.Equal(["Festival of Music"], result.UnmatchedColumns);
        var day = Assert.Single(result.Days);
        Assert.Equal(new DateOnly(2026, 12, 12), day.Key);
        Assert.Equal(new PlacementAssignment("admissions-one", "A. Alpha", "B. Bravo", false), day.Value.For("admissions-one"));
        Assert.Equal(new PlacementAssignment("access-control", "C. Charlie/D. Delta", "", false), day.Value.For("access-control"));
        Assert.True(day.Value.For("waterpark-gate")!.IsClosed);
        Assert.Equal(["F. Float", "", "", "G. Golf"], day.Value.Breakers);
    }

    [Fact]
    public async Task Workbook_NotAWorkbook_OrMissingSheet_Throws()
    {
        var text = Path.Combine(_directory, "notes.xlsx");
        await File.WriteAllTextAsync(text, "hello");
        var reader = new XlsxPlacementWorkbookReader();

        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(text, null, PlacementDefaults.Locations));
        var path = WriteWorkbook(new Dictionary<string, string[][]> { ["Manual"] = [["x"]] });
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(path, null, PlacementDefaults.Locations));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(path, "2026", PlacementDefaults.Locations));
    }

    [Fact]
    public async Task Workbook_IsNeverModified()
    {
        var path = WriteWorkbook(new Dictionary<string, string[][]> { ["2026"] = [["Date", "", "", "Admissions One"], [""], ["46368", "", "", "A. Alpha"]] });
        var before = await File.ReadAllBytesAsync(path);
        var stamp = File.GetLastWriteTimeUtc(path);

        await new XlsxPlacementWorkbookReader().ReadAsync(path, "2026", PlacementDefaults.Locations);

        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Dib_IsBottomUp_WithA40ByteHeader()
    {
        // 1×2 picture: top pixel red, bottom pixel blue (BGRA).
        var dib = DibPayload.Build(1, 2, [0, 0, 255, 255, 255, 0, 0, 255]);

        Assert.Equal(40 + 8, dib.Length);
        Assert.Equal(40, BitConverter.ToInt32(dib, 0));
        Assert.Equal(2, BitConverter.ToInt32(dib, 8));
        Assert.Equal(32, BitConverter.ToInt16(dib, 14));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, dib[40..44]); // bottom row first
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, dib[44..48]);
        Assert.Throws<ArgumentException>(() => DibPayload.Build(2, 2, new byte[4]));
    }

    [Theory]
    [InlineData("Access Control", "access-control")]
    [InlineData("Access Control-Carowinds OD (1220)", "access-control")]
    [InlineData("Administration / Office", "administration")]
    [InlineData("lost & found", "lost-and-found")]
    [InlineData("Festival of Music", null)]
    [InlineData("Sal", null)]
    public void LocationMatcher_MatchesWorkbookHeaders(string header, string? expectedId) =>
        Assert.Equal(expectedId, PlacementLocationMatcher.Match(header, PlacementDefaults.Locations)?.Id);

    // ----- RC.19 Stage 9: every location and field, or said that it isn't imported -----

    private static readonly string[] Names = [.. PlacementDefaults.Locations.Select(l => l.Name.Split(" (")[0])];
    private static readonly string[] Numbers = [.. PlacementDefaults.Locations.Select(l => l.Name.Contains('(', StringComparison.Ordinal) ? l.Name.Split('(', ')')[1] : string.Empty)];
    private static readonly string[] Labels = ["", "", "", .. Enumerable.Repeat(new[] { "Open", "Close" }, 11).SelectMany(x => x), "AM 1", "AM 2", "PM 1", "PM 2"];
    private static readonly string[] FullRow = ["46368", "12:00 - 20:00", "170", .. Enumerable.Range(1, 26).Select(i => $"Synthetic N{i:00}")];

    private static string[] Headings(Func<string, string, string> heading) => ["Date", "Hours", "Op Day", .. Names.Zip(Numbers, heading).SelectMany(h => new[] { h, "" }), "Breaker / Float"];

    private async Task<PlacementWorkbookReadResult> ReadAsync(IReadOnlyList<PlacementLocation> locations, params string[][] rows) =>
        await new XlsxPlacementWorkbookReader().ReadAsync(WriteWorkbook(new() { ["2026"] = rows }), null, locations);

    private static void AssertFullDay(PlacementDay day)
    {
        for (var i = 0; i < 11; i++)
        {
            Assert.Equal(new PlacementAssignment(PlacementDefaults.Locations[i].Id, $"Synthetic N{(2 * i) + 1:00}", $"Synthetic N{(2 * i) + 2:00}", false), day.For(PlacementDefaults.Locations[i].Id));
        }

        Assert.Equal(["Synthetic N23", "Synthetic N24", "Synthetic N25", "Synthetic N26"], day.Breakers);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("name (number)")]
    [InlineData("number name")] // imported only Admissions One, Training and the office before RC.19
    [InlineData("number - name")]
    [InlineData("(number) name")]
    [InlineData("Admissions name")] // imported only Admissions One before RC.19
    public async Task Workbook_EveryLocationAndField_IsRead_HoweverTheHeadingIsWritten(string form)
    {
        string Heading(string name, string number) => number.Length == 0
            ? form.StartsWith("Admissions", StringComparison.Ordinal) && !name.StartsWith("Admissions", StringComparison.Ordinal) ? "Admissions " + name : name
            : form.Replace("name", name, StringComparison.Ordinal).Replace("number", number, StringComparison.Ordinal);

        var result = await ReadAsync(PlacementDefaults.Locations, Headings(Heading), Labels, FullRow);

        AssertFullDay(Assert.Single(result.Days).Value);
        Assert.Equal(PlacementDefaults.Locations.Select(l => l.Id), result.Locations.Select(l => l.LocationId));
        Assert.All(result.Locations, l => Assert.Equal((1, 1), (l.OpenDates, l.CloseDates)));
        Assert.Equal(("D", "E"), (result.Locations[0].OpenColumn, result.Locations[0].CloseColumn));
        Assert.Equal(("Z–AC", 1), (result.BreakerColumns, result.BreakerDates));
        Assert.Empty(result.UnmatchedColumns);
        Assert.Empty(result.SkippedColumns);
        Assert.Empty(result.RowsWithoutDate);
    }

    [Fact]
    public async Task Workbook_LocationsRenamedHere_AreStillFound()
    {
        var numberFirst = PlacementDefaults.Locations.Select((l, i) => Numbers[i].Length > 0 ? l with { Name = $"{Numbers[i]} {Names[i]}" } : l).ToArray();
        AssertFullDay(Assert.Single((await ReadAsync(numberFirst, Headings((name, _) => name), Labels, FullRow)).Days).Value);

        var otherNames = PlacementDefaults.Locations.Select((l, i) => l with { Name = $"Synthetic Place {(char)('A' + i)}" }).ToArray();
        AssertFullDay(Assert.Single((await ReadAsync(otherNames, Headings((name, _) => name), Labels, FullRow)).Days).Value);
    }

    [Fact]
    public async Task Workbook_OneColumnPerLocation_NeverTakesTheNextLocationsNames()
    {
        var result = await ReadAsync(PlacementDefaults.Locations, ["Date", "Admissions One", "Sales", "Toll Plaza"], ["46368", "Synthetic A", "Synthetic B", "Synthetic C"], ["46369", "Synthetic D"]);

        Assert.Equal(2, result.Days.Count); // no Open/Close row: the first date is directly under the headings
        var day = result.Days[Date];
        Assert.Equal(("Synthetic A", ""), (day.For("admissions-one")!.Open, day.For("admissions-one")!.Close));
        Assert.Equal(("Synthetic B", ""), (day.For("sales")!.Open, day.For("sales")!.Close));
        Assert.All(result.Locations, l => Assert.Null(l.CloseColumn));
    }

    [Fact]
    public async Task Workbook_TwoBreakerColumns_NeverTakeTheNextLocationsNames()
    {
        var result = await ReadAsync(PlacementDefaults.Locations, ["Date", "Breaker", "", "Sales"], ["", "AM", "PM", "Open", "Close"], ["46368", "Synthetic A", "Synthetic B", "Synthetic C", "Synthetic D"]);

        var day = Assert.Single(result.Days).Value;
        Assert.Equal(["Synthetic A", "", "Synthetic B", ""], day.Breakers);
        Assert.Equal(("Synthetic C", "Synthetic D"), (day.For("sales")!.Open, day.For("sales")!.Close));
    }

    [Fact]
    public async Task Workbook_WhatIsNotImported_IsReported()
    {
        var result = await ReadAsync(PlacementDefaults.Locations,
            ["Date", "Sales", "", "", "Festival of Music", "", "Guest"],
            ["", "Open", "Close", "Mid", "Open", "Close", "Open"],
            ["46368", "Synthetic A", "Synthetic B", "Synthetic C", "Synthetic D", "", "Synthetic E"],
            ["", "Synthetic F"],
            ["46368", "Synthetic G"]);

        Assert.Equal(["Festival of Music", "Guest"], result.UnmatchedColumns); // "Guest" fits two locations, so neither is guessed
        Assert.Equal([("D", "Sales", 1), ("E", "Festival of Music", 1), ("G", "Guest", 1)], result.SkippedColumns.Select(c => (c.Column, c.Heading, c.Dates)));
        Assert.Equal([4], result.RowsWithoutDate);
        Assert.Equal([Date], result.RepeatedDates);
        Assert.Equal("Synthetic G", Assert.Single(result.Days).Value.For("sales")!.Open);
    }

    [Theory]
    [InlineData("46002", "2025-12-11")]
    [InlineData("46002.5", "2025-12-11")]
    [InlineData("12/11/2025", "2025-12-11")]
    [InlineData("12/11", "2025-12-11")] // the sheet's year, not the year it is read in
    [InlineData("December 11", "2025-12-11")]
    [InlineData("Thursday, December 11", "2025-12-11")]
    [InlineData("1/3/2026", "2026-01-03")] // a sheet may run into the next year
    [InlineData("Friday, December 11", null)] // the weekday doesn't fit: reported, not guessed
    [InlineData("Week 3", null)]
    public async Task Workbook_Dates(string cell, string? expected)
    {
        var path = WriteWorkbook(new() { ["2025"] = [["Date", "Sales"], ["", "Open", "Close"], [cell, "Synthetic A"]] });
        var result = await new XlsxPlacementWorkbookReader().ReadAsync(path, "2025", PlacementDefaults.Locations);

        Assert.Equal(expected, result.FirstDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected is null ? 1 : 0, result.RowsWithoutDate.Count);
    }

    /// <summary>Writes a minimal .xlsx with inline strings and numbers.</summary>
    private string WriteWorkbook(Dictionary<string, string[][]> sheets)
    {
        var path = Path.Combine(_directory, $"book-{Guid.NewGuid():N}.xlsx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var workbook = new StringBuilder("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        var rels = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        var index = 0;
        foreach (var (name, rows) in sheets)
        {
            index++;
            workbook.Append($"<sheet name=\"{name}\" sheetId=\"{index}\" r:id=\"rId{index}\"/>");
            rels.Append($"<Relationship Id=\"rId{index}\" Type=\"worksheet\" Target=\"worksheets/sheet{index}.xml\"/>");
            var sheet = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < rows.Length; r++)
            {
                sheet.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var value = rows[r][c];
                    if (value.Length == 0)
                    {
                        continue;
                    }

                    var reference = Column(c + 1) + (r + 1);
                    sheet.Append(double.TryParse(value, out _)
                        ? $"<c r=\"{reference}\"><v>{value}</v></c>"
                        : $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(value)}</t></is></c>");
                }

                sheet.Append("</row>");
            }

            sheet.Append("</sheetData></worksheet>");
            Write(zip, $"xl/worksheets/sheet{index}.xml", sheet.ToString());
        }

        Write(zip, "xl/workbook.xml", workbook.Append("</sheets></workbook>").ToString());
        Write(zip, "xl/_rels/workbook.xml.rels", rels.Append("</Relationships>").ToString());
        return path;
    }

    private static string Column(int number)
    {
        var name = string.Empty;
        while (number > 0)
        {
            var remainder = (number - 1) % 26;
            name = (char)('A' + remainder) + name;
            number = (number - 1) / 26;
        }

        return name;
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using var stream = zip.CreateEntry(name).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
