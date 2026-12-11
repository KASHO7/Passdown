using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;

namespace Carowinds.Passdown.Documents.Tests.Placement;

/// <summary>Phase 40 (spec §24A.6): the copied placement table, its plain lines, HTML table and PNG. Synthetic names only.</summary>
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
    public void Build_KeepsLocationOrder_LeavesOutClosedAndEmpty()
    {
        var table = PlacementTableBuilder.Build(Date, "12:00 PM – 8:00 PM", PlacementDefaults.Locations, SampleDay());

        Assert.Equal(["Admissions One", "Access Control (1220)", "Guest Services (1230)", "Toll Plaza (1260)"], table.Rows.Select(r => r.Location));
        Assert.Equal([("AM 1", "L. Foster"), ("PM 1", "B. Hayes")], table.Breakers.Select(b => (b.Slot, b.Name)));
        Assert.Equal("#F4B084", table.Rows[0].ColorHex);
    }

    [Fact]
    public void HiddenLocation_WithNames_StillShows()
    {
        var locations = PlacementDefaults.Locations.Select(l => l.Id == "toll-plaza" ? l with { IsHidden = true } : l).ToArray();

        var table = PlacementTableBuilder.Build(Date, null, locations, SampleDay());

        Assert.Contains(table.Rows, r => r.LocationId == "toll-plaza");
    }

    [Fact]
    public void PlainLines_ReadNaturally()
    {
        var table = PlacementTableBuilder.Build(Date, null, PlacementDefaults.Locations, SampleDay());

        Assert.Equal(
        [
            "Admissions One: Open J. Rivera · Close A. Lopez",
            "Access Control (1220): Open T. Nguyen · Close M. Carter/S. Kim",
            "Guest Services (1230): K. Patel (all day)",
            "Toll Plaza (1260): Open D. Brooks",
            "Breaker / Float: AM 1 L. Foster · PM 1 B. Hayes",
        ], PlacementTableBuilder.PlainLines(table));
    }

    [Fact]
    public void HtmlTable_EncodesNames_AndHasOneRowPerLocation()
    {
        var day = new PlacementDay([new PlacementAssignment("admissions-one", "<b>x</b>", "A & B", false)], []);
        var html = PlacementTableBuilder.HtmlTable(PlacementTableBuilder.Build(Date, null, PlacementDefaults.Locations, day));

        Assert.StartsWith("<table", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("A &amp; B", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>x</b>", html, StringComparison.Ordinal);
        Assert.Equal(2, html.Split("<tr>").Length - 1);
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
        Assert.InRange(height, 300, 900);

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
