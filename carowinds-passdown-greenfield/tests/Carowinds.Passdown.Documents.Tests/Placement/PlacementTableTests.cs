using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;

namespace Carowinds.Passdown.Documents.Tests.Placement;

/// <summary>
/// Phase 40E (spec §24A.6): the pictured placement — one continuous list of the locations with names and the locations
/// the user closed for the date (automatic closures and empty locations left out), every breaker as an equal name, the
/// header with the effective operation — and its measured, adaptive PNG. Synthetic names only. Set
/// <c>PLACEMENT_REFERENCE_DIR</c> to write the review renders (examples A–G) there.
/// </summary>
public sealed class PlacementTableTests
{
    private static readonly DateOnly Date = new(2026, 12, 12);

    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 9:00 PM", "11:15 AM", "11:30 AM");

    private static readonly PlacementParkDay ParkClosed = new(OperationsCalendarOperatingState.Closed);

    internal static PlacementDay SampleDay() => new(
        [
            new PlacementAssignment("admissions-one", "Morgan", "Taylor", false),
            new PlacementAssignment("access-control", "Alex", "Jordan/Casey", false),
            new PlacementAssignment("guest-services", "Jamie", "Jamie", false),
            new PlacementAssignment("waterpark-gate", "", "", true),
            new PlacementAssignment("toll-plaza", "Sam", "", false),
        ],
        ["Riley", "", "Avery", ""]);

    private static PlacementTable Build(PlacementDay day, PlacementParkDay? park = null, IReadOnlyList<PlacementLocation>? locations = null, PlacementRuleSet? rules = null, DateOnly? date = null) =>
        PlacementTableBuilder.Build(date ?? Date, park ?? Open, locations ?? PlacementDefaults.Locations, day, rules ?? PlacementRuleSet.Defaults);

    // ----- Which locations appear -----

    [Fact]
    public void Rows_AreLocationsWithNames_AndTheDatesOwnClosures_InLocationOrder()
    {
        var table = Build(SampleDay());

        Assert.Equal(["admissions-one", "access-control", "guest-services", "waterpark-gate", "toll-plaza"], table.Rows.Select(r => r.LocationId));
        var waterpark = table.Rows.Single(r => r.LocationId == "waterpark-gate");
        Assert.True(waterpark.IsClosedForDate);
        Assert.Equal(("Closed", "Closed"), (waterpark.Open, waterpark.Close)); // in its normal row, both columns
        Assert.DoesNotContain(table.Rows, r => r.LocationId == "sales"); // unassigned: left out
        var toll = table.Rows.Single(r => r.LocationId == "toll-plaza");
        Assert.Equal(("Sam", ""), (toll.Open, toll.Close)); // partially assigned: still a row
        Assert.Equal("#F4B084", table.Rows[0].ColorHex);
    }

    [Fact]
    public void AutomaticallyClosedLocations_AreLeftOut_UnlessTheyHaveNames()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "Morgan", "", false), new PlacementAssignment("toll-plaza", "Sam", "", false)], []);
        var season = PlacementRuleSet.Defaults.WithRule(
            "waterpark-gate",
            new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 9, 7), [])]),
            DateOnly.MinValue);

        var table = Build(day, ParkClosed, rules: season);

        // Access Control, Guest Services (follow the park) and Waterpark Gate (out of season) are closed but not shown.
        Assert.Equal(["admissions-one", "toll-plaza"], table.Rows.Select(r => r.LocationId));
        Assert.True(table.Rows[1].IsRuleConflict); // names on a location its rule closes: kept, flagged
        Assert.False(table.Rows[0].IsRuleConflict);
    }

    [Fact]
    public void ARangeException_IsAnAutomaticClosure_AndIsLeftOut()
    {
        var rules = PlacementRuleSet.Defaults.WithException(new PlacementLocationException("x1", "sales", Date.AddDays(-1), Date.AddDays(1), PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch));
        var table = Build(new PlacementDay([new PlacementAssignment("admissions-one", "Morgan", "", false)], []), rules: rules);
        Assert.DoesNotContain(table.Rows, r => r.LocationId == "sales");
    }

    [Fact]
    public void ClosedTypedIntoAField_StaysInThatColumn_AndIsNotAPerson()
    {
        var day = new PlacementDay([new PlacementAssignment("toll-plaza", "Closed", "Chris", false), new PlacementAssignment("sales", "", "closed", false)], []);

        var table = Build(day, ParkClosed);

        var toll = table.Rows.Single(r => r.LocationId == "toll-plaza");
        Assert.Equal(("Closed", "Chris"), (toll.Open, toll.Close)); // the other field is not changed
        Assert.False(toll.IsClosedForDate);
        var sales = table.Rows.Single(r => r.LocationId == "sales");
        Assert.Equal(("", "closed"), (sales.Open, sales.Close));
        Assert.False(sales.IsRuleConflict); // only a status: no names on a closed location
        Assert.True(PlacementTable.IsClosedWord(sales.Close));
        Assert.Empty(PlacementEligibility.Names("Closed"));
        Assert.Equal(["Chris"], PlacementEligibility.Names("Closed / Chris"));
    }

    [Fact]
    public void HiddenLocation_ShowsWithNamesOrItsDatesClosure_Only()
    {
        var hidden = PlacementDefaults.Locations.Select(l => l.Id is "toll-plaza" or "access-control" or "sales" ? l with { IsHidden = true } : l).ToArray();
        var day = new PlacementDay([new PlacementAssignment("toll-plaza", "Sam", "", false), new PlacementAssignment("access-control", "", "", true)], []);

        var table = Build(day, ParkClosed, hidden);

        Assert.Contains(table.Rows, r => r.LocationId == "toll-plaza");
        Assert.Contains(table.Rows, r => r.LocationId == "access-control" && r.IsClosedForDate);
        Assert.DoesNotContain(table.Rows, r => r.LocationId == "sales");
    }

    [Fact]
    public void ClosedChoice_ShowsClosed_NotTheNamesUnderIt()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "Morgan", "Taylor", true), new PlacementAssignment("sales", "Quinn", "", false)], []);

        var row = Build(day).Rows.Single(r => r.LocationId == "admissions-one");

        Assert.Equal(("Closed", "Closed"), (row.Open, row.Close));
    }

    [Fact]
    public void CustomLocations_KeepOrder_AndStoredOrAssignedColours()
    {
        var locations = PlacementDefaults.Locations.Take(2).Concat([new PlacementLocation("custom-1", "Group Sales Window (1245)"), new PlacementLocation("custom-2", "Season Pass Desk")]).ToArray();
        var rules = PlacementRuleSet.Defaults.WithColor("custom-2", "#123456");
        var day = new PlacementDay([new PlacementAssignment("custom-2", "Peyton", "", false), new PlacementAssignment("custom-1", "Kendall", "", false), new PlacementAssignment("admissions-one", "Morgan", "", false)], []);

        var table = Build(day, locations: locations, rules: rules);

        Assert.Equal(["admissions-one", "custom-1", "custom-2"], table.Rows.Select(r => r.LocationId));
        Assert.Equal(("Group Sales Window", "1245"), (table.Rows[1].DisplayName, table.Rows[1].Number));
        Assert.Equal("#C5B0D5", table.Rows[1].ColorHex); // first extra colour
        Assert.Equal("#123456", table.Rows[2].ColorHex); // the stored colour wins
    }

    [Fact]
    public void LocationNumber_IsSplitFromTheName()
    {
        Assert.Equal(("Access Control", "1220"), PlacementTableBuilder.SplitNumber("Access Control (1220)"));
        Assert.Equal(("Admissions One", (string?)null), PlacementTableBuilder.SplitNumber("Admissions One"));
        Assert.Equal(("Lost & Found", "1285"), PlacementTableBuilder.SplitNumber("Lost & Found (1285)"));
    }

    [Fact]
    public void ClosuresAlone_AreNotAPlacement_AndRenderRefusesAnEmptyOne()
    {
        Assert.True(Build(new PlacementDay([new PlacementAssignment("waterpark-gate", "", "", true)], [])).IsEmpty);
        var empty = Build(PlacementDay.Empty);
        Assert.True(empty.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => PlacementImageRenderer.RenderPng(empty));
        Assert.False(Build(new PlacementDay([], ["Riley", "", "", ""])).IsEmpty); // a breaker alone is
    }

    // ----- Breakers -----

    [Fact]
    public void Breakers_AreEqualNames_InFieldOrder_WithNoSlotLabelsOrPlaceholders()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "Morgan", "", false)], ["Riley", "", "Avery / Kendall", "Peyton"]);

        var table = Build(day);

        Assert.Equal([("AM 1", "Riley"), ("PM 1", "Avery / Kendall"), ("PM 2", "Peyton")], table.Breakers.Select(b => (b.Slot, b.Name))); // the four fields, kept
        Assert.Equal(["Riley", "Avery", "Kendall", "Peyton"], table.BreakerNames);
        Assert.DoesNotContain(table.BreakerNames, n => n.StartsWith("AM", StringComparison.Ordinal) || n.StartsWith("PM", StringComparison.Ordinal));
        Assert.Empty(Build(new PlacementDay([new PlacementAssignment("admissions-one", "Morgan", "", false)], [])).BreakerNames);
    }

    [Fact]
    public void SeveralPeopleInAField_AreOneLineEach()
    {
        var row = Build(new PlacementDay([new PlacementAssignment("admissions-one", "Morgan / Taylor, Alex", " Jordan ", false)], [])).Rows[0];
        Assert.Equal(["Morgan", "Taylor", "Alex"], row.OpenLines);
        Assert.Equal(["Jordan"], row.CloseLines);
    }

    // ----- Header -----

    [Fact]
    public void Title_IsTheFullDate_NeverTodayOrTomorrow()
    {
        // Owner decision 2026-12-11: the picture names the date itself, so it still reads correctly later.
        Assert.Equal("Saturday, December 12, 2026", Build(SampleDay()).Title);
        Assert.Equal("Sunday, December 13, 2026", Build(SampleDay(), date: Date.AddDays(1)).Title);
        Assert.DoesNotContain("Today", Build(SampleDay()).Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Tomorrow", Build(SampleDay()).Title, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Carowinds · Admissions Placement", PlacementTable.Kicker);
    }

    [Fact]
    public void Header_OrdinaryDay_ShortensWholeHours_AndHasNoExtraLine()
    {
        var table = Build(SampleDay());
        Assert.Equal("12:00 PM – 9:00 PM", table.HoursText);
        Assert.Equal("12 PM – 9 PM", table.CompactHoursLine);
        Assert.Equal("10:30 AM – 9 PM", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:30 AM – 9:00 PM")).CompactHoursLine);
        Assert.True(table.HasHours);
        Assert.Null(table.DetailLine);
    }

    [Fact]
    public void Header_BuyoutManualAndGateOverrides()
    {
        Assert.Equal("Private buyout", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.PrivateBuyout, "6:00 PM – 11:00 PM")).DetailLine);
        Assert.Equal("Hours not set", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.PrivateBuyout)).HoursLine);
        Assert.Equal("Manual hours", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.CustomHours, "10:00 AM – 8:00 PM")).DetailLine);
        var early = Open with { AvenueText = "10:00 AM", IsAvenueOverridden = true, NorthGateText = "10:30 AM", IsNorthGateOverridden = true };
        Assert.Equal("Avenue opens 10:00 AM · North Gate opens 10:30 AM", Build(SampleDay(), early).DetailLine);
    }

    [Fact]
    public void Header_UnknownOrClosed_NeverInventsHours()
    {
        var unknown = Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.NotPublished));
        Assert.Equal("Hours not published", unknown.CompactHoursLine);
        Assert.Null(unknown.HoursText);
        Assert.False(unknown.HasHours);
        Assert.Equal("Park closed", Build(SampleDay(), ParkClosed).CompactHoursLine);
    }

    // ----- Layout -----

    [Theory]
    [InlineData(1, PlacementPictureDensity.Spacious)]
    [InlineData(4, PlacementPictureDensity.Spacious)]
    [InlineData(5, PlacementPictureDensity.Comfortable)]
    [InlineData(7, PlacementPictureDensity.Comfortable)]
    [InlineData(8, PlacementPictureDensity.Compact)]
    [InlineData(11, PlacementPictureDensity.Compact)]
    [InlineData(12, PlacementPictureDensity.HighCapacity)]
    [InlineData(40, PlacementPictureDensity.HighCapacity)]
    public void Density_FollowsTheNumberOfRows(int rows, PlacementPictureDensity expected) =>
        Assert.Equal(expected, PlacementImageRenderer.DensityFor(rows));

    [Fact]
    public void Layout_ShrinksTypeAndPaddingAsRowsGrow_AndNumbersGoInline()
    {
        var quiet = PlacementImageRenderer.LayoutFor(Build(PictureExamples.A().Day));
        var full = PlacementImageRenderer.LayoutFor(Build(PictureExamples.D().Day));

        Assert.True(quiet.NameSize > full.NameSize);
        Assert.True(quiet.RowPadding > full.RowPadding);
        Assert.False(quiet.NumberInline);
        Assert.True(full.NumberInline);
        Assert.True(full.NameSize >= 14); // never below a readable size
    }

    [Fact]
    public void Layout_ColumnsFillThePage_AndFollowTheMeasuredNames()
    {
        foreach (var example in PictureExamples.All())
        {
            var table = Build(example.Day, example.Park, example.Locations, example.Rules, example.Date);
            if (table.IsEmpty)
            {
                continue;
            }

            var layout = PlacementImageRenderer.LayoutFor(table);
            Assert.InRange(layout.PageWidth, 760f, PlacementImageRenderer.MaxPageWidth);
            Assert.Equal(layout.PageWidth - (2 * layout.Margin), layout.LocationColumnWidth + (2 * layout.NameColumnWidth), 1);
            Assert.True(layout.NameColumnWidth >= 118, example.Name);
        }

        var shortNames = PlacementImageRenderer.LayoutFor(Build(PictureExamples.D().Day));
        var longNames = PlacementImageRenderer.LayoutFor(Build(new PlacementDay(
            PictureExamples.D().Day.Assignments.Select(a => a with { Open = a.Open + " Featherstonehaugh-Abernathy" }).ToArray(),
            PictureExamples.D().Day.Breakers)));
        Assert.True(longNames.NameColumnWidth > shortNames.NameColumnWidth, $"{longNames} vs {shortNames}");
        Assert.True(longNames.PageWidth >= shortNames.PageWidth);
    }

    [Fact]
    public void Measure_UsesTheEmbeddedLatoMetrics()
    {
        var narrow = PlacementImageRenderer.Measure("iiii", 20);
        var wide = PlacementImageRenderer.Measure("WWWW", 20);
        Assert.True(wide > 2 * narrow);
        Assert.Equal(2 * PlacementImageRenderer.Measure("Morgan", 10), PlacementImageRenderer.Measure("Morgan", 20), 2);
        Assert.True(PlacementImageRenderer.Measure("Morgan", 20, semiBold: true) > PlacementImageRenderer.Measure("Morgan", 20));
    }

    // ----- Rendering -----

    private static (int Width, int Height) Size(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        return ((png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19], (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23]);
    }

    private static (int Width, int Height) Render(PictureExamples.Example example) =>
        Size(PlacementImageRenderer.RenderPng(Build(example.Day, example.Park, example.Locations, example.Rules, example.Date)));

    [Fact]
    public void QuietDay_IsASubstantialLandscapePicture_NotABanner()
    {
        var (width, height) = Render(PictureExamples.A());

        Assert.InRange(width, 2000, 2600); // crisp for Teams
        Assert.InRange(width / (double)height, 1.45, 1.95); // about 16:9, not a strip
    }

    [Fact]
    public void Pictures_GrowInHeight_WithTheRows_WithNoLocationLimit()
    {
        var heights = new[] { PictureExamples.A(), PictureExamples.C(), PictureExamples.D(), PictureExamples.E() }.Select(e => Render(e).Height).ToArray();
        Assert.True(heights.SequenceEqual(heights.Order()), string.Join(", ", heights));

        var many = Enumerable.Range(1, 30).Select(i => new PlacementLocation($"custom-{i}", $"Window {i} ({1300 + i})")).ToArray();
        var day = new PlacementDay(many.Select(l => new PlacementAssignment(l.Id, "Morgan", "Taylor", false)).ToArray(), []);
        var (width, height) = Size(PlacementImageRenderer.RenderPng(PlacementTableBuilder.Build(Date, Open, many, day)));
        Assert.True(height > width); // thirty rows: tall, not shrunk
    }

    /// <summary>
    /// Examples A–G for owner review (spec §24A.6). Each must render (QuestPDF refuses content that cannot be laid out, so
    /// a successful render has nothing clipped) at a valid size.
    /// </summary>
    [Fact]
    public void ReviewExamples_AllRender()
    {
        var outDir = Environment.GetEnvironmentVariable("PLACEMENT_REFERENCE_DIR");
        foreach (var example in PictureExamples.All())
        {
            var table = Build(example.Day, example.Park, example.Locations, example.Rules, example.Date);
            if (table.IsEmpty)
            {
                Assert.Throws<InvalidOperationException>(() => PlacementImageRenderer.RenderPng(table));
                continue;
            }

            var png = PlacementImageRenderer.RenderPng(table);
            var (width, height) = Size(png);
            Assert.InRange(width, 1500, 2600);
            Assert.True(height > 300, example.Name);
            if (outDir is { Length: > 0 })
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllBytes(Path.Combine(outDir, example.Name + ".png"), png);
            }
        }
    }

    [Theory]
    [InlineData("#F4B084", 0, "#FFFFFF")]
    [InlineData("#F4B084", 1, "#F4B084")]
    [InlineData("#000000", 0.5, "#808080")]
    public void Tint_MixesWithWhite(string hex, double strength, string expected) =>
        Assert.Equal(expected, PlacementImageRenderer.Tint(hex, strength));
}

/// <summary>Phase 40E: the review examples A–G of the picture redesign brief (synthetic first names, fictional data).</summary>
internal static class PictureExamples
{
    internal sealed record Example(string Name, DateOnly Date, PlacementParkDay Park, IReadOnlyList<PlacementLocation> Locations, PlacementDay Day, PlacementRuleSet Rules);

    private static readonly PlacementParkDay Noon = new(OperationsCalendarOperatingState.Open, "12:00 PM – 9:00 PM");

    private static PlacementRuleSet Season() => PlacementRuleSet.Defaults.WithRule(
        "waterpark-gate",
        new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 9, 7), [])]),
        DateOnly.MinValue);

    private static PlacementAssignment A(string id, string open, string close) => new(id, open, close, false);

    private static PlacementAssignment Shut(string id) => new(id, "", "", true);

    private static readonly PlacementAssignment[] Quiet =
    [
        A("admissions-one", "Morgan", "Taylor"),
        A("access-control", "Alex", "Jordan"),
        A("guest-services", "Jamie", "Casey"),
        A("toll-plaza", "Sam", "Chris"),
    ];

    private static readonly PlacementAssignment[] Summer =
    [
        A("admissions-one", "Morgan", "Taylor"),
        A("access-control", "Alex", "Jordan"),
        A("guest-services", "Jamie", "Casey"),
        A("waterpark-gate", "Drew", "Quinn"),
        A("toll-plaza", "Sam", "Chris"),
        A("sales", "Harper", "Rowan"),
        A("south-gate", "Emerson", "Finley"),
        A("guest-experience", "Hayden", "Skyler"),
        A("lost-and-found", "Reese", "Dakota"),
        A("training", "Logan", "Parker"),
        A("administration", "Jesse", "Cameron"),
    ];

    internal static Example A() => new("A-quiet-day", new DateOnly(2026, 12, 12), Noon, PlacementDefaults.Locations,
        new PlacementDay(Quiet, ["Riley", "", "Avery", ""]), Season());

    internal static Example B() => new("B-intentional-closure", new DateOnly(2026, 12, 12), Noon, PlacementDefaults.Locations,
        new PlacementDay([.. Quiet, Shut("waterpark-gate")], ["Riley", "", "Avery", ""]), Season());

    internal static Example C() => new("C-moderate-day", new DateOnly(2026, 10, 10), new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM"), PlacementDefaults.Locations,
        new PlacementDay([.. Quiet, A("sales", "Harper", "Rowan"), A("south-gate", "Emerson", "Finley"), A("guest-experience", "Hayden", "Skyler")], ["Riley", "Kendall", "Avery", ""]), Season());

    internal static Example D() => new("D-full-summer", new DateOnly(2026, 7, 11), new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM", "9:15 AM", "9:30 AM"), PlacementDefaults.Locations,
        new PlacementDay(Summer, ["Riley", "Kendall", "Avery", "Peyton"]), Season());

    internal static Example E()
    {
        var locations = PlacementDefaults.Locations.Concat(
        [
            new PlacementLocation("custom-1", "Group Sales Window (1245)"),
            new PlacementLocation("custom-2", "Season Pass Processing"),
            new PlacementLocation("custom-3", "Fast Lane Redemption (1290)"),
            new PlacementLocation("custom-4", "Tour Bus Lot"),
        ]).ToArray();
        return new("E-high-capacity", new DateOnly(2026, 7, 4), new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 11:00 PM"), locations,
            new PlacementDay([.. Summer, A("custom-1", "Blake", "Ellis"), A("custom-2", "Marlowe", "Sutton"), A("custom-3", "Tatum", "Lennon"), A("custom-4", "Kai", "Remy")], ["Riley", "Kendall", "Avery", "Peyton"]), Season());
    }

    internal static Example F()
    {
        var locations = PlacementDefaults.Locations.Concat([new PlacementLocation("custom-1", "Season Pass Processing and Guest Relations Annex (1295)")]).ToArray();
        return new("F-long-and-multiple-names", new DateOnly(2026, 12, 19), new PlacementParkDay(OperationsCalendarOperatingState.Open, "2:00 PM – 10:00 PM"), locations,
            new PlacementDay(
                [
                    A("admissions-one", "Morgan / Taylor / Alexandria", "Jordan"),
                    A("access-control", "Bartholomew Featherstonehaugh", "Casey / Jamie"),
                    A("guest-services", "Jamie", "Anastasia Vandermolen-Whitaker / Sam / Chris"),
                    A("toll-plaza", "Sam", "Chris"),
                    A("custom-1", "Maximiliana Rosenkrantz-Delacroix", "Peyton"),
                ],
                ["Riley / Kendall", "Lorenzo Fitzgerald-Okonkwo", "Avery", ""]),
            Season());
    }

    internal static IEnumerable<Example> All()
    {
        yield return A();
        yield return B();
        yield return C();
        yield return D();
        yield return E();
        yield return F();

        // G — edge cases.
        var date = new DateOnly(2026, 12, 13);
        yield return new("G1-one-location", date, Noon, PlacementDefaults.Locations, new PlacementDay([A("admissions-one", "Morgan", "Taylor")], []), Season());
        yield return new("G2-two-locations-no-breakers", date, Noon, PlacementDefaults.Locations, new PlacementDay([A("admissions-one", "Morgan", "Taylor"), A("toll-plaza", "Sam", "Chris")], []), Season());
        yield return new("G3-opening-and-closing-only", date, Noon, PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "Morgan", ""), A("access-control", "", "Jordan"), A("guest-services", "Jamie", ""), A("toll-plaza", "", "Chris")], ["Riley", "", "", ""]), Season());
        yield return new("G4-four-breakers-closures-typed-closed", date, Noon, PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "Morgan", "Taylor"), A("access-control", "Alex", "Closed"), Shut("waterpark-gate"), A("toll-plaza", "Sam", "Chris"), Shut("lost-and-found")], ["Riley", "Kendall", "Avery", "Peyton"]), Season());
        yield return new("G5-unknown-hours", date, new PlacementParkDay(OperationsCalendarOperatingState.NotPublished), PlacementDefaults.Locations,
            new PlacementDay(Quiet, ["Riley", "", "", ""]), Season());
        yield return new("G6-private-buyout-early-gates", date, new PlacementParkDay(OperationsCalendarOperatingState.PrivateBuyout, "6:00 PM – 11:00 PM", "4:30 PM", "4:45 PM", IsAvenueOverridden: true, IsNorthGateOverridden: true), PlacementDefaults.Locations,
            new PlacementDay(Quiet, ["Riley", "", "Avery", ""]), Season());
        yield return new("G7-park-closed-breaker-only", date, new PlacementParkDay(OperationsCalendarOperatingState.Closed), PlacementDefaults.Locations,
            new PlacementDay([], ["Riley", "", "", ""]), Season());
        yield return new("G8-no-assignments", date, Noon, PlacementDefaults.Locations, new PlacementDay([Shut("waterpark-gate")], []), Season());
    }
}
