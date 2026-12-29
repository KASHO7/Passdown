using System.Diagnostics;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 43D2A: strict reading, the writer rule between running copies (with real second processes) and the unsaved-entries file. Synthetic names only.</summary>
public sealed class Phase43D2AStorageTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 10, 17);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d2a-{Guid.NewGuid():N}");

    public Phase43D2AStorageTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PlacementPath => Path.Combine(_directory, "admissions-placement.json");

    private string RulesPath => Path.Combine(_directory, "admissions-placement-rules.json");

    private string RosterPath => Path.Combine(_directory, "admissions-roster.json");

    private static PlacementDayEdit Edit(string value, string expected = "", string location = "sales") =>
        new(Date, [new PlacementFieldEdit(PlacementField.Open(location), expected, value)]);

    // ----- Strict reading -----

    public static TheoryData<string?, PlacementFileStatus> PlacementContents => new()
    {
        { null, PlacementFileStatus.Missing },
        { """{ "Version": 1 }""", PlacementFileStatus.Valid },
        { """{ "Version": 1, "Locations": [], "Dates": {} }""", PlacementFileStatus.Valid },
        { """{ "Dates": {} }""", PlacementFileStatus.Valid },
        { """{ "Version": 1, "Dates": { "2026-10-17": { "Assignments": [ { "LocationId": "gone", "Open": "Syn", "Close": "Not on the roster" } ], "Breakers": ["Synthetic Old"] } } }""", PlacementFileStatus.Valid },
        { "", PlacementFileStatus.Malformed },
        { "null", PlacementFileStatus.Malformed },
        { "[]", PlacementFileStatus.Malformed },
        { "{ not json", PlacementFileStatus.Malformed },
        { """{ "Version": 1, "Dates": { "2026-10-17": { "Assignments": [ { "LocationId": "sales", "Op""", PlacementFileStatus.Malformed },
        { """{ "Version": 0 }""", PlacementFileStatus.Malformed },
        { """{ "Version": 1, "Dates": { "2026-10-17": { "Breakers": ["Synthetic A"] }, "2026-10-17": { "Breakers": ["Synthetic B"] } } }""", PlacementFileStatus.Malformed },
        { """{ "Version": 2, "Dates": [ "another shape" ] }""", PlacementFileStatus.UnsupportedVersion },
        { """{ "Version": 99999999999 }""", PlacementFileStatus.UnsupportedVersion },
        { """{ "Version": 1, "Locations": [ { "Id": "custom-1", "Name": "Synthetic Gate" }, { "Id": "custom-1", "Name": "Synthetic Booth" } ] }""", PlacementFileStatus.ConflictingIds },
    };

    [Theory]
    [MemberData(nameof(PlacementContents))]
    public async Task PlacementFile_IsToldApart_AndOnlyChangedWhenUnderstood(string? content, PlacementFileStatus expected)
    {
        if (content is not null)
        {
            await File.WriteAllTextAsync(PlacementPath, content);
        }

        var store = new FilePlacementStore(PlacementPath);
        Assert.Equal(expected, await store.CheckAsync());

        var locations = new PlacementLocationsEdit(PlacementDefaults.Locations, [.. PlacementDefaults.Locations, new PlacementLocation("n", "Synthetic New")]);
        if (expected is PlacementFileStatus.Missing or PlacementFileStatus.Valid)
        {
            await store.ApplyEditAsync(Edit("Synthetic Rivera"));
            await store.ApplyLocationsEditAsync(locations);
            return;
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ApplyLocationsEditAsync(locations));
        if (expected != PlacementFileStatus.ConflictingIds)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ApplyEditAsync(Edit("Synthetic Rivera")));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveDaysIfEmptyAsync(new Dictionary<DateOnly, PlacementDay> { [Date] = new([], ["Synthetic Kim"]) }));
        }

        Assert.Equal(content, await File.ReadAllTextAsync(PlacementPath));
    }

    [Fact]
    public async Task RepeatedLocationIds_AreBothKept_WhenAPlacementIsSaved()
    {
        await File.WriteAllTextAsync(PlacementPath, """{ "Version": 1, "Locations": [ { "Id": "custom-1", "Name": "Synthetic Gate" }, { "Id": "custom-1", "Name": "Synthetic Booth" } ] }""");
        await new FilePlacementStore(PlacementPath).ApplyEditAsync(Edit("Synthetic Rivera", location: "custom-1"));

        var text = await File.ReadAllTextAsync(PlacementPath);
        Assert.Contains("Synthetic Gate", text, StringComparison.Ordinal);
        Assert.Contains("Synthetic Booth", text, StringComparison.Ordinal);
        Assert.Contains("Synthetic Rivera", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "Version": 1, "Members": [ { "Id": "a", "DisplayName": "Synthetic A" }, { "Id": "a", "DisplayName": "Synthetic B" } ] }""", PlacementFileStatus.ConflictingIds)]
    [InlineData("""{ "Version": 1, "Members": [ { "Id": "a", "Displ""", PlacementFileStatus.Malformed)]
    [InlineData("""{ "Version": 2 }""", PlacementFileStatus.UnsupportedVersion)]
    public async Task RosterFile_InDoubt_IsNotChanged(string content, PlacementFileStatus expected)
    {
        await File.WriteAllTextAsync(RosterPath, content);
        var store = new FileAdmissionsRosterStore(RosterPath);

        Assert.Equal(expected, (await store.LoadAsync()).Status);
        var add = new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember("n", "Synthetic New", AdmissionsRosterGroup.TeamLead, true))]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ApplyEditAsync(add));
        Assert.Equal(content, await File.ReadAllTextAsync(RosterPath));
    }

    [Theory]
    [InlineData("""{ "Version": 1, "Locations": [ { "LocationId": "sales", "Color": "#111111" }, { "LocationId": "sales", "Color": "#222222" } ] }""", PlacementFileStatus.ConflictingIds)]
    [InlineData("""{ "Version": 1, "Exceptions": [ { "Id": "x1", "LocationId": "sales", "From": "2026-10-17", "To": "2026-10-17", "State": "Open" }, { "Id": "x1", "LocationId": "training", "From": "2026-10-17", "To": "2026-10-17", "State": "Open" } ] }""", PlacementFileStatus.ConflictingIds)]
    [InlineData("", PlacementFileStatus.Malformed)]
    [InlineData("""{ "Version": 7 }""", PlacementFileStatus.UnsupportedVersion)]
    public async Task RulesFile_InDoubt_IsNotChanged(string content, PlacementFileStatus expected)
    {
        await File.WriteAllTextAsync(RulesPath, content);
        var store = new FilePlacementRulesStore(RulesPath);

        Assert.Equal(expected, (await store.LoadAsync()).Status);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ApplyEditAsync(new PlacementRulesEdit([new PlacementMissingColorChange("training", "#333333")])));
        Assert.Equal(content, await File.ReadAllTextAsync(RulesPath));
    }

    [Fact]
    public async Task FileThatCannotBeOpened_IsInaccessible_NotMissing()
    {
        Directory.CreateDirectory(PlacementPath); // opening it fails on every system, whoever runs the test
        var store = new FilePlacementStore(PlacementPath);
        Assert.Equal(PlacementFileStatus.Inaccessible, await store.CheckAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => store.ApplyEditAsync(Edit("Synthetic Rivera")));
        Assert.True(Directory.Exists(PlacementPath));
    }

    /// <summary>Narrow saves also leave what this version doesn't understand in other entries alone.</summary>
    [Fact]
    public async Task UnrelatedSave_KeepsOtherEntriesWordForWord()
    {
        await File.WriteAllTextAsync(RosterPath, """{ "Version": 1, "Members": [ { "Id": "a", "DisplayName": "Synthetic A", "Group": "Director" }, { "Id": "b", "DisplayName": "Synthetic B", "Group": "TeamLead", "IsActive": false } ] }""");
        await File.WriteAllTextAsync(RulesPath, """{ "Version": 1, "Locations": [ { "LocationId": "sales", "Color": "teal", "Rules": [ { "Kind": "Teleport" } ] } ], "Exceptions": [ { "Id": "odd", "LocationId": "sales", "From": "2026-07-10", "To": "2026-07-01" } ] }""");

        var roster = new FileAdmissionsRosterStore(RosterPath);
        var before = (await roster.LoadAsync()).Roster;
        await roster.ApplyEditAsync(AdmissionsRosterEdit.Between(before, before.SetActive("b", true)));
        await new FilePlacementRulesStore(RulesPath).ApplyEditAsync(new PlacementRulesEdit([new PlacementLocationRuleChange("training", [], PlacementLocationRule.FollowsPark, Date)]));

        Assert.Contains("\"Director\"", await File.ReadAllTextAsync(RosterPath), StringComparison.Ordinal);
        var rules = await File.ReadAllTextAsync(RulesPath);
        Assert.All(new[] { "\"teal\"", "\"Teleport\"", "\"odd\"", "\"training\"" }, kept => Assert.Contains(kept, rules, StringComparison.Ordinal));
    }

    // ----- Running copies -----

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(typeof(PlacementWriterProcess).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    [Fact]
    public async Task TwoProcesses_SavingAtTheSameTime_LoseNothing()
    {
        const int count = 60;
        using var a = Start("roster", _directory, "A", $"{count}");
        using var b = Start("roster", _directory, "B", $"{count}");
        using var c = Start("days", _directory, "sales", $"{count}");
        using var d = Start("days", _directory, "training", $"{count}");
        foreach (var process in new[] { a, b, c, d })
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(0, process.ExitCode);
        }

        Assert.Equal(2 * count, (await new FileAdmissionsRosterStore(RosterPath).LoadAsync()).Roster.Members.Count);
        var days = await new FilePlacementStore(PlacementPath).LoadRangeAsync(DateOnly.MinValue, DateOnly.MaxValue);
        Assert.Equal(count, days.Count);
        Assert.All(days.Values, day => Assert.Equal(2, day.Assignments.Count));
    }

    [Fact]
    public async Task LockHeldByAnotherProcess_StopsASave_AndIsFreedWhenThatProcessDies()
    {
        using var holder = Start("hold", _directory);
        try
        {
            Assert.Equal("held", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));
            var store = new FilePlacementStore(PlacementPath);
            await Assert.ThrowsAsync<TimeoutException>(() => store.ApplyEditAsync(Edit("Synthetic Rivera")));
            Assert.False(File.Exists(PlacementPath));

            // Another data folder is not affected.
            var other = Path.Combine(_directory, "other profile", "admissions-placement.json");
            await new FilePlacementStore(other).ApplyEditAsync(Edit("Synthetic Kim"));
            Assert.True(File.Exists(other));
        }
        finally
        {
            holder.Kill();
            await holder.WaitForExitAsync();
        }

        await new FilePlacementStore(PlacementPath).ApplyEditAsync(Edit("Synthetic Rivera"));
        Assert.Equal("Synthetic Rivera", (await new FilePlacementStore(PlacementPath).LoadDayAsync(Date)).For("sales")!.Open);
    }

    // ----- Unsaved entries -----

    private static PlacementDayEdit[] Unsaved() =>
    [
        new(Date,
        [
            new PlacementFieldEdit(PlacementField.Open("sales"), "Synthetic Kim", ""),
            new PlacementFieldEdit(PlacementField.Closed("training"), "", PlacementDay.ClosedValue),
            new PlacementFieldEdit(PlacementField.Breaker(3), "", "Synthetic Evans"),
        ]),
        new(Date.AddDays(1), [new PlacementFieldEdit(PlacementField.Close("sales"), "", "Synthetic Vance")], IsAllOrNothing: true),
    ];

    private string[] RecoveryFiles() => Directory.GetFiles(_directory, FilePlacementRecoveryStore.FilePattern);

    private static void AssertSame(IReadOnlyList<PlacementDayEdit> expected, IReadOnlyList<PlacementDayEdit> actual)
    {
        Assert.Equal(expected.Select(e => (e.Date, e.IsAllOrNothing)), actual.Select(e => (e.Date, e.IsAllOrNothing)));
        Assert.Equal(expected.SelectMany(e => e.Fields), actual.SelectMany(e => e.Fields));
    }

    [Fact]
    public async Task UnsavedEntries_RoundTrip_AndOnlyGoOnceTheNextRunHasKeptThem()
    {
        using (var first = new FilePlacementRecoveryStore(_directory))
        {
            await first.SaveAsync(Unsaved());
        }

        using (var crashed = new FilePlacementRecoveryStore(_directory))
        {
            AssertSame(Unsaved(), (await crashed.LoadAsync()).Edits); // read, then ended before keeping or finishing anything
        }

        using var next = new FilePlacementRecoveryStore(_directory);
        AssertSame(Unsaved(), (await next.LoadAsync()).Edits);
        await next.SaveAsync([Unsaved()[1]]);
        Assert.Equal([next.FilePath], RecoveryFiles());

        await next.SaveAsync([]);
        Assert.Empty(RecoveryFiles());
    }

    [Fact]
    public async Task UnsavedEntries_OfACopyStillRunning_AreLeftAlone()
    {
        using var running = new FilePlacementRecoveryStore(_directory);
        await running.SaveAsync(Unsaved());

        using var second = new FilePlacementRecoveryStore(_directory);
        Assert.Empty((await second.LoadAsync()).Edits);
        await second.SaveAsync([]);
        Assert.Equal([running.FilePath], RecoveryFiles());
    }

    [Theory]
    [InlineData("{ \"Version\": 1, \"Entries\": [ { \"Date\": \"2026")]
    [InlineData("""{ "Version": 2, "Entries": [] }""")]
    [InlineData("""{ "Entries": [] }""")]
    [InlineData("""{ "Version": 1, "Entries": [ { "Date": "soon", "AllOrNothing": false, "Fields": [ { "Kind": "Breaker", "Slot": 0, "Expected": "", "Value": "Synthetic A" } ] } ] }""")]
    [InlineData("""{ "Version": 1, "Entries": [ { "Date": "2026-10-17", "AllOrNothing": false, "Fields": [ { "Kind": "Breaker", "Slot": 4, "Expected": "", "Value": "Synthetic A" } ] } ] }""")]
    [InlineData("""{ "Version": 1, "Entries": [ { "Date": "2026-10-17", "AllOrNothing": false, "Fields": [ { "Kind": "Open", "Expected": "", "Value": "Synthetic A" } ] } ] }""")]
    [InlineData("""{ "Version": 1, "Entries": [ { "Date": "2026-10-17", "AllOrNothing": false, "Fields": [ { "Kind": "Open", "LocationId": "sales", "Value": "Synthetic A" } ] } ] }""")]
    public async Task UnsavedEntries_FileNotUnderstood_IsKeptWhole_AndDoesNotStopThisRun(string content)
    {
        var odd = Path.Combine(_directory, "placement-unsaved-odd.json");
        await File.WriteAllTextAsync(odd, content);

        using var store = new FilePlacementRecoveryStore(_directory);
        var found = await store.LoadAsync();
        Assert.Empty(found.Edits);
        Assert.Equal(1, found.UnreadableFiles);

        await store.SaveAsync(Unsaved());
        await store.SaveAsync([]);
        Assert.Equal(content, await File.ReadAllTextAsync(odd));
    }

    [Fact]
    public async Task UnsavedEntries_ThatCannotBeWritten_AreReported()
    {
        var blocked = Path.Combine(_directory, "file");
        await File.WriteAllTextAsync(blocked, "");
        using var store = new FilePlacementRecoveryStore(Path.Combine(blocked, "below"));
        Assert.Empty((await store.LoadAsync()).Edits);
        await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(Unsaved()));
    }

    [Fact]
    public void UnsavedEntries_StayInLocalAppData() =>
        Assert.Equal(AppPaths.LocalApplicationDataDirectory, FilePlacementRecoveryStore.DefaultDirectory);
}
