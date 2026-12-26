using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// The user's choice of folder and on/off always counts, also in the middle of a pass, and a finalized version waiting for a decision survives a
/// change of the folder. Real databases, a real settings file and real local folders; everything made up. A change in the middle is made at an
/// exact step (<see cref="At{T}"/>), never by waiting for luck.
/// </summary>
public sealed class FolderChoiceAndHistoryTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 6, 0, 0, TimeSpan.Zero);
    private static readonly Guid[] Ids = [Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc")];
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-folder-choice-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ------------------------------------------------------------------ the user's choice counts

    /// <summary>The exact moment found in the audit: the choice is stored between the pass's look at the settings and its own note of the folder.</summary>
    [Theory]
    [InlineData("other folder", true)]
    [InlineData("off", true)]
    [InlineData("other folder", false)]
    [InlineData("off", false)]
    public async Task AChoiceMadeWhileTheFolderIsNoted_IsKept_AndNothingGoesToTheEarlierFolder(string choice, bool usedAnotherFolderBefore)
    {
        var a = Start(0);
        await EditAsync(a, 0, "one");
        if (usedAnotherFolderBefore)
        {
            await PassAsync(a);
        }

        await a.Settings.SetSyncRootAsync(Folder("second"));
        a.Config.BeforeFolderIsNoted = () => Choose(a, choice).Wait();
        var outcome = (await a.Sync.RunAsync()).Outcome;

        await AssertChoiceAsync(a, choice, outcome);
        Assert.Empty(Drafts("second"));
        a = Restart(a);
        await EditAsync(a, 1, "two");
        outcome = (await a.Sync.RunAsync()).Outcome;
        await AssertChoiceAsync(a, choice, outcome);
        Assert.Empty(Drafts("second"));
        Assert.Equal(choice == "off" ? 0 : 2, Drafts("third").Length);
    }

    [Theory]
    [InlineData("other folder")]
    [InlineData("off")]
    public async Task AChoiceMadeWhileRecordsAreSent_LetsOnlyTheOneUnderWayEnd(string choice)
    {
        var a = Start(0, limit: SyncTransferGate.WaitLimit);
        for (var day = 0; day < 6; day++)
        {
            await EditAsync(a, day, $"text {day}");
        }

        await a.Settings.SetSyncRootAsync(Folder("second"));
        Task? chosen = null;
        a.Steps.Before = method =>
        {
            if (chosen is null && method == "GetAsync" && Drafts("second").Length == 1)
            {
                chosen = Task.Run(() => Choose(a, choice)); // stored at once ...
                Assert.True(SpinWait.SpinUntil(() => a.Config.LoadAsync().Result is var now && (!now.PersonalSyncEnabled || now.SyncRootPath == Folder("third")), 5000));
                Assert.False(chosen.Wait(50)); // ... but not reported as done before the record under way has ended
            }
        };
        var pass = a.Sync.RunAsync();
        while (chosen is null)
        {
            Assert.False(pass.IsCompleted && chosen is null);
            await Task.Delay(1);
        }

        await chosen;
        Assert.Equal(2, Drafts("second").Length); // the first, and the one under way
        var outcome = (await pass).Outcome;
        Assert.Equal(2, Drafts("second").Length);
        await AssertChoiceAsync(a, choice, outcome);
        Assert.Equal(choice == "off" ? 0 : 6, Drafts("third").Length);

        a = Restart(a);
        await EditAsync(a, 7, "later");
        await a.Sync.RunAsync();
        Assert.Equal(2, Drafts("second").Length);
        Assert.Equal(choice == "off" ? 0 : 7, Drafts("third").Length);
    }

    [Theory]
    [InlineData("other folder")]
    [InlineData("off")]
    public async Task AChoiceMadeWhileRecordsAreTakenIn_StopsAfterTheOneUnderWay(string choice)
    {
        var (a, b) = (Start(0, limit: SyncTransferGate.WaitLimit), Start(1));
        for (var day = 0; day < 6; day++)
        {
            await EditAsync(b, day, $"from B {day}");
        }

        await PassAsync(b);
        Task? chosen = null;
        a.Steps.Before = method =>
        {
            if (chosen is null && method == "SaveAsync")
            {
                chosen = Task.Run(() => Choose(a, choice));
                Assert.True(SpinWait.SpinUntil(() => a.Config.LoadAsync().Result is var now && (!now.PersonalSyncEnabled || now.SyncRootPath == Folder("third")), 5000));
            }
        };
        var outcome = (await a.Sync.RunAsync()).Outcome;
        await chosen!;

        await AssertChoiceAsync(a, choice, outcome);
        Assert.Single(await HeldAsync(a, 6));
        Assert.Equal(6, Drafts("shared").Length);

        a.Steps.Before = null;
        await Choose(a, "back"); // nothing is lost: the rest arrives when that folder is chosen again
        await PassAsync(a);
        Assert.Equal(6, (await HeldAsync(a, 6)).Count);
    }

    [Fact]
    public async Task TheLastOfSeveralQuickChoicesCounts_AndSwitchingOffAndOnGoesOn()
    {
        var a = Start(0);
        await EditAsync(a, 0, "one");
        a.Config.BeforeFolderIsNoted = () =>
        {
            a.Settings.SetSyncRootAsync(Folder("third")).Wait();
            a.Settings.SetEnabledAsync(false).Wait();
            a.Settings.SetSyncRootAsync(Folder("fourth")).Wait();
            a.Settings.SetEnabledAsync(true).Wait();
        };
        await PassAsync(a);

        Assert.Equal((true, Folder("fourth")), await StoredAsync(a));
        Assert.Empty(Drafts("shared"));
        Assert.Empty(Drafts("third"));
        Assert.Single(Drafts("fourth"));

        await a.Settings.SetEnabledAsync(false);
        await EditAsync(a, 1, "while off");
        Assert.Equal(PersonalSyncOutcome.Disabled, (await a.Sync.RunAsync()).Outcome);
        Assert.Single(Drafts("fourth"));
        await a.Settings.SetEnabledAsync(true);
        await PassAsync(Restart(a));
        Assert.Equal(2, Drafts("fourth").Length);
    }

    [Fact]
    public async Task APassThatFailsWhileTheChoiceIsStored_DoesNotUndoIt()
    {
        var a = Start(0);
        await EditAsync(a, 0, "one");
        a.Config.BeforeFolderIsNoted = () =>
        {
            Choose(a, "off").Wait();
            throw new IOException("synthetic");
        };
        await Assert.ThrowsAsync<IOException>(() => a.Sync.RunAsync());

        Assert.Equal((false, Folder("shared")), await StoredAsync(a));
        a = Restart(a);
        Assert.Equal(PersonalSyncOutcome.Disabled, (await a.Sync.RunAsync()).Outcome);
        Assert.Empty(Drafts("shared"));
    }

    [Fact]
    public async Task AConflictWaiting_SurvivesAChoiceInTheMiddleOfAPass()
    {
        var (a, b) = (Start(0), Start(1));
        await EditAsync(a, 0, "from A");
        await EditAsync(b, 0, "from B");
        await PassAsync(b);
        await PassAsync(a);
        await a.Settings.SetSyncRootAsync(Folder("second"));
        a.Config.BeforeFolderIsNoted = () => Choose(a, "other folder").Wait();
        await PassAsync(a);

        Assert.Contains("from B", (await Restart(a).Conflicts.ListAsync()).Single().RemotePayloadJson, StringComparison.Ordinal);
        Assert.Empty(Drafts("second"));
        Assert.Empty(Drafts("third")); // still held back for the decision
    }

    [Theory]
    [InlineData("other folder")]
    [InlineData("off")]
    public async Task ADecisionOnItsWay_IsNotSentToTheEarlierFolder(string choice)
    {
        var (a, b) = (Start(0), Start(1));
        await EditAsync(a, 0, "from A");
        await EditAsync(b, 0, "from B");
        await PassAsync(b);
        await PassAsync(a);
        var before = File.ReadAllText(Drafts("shared").Single());
        a.Steps.Before = method =>
        {
            if (method == "GetAsync") // the settings have been read, the file has not been written
            {
                a.Steps.Before = null;
                Choose(a, choice).Wait();
            }
        };
        var result = await a.Resolution.ResolveKeepLocalAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Date));

        Assert.Equal(ConflictResolutionOutcome.ExportUnavailable, result.Outcome);
        Assert.Equal(before, File.ReadAllText(Drafts("shared").Single()));
        Assert.Single(await a.Conflicts.ListAsync());
        Assert.Empty(Drafts("third"));
    }

    [Fact]
    public async Task PriceHistory_IsNotSentToTheEarlierFolder()
    {
        var a = Start(0, new WritesPriceFile());
        WritesPriceFile.Before = () => Choose(a, "other folder").Wait();
        await PassAsync(a);

        Assert.False(File.Exists(Path.Combine(Folder("shared"), "price.txt")));
        Assert.True(File.Exists(Path.Combine(Folder("third"), "price.txt")));
    }

    /// <summary>Two windows share the settings file. One stores the user's choices while the other notes folders.</summary>
    [Fact]
    public async Task TwoWindows_NeverUndoEachOther()
    {
        var path = Path.Combine(Folder("settings"), "sync-config.json");
        ISyncConfigurationStore one = new FileSyncConfigurationStore(path), two = new FileSyncConfigurationStore(path);
        for (var round = 0; round < 60; round++)
        {
            var (folder, on, space) = ($"/synthetic/{round}", round % 2 == 0, Guid.NewGuid());
            await Task.WhenAll(
                Task.Run(() => one.UpdateAsync(current => current with { SyncRootPath = folder, PersonalSyncEnabled = on })),
                Task.Run(() => two.UpdateAsync(current => current with { LastKnownSyncSpaceId = space })));
            Assert.Equal(new SyncConfiguration(on, folder, space), await one.LoadAsync());
            Assert.Equal(new SyncConfiguration(on, folder, space), await two.LoadAsync());
        }
    }

    [Fact]
    public async Task AChoiceThatCannotBeStored_IsReported_AndTheEarlierOneStays()
    {
        var a = Start(0);
        var earlier = await StoredAsync(a);
        using (new FileStream(a.ConfigPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => a.Settings.SetEnabledAsync(false));
        }

        Assert.Equal(earlier, await StoredAsync(a));
        await a.Settings.SetEnabledAsync(false);
        Assert.False((await StoredAsync(a)).Enabled);
    }

    // ------------------------------------------------------------------ finalized versions

    [Fact]
    public async Task AFinalizedVersionThatWaits_SurvivesOtherFolders_Restarts_AndTheWayBack()
    {
        var (a, b, fromA, fromB) = await TwoFinalizedAsync(sameId: false);
        var files = HistoryFiles("shared");
        var first = await AssertWaitsAsync(b, fromA, fromB);

        await b.Settings.SetSyncRootAsync(Folder("second"));
        for (var pass = 0; pass < 2; pass++)
        {
            await PassAsync(b);
            b = Restart(b);
            Assert.Equal(first.DetectedAtUtc, (await AssertWaitsAsync(b, fromA, fromB)).DetectedAtUtc);
        }

        Assert.Equal(2, HistoryFiles("second").Count); // B's own record; never A's, which B can't vouch for (it has no PDF of it)
        Assert.DoesNotContain(HistoryFiles("second").Keys, name => name.Contains(fromA.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));

        await b.Settings.SetSyncRootAsync(Folder("shared"));
        await PassAsync(b);
        await PassAsync(Restart(b));
        var back = await AssertWaitsAsync(b, fromA, fromB);
        Assert.Equal((Ids[0], 1), (back.RemoteDeviceId, back.RemoteRevision));
        AssertUntouched(files, "shared");
        Assert.Equal(fromA.ContentHash, (await a.History.GetByIdAsync(fromA.Id))!.ContentHash);
    }

    /// <summary>What is left when the old folder is gone: the other text. Its PDF was only there and on the other computer.</summary>
    [Fact]
    public async Task WhenTheOldFolderIsGone_TheOtherTextRemains_ButNotItsPdf()
    {
        var (_, b, fromA, fromB) = await TwoFinalizedAsync(sameId: false);
        Directory.Delete(Folder("shared"), recursive: true);
        await b.Settings.SetSyncRootAsync(Folder("second"));
        await PassAsync(b);
        b = Restart(b);

        var waiting = await AssertWaitsAsync(b, fromA, fromB);
        var payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(waiting.RemotePayloadJson!)!;
        Assert.Equal((fromA.SnapshotJson, fromA.PdfSha256), (payload.SnapshotJson, payload.PdfSha256));
        Assert.DoesNotContain(HistoryFiles("second").Values, bytes => bytes.AsSpan().SequenceEqual(fromA.PdfBytes));
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("PDF missing")]
    [InlineData("PDF only")]
    [InlineData("unreadable")]
    public async Task AnotherRecordWithTheSameId_IsNeverOverwritten(string inTheOldFolder)
    {
        var (_, b, fromA, fromB) = await TwoFinalizedAsync(sameId: true);
        await AssertWaitsAsync(b, fromA, fromB);
        await b.Settings.SetSyncRootAsync(Folder("second"));
        await PassAsync(b);
        await AssertWaitsAsync(b, fromA, fromB);
        await PassAsync(Restart(b));
        await AssertWaitsAsync(b, fromA, fromB); // sending B's own record settles nothing
        var sent = HistoryFiles("second"); // nothing of A's is here, so B's own record goes out as every other does
        Assert.Equal(2, sent.Count);
        Assert.Contains(sent.Values, bytes => bytes.AsSpan().SequenceEqual(fromB.PdfBytes));

        var json = SyncPathService.GetHistoryJsonFilePath(Folder("shared"), Date, fromA.Id);
        var pdf = SyncPathService.GetHistoryPdfFilePath(Folder("shared"), Date, fromA.Id);
        switch (inTheOldFolder)
        {
            case "PDF missing": File.Delete(pdf); break;
            case "PDF only": File.Delete(json); break;
            case "unreadable": File.WriteAllText(json, "{ cut off"); break;
        }

        var files = HistoryFiles("shared");
        await b.Settings.SetSyncRootAsync(Folder("shared"));
        await PassAsync(b);
        await PassAsync(Restart(b));
        AssertUntouched(files, "shared");
        await AssertWaitsAsync(b, fromA, fromB);
    }

    /// <summary>The files alone must be enough: RC.17 and earlier may have dropped the waiting version already.</summary>
    [Theory]
    [InlineData("PDF missing")]
    [InlineData("PDF only")]
    [InlineData("unreadable")]
    public async Task WithoutAnythingRemembered_AnotherRecordWithTheSameId_IsNeverOverwritten(string inTheFolder)
    {
        var (_, b, fromA, _) = await TwoFinalizedAsync(sameId: true);
        Sql(b, "DELETE FROM sync_conflicts; DELETE FROM sync_entity_state;");
        var json = SyncPathService.GetHistoryJsonFilePath(Folder("shared"), Date, fromA.Id);
        var pdf = SyncPathService.GetHistoryPdfFilePath(Folder("shared"), Date, fromA.Id);
        switch (inTheFolder)
        {
            case "PDF missing": File.Delete(pdf); break;
            case "PDF only": File.Delete(json); break;
            case "unreadable": File.WriteAllText(json, "{ cut off"); break;
        }

        var files = HistoryFiles("shared");
        var result = await PassAsync(b);
        AssertUntouched(files, "shared");
        Assert.Equal(1, result.HeldBackCount);
        Assert.Equal(0, result.HistoryExportedCount);
    }

    [Fact]
    public async Task ADifferentThirdVersion_NeverReplacesTheOneThatWaits()
    {
        var (_, b, fromA, fromB) = await TwoFinalizedAsync(sameId: true);
        await b.Settings.SetSyncRootAsync(Folder("second"));
        var c = Start(2);
        await c.Settings.SetSyncRootAsync(Folder("second"));
        await c.History.AddAsync(Finalized("from C", fromA.Id));
        await PassAsync(c);
        var files = HistoryFiles("second");
        await PassAsync(b);

        Assert.NotNull((await AssertWaitsAsync(b, fromA, fromB)).NewerRemoteDeviceId);
        AssertUntouched(files, "second");
    }

    [Fact]
    public async Task TheSameFinalizedRecordOnBothComputers_IsNoConflict_InAnyFolder()
    {
        var (a, b) = (Start(0), Start(1));
        var same = Finalized("same", Guid.NewGuid());
        await a.History.AddAsync(same);
        await b.History.AddAsync(same);
        foreach (var folder in new[] { "shared", "second", "shared" })
        {
            foreach (var device in new[] { a, b, a })
            {
                await device.Settings.SetSyncRootAsync(Folder(folder));
                var result = await PassAsync(device);
                Assert.Equal((0, 0), (result.HistoryConflictCount, result.HeldBackCount));
                Assert.Empty(await device.Conflicts.ListAsync());
            }

            Assert.Equal(2, HistoryFiles(folder).Count);
        }
    }

    /// <summary>B had finished the PDF but not the JSON: its own half may be completed.</summary>
    [Fact]
    public async Task AnInterruptedExportOfTheOwnRecord_IsCompleted()
    {
        var b = Start(1);
        var own = Finalized("own", Guid.NewGuid());
        await b.History.AddAsync(own);
        var pdf = SyncPathService.GetHistoryPdfFilePath(Folder("shared"), Date, own.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(pdf)!);
        File.WriteAllBytes(pdf, own.PdfBytes!);

        Assert.Equal(1, (await PassAsync(b)).HistoryExportedCount);
        Assert.Equal(2, HistoryFiles("shared").Count);
    }

    /// <summary>A state without its version would block the record for ever.</summary>
    [Fact]
    public async Task AFinalizedStateWithoutItsVersion_DoesNotBlockTheRecord()
    {
        var (_, b, fromA, _) = await TwoFinalizedAsync(sameId: true);
        Sql(b, "DELETE FROM sync_conflicts;");
        File.Delete(SyncPathService.GetHistoryJsonFilePath(Folder("shared"), Date, fromA.Id));
        File.Delete(SyncPathService.GetHistoryPdfFilePath(Folder("shared"), Date, fromA.Id));
        Assert.Equal(1, (await PassAsync(b)).HistoryExportedCount);
    }

    /// <summary>Settings reads the folder too, and may create its manifest. A reading that began before the choice must not do that afterwards.</summary>
    [Theory]
    [InlineData("other folder")]
    [InlineData("off")]
    public async Task AReadingOfTheSettingsThatIsLate_LeavesTheEarlierFolderAlone(string choice)
    {
        var a = Start(0);
        a.Config.AfterRead = () => Choose(a, choice).Wait();
        var shown = await a.Settings.LoadAsync();

        Assert.Empty(Directory.GetFileSystemEntries(Folder("shared")));
        Assert.Equal(await StoredAsync(a), (shown.PersonalSyncEnabled, shown.SyncRootPath));
    }

    [Fact]
    public async Task AChoiceDuringATransferThatHangs_IsStoredAndShownAfterTheLimit()
    {
        var store = new FileSyncConfigurationStore(Path.Combine(Folder("settings"), "sync-config.json"));
        await store.SaveAsync(new SyncConfiguration(true, Folder("shared")));
        var gate = new SyncTransferGate(store) { Limit = TimeSpan.FromMilliseconds(50) };
        var settings = new PersonalSyncSettingsService(store, new SyncFolderValidator(), new NoSuggestions(), new FixedDeviceId(Ids[0]), new FakeClock(Now), gate);
        using (await gate.EnterAsync(Folder("shared"), default))
        {
            var shown = await settings.SetSyncRootAsync(Folder("third"));
            Assert.Equal((true, Folder("third"), PersonalSyncStatus.FolderUnavailable), (shown.PersonalSyncEnabled, shown.SyncRootPath, shown.Status));
            Assert.Equal(PersonalSyncStatus.Off, (await settings.SetEnabledAsync(false)).Status);
        }

        Assert.Equal(PersonalSyncStatus.Ready, (await settings.SetEnabledAsync(true)).Status);
    }

    // ------------------------------------------------------------------ isolation

    [Fact]
    public async Task APass_UsesTheLockFileOfTheTests()
    {
        await PassAsync(Start(0));
        Assert.True(File.Exists(PersonalSyncProcessLock.DefaultPath));
        Assert.StartsWith(TestStorage.Root, PersonalSyncProcessLock.DefaultPath, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the simulated computers

    private sealed record Device(
        int Number, string Db, string ConfigPath, ObservedStore Config, At<IAssociateDraftRepository> Steps, IAssociateDraftRepository Drafts, SyncChangeTracker Tracker,
        IFinalizedPassdownRepository History, ISyncConflictRepository Conflicts, ISyncEntityStateRepository States, IPersonalSyncSettingsService Settings,
        PersonalSyncService Sync, PersonalSyncConflictResolutionService Resolution);

    private Device Start(int number, IOfficialPriceHistorySync? prices = null, TimeSpan? limit = null)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, $"computer{number}.db");
        var configPath = Path.Combine(_root, $"settings{number}.json");
        var db = new SqliteConnectionFactory(path);
        new MigrationRunner(db,
        [
            new Migration0001CreateSchemaVersionTable(), new Migration0002CreateSourceStateTable(), new Migration0003CreateDatedResultsTable(),
            new Migration0004CreateCatalogProductsTable(), new Migration0005CreateProductHistoryTable(), new Migration0006CreateAssociateDraftsTable(),
            new Migration0007CreateManagerDraftsTable(), new Migration0008CreateFinalizedPassdownsTable(), new Migration0009AddFinalizedPassdownPdfColumns(),
            new Migration0010CreateOperationalNotesTable(), new Migration0011CreateDeepRefreshStatusTable(), new Migration0012CreateSyncEntityStateTable(),
            new Migration0013CreateSyncConflictsTable(), new Migration0014CreateMonthlyErtConfigurationsTable(), new Migration0015CreateErtDateOverridesTable(),
        ], NullLogger<MigrationRunner>.Instance).Run();
        var clock = new FakeClock(Now.AddMinutes(number));
        var config = new ObservedStore(new FileSyncConfigurationStore(configPath));
        if (!File.Exists(configPath))
        {
            config.SaveAsync(new SyncConfiguration(true, Folder("shared"))).Wait();
        }

        var drafts = At<IAssociateDraftRepository>.Wrap(new SqliteAssociateDraftRepository(db));
        var steps = (At<IAssociateDraftRepository>)(object)drafts;
        var notes = new SqliteOperationalNoteRepository(db);
        var history = new SqliteFinalizedPassdownRepository(db);
        var states = new SqliteSyncEntityStateRepository(db);
        var conflicts = new SqliteSyncConflictRepository(db);
        var unitOfWork = new SqliteUnitOfWorkFactory(db);
        var monthly = new SqliteMonthlyErtRepository(db);
        var overrides = new SqliteErtDateOverrideRepository(db);
        var ids = new FixedDeviceId(Ids[number]);
        var gate = new SyncTransferGate(config) { Limit = limit ?? TimeSpan.FromMilliseconds(50) };
        var settings = new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), ids, clock, transferGate: gate);
        return new Device(
            number, path, configPath, config, steps, drafts, new SyncChangeTracker(states, clock), history, conflicts, states, settings,
            new PersonalSyncService(settings, config, ids, drafts, notes, history, states, conflicts, clock, monthly, overrides, unitOfWork, officialPriceHistorySync: prices, transferGate: gate),
            new PersonalSyncConflictResolutionService(settings, ids, drafts, notes, states, conflicts, unitOfWork, clock, monthly, overrides, transferGate: gate));
    }

    private Device Restart(Device device) => Start(device.Number);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private async Task Choose(Device device, string choice) => await (choice switch
    {
        "off" => device.Settings.SetEnabledAsync(false),
        "back" => BackAsync(),
        _ => device.Settings.SetSyncRootAsync(Folder("third")),
    });

    private async Task<PersonalSyncSettingsSnapshot> BackAsync()
    {
        var a = Start(0);
        await a.Settings.SetEnabledAsync(true);
        return await a.Settings.SetSyncRootAsync(Folder("shared"));
    }

    private static async Task<(bool Enabled, string? Folder)> StoredAsync(Device device)
    {
        var stored = await device.Config.LoadAsync();
        return (stored.PersonalSyncEnabled, stored.SyncRootPath);
    }

    private async Task AssertChoiceAsync(Device device, string choice, PersonalSyncOutcome outcome)
    {
        Assert.Equal(choice == "off" ? PersonalSyncOutcome.Disabled : PersonalSyncOutcome.Completed, outcome);
        var stored = await StoredAsync(device);
        Assert.Equal(choice != "off", stored.Enabled);
        if (choice != "off")
        {
            Assert.Equal(Folder("third"), stored.Folder);
        }

        var shown = await device.Settings.LoadAsync();
        Assert.Equal(stored, (shown.PersonalSyncEnabled, shown.SyncRootPath));
    }

    private static async Task EditAsync(Device device, int day, string text)
    {
        var date = Date.AddDays(day);
        await device.Drafts.SaveAsync(new AssociateDraft(
            date, AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(AssociateDraftPayload.CreateDefault() with { OperationalNotes = [text] }), Now.AddMinutes(device.Number)));
        await device.Tracker.MarkLocalChangeAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(date), unitOfWork: null);
    }

    private static async Task<List<string>> HeldAsync(Device device, int days)
    {
        var held = new List<string>();
        for (var day = 0; day < days; day++)
        {
            if (await device.Drafts.GetAsync(Date.AddDays(day)) is { } draft)
            {
                held.Add(draft.PayloadJson);
            }
        }

        return held;
    }

    private static async Task<PersonalSyncResult> PassAsync(Device device)
    {
        var result = await device.Sync.RunAsync();
        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome); // a pass that did not run proves nothing
        return result;
    }

    private string[] Drafts(string folder) =>
        Directory.GetFiles(Folder(folder), "2026-09-*.json", SearchOption.AllDirectories).Where(file => !file.Contains("istory", StringComparison.Ordinal)).ToArray();

    private Dictionary<string, byte[]> HistoryFiles(string folder) =>
        Directory.GetFiles(Folder(folder), "*", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(Folder(folder), file).Contains("istory", StringComparison.Ordinal))
            .ToDictionary(file => Path.GetFileName(file), File.ReadAllBytes);

    private void AssertUntouched(Dictionary<string, byte[]> before, string folder)
    {
        var after = HistoryFiles(folder);
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }

    private async Task<(Device A, Device B, FinalizedPassdown FromA, FinalizedPassdown FromB)> TwoFinalizedAsync(bool sameId)
    {
        var (a, b) = (Start(0), Start(1));
        var fromA = Finalized("from A", Guid.NewGuid());
        var fromB = Finalized("from B", sameId ? fromA.Id : Guid.NewGuid());
        await a.History.AddAsync(fromA);
        await b.History.AddAsync(fromB);
        await PassAsync(a);
        Assert.Equal(1, (await PassAsync(b)).HistoryConflictCount);
        return (a, b, fromA, fromB);
    }

    private static async Task<SyncConflictRecord> AssertWaitsAsync(Device device, FinalizedPassdown waiting, FinalizedPassdown stored)
    {
        var kept = (await device.History.GetByIdAsync(stored.Id))!;
        Assert.Equal((stored.ContentHash, stored.PdfSha256), (kept.ContentHash, kept.PdfSha256));
        Assert.Equal(stored.PdfBytes, kept.PdfBytes);
        var conflict = (await device.Conflicts.ListAsync()).Single();
        Assert.Equal((SyncEntityIdentity.ForFinalizedPassdown(waiting.Id), waiting.ContentHash), (conflict.EntityId, conflict.RemoteContentHash));
        Assert.Contains(JsonEncodedText.Encode("from A").ToString(), conflict.RemotePayloadJson, StringComparison.Ordinal);
        Assert.Equal(SyncConflictState.Conflicting, (await device.States.GetAsync(SyncEntityType.FinalizedPassdown, conflict.EntityId))!.ConflictState);
        return conflict;
    }

    private static FinalizedPassdown Finalized(string text, Guid id)
    {
        var snapshot = new FinalizedPassdownSnapshot(
            FinalizedPassdownSnapshot.CurrentSchemaVersion, Date, Date.ToString("dddd, MMMM d", System.Globalization.CultureInfo.InvariantCulture),
            new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "Open 10am - 9pm", null, null, null, null, null),
            new FinalizedAttendanceSnapshot(12000, 500), new FinalizedEarlyRideTimeSnapshot(false, null, []),
            new FinalizedDailyFeatureSnapshot("Feature", text), [], [], false, "2026-09-09 06:00");
        var json = FinalizedPassdownSnapshotSerializer.Serialize(snapshot);
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 " + text);
        return new FinalizedPassdown(
            id, Date, Now, FinalizedPassdownSnapshot.CurrentSchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json),
            FinalizationOrigin.Manual, pdf, Convert.ToHexStringLower(SHA256.HashData(pdf)), pdf.LongLength);
    }

    private static void Sql(Device device, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={device.Db}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>The real settings file, with a step just before the pass writes its own note of the folder into it.</summary>
    private sealed class ObservedStore(ISyncConfigurationStore inner) : ISyncConfigurationStore
    {
        public Action? BeforeFolderIsNoted { get; set; }

        public Action? AfterRead { get; set; }

        public async Task<SyncConfiguration> LoadAsync(CancellationToken cancellationToken = default)
        {
            var read = await inner.LoadAsync(cancellationToken);
            var step = AfterRead;
            AfterRead = null;
            step?.Invoke();
            return read;
        }

        public Task SaveAsync(SyncConfiguration configuration, CancellationToken cancellationToken = default)
        {
            Step();
            return inner.SaveAsync(configuration, cancellationToken);
        }

        public Task<SyncConfiguration> UpdateAsync(Func<SyncConfiguration, SyncConfiguration> change, CancellationToken cancellationToken = default)
        {
            Step();
            return inner.UpdateAsync(change, cancellationToken);
        }

        private void Step()
        {
            var step = BeforeFolderIsNoted;
            BeforeFolderIsNoted = null; // the user's own changes in the step come through here too
            step?.Invoke();
        }
    }

    private sealed class WritesPriceFile : IOfficialPriceHistorySync
    {
        public static Action? Before { get; set; }

        public async Task<OfficialPriceHistorySyncResult> RunAsync(
            string selectedRootPath, Guid deviceId, DateTimeOffset nowUtc, Func<CancellationToken, Task<IDisposable>>? beforeTransfer = null, CancellationToken cancellationToken = default)
        {
            var before = Before;
            Before = null;
            before?.Invoke();
            using (await beforeTransfer!(cancellationToken))
            {
                await File.WriteAllTextAsync(Path.Combine(selectedRootPath, "price.txt"), "synthetic", cancellationToken);
            }

            return new(0, 0, 0, 0, 0, 0, Exported: true);
        }
    }

    private sealed class FixedDeviceId(Guid id) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => id;
    }

    private sealed class NoSuggestions : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }
}

/// <summary>Passes every call on, after telling the test which method it is.</summary>
public class At<T> : DispatchProxy
    where T : class
{
    private T _inner = null!;

    public Action<string>? Before { get; set; }

    public static T Wrap(T inner)
    {
        var proxy = Create<T, At<T>>();
        ((At<T>)(object)proxy)._inner = inner;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Before?.Invoke(targetMethod!.Name);
        return targetMethod!.Invoke(_inner, args);
    }
}
