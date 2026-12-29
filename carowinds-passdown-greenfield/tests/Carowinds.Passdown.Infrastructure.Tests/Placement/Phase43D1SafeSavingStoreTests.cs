using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 43D1: field changes against the real placement file — overlap, failure, repetition and compatibility. Synthetic names only.</summary>
public sealed class Phase43D1SafeSavingStoreTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 10, 17);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d1-store-{Guid.NewGuid():N}");

    public Phase43D1SafeSavingStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FilePath => Path.Combine(_directory, "admissions-placement.json");

    private static PlacementDayEdit Set(DateOnly date, PlacementField field, string expected, string value) => new(date, [new PlacementFieldEdit(field, expected, value)]);

    /// <summary>Many overlapping edits of different fields on one date, with reads in between: none is lost and no read sees a partial file.</summary>
    [Fact]
    public async Task OverlappingEdits_OfDifferentFields_AreAllKept()
    {
        var store = new FilePlacementStore(FilePath);
        var fields = PlacementDefaults.Locations.SelectMany(l => new[] { PlacementField.Open(l.Id), PlacementField.Close(l.Id) })
            .Concat(Enumerable.Range(0, 4).Select(PlacementField.Breaker)).ToArray();
        var edits = fields.Select((field, i) => Task.Run(async () =>
        {
            var result = await store.ApplyEditAsync(Set(Date, field, "", $"Synthetic {i}"));
            Assert.Equal(PlacementEditStatus.Applied, result.Status);
            Assert.Equal($"Synthetic {i}", (await store.LoadDayAsync(Date)).Value(field));
        }));
        await Task.WhenAll(edits);

        var day = await new FilePlacementStore(FilePath).LoadDayAsync(Date);
        Assert.All(fields.Select((field, i) => (field, i)), x => Assert.Equal($"Synthetic {x.i}", day.Value(x.field)));
        Assert.Equal([FilePath], Directory.GetFiles(_directory)); // no temporary files left
    }

    /// <summary>Overlapping edits of one field from the same starting value: exactly one wins and every other is told.</summary>
    [Fact]
    public async Task OverlappingEdits_OfOneField_HaveOneWinner_AndTheRestAreConflicts()
    {
        var store = new FilePlacementStore(FilePath);
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => store.ApplyEditAsync(Set(Date, PlacementField.Open("sales"), "", $"Synthetic {i}")))));
        var winner = Assert.Single(results, r => r.Status == PlacementEditStatus.Applied).Day.Value(PlacementField.Open("sales"));
        Assert.Equal(11, results.Count(r => r.Status == PlacementEditStatus.Conflict && r.Conflicts.Single().Saved == winner));
        Assert.Equal(winner, (await store.LoadDayAsync(Date)).Value(PlacementField.Open("sales")));
    }

    /// <summary>Import and Copy week also decide on the latest saved dates, inside the same step.</summary>
    [Fact]
    public async Task OverlappingImportAndEdit_KeepTheWholeImportOrTheEdit_NeverAMix()
    {
        for (var round = 0; round < 10; round++)
        {
            var date = Date.AddDays(round);
            var store = new FilePlacementStore(FilePath);
            var import = Task.Run(() => store.SaveDaysIfEmptyAsync(new Dictionary<DateOnly, PlacementDay> { [date] = new([new PlacementAssignment("sales", "Synthetic Import", "", false)], []) }));
            var edit = Task.Run(() => store.ApplyEditAsync(Set(date, PlacementField.Open("sales"), "", "Synthetic Typed")));
            await Task.WhenAll(import, edit);
            var imported = (await import).Dates.Count == 1;
            Assert.Equal(imported ? PlacementEditStatus.Conflict : PlacementEditStatus.Applied, (await edit).Status);
            Assert.Equal(imported ? "Synthetic Import" : "Synthetic Typed", (await store.LoadDayAsync(date)).Value(PlacementField.Open("sales")));
        }
    }

    /// <summary>A save that stops, or a file that can't be read, changes nothing; the same edit works afterwards beside newer changes.</summary>
    [Fact]
    public async Task FailedSave_ChangesNothing_AndARetryKeepsNewerUnrelatedChanges()
    {
        var store = new FilePlacementStore(FilePath);
        await store.ApplyEditAsync(Set(Date, PlacementField.Open("sales"), "", "Synthetic Kim"));
        var good = await File.ReadAllTextAsync(FilePath);
        var edit = Set(Date, PlacementField.Close("sales"), "", "Synthetic Lopez");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ApplyEditAsync(edit, new CancellationToken(canceled: true)));
        Assert.Equal(good, await File.ReadAllTextAsync(FilePath));

        await File.WriteAllTextAsync(FilePath, good[..(good.Length / 2)]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ApplyEditAsync(edit));
        Assert.Equal(good[..(good.Length / 2)], await File.ReadAllTextAsync(FilePath));

        await File.WriteAllTextAsync(FilePath, good);
        await store.ApplyEditAsync(Set(Date, PlacementField.Open("sales"), "Synthetic Kim", "Synthetic Patel"));
        Assert.Equal(PlacementEditStatus.Applied, (await store.ApplyEditAsync(edit)).Status);
        Assert.Equal(new PlacementAssignment("sales", "Synthetic Patel", "Synthetic Lopez", false), (await store.LoadDayAsync(Date)).For("sales"));
    }

    /// <summary>A repeated or conflicting edit doesn't rewrite the file at all.</summary>
    [Fact]
    public async Task RepeatedOrConflictingEdit_DoesNotWrite()
    {
        var store = new FilePlacementStore(FilePath);
        var edit = Set(Date, PlacementField.Open("sales"), "", "Synthetic Kim");
        await store.ApplyEditAsync(edit);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(FilePath, stamp);
        Assert.Equal(PlacementEditStatus.AlreadyApplied, (await store.ApplyEditAsync(edit)).Status);
        Assert.Equal(PlacementEditStatus.Conflict, (await store.ApplyEditAsync(Set(Date, PlacementField.Open("sales"), "Synthetic Old", "Synthetic New"))).Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(FilePath));
    }

    /// <summary>A version 1 file written by RC.16: an edit changes one value; other dates, partial names, unknown locations and the layout stay.</summary>
    [Fact]
    public async Task EarlierFile_OnlyTheEditedValueChanges_AndTheFormatStaysVersion1()
    {
        const string earlier = """
            {
              "Version": 1,
              "Locations": [ { "Id": "sales", "Name": "Sales (1240)", "IsHidden": false }, { "Id": "custom-1", "Name": "Synthetic Booth", "IsHidden": true } ],
              "Dates": {
                "2026-10-16": { "Assignments": [ { "LocationId": "sales", "Open": "Pa", "Close": "S. K/Synthetic Lopez", "IsClosed": false } ], "Breakers": [ "Va", "", "", "" ] },
                "2026-10-17": { "Assignments": [ { "LocationId": "custom-7", "Open": "Synthetic Evans", "Close": "", "IsClosed": true }, { "LocationId": "sales", "Open": "Pa", "Close": "", "IsClosed": false } ], "Breakers": [ "", "", "", "Synthetic Hayes" ] }
              }
            }
            """;
        await File.WriteAllTextAsync(FilePath, earlier);
        await new FilePlacementStore(FilePath).ApplyEditAsync(Set(Date, PlacementField.Close("sales"), "", "Synthetic Kim"));

        var expected = JsonNode.Parse(earlier)!;
        expected["Dates"]!["2026-10-17"]!["Assignments"]![1]!["Close"] = "Synthetic Kim";
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(await File.ReadAllTextAsync(FilePath))));
    }
}
