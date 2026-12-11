using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;

namespace Carowinds.Passdown.Documents.Tests.Placement;

/// <summary>
/// Phase 40 / 40C (spec §24A.6): the pictured placement (panels for locations with names, closed locations listed,
/// empty ones left out, header with effective operation) and its landscape PNG. Synthetic names only. Set
/// <c>PLACEMENT_REFERENCE_DIR</c> to write the reference renders there for visual review.
/// </summary>
public sealed class PlacementTableTests
{
    private static readonly DateOnly Date = new(2026, 12, 12);

    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM", "11:15 AM", "11:30 AM");

    internal static PlacementDay SampleDay() => new(
        [
            new PlacementAssignment("admissions-one", "J. Rivera", "A. Lopez", false),
            new PlacementAssignment("access-control", "T. Nguyen", "M. Carter/S. Kim", false),
            new PlacementAssignment("guest-services", "K. Patel", "K. Patel", false),
            new PlacementAssignment("waterpark-gate", "", "", true),
            new PlacementAssignment("toll-plaza", "D. Brooks", "", false),
        ],
        ["L. Foster", "", "B. Hayes", ""]);

    private static PlacementTable Build(PlacementDay day, PlacementParkDay? park = null, IReadOnlyList<PlacementLocation>? locations = null, PlacementRuleSet? rules = null, DateOnly? date = null) =>
        PlacementTableBuilder.Build(date ?? Date, park ?? Open, locations ?? PlacementDefaults.Locations, day, rules ?? PlacementRuleSet.Defaults);

    // ----- Which locations appear -----

    [Fact]
    public void Panels_AreLocationsWithNames_InOrder_ClosedListed_EmptyLeftOut()
    {
        var table = Build(SampleDay());

        Assert.Equal(["admissions-one", "access-control", "guest-services", "toll-plaza"], table.Rows.Select(r => r.LocationId));
        Assert.Equal(["waterpark-gate"], table.ClosedLocations.Select(c => c.LocationId));
        Assert.False(table.ClosedLocations[0].IsAutomatic);
        Assert.DoesNotContain(table.Rows, r => r.LocationId == "sales");
        Assert.DoesNotContain(table.ClosedLocations, r => r.LocationId == "sales");
        var toll = table.Rows.Single(r => r.LocationId == "toll-plaza");
        Assert.Equal(("D. Brooks", ""), (toll.Open, toll.Close)); // a partial assignment is still a panel
        Assert.Equal([("AM 1", "L. Foster"), ("PM 1", "B. Hayes")], table.Breakers.Select(b => (b.Slot, b.Name)));
        Assert.Equal("#F4B084", table.Rows[0].ColorHex);
    }

    [Fact]
    public void LocationNumber_IsSplitFromTheName()
    {
        var row = Build(SampleDay()).Rows.Single(r => r.LocationId == "access-control");
        Assert.Equal(("Access Control", "1220"), (row.DisplayName, row.Number));
        Assert.Equal(("Admissions One", (string?)null), PlacementTableBuilder.SplitNumber("Admissions One"));
        Assert.Equal(("Lost & Found", "1285"), PlacementTableBuilder.SplitNumber("Lost & Found (1285)"));
    }

    [Fact]
    public void AutomaticallyClosedLocations_AreListed_ButNeverForAMissingName()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "J. Rivera", "", false)], []);
        var closedPark = new PlacementParkDay(OperationsCalendarOperatingState.Closed);

        var table = Build(day, closedPark);

        Assert.Equal(["access-control", "guest-services", "toll-plaza"], table.ClosedLocations.Select(c => c.LocationId));
        Assert.All(table.ClosedLocations, c => Assert.True(c.IsAutomatic));
        Assert.Empty(Build(day).ClosedLocations); // open day: empty locations are not "closed"
    }

    [Fact]
    public void NamesOnARuleClosedLocation_StayAPanel_MarkedAsConflict()
    {
        var day = new PlacementDay([new PlacementAssignment("toll-plaza", "D. Brooks", "", false)], []);

        var table = Build(day, new PlacementParkDay(OperationsCalendarOperatingState.Closed));

        var toll = Assert.Single(table.Rows);
        Assert.True(toll.IsRuleConflict);
        Assert.DoesNotContain(table.ClosedLocations, c => c.LocationId == "toll-plaza");
    }

    [Fact]
    public void HiddenLocation_ShowsOnlyWithNames()
    {
        var hiddenToll = PlacementDefaults.Locations.Select(l => l.Id == "toll-plaza" ? l with { IsHidden = true } : l).ToArray();
        var hiddenAccess = PlacementDefaults.Locations.Select(l => l.Id == "access-control" ? l with { IsHidden = true } : l).ToArray();
        var closedPark = new PlacementParkDay(OperationsCalendarOperatingState.Closed);
        var day = new PlacementDay([new PlacementAssignment("toll-plaza", "D. Brooks", "", false)], []);

        Assert.Contains(Build(day, locations: hiddenToll).Rows, r => r.LocationId == "toll-plaza");
        Assert.DoesNotContain(Build(day, closedPark, hiddenAccess).ClosedLocations, r => r.LocationId == "access-control");
    }

    [Fact]
    public void ClosedChoice_DropsAnyNames()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "J. Rivera", "A. Lopez", true), new PlacementAssignment("sales", "Q. Quinn", "", false)], []);

        var table = Build(day);

        Assert.DoesNotContain(table.Rows, r => r.LocationId == "admissions-one");
        Assert.Contains(table.ClosedLocations, c => c.LocationId == "admissions-one");
    }

    [Fact]
    public void OnlyClosedLocations_IsStillEmpty_AndRenderRefuses()
    {
        Assert.True(Build(new PlacementDay([new PlacementAssignment("waterpark-gate", "", "", true)], [])).IsEmpty);
        var empty = Build(PlacementDay.Empty);
        Assert.True(empty.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => PlacementImageRenderer.RenderPng(empty));
    }

    // ----- Header -----

    [Fact]
    public void Header_OrdinaryDay_HasNoExtraLine()
    {
        var table = Build(SampleDay());
        Assert.Equal("12:00 PM – 8:00 PM", table.HoursText);
        Assert.Equal("12:00 PM – 8:00 PM", table.HoursLine);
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
        Assert.Equal("Hours not published", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.NotPublished)).HoursLine);
        Assert.Null(Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.NotPublished)).HoursText);
        Assert.Equal("Park closed", Build(SampleDay(), new PlacementParkDay(OperationsCalendarOperatingState.Closed)).HoursLine);
    }

    // ----- Rendering -----

    private static (int Width, int Height) Size(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        return ((png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19], (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23]);
    }

    [Fact]
    public void SmallPlacement_IsALandscapeBoard()
    {
        var (width, height) = Size(PlacementImageRenderer.RenderPng(Build(SampleDay())));

        Assert.InRange(width, 1700, 1710); // 640 pt at 192 dpi
        Assert.InRange(width / (double)height, 2.0, 2.9);
    }

    [Fact]
    public void LargePlacement_UsesThreeColumns_AndGrowsInHeight()
    {
        var table = Build(ReferenceScenarios.FullSummer().Day, locations: ReferenceScenarios.FullSummer().Locations);
        Assert.Equal(3, table.ColumnCount);
        var (width, height) = Size(PlacementImageRenderer.RenderPng(table));
        Assert.InRange(width, 2395, 2405); // 900 pt at 192 dpi
        Assert.True(height > 500);
    }

    /// <summary>
    /// The ten reference renders for owner review (spec §24A.6). Each must render (QuestPDF refuses content that cannot
    /// be laid out, so a successful render has no clipped content) and grow with its content.
    /// </summary>
    [Fact]
    public void ReferenceRenders_AllRender()
    {
        var outDir = Environment.GetEnvironmentVariable("PLACEMENT_REFERENCE_DIR");
        foreach (var scenario in ReferenceScenarios.All())
        {
            var table = PlacementTableBuilder.Build(scenario.Date, scenario.Park, scenario.Locations, scenario.Day, scenario.Rules);
            var png = PlacementImageRenderer.RenderPng(table);
            var (width, height) = Size(png);
            Assert.True(width > height, scenario.Name);
            if (outDir is { Length: > 0 })
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllBytes(Path.Combine(outDir, scenario.Name + ".png"), png);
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

/// <summary>Phase 40C: synthetic reference placements for the picture review (no real names).</summary>
internal static class ReferenceScenarios
{
    internal sealed record Scenario(string Name, DateOnly Date, PlacementParkDay Park, IReadOnlyList<PlacementLocation> Locations, PlacementDay Day, PlacementRuleSet Rules);

    private static PlacementRuleSet WaterparkSeason() => PlacementRuleSet.Defaults.WithRule(
        "waterpark-gate",
        new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 9, 7), [])]),
        DateOnly.MinValue);

    private static PlacementAssignment A(string id, string open, string close) => new(id, open, close, false);

    private static PlacementAssignment Closed(string id) => new(id, "", "", true);

    internal static Scenario FullSummer() => new(
        "02-full-summer-day",
        new DateOnly(2026, 7, 11),
        new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM", "9:15 AM", "9:30 AM"),
        PlacementDefaults.Locations,
        new PlacementDay(
            [
                A("admissions-one", "J. Rivera", "A. Lopez"),
                A("access-control", "T. Nguyen", "M. Carter"),
                A("guest-services", "K. Patel", "R. Ortiz"),
                A("waterpark-gate", "S. Kim", "E. Wallace"),
                A("toll-plaza", "D. Brooks", "C. Young"),
                A("sales", "P. Ramos", "H. Bell"),
                A("south-gate", "N. Grant", "O. Stone"),
                A("guest-experience", "V. Lane", "W. Price"),
                A("lost-and-found", "Y. Fox", "Z. Hart"),
                A("training", "G. Moss", ""),
                A("administration", "F. Webb", "I. Cole"),
            ],
            ["L. Foster", "B. Hayes", "U. Diaz", "X. Reed"]),
        WaterparkSeason());

    internal static IEnumerable<Scenario> All()
    {
        yield return new Scenario(
            "01-quiet-winterfest-day",
            new DateOnly(2026, 12, 12),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "4:00 PM – 10:00 PM", "3:15 PM", "3:30 PM"),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", "A. Lopez"), A("access-control", "T. Nguyen", "M. Carter"), A("guest-services", "K. Patel", "R. Ortiz"), A("toll-plaza", "D. Brooks", "C. Young")], ["L. Foster", "", "", ""]),
            WaterparkSeason());

        yield return FullSummer();

        yield return new Scenario(
            "03-all-configured-locations",
            new DateOnly(2026, 8, 1),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM"),
            PlacementDefaults.Locations,
            FullSummer().Day,
            WaterparkSeason());

        var custom = PlacementDefaults.Locations.Concat(
        [
            new PlacementLocation("custom-1", "Fast Lane Plus Redemption Booth (1290)"),
            new PlacementLocation("custom-2", "Season Pass Processing Center"),
            new PlacementLocation("custom-3", "Group Sales Window (1245)"),
        ]).ToArray();
        yield return new Scenario(
            "04-additional-custom-locations",
            new DateOnly(2026, 7, 4),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 11:00 PM"),
            custom,
            new PlacementDay(FullSummer().Day.Assignments.Concat([A("custom-1", "Q. Quinn", "T. Abara"), A("custom-2", "Bartholomew Featherstonehaugh", "Anastasia Vandermolen-Whitaker"), A("custom-3", "M. Ito", "")]).ToArray(), FullSummer().Day.Breakers),
            WaterparkSeason());

        yield return new Scenario(
            "05-multiple-employees-per-shift",
            new DateOnly(2026, 12, 19),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "2:00 PM – 10:00 PM"),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera / A. Lopez / S. Kim", "M. Carter / R. Ortiz"), A("access-control", "T. Nguyen / P. Ramos", "H. Bell"), A("guest-services", "K. Patel", "N. Grant / O. Stone / V. Lane"), A("toll-plaza", "D. Brooks / C. Young", "W. Price / Y. Fox")], ["L. Foster", "", "B. Hayes", ""]),
            WaterparkSeason());

        yield return new Scenario(
            "06-multiple-closed-locations",
            new DateOnly(2026, 11, 28),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "5:00 PM – 10:00 PM"),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", "A. Lopez"), A("access-control", "T. Nguyen", "M. Carter"), A("toll-plaza", "D. Brooks", "C. Young"), Closed("guest-services"), Closed("sales"), Closed("south-gate"), Closed("lost-and-found")], ["L. Foster", "", "", ""]),
            WaterparkSeason());

        yield return new Scenario(
            "07-private-buyout",
            new DateOnly(2026, 10, 3),
            new PlacementParkDay(OperationsCalendarOperatingState.PrivateBuyout, "6:00 PM – 11:00 PM", "5:15 PM", "5:30 PM"),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", "A. Lopez"), A("access-control", "T. Nguyen", "M. Carter"), A("toll-plaza", "D. Brooks", "C. Young")], ["", "", "", ""]),
            WaterparkSeason());

        yield return new Scenario(
            "08-early-ave-and-ng-openings",
            new DateOnly(2026, 6, 20),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM", "8:30 AM", "8:45 AM", IsAvenueOverridden: true, IsNorthGateOverridden: true),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", "A. Lopez"), A("access-control", "T. Nguyen", "M. Carter"), A("guest-services", "K. Patel", "R. Ortiz"), A("waterpark-gate", "S. Kim", "E. Wallace"), A("toll-plaza", "D. Brooks", "C. Young"), A("south-gate", "N. Grant", "O. Stone")], ["L. Foster", "B. Hayes", "", ""]),
            WaterparkSeason());

        yield return new Scenario(
            "09-all-four-breakers",
            new DateOnly(2026, 12, 26),
            new PlacementParkDay(OperationsCalendarOperatingState.Open, "11:00 AM – 10:00 PM"),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", "A. Lopez"), A("access-control", "T. Nguyen", "M. Carter"), A("guest-services", "K. Patel", "R. Ortiz"), A("toll-plaza", "D. Brooks", "C. Young"), A("sales", "P. Ramos", "H. Bell")], ["Lorenzo Fitzgerald-Okonkwo", "B. Hayes / U. Diaz", "Maximiliana Rosenkrantz", "X. Reed"]),
            WaterparkSeason());

        yield return new Scenario(
            "10-partially-assigned",
            new DateOnly(2027, 1, 2),
            new PlacementParkDay(OperationsCalendarOperatingState.NotPublished),
            PlacementDefaults.Locations,
            new PlacementDay([A("admissions-one", "J. Rivera", ""), A("access-control", "", "M. Carter"), A("toll-plaza", "D. Brooks", "")], ["", "", "", ""]),
            WaterparkSeason());
    }
}
