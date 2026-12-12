using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 40D (owner decision R1): the separate local roster file. Synthetic names only.</summary>
public sealed class AdmissionsRosterStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-roster-tests-{Guid.NewGuid():N}");

    public AdmissionsRosterStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string RosterPath => Path.Combine(_directory, "admissions-roster.json");

    private static AdmissionsRoster Sample()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove, () => "id-rivera")
            .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead, () => "id-kim");
        return roster.SetActive("id-kim", false);
    }

    [Fact]
    public async Task MissingFile_IsAnEmptyRoster_AndNothingIsWritten()
    {
        var result = await new FileAdmissionsRosterStore(RosterPath).LoadAsync();

        Assert.True(result.IsReadable);
        Assert.False(result.Existed);
        Assert.Empty(result.Roster.Members);
        Assert.False(File.Exists(RosterPath));
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsIdsNamesGroupsAndActive()
    {
        var store = new FileAdmissionsRosterStore(RosterPath);
        await store.SaveAsync(Sample());

        var loaded = (await new FileAdmissionsRosterStore(RosterPath).LoadAsync()).Roster;

        Assert.Equal(
            Sample().Members.OrderBy(m => m.Id),
            loaded.Members.OrderBy(m => m.Id));
        Assert.Contains("\"Version\": 1", await File.ReadAllTextAsync(RosterPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"Version\": 2, \"Members\": []}")]
    public async Task UnreadableOrNewerFile_IsReportedAndNeverReplaced(string content)
    {
        await File.WriteAllTextAsync(RosterPath, content);
        var store = new FileAdmissionsRosterStore(RosterPath);

        var result = await store.LoadAsync();
        Assert.False(result.IsReadable);
        Assert.True(result.Existed);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(Sample()));
        Assert.Equal(content, await File.ReadAllTextAsync(RosterPath));
    }

    [Fact]
    public async Task Load_SkipsBrokenEntriesAndRepeatedIdsOrNames_AndUnknownGroupIsTeamLead()
    {
        await File.WriteAllTextAsync(RosterPath, """
            { "Version": 1, "Members": [
              { "Id": "a", "DisplayName": "Synthetic Rivera", "Group": "SupervisorAndAbove", "IsActive": true },
              { "Id": "a", "DisplayName": "Synthetic Other", "Group": "TeamLead", "IsActive": true },
              { "Id": "b", "DisplayName": " synthetic  RIVERA ", "Group": "TeamLead", "IsActive": true },
              { "Id": "c", "DisplayName": "", "Group": "TeamLead" },
              null,
              { "Id": "d", "DisplayName": "Synthetic Evans", "Group": "Director" }
            ] }
            """);

        var roster = (await new FileAdmissionsRosterStore(RosterPath).LoadAsync()).Roster;

        Assert.Equal(["Synthetic Evans", "Synthetic Rivera"], roster.Members.Select(m => m.DisplayName));
        Assert.Equal(AdmissionsRosterGroup.TeamLead, roster.FindById("d")!.Group);
        Assert.True(roster.FindById("d")!.IsActive);
    }

    [Fact]
    public async Task SavingTheRoster_NeverTouchesThePlacementFiles()
    {
        var placementPath = Path.Combine(_directory, "admissions-placement.json");
        await File.WriteAllTextAsync(placementPath, "{\"Version\":1}");

        await new FileAdmissionsRosterStore(RosterPath).SaveAsync(Sample());

        Assert.Equal("{\"Version\":1}", await File.ReadAllTextAsync(placementPath));
        Assert.Equal(["admissions-placement.json", "admissions-roster.json"], Directory.GetFiles(_directory).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void DefaultPath_IsLocalAppData_NotASyncFolder() =>
        Assert.Equal("admissions-roster.json", Path.GetFileName(FileAdmissionsRosterStore.DefaultPath));
}
