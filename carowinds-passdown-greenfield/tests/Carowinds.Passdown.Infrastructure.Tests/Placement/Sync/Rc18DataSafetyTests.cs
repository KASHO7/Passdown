using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Tests.Packaging;
using Carowinds.Passdown.Infrastructure.Tests.PersonalSync;
using Carowinds.Passdown.Infrastructure.Tests.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Integration for RC.18 (docs/placement-integration-rc18.md): the data of RC.17 under the combined app, and a restored operational backup
/// with Placement Sync on. Made-up data in temporary folders; the real stores, synchronization, database steps and backup helper.
/// </summary>
public sealed class Rc18DataSafetyTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("sales");
    private static readonly PlacementField Close = PlacementField.Close("sales");

    private readonly SyncSimulation _cloud = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _cloud.Dispose();
    }

    private static int Migrate(string folder, int upTo) => new MigrationRunner(
        new SqliteConnectionFactory(Path.Combine(folder, "carowinds-passdown.db")),
        [.. FinalizedVersionPreservationTests.AllMigrations().Where(m => m.Version <= upTo)], NullLogger<MigrationRunner>.Instance).Run();

    private static Dictionary<string, string> Files(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), f => Convert.ToHexString(File.ReadAllBytes(f)));

    [Fact]
    public async Task The_data_of_rc17_is_all_there_after_the_upgrade_and_nothing_is_rewritten_or_shared()
    {
        var a = _cloud.Add("a");
        Rc8ProfileBuilder.Create(a.Local);
        Assert.Equal(18, Migrate(a.Local, 18));
        SqliteConnection.ClearAllPools();
        var database = Path.Combine(a.Local, "carowinds-passdown.db");
        var before = Rc8ProfileBuilder.Dump(database, "schema_version");
        var files = new Dictionary<string, string>
        {
            ["admissions-placement.json"] = """
                {"Version":1,"Locations":[{"Id":"admissions-one","Name":"Admissions One","IsHidden":false},{"Id":"sales","Name":"Sales (1240)","IsHidden":false},{"Id":"custom-1","Name":"Synthetic Booth","IsHidden":true}],
                "Dates":{"2026-10-17":{"Assignments":[{"LocationId":"sales","Open":"Synthetic Rivera","Close":"Synthetic Lopez","IsClosed":false},{"LocationId":"custom-1","Open":"","Close":"","IsClosed":true}],"Breakers":["Synthetic Float","","",""]}}}
                """,
            ["admissions-placement-rules.json"] = """
                {"Version":1,"Locations":[{"LocationId":"sales","Color":"#F4A582","Rules":[{"EffectiveFrom":"2026-01-01","Kind":"FollowsPark","RequiresParkOperating":true}]}],
                "Exceptions":[{"Id":"x1","LocationId":"custom-1","From":"2026-10-20","To":"2026-10-25","State":"Closed","CreatedAt":"2026-10-01T12:00:00+00:00"}]}
                """,
            ["admissions-roster.json"] = """{"Version":1,"Members":[{"Id":"p1","DisplayName":"Synthetic Rivera","Group":"TeamLead","IsActive":true},{"Id":"p2","DisplayName":"Synthetic Lopez","Group":"TeamLead","IsActive":false}]}""",
            ["placement-display.json"] = """{"IsPreviewVisible":false,"IsRosterPanelVisible":true}""",
            ["morning-message-v2.json"] = """{"made-up":"kept as it is"}""",
        };
        foreach (var (name, text) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(a.Local, name), text);
        }

        Assert.Equal(19, Migrate(a.Local, int.MaxValue));
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, Rc8ProfileBuilder.Dump(database, "schema_version", "finalized_passdown_versions"));

        a.Restart();
        var day = await a.Placement.LoadDayAsync(new DateOnly(2026, 10, 17));
        Assert.Equal(("Synthetic Rivera", "Synthetic Lopez", "Synthetic Float"), (day.For("sales")!.Open, day.For("sales")!.Close, day.Breakers[0]));
        Assert.True(day.For("custom-1")!.IsClosed);
        Assert.Equal(["Admissions One", "Sales (1240)", "Synthetic Booth"], (await a.Placement.LoadLocationsAsync()).Select(l => l.Name));
        var rules = (await a.Rules.LoadAsync()).Rules;
        Assert.Equal(("#F4A582", PlacementRuleKind.FollowsPark), (rules.For("sales")!.ColorHex, Assert.Single(rules.For("sales")!.Versions).Rule.Kind));
        Assert.Equal((new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 25)), (Assert.Single(rules.Exceptions).From, rules.Exceptions[0].To));
        Assert.Equal([("Synthetic Lopez", false), ("Synthetic Rivera", true)], (await a.Roster.LoadAsync()).Roster.Members.OrderBy(m => m.DisplayName).Select(m => (m.DisplayName, m.IsActive)));
        Assert.Equal(PlacementSyncSettings.Off, await new FilePlacementSyncSettingsStore(Path.Combine(a.Local, "placement-sync.json")).LoadAsync());
        foreach (var (name, text) in files)
        {
            Assert.Equal(text, await File.ReadAllTextAsync(Path.Combine(a.Local, name)));
        }

        Assert.False(File.Exists(Path.Combine(a.Local, "placement-sync.json")) || Directory.Exists(a.State));
    }

    /// <summary>Two computers in step, everything Placement keeps on the first one, and a backup of it by the helper.</summary>
    private async Task<(SimulatedComputer A, SimulatedComputer B, string Backup)> BackedUpAsync()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await SyncManifestService.WriteIdentityAsync(a.Folder, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        await SyncManifestService.WriteIdentityAsync(b.Folder, (await SyncManifestService.ReadAsync(a.Folder)).SyncSpaceId!.Value, DateTimeOffset.UnixEpoch);
        await a.SetAsync(Day, Open, "Synthetic Old");
        await a.EditRulesAsync(new PlacementAddExceptionChange(new PlacementLocationException("range-a", "sales", Day.AddDays(3), Day.AddDays(6), PlacementExceptionState.Closed, DateTimeOffset.UnixEpoch)));
        foreach (var computer in new[] { a, b })
        {
            var workflow = Workflow(computer);
            Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(await workflow.CompareAsync(computer.Folder))).Status);
            _cloud.DeliverAll();
        }

        await _cloud.SettleAsync();
        await new FilePlacementSyncSettingsStore(Path.Combine(a.Local, "placement-sync.json")).SaveAsync(new PlacementSyncSettings(true, a.Folder));
        await File.WriteAllTextAsync(Path.Combine(a.Local, "placement-unsaved-0123456789abcdef0123456789abcdef.json"), """{"Version":1,"Entries":[]}""");
        Migrate(a.Local, int.MaxValue);
        SqliteConnection.ClearAllPools();
        Directory.CreateDirectory(Path.GetDirectoryName(Drive(a))!);
        var backup = await HelperAsync(a, "New-Backup $live $drive");
        Assert.True(Directory.Exists(backup), backup);
        var saved = Files(Path.Combine(backup, "Data"));
        foreach (var file in Files(a.Local).Where(f => !f.Key.EndsWith(".lock", StringComparison.Ordinal)))
        {
            Assert.Equal(file.Value, saved[file.Key]);
        }

        Assert.Contains("placement-sync.json", saved.Keys);
        Assert.Contains("placement-sync-state/computer.json", saved.Keys);
        Assert.Contains(saved.Keys, k => k.StartsWith("placement-backups/", StringComparison.Ordinal));
        return (a, b, backup);
    }

    private static PlacementSyncWorkflow Workflow(SimulatedComputer computer) => new(
        computer.Placement, computer.Rules, computer.Roster, computer.Local, computer.State, Path.Combine(computer.Local, "placement-backups"), computer);

    private static Task<string> HelperAsync(SimulatedComputer computer, string lines) =>
        BackupHelper.RunAsync(computer.Root, computer.Local, Drive(computer), lines);

    /// <summary>Not beside the app's data, which the helper refuses.</summary>
    private static string Drive(SimulatedComputer computer) => Path.Combine(Path.GetDirectoryName(computer.Root)!, "drive", "Carowinds Operations Backups");

    private static async Task RestoreAsync(SimulatedComputer computer, string backup)
    {
        var aside = await HelperAsync(computer, $"(Restore-Data '{backup}' $live).Aside");
        Assert.True(Directory.Exists(aside), aside); // the newer data is only set aside
        computer.Restart();
    }

    [PowerShellFact]
    public async Task A_restored_backup_never_overwrites_what_this_computer_shared_later_and_the_user_decides()
    {
        var (a, b, backup) = await BackedUpAsync();
        await a.SetAsync(Day, Open, "Synthetic New");
        await a.SetAsync(Day.AddDays(1), Open, "Synthetic Next Day");
        await _cloud.SettleAsync();
        await RestoreAsync(a, backup);
        Assert.Equal("Synthetic Old", await a.GetAsync(Day, Open));

        // The ordinary pass notices it, stops and publishes nothing.
        var shared = Files(a.Folder);
        var workflow = Workflow(a);
        Assert.Equal(PlacementSyncStatus.NewReference, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.NotEqual(PlacementSyncStatus.Completed, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Equal(shared, Files(a.Folder));

        // Comparing shows the difference; confirming keeps both values until somebody decides.
        var preview = await workflow.CompareAsync(a.Folder);
        Assert.Contains(preview.Comparison!.Conflicts, c => c.Candidates.Select(v => v.Value).Order().SequenceEqual(["Synthetic New", "Synthetic Old"]));
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(preview)).Status);
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic New", await b.GetAsync(Day, Open));
        Assert.Equal("Synthetic Next Day", await b.GetAsync(Day.AddDays(1), Open));
        Assert.Equal("Synthetic Next Day", await a.GetAsync(Day.AddDays(1), Open)); // came back
        Assert.Single(await b.ConflictsAsync());
        Assert.Equal(2, (await a.Rules.LoadAsync()).Rules.Exceptions.Concat((await b.Rules.LoadAsync()).Rules.Exceptions).Count(e => e.Id == "range-a"));
    }

    /// <summary>This computer had answered the other one's change, so the folder is ahead of the restored record: the same question comes.</summary>
    [PowerShellFact]
    public async Task A_restored_backup_never_overwrites_what_the_other_computer_changed_later()
    {
        var (a, b, backup) = await BackedUpAsync();
        await b.SetAsync(Day, Open, "Synthetic New");
        await b.SetAsync(Day, Close, "Synthetic Close");
        await _cloud.SettleAsync();
        await RestoreAsync(a, backup);

        var workflow = Workflow(a);
        Assert.Equal(PlacementSyncStatus.NewReference, (await workflow.FinishAsync(a.Folder)).Status);
        Assert.Equal(PlacementSyncStatus.Completed, (await workflow.ConfirmAsync(await workflow.CompareAsync(a.Folder))).Status);
        await _cloud.SettleAsync();
        Assert.Equal(("Synthetic New", "Synthetic Close"), (await b.GetAsync(Day, Open), await b.GetAsync(Day, Close)));
        Assert.Equal("Synthetic Close", await a.GetAsync(Day, Close));
        Assert.Equal(["Synthetic New", "Synthetic Old"], Assert.Single(await a.ConflictsAsync()).Candidates.Select(c => c.Value).Order());

        await a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Use), "Synthetic New");
        await _cloud.SettleAsync();
        Assert.Equal(("Synthetic New", "Synthetic New"), (await a.GetAsync(Day, Open), await b.GetAsync(Day, Open)));
    }

    [PowerShellFact]
    public async Task A_restored_backup_goes_on_by_itself_when_nothing_was_shared_since()
    {
        var (a, b, backup) = await BackedUpAsync();
        await RestoreAsync(a, backup);
        await b.SetAsync(Day, Close, "Synthetic Close");
        await _cloud.SettleAsync();
        Assert.Equal(("Synthetic Old", "Synthetic Close"), (await a.GetAsync(Day, Open), await a.GetAsync(Day, Close)));
        Assert.Empty(await a.ConflictsAsync());
    }
}
