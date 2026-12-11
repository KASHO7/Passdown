using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;

namespace Carowinds.Passdown.Documents.Tests.Placement;

/// <summary>Phase 40 (spec §24A.6): the placement table (every shown location, closed and empty rows marked) and its PNG. Synthetic names only.</summary>
public sealed class PlacementTableTests
{
    private static readonly DateOnly Date = new(2026, 12, 12);

    internal static PlacementDay SampleDay() => new(
        [
            new PlacementAssignment("admissions-one", "J. Rivera", "A. Lopez", false),
            new PlacementAssignment("access-control", "T. Nguyen", "M. Carter/S. Kim", false),
            new PlacementAssignment("guest-services", "K. Patel", "K. Patel", false),
            new PlacementAssignment("waterpark-gate", "", "", true),
            new PlacementAssignment("toll-plaza", "D. Brooks", "", false),
        ],
        ["L. Foster", "", "B. Hayes", ""]);

    [Fact]
    public void Build_ListsEveryShownLocation_InOrder_MarkingClosedAndEmpty()
    {
        var table = PlacementTableBuilder.Build(Date, "12:00 PM – 8:00 PM", PlacementDefaults.Locations, SampleDay());

        Assert.Equal(PlacementDefaults.Locations.Where(l => !l.IsHidden).Select(l => l.Name), table.Rows.Select(r => r.Location));
        var waterpark = Assert.Single(table.Rows, r => r.LocationId == "waterpark-gate");
        Assert.True(waterpark.IsClosed);
        Assert.False(waterpark.HasNames);
        var unplaced = Assert.Single(table.Rows, r => r.LocationId == "sales");
        Assert.False(unplaced.IsClosed);
        Assert.False(unplaced.HasNames);
        var toll = Assert.Single(table.Rows, r => r.LocationId == "toll-plaza");
        Assert.Equal(("D. Brooks", ""), (toll.Open, toll.Close));
        Assert.Equal([("AM 1", "L. Foster"), ("PM 1", "B. Hayes")], table.Breakers.Select(b => (b.Slot, b.Name)));
        Assert.Equal("#F4B084", table.Rows[0].ColorHex);
    }

    [Fact]
    public void HiddenLocation_ShowsOnlyWithNames()
    {
        var hiddenToll = PlacementDefaults.Locations.Select(l => l.Id == "toll-plaza" ? l with { IsHidden = true } : l).ToArray();
        var hiddenSales = PlacementDefaults.Locations.Select(l => l.Id == "sales" ? l with { IsHidden = true } : l).ToArray();

        Assert.Contains(PlacementTableBuilder.Build(Date, null, hiddenToll, SampleDay()).Rows, r => r.LocationId == "toll-plaza");
        Assert.DoesNotContain(PlacementTableBuilder.Build(Date, null, hiddenSales, SampleDay()).Rows, r => r.LocationId == "sales");
    }

    [Fact]
    public void ClosedLocation_DropsAnyNames()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "J. Rivera", "A. Lopez", true)], []);

        var row = PlacementTableBuilder.Build(Date, null, PlacementDefaults.Locations, day).Rows[0];

        Assert.True(row.IsClosed);
        Assert.False(row.HasNames);
    }

    [Fact]
    public void OnlyClosedLocations_IsStillEmpty()
    {
        var day = new PlacementDay([new PlacementAssignment("waterpark-gate", "", "", true)], []);

        Assert.True(PlacementTableBuilder.Build(Date, null, PlacementDefaults.Locations, day).IsEmpty);
    }

    [Fact]
    public void EmptyDay_GivesEmptyTable_AndRenderRefuses()
    {
        var table = PlacementTableBuilder.Build(Date, null, PlacementDefaults.Locations, PlacementDay.Empty);

        Assert.True(table.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => PlacementImageRenderer.RenderPng(table));
    }

    [Fact]
    public void RenderPng_ProducesAPngAtTwiceTheWidth()
    {
        var png = PlacementImageRenderer.RenderPng(PlacementTableBuilder.Build(Date, "12:00 PM – 8:00 PM", PlacementDefaults.Locations, SampleDay()));

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        Assert.InRange(width, 1380, 1390); // 520 pt at 192 dpi
        Assert.InRange(height, 700, 1400); // every shown location (11) plus the Breaker row

        if (Environment.GetEnvironmentVariable("PLACEMENT_IMAGE_OUT") is { Length: > 0 } outPath)
        {
            File.WriteAllBytes(outPath, png);
        }
    }

    [Theory]
    [InlineData("#F4B084", 0, "#FFFFFF")]
    [InlineData("#F4B084", 1, "#F4B084")]
    [InlineData("#000000", 0.5, "#808080")]
    public void Tint_MixesWithWhite(string hex, double strength, string expected) =>
        Assert.Equal(expected, PlacementImageRenderer.Tint(hex, strength));
}
