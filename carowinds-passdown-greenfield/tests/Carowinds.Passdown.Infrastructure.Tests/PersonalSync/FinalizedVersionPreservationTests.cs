using System.Security.Cryptography;
using System.Text;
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
/// Finalized versions of other computers are kept with their PDFs, and a good text is never lost because of its PDF
/// (docs/finalized-history-preservation.md). Simulated computers with real databases and real local folders; everything made up.
/// </summary>
public sealed class FinalizedVersionPreservationTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 10, 10, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-finalized-versions-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task AnotherVersionOfADate_IsKeptWithItsPdf_OnceForAnyNumberOfDeliveries()
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var b = await TwoAsync(fromA, fromB);
        var id = (await AssertKeptAsync(b, fromA, 0)).Summary.VersionId;
        for (var pass = 0; pass < 3; pass++)
        {
            Assert.Equal(1, (await PassAsync(b)).HistoryConflictCount);
            Assert.Equal(0, b.Sync.LastPassHistoryPdfBytesRead); // kept already
            b = Start(1);
        }

        Assert.Equal(id, (await AssertKeptAsync(b, fromA, 0)).Summary.VersionId);
        Assert.Single(await b.Versions.ListAsync());
        await AssertPrimaryAsync(b, fromB);
        await AssertConflictAsync(b, fromA);
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("damaged", true)]
    [InlineData("another version's", true)]
    [InlineData("too large", true)]
    [InlineData("missing", false)]
    [InlineData("damaged", false)]
    [InlineData("another version's", false)]
    [InlineData("too large", false)]
    public async Task AGoodText_IsKeptWithoutItsPdf_AndCompletedWhenTheRightOneArrives(string pdf, bool dateTaken)
    {
        var (fromA, fromB, other) = (Finalized("from A"), Finalized("from B"), Finalized("unrelated"));
        var (a, b) = (Start(0), Start(1));
        await a.History.AddAsync(fromA);
        if (dateTaken)
        {
            await b.History.AddAsync(fromB);
        }

        await PassAsync(a);
        var path = PdfPath("shared", fromA);
        switch (pdf)
        {
            case "missing": File.Delete(path); break;
            case "damaged": File.WriteAllBytes(path, fromA.PdfBytes![..10]); break;
            case "another version's": File.WriteAllBytes(path, other.PdfBytes!); break;
            case "too large":
                using (var large = File.Create(path))
                {
                    large.SetLength(SyncFileReader.MaxPdfFileBytes + 1);
                }

                break;
        }

        for (var pass = 0; pass < 2; pass++)
        {
            await PassAsync(b);
            var kept = await SingleVersionAsync(b);
            Assert.Equal(Identity(fromA), kept.Summary.Identity);
            Assert.Equal(pdf == "missing" ? FinalizedVersionPdfState.Missing : FinalizedVersionPdfState.Unverified, kept.Summary.PdfState);
            Assert.Equal(DeviceId(0), kept.Summary.PublishedByDeviceId);
            Assert.False(kept.Summary.IsPrimaryRecord);
            Assert.Null(kept.PdfBytes);
            Assert.Equal(fromA.SnapshotJson, Text(kept));
            Assert.Equal(dateTaken ? 1 : 0, (await b.History.ListAsync()).Count);
            Assert.Empty(await b.Conflicts.ListAsync()); // as before: a conflict needs the complete pair
            b = Start(1);
        }

        File.WriteAllBytes(path, fromA.PdfBytes!);
        await PassAsync(b);
        if (dateTaken)
        {
            await AssertKeptAsync(b, fromA, 0);
            await AssertPrimaryAsync(b, fromB);
            await AssertConflictAsync(b, fromA);
        }
        else
        {
            await AssertPrimaryAsync(b, fromA);
            Assert.True((await SingleVersionAsync(b)).Summary.IsPrimaryRecord); // not another version any more
        }
    }

    [Fact]
    public async Task SeveralVersionsWithOneId_AreAllKept()
    {
        var fromB = Finalized("from B");
        FinalizedPassdown[] others = [Finalized("from A", fromB.Id), Finalized("from C", fromB.Id), Finalized("from D", fromB.Id)];
        var b = Start(1);
        await b.History.AddAsync(fromB);
        for (var number = 0; number < others.Length; number++)
        {
            Publish("shared", others[number], DeviceId(number == 0 ? 0 : number + 1));
            await PassAsync(b);
        }

        Publish("shared", Finalized("from A, changed", fromB.Id), DeviceId(0));
        await PassAsync(b);

        Assert.Equal(4, (await b.Versions.ListAsync()).Count);
        await AssertKeptAsync(b, others[0], 0);
        await AssertKeptAsync(b, others[1], 2);
        await AssertKeptAsync(b, others[2], 3);
        await AssertPrimaryAsync(b, fromB);
        await AssertConflictAsync(b, others[0]); // the first one still blocks the export, as before
        Assert.Equal("from A, changed", Feature(b, (await b.Versions.ListAsync()).Single(v => others.All(o => o.ContentHash != v.Identity.ContentHash)).VersionId));
    }

    /// <summary>The audit's case: the first version waits, and the same computer puts another text under the same id and number.</summary>
    [Fact]
    public async Task AChangedVersionOfTheSameComputer_IsKeptToo()
    {
        var (first, fromB) = (Finalized("first"), Finalized("from B"));
        var b = await TwoAsync(first, fromB);
        var second = Finalized("second", first.Id);
        Publish("shared", second, DeviceId(0));
        await PassAsync(b);
        await AssertKeptAsync(b, first, 0);
        await AssertKeptAsync(b, second, 0);
        await AssertConflictAsync(b, first);
    }

    [Fact]
    public async Task ThreeComputersWithOneDate_EachKeepTheTwoOthers()
    {
        FinalizedPassdown[] own = [Finalized("0"), Finalized("1"), Finalized("2")];
        for (var number = 0; number < 3; number++)
        {
            await Start(number).History.AddAsync(own[number]);
        }

        foreach (var number in new[] { 0, 1, 2, 0, 1 })
        {
            await PassAsync(Start(number));
        }

        for (var number = 0; number < 3; number++)
        {
            var computer = Start(number);
            await AssertPrimaryAsync(computer, own[number]);
            Assert.Equal(2, (await computer.Versions.ListAsync()).Count);
            foreach (var other in Enumerable.Range(0, 3).Where(other => other != number))
            {
                await AssertKeptAsync(computer, own[other], other);
            }
        }
    }

    [Theory]
    [InlineData("other PDF")]
    [InlineData("own record without PDF")]
    [InlineData("other time")]
    public async Task ARecordWithTheSameIdAndText_ThatDiffersElsewhere_IsAVersionOfItsOwn(string difference)
    {
        var fromA = Finalized("same");
        var otherPdf = Encoding.ASCII.GetBytes("%PDF-1.4 looks different");
        var own = difference switch
        {
            "other PDF" => fromA with { PdfBytes = otherPdf, PdfSha256 = Sha(otherPdf), PdfSizeBytes = otherPdf.Length },
            "own record without PDF" => fromA with { PdfBytes = null, PdfSha256 = null, PdfSizeBytes = null },
            _ => fromA with { FinalizedAtUtc = fromA.FinalizedAtUtc.AddMinutes(1) },
        };
        var b = Start(1);
        await b.History.AddAsync(own);
        Publish("shared", fromA, DeviceId(0));
        for (var pass = 0; pass < 2; pass++)
        {
            await PassAsync(b);
            b = Start(1);
        }

        Assert.Single(await b.Versions.ListAsync());
        await AssertKeptAsync(b, fromA, 0);
        await AssertPrimaryAsync(b, own); // no PDF is added to an old record
        Assert.Empty(await b.Conflicts.ListAsync());
    }

    [Fact]
    public async Task ExactlyTheOwnRecord_AndAVersionPassedOnByAnotherComputer_AddNothing()
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var b = await TwoAsync(fromA, fromB);
        Publish("shared", fromA, DeviceId(2));
        Publish("shared", fromB, DeviceId(2));
        await PassAsync(b);
        await AssertKeptAsync(b, fromA, 0);
        Assert.Single(await b.Versions.ListAsync());
    }

    [Fact]
    public async Task KeptVersions_SurviveOtherFolders_SwitchingOff_Restarts_AndTheLossOfTheFolder()
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var b = await TwoAsync(fromA, fromB);

        await b.Settings.SetEnabledAsync(false);
        Assert.Equal(PersonalSyncOutcome.Disabled, (await b.Sync.RunAsync()).Outcome);
        await AssertKeptAsync(b = Start(1), fromA, 0);

        await b.Settings.SetEnabledAsync(true);
        await b.Settings.SetSyncRootAsync(Folder("second"));
        await PassAsync(b);
        await AssertKeptAsync(b = Start(1), fromA, 0);
        Assert.False(File.Exists(PdfPath("second", fromA))); // never passed on

        Directory.Delete(Folder("shared"), recursive: true);
        await PassAsync(b);
        await AssertKeptAsync(b, fromA, 0);
        await AssertPrimaryAsync(b, fromB);
        await AssertConflictAsync(b, fromA);
    }

    /// <summary>PR #28: back in the folder, the conflict gets its computer again and the record with the same id stays unsent, although the PDF isn't read again.</summary>
    [Fact]
    public async Task BackInTheFolder_TheConflictIsRecognized_AndStillHoldsTheOwnRecordBack()
    {
        var fromA = Finalized("from A");
        var b = await TwoAsync(fromA, Finalized("from B", fromA.Id));
        await b.Settings.SetSyncRootAsync(Folder("second"));
        await PassAsync(b);
        Assert.Equal(Guid.Empty, (await b.Conflicts.ListAsync()).Single().RemoteDeviceId);
        await b.Settings.SetSyncRootAsync(Folder("shared"));
        var result = await PassAsync(b);
        Assert.Equal((0L, 0, 0), (b.Sync.LastPassHistoryPdfBytesRead, result.HeldBackCount, result.HistoryExportedCount));
        Assert.Equal(DeviceId(0), (await b.Conflicts.ListAsync()).Single().RemoteDeviceId);
        Assert.Equal(fromA.PdfBytes, File.ReadAllBytes(PdfPath("shared", fromA)));
    }

    /// <summary>The PDF is gone from the folder and the sync has forgotten the conflict: the kept version is enough to recognize it again.</summary>
    [Fact]
    public async Task AKeptVersion_WithoutItsPdfInTheFolder_IsStillAConflict()
    {
        var fromA = Finalized("from A");
        var b = await TwoAsync(fromA, Finalized("from B", fromA.Id));
        Sql(b, "DELETE FROM sync_conflicts; DELETE FROM sync_entity_state;");
        File.Delete(PdfPath("shared", fromA));
        var result = await PassAsync(b);
        Assert.Equal((1, 0, 0), (result.HistoryConflictCount, result.HistoryIncompleteCount, result.HistoryExportedCount));
        Assert.False(File.Exists(PdfPath("shared", fromA)));
        await AssertKeptAsync(b, fromA, 0);
        await AssertConflictAsync(b, fromA);
    }

    [Theory]
    [InlineData("finalized_passdown_versions", "ABORT")]
    [InlineData("sync_conflicts", "ABORT")]
    [InlineData("sync_entity_state", "ABORT")]
    [InlineData("finalized_passdown_versions", "ROLLBACK")] // what SQLite does by itself when the disk is full
    [InlineData("sync_entity_state", "ROLLBACK")]
    public async Task ADatabaseThatRefuses_KeepsNothingHalf_StopsNothingElse_AndTheNextPassMakesItGood(string table, string how)
    {
        var (fromA, fromB, later) = (Finalized("from A"), Finalized("from B"), Finalized("another day", day: 1));
        var (a, b) = (Start(0), Start(1));
        await a.History.AddAsync(fromA);
        await a.History.AddAsync(later);
        await b.History.AddAsync(fromB);
        await PassAsync(a);
        var column = table == "finalized_passdown_versions" ? "record_id" : "entity_id";
        Sql(b, $"CREATE TRIGGER refuse BEFORE INSERT ON {table} WHEN NEW.{column} = '{(column == "record_id" ? fromA.Id.ToString() : SyncEntityIdentity.ForFinalizedPassdown(fromA.Id))}' BEGIN SELECT RAISE({how}, 'synthetic'); END;");

        var result = await PassAsync(b);
        Assert.Equal((1, 0, 1, 1), (result.IoFailureCount, result.HistoryConflictCount, result.HistoryImportedCount, result.HistoryExportedCount));
        Assert.Empty(await b.Versions.ListAsync());
        Assert.Empty(await b.Conflicts.ListAsync());
        Assert.Null(await b.States.GetAsync(SyncEntityType.FinalizedPassdown, SyncEntityIdentity.ForFinalizedPassdown(fromA.Id)));
        await AssertPrimaryAsync(b, fromB);

        Sql(b, "DROP TRIGGER refuse;");
        await PassAsync(b);
        await AssertKeptAsync(b, fromA, 0);
        await AssertConflictAsync(b, fromA);
    }

    /// <summary>Found by the review: the export of the same pass replaced the version that could not be stored.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVersionTheDatabaseRefuses_IsNotOverwrittenByTheOwnRecord(bool otherText)
    {
        var fromA = Finalized("from A");
        var own = otherText ? Finalized("from B", fromA.Id) : fromA with { FinalizedAtUtc = fromA.FinalizedAtUtc.AddMinutes(1) };
        var b = Start(1);
        await b.History.AddAsync(own);
        Publish("shared", fromA, DeviceId(0));
        var json = SyncPathService.GetHistoryJsonFilePath(Folder("shared"), fromA.PassdownDate, fromA.Id);
        var inTheFolder = File.ReadAllText(json);
        Sql(b, "CREATE TRIGGER refuse BEFORE INSERT ON finalized_passdown_versions BEGIN SELECT RAISE(ABORT, 'synthetic'); END;");
        var result = await PassAsync(b);
        Assert.Equal((1, 19, 0, 1), (result.IoFailureCount, result.DatabaseErrorCode, result.HistoryExportedCount, result.HeldBackCount));
        Assert.Equal(inTheFolder, File.ReadAllText(json));

        Sql(b, "DROP TRIGGER refuse;");
        await PassAsync(b);
        Assert.Equal(inTheFolder, File.ReadAllText(json));
        await AssertKeptAsync(b, fromA, 0);
        await AssertPrimaryAsync(b, own);
    }

    [Fact]
    public async Task TwoVersionsOfAFreeDate_InOnePass_AreBothKept()
    {
        FinalizedPassdown[] both = [Finalized("from A"), Finalized("from C")];
        Publish("shared", both[0], DeviceId(0));
        Publish("shared", both[1], DeviceId(2));
        var b = Start(1);
        await PassAsync(b);
        var primary = (await b.History.GetByDateAsync(Date))!.Id;
        await AssertPrimaryAsync(b, both.Single(record => record.Id == primary));
        await AssertKeptAsync(b, both.Single(record => record.Id != primary), both[0].Id == primary ? 2 : 0);
    }

    [Fact]
    public async Task APdfInUse_IsMissing_AndTakenInOnceItIsFree()
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var b = Start(1);
        await b.History.AddAsync(fromB);
        Publish("shared", fromA, DeviceId(0));
        using (new FileStream(PdfPath("shared", fromA), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(1, (await PassAsync(b)).IoFailureCount);
            Assert.Equal(FinalizedVersionPdfState.Missing, (await SingleVersionAsync(b)).Summary.PdfState);
        }

        await PassAsync(b);
        await AssertKeptAsync(b, fromA, 0);
    }

    /// <summary>A PDF larger than SQLite's memory for a transaction makes it lock the file at once; anything read through a second connection after that would fail.</summary>
    [Fact]
    public async Task ALargePdf_IsStoredWithItsConflict()
    {
        var pdf = new byte[8 * 1024 * 1024];
        new Random(1).NextBytes(pdf);
        var fromA = Finalized("from A") with { PdfBytes = pdf, PdfSha256 = Sha(pdf), PdfSizeBytes = pdf.LongLength };
        var b = await TwoAsync(fromA, Finalized("from B"));
        await AssertKeptAsync(b, fromA, 0);
        await AssertConflictAsync(b, fromA);
    }

    [Fact]
    public async Task ATextTheDatabaseRefuses_StopsNothingElse()
    {
        var fromA = Finalized("from A");
        var (a, b) = (Start(0), Start(1));
        await a.History.AddAsync(fromA);
        await PassAsync(a);
        File.Delete(PdfPath("shared", fromA));
        Sql(b, "CREATE TRIGGER refuse BEFORE INSERT ON finalized_passdown_versions BEGIN SELECT RAISE(ABORT, 'synthetic'); END;");
        Assert.Equal((1, 1), (await PassAsync(b) is var result ? (result.IoFailureCount, result.HistoryIncompleteCount) : default));
        Sql(b, "DROP TRIGGER refuse;");
        await PassAsync(b);
        Assert.Equal(FinalizedVersionPdfState.Missing, (await SingleVersionAsync(b)).Summary.PdfState);
    }

    [Fact]
    public async Task AnEndInTheMiddle_LeavesNothingHalf()
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var (a, b) = (Start(0), Start(1, endsBeforeCommit: true));
        await a.History.AddAsync(fromA);
        await b.History.AddAsync(fromB);
        await PassAsync(a);
        await Assert.ThrowsAsync<OperationCanceledException>(() => b.Sync.RunAsync());

        b = Start(1);
        Assert.Empty(await b.Versions.ListAsync());
        Assert.Empty(await b.Conflicts.ListAsync());
        await PassAsync(b);
        await AssertKeptAsync(b, fromA, 0);
        await AssertConflictAsync(b, fromA);
    }

    /// <summary>A version whose conflict was open before the upgrade, also one whose computer was forgotten by a folder change.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVersionFromBeforeTheUpgrade_GetsItsPdfAndComputer(bool computerForgotten)
    {
        var (fromA, fromB) = (Finalized("from A"), Finalized("from B"));
        var b = await TwoAsync(fromA, fromB);
        Sql(b, $"DROP TABLE finalized_passdown_versions; DELETE FROM schema_version WHERE version = 19; PRAGMA user_version = 18; {(computerForgotten ? $"UPDATE sync_conflicts SET remote_device_id = '{Guid.Empty}', remote_revision = 0;" : "")}");
        SqliteConnection.ClearAllPools();

        b = Start(1);
        var upgraded = await SingleVersionAsync(b);
        Assert.Equal((Identity(fromA), FinalizedVersionPdfState.Missing, computerForgotten ? null : (Guid?)DeviceId(0)), (upgraded.Summary.Identity, upgraded.Summary.PdfState, upgraded.Summary.PublishedByDeviceId));
        Assert.Equal(fromA.SnapshotJson, Text(upgraded));
        await PassAsync(b);
        Assert.Equal(upgraded.Summary.VersionId, (await AssertKeptAsync(b, fromA, 0)).Summary.VersionId);
        await AssertConflictAsync(b, fromA);
    }

    // ------------------------------------------------------------------ the store itself

    [Fact]
    public async Task TheStore_RefusesAForeignPdf_AndNeverChangesAKeptOne()
    {
        var b = Start(1);
        var (one, two) = (Finalized("one"), Finalized("two"));
        await Assert.ThrowsAsync<ArgumentException>(() => b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Kept, two.PdfBytes)));
        await Assert.ThrowsAsync<ArgumentException>(() => b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Kept, null)));
        await Assert.ThrowsAsync<ArgumentException>(() => b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Unverified, two.PdfBytes)));
        Assert.Empty(await b.Versions.ListAsync());

        await b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Kept, one.PdfBytes));
        await b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Missing, null) with { PayloadJson = "{}", SeenAtUtc = Now.AddDays(1), PublishedByDeviceId = DeviceId(2) });
        var kept = await AssertKeptAsync(b, one, 0);
        Assert.Equal(Now, kept.Summary.FirstSeenAtUtc);
        Assert.Equal(FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(one)), kept.PayloadJson);
    }

    [Fact]
    public async Task ThePdfChecksum_HasOneSpelling()
    {
        var b = Start(1);
        var one = Finalized("one");
        await b.Versions.KeepAsync(ToKeep(one with { PdfSha256 = one.PdfSha256!.ToUpperInvariant() }, FinalizedVersionPdfState.Missing, null));
        await b.Versions.KeepAsync(ToKeep(one, FinalizedVersionPdfState.Kept, one.PdfBytes));
        await AssertKeptAsync(b, one, 0);
        Assert.Single(await b.Versions.ListAsync());
    }

    [Fact]
    public async Task AStoredPdfThatWasDamagedLater_IsNotHandedOut()
    {
        var b = await TwoAsync(Finalized("from A"), Finalized("from B"));
        Sql(b, "UPDATE finalized_passdown_versions SET pdf_bytes = zeroblob(pdf_size_bytes);");
        Assert.Null((await SingleVersionAsync(b)).PdfBytes);
    }

    [Fact]
    public void KeepingVersions_NeedsTransactions()
    {
        var b = Start(1);
        Assert.Throws<ArgumentNullException>(() => Service(b, b.Versions, unitOfWork: null));
    }

    // ------------------------------------------------------------------ the simulated computers

    private sealed record Computer(
        int Number, string Db, SqliteConnectionFactory Factory, ISyncConfigurationStore Config, IDeviceIdProvider Ids, IPersonalSyncSettingsService Settings, IFinalizedPassdownRepository History,
        IFinalizedPassdownVersionRepository Versions, ISyncConflictRepository Conflicts, ISyncEntityStateRepository States)
    {
        public PersonalSyncService Sync { get; set; } = null!;
    }

    private Computer Start(int number, bool endsBeforeCommit = false)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, $"computer{number}.db");
        var db = new SqliteConnectionFactory(path);
        new MigrationRunner(db, AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        var config = new FileSyncConfigurationStore(Path.Combine(_root, $"settings{number}.json"));
        if (config.LoadAsync().Result.SyncRootPath is null)
        {
            config.SaveAsync(new SyncConfiguration(true, Folder("shared"))).Wait();
        }

        var ids = new FixedDeviceId(DeviceId(number));
        var settings = new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), ids, new FakeClock(Now));
        var versions = new SqliteFinalizedPassdownVersionRepository(db);
        var computer = new Computer(
            number, path, db, config, ids, settings, new SqliteFinalizedPassdownRepository(db), versions, new SqliteSyncConflictRepository(db), new SqliteSyncEntityStateRepository(db));
        computer.Sync = Service(computer, endsBeforeCommit ? new EndsAfterKeeping(versions) : versions, new SqliteUnitOfWorkFactory(db));
        return computer;
    }

    private static PersonalSyncService Service(Computer c, IFinalizedPassdownVersionRepository versions, IUnitOfWorkFactory? unitOfWork) => new(
        c.Settings, c.Config, c.Ids, new SqliteAssociateDraftRepository(c.Factory), new SqliteOperationalNoteRepository(c.Factory), c.History, c.States, c.Conflicts, new FakeClock(Now),
        new SqliteMonthlyErtRepository(c.Factory), new SqliteErtDateOverrideRepository(c.Factory), unitOfWork, finalizedVersionRepository: versions);

    internal static IReadOnlyList<IMigration> AllMigrations() =>
        typeof(IMigration).Assembly.GetTypes().Where(type => !type.IsAbstract && typeof(IMigration).IsAssignableFrom(type))
            .Select(type => (IMigration)Activator.CreateInstance(type)!).OrderBy(migration => migration.Version).ToList();

    private static Guid DeviceId(int number) => Guid.Parse($"aaaaaaaa-0000-4000-8000-00000000000{number}");

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string PdfPath(string folder, FinalizedPassdown record) => SyncPathService.GetHistoryPdfFilePath(Folder(folder), record.PassdownDate, record.Id);

    /// <summary>A as 0 with its record sent, B as 1 with its own; B has taken in A's.</summary>
    private async Task<Computer> TwoAsync(FinalizedPassdown fromA, FinalizedPassdown fromB)
    {
        var (a, b) = (Start(0), Start(1));
        await a.History.AddAsync(fromA);
        await b.History.AddAsync(fromB);
        await PassAsync(a);
        await PassAsync(b);
        return b;
    }

    /// <summary>Puts the pair into the folder as the given computer would, over whatever is there.</summary>
    private void Publish(string folder, FinalizedPassdown record, Guid device)
    {
        var envelope = new SyncEnvelope
        {
            SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
            EntityType = SyncEntityType.FinalizedPassdown,
            EntityId = SyncEntityIdentity.ForFinalizedPassdown(record.Id),
            DeviceId = device,
            Revision = 1,
            ModifiedUtc = record.FinalizedAtUtc,
            IsDeleted = false,
            PayloadSchemaVersion = FinalizedPassdownSyncPayload.CurrentSchemaVersion,
            Payload = JsonSerializer.SerializeToElement(FinalizedPassdownSyncPayload.FromDomain(record), FinalizedPassdownSyncPayloadSerializer.Options),
            ContentHash = record.ContentHash,
        };
        SyncManifestService.WriteIdentityAsync(Folder(folder), Guid.NewGuid(), Now).Wait(); // the other computer's first sync did; one that is there stays
        Directory.CreateDirectory(SyncPathService.GetHistoryDirectoryPath(Folder(folder)));
        File.WriteAllBytes(PdfPath(folder, record), record.PdfBytes!);
        File.WriteAllText(SyncPathService.GetHistoryJsonFilePath(Folder(folder), record.PassdownDate, record.Id), SyncEnvelopeSerializer.Serialize(envelope));
    }

    private static async Task<PersonalSyncResult> PassAsync(Computer computer)
    {
        var result = await computer.Sync.RunAsync();
        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
        return result;
    }

    private static async Task<FinalizedVersion> SingleVersionAsync(Computer computer) =>
        (await computer.Versions.GetAsync(Assert.Single(await computer.Versions.ListAsync()).VersionId))!;

    private static async Task<FinalizedVersion> AssertKeptAsync(Computer computer, FinalizedPassdown expected, int from)
    {
        var summary = Assert.Single(await computer.Versions.ListAsync(), version => version.Identity == Identity(expected));
        Assert.Equal((FinalizedVersionPdfState.Kept, DeviceId(from), false), (summary.PdfState, summary.PublishedByDeviceId, summary.IsPrimaryRecord));
        var version = (await computer.Versions.GetAsync(summary.VersionId))!;
        Assert.Equal(expected.PdfBytes, version.PdfBytes);
        Assert.Equal(expected.SnapshotJson, Text(version));
        return version;
    }

    private static async Task AssertPrimaryAsync(Computer computer, FinalizedPassdown expected)
    {
        var stored = (await computer.History.GetByDateAsync(expected.PassdownDate))!;
        Assert.Equal(expected.PdfBytes, stored.PdfBytes);
        Assert.Equal(expected with { PdfBytes = null }, stored with { PdfBytes = null });
    }

    private static async Task AssertConflictAsync(Computer computer, FinalizedPassdown expected)
    {
        var conflict = Assert.Single(await computer.Conflicts.ListAsync());
        Assert.Equal((SyncEntityIdentity.ForFinalizedPassdown(expected.Id), expected.ContentHash), (conflict.EntityId, conflict.RemoteContentHash));
        Assert.Equal(SyncConflictState.Conflicting, (await computer.States.GetAsync(SyncEntityType.FinalizedPassdown, conflict.EntityId))!.ConflictState);
    }

    private static string Text(FinalizedVersion version) => FinalizedPassdownSyncPayloadSerializer.Deserialize(version.PayloadJson).SnapshotJson;

    private static string? Feature(Computer computer, long versionId) =>
        FinalizedPassdownSnapshotSerializer.Deserialize(Text(computer.Versions.GetAsync(versionId).Result!)).DailyFeature.Text;

    private static FinalizedVersionIdentity Identity(FinalizedPassdown record) => FinalizedPassdownSyncPayload.FromDomain(record).ToIdentity();

    private static FinalizedVersionToKeep ToKeep(FinalizedPassdown record, FinalizedVersionPdfState state, byte[]? pdf) => new(
        Identity(record), FinalizedPassdownSyncPayload.CurrentSchemaVersion, FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(record)), DeviceId(0), Now, state, pdf);

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static FinalizedPassdown Finalized(string text, Guid? id = null, int day = 0)
    {
        var date = Date.AddDays(day);
        var json = FinalizedPassdownSnapshotSerializer.Serialize(new FinalizedPassdownSnapshot(
            FinalizedPassdownSnapshot.CurrentSchemaVersion, date, "Synthetic day",
            new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "Open 10am - 9pm", null, null, null, null, null),
            new FinalizedAttendanceSnapshot(12000, 500), new FinalizedEarlyRideTimeSnapshot(false, null, []),
            new FinalizedDailyFeatureSnapshot("Feature", text), [], [], false, "synthetic"));
        var pdf = Encoding.ASCII.GetBytes($"%PDF-1.4 synthetic {text}");
        return new FinalizedPassdown(
            id ?? Guid.NewGuid(), date, Now, FinalizedPassdownSnapshot.CurrentSchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json),
            FinalizationOrigin.Scheduled, pdf, Sha(pdf), pdf.LongLength);
    }

    private static void Sql(Computer computer, string sql)
    {
        using var connection = computer.Factory.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>Stops the pass after the version is written and before the transaction ends.</summary>
    private sealed class EndsAfterKeeping(IFinalizedPassdownVersionRepository inner) : IFinalizedPassdownVersionRepository
    {
        public Task<IReadOnlyList<FinalizedVersionSummary>> ListAsync(CancellationToken cancellationToken = default) => inner.ListAsync(cancellationToken);

        public Task<FinalizedVersion?> GetAsync(long versionId, CancellationToken cancellationToken = default) => inner.GetAsync(versionId, cancellationToken);

        public async Task KeepAsync(FinalizedVersionToKeep version, IUnitOfWork? unitOfWork = null, CancellationToken cancellationToken = default)
        {
            Assert.NotNull(unitOfWork);
            await inner.KeepAsync(version, unitOfWork, cancellationToken);
            throw new OperationCanceledException("synthetic end");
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
