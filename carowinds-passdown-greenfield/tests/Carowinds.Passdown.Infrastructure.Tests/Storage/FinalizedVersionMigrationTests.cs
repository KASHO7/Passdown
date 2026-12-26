using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.PersonalSync;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.Storage;

/// <summary>
/// The upgrade of an RC.17 database (schema 18) to 19: a checked backup first, every existing row unchanged, waiting finalized texts copied, and
/// after any failure either the old or the new database, never something between. Synthetic profiles in temporary folders only.
/// </summary>
public sealed class FinalizedVersionMigrationTests : IDisposable
{
    private static readonly Guid Other = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "carowinds-schema19", Guid.NewGuid().ToString("N"));

    private static readonly IReadOnlyList<IMigration> New = FinalizedVersionPreservationTests.AllMigrations();
    private static readonly IReadOnlyList<IMigration> Rc17 = New.Where(migration => migration.Version <= 18).ToList();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_profile, recursive: true);
    }

    private string Database => Path.Combine(_profile, "carowinds-passdown.db");

    private static MigrationRunner Runner(string database, IReadOnlyList<IMigration> migrations, SqliteDatabaseBackup? backup = null) =>
        new(new SqliteConnectionFactory(database), migrations, NullLogger<MigrationRunner>.Instance, backup);

    private string[] Backups()
    {
        var folder = Path.Combine(_profile, SqliteDatabaseBackup.BackupDirectoryName);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*18-to-19*") : [];
    }

    /// <summary>The older profile with its drafts, notes and History PDF, plus finalized versions waiting in every shape RC.17 can leave.</summary>
    private (string Before, FinalizedPassdown Waiting, FinalizedPassdown Forgotten) CreateRc17Profile()
    {
        var factory = Rc8ProfileBuilder.Create(_profile);
        Assert.Equal(18, Runner(Database, Rc17).Run());
        var (waiting, forgotten, damaged, foreign) = (Finalized("waiting"), Finalized("computer forgotten"), Finalized("damaged"), Finalized("foreign"));
        var conflicts = new SqliteSyncConflictRepository(factory);
        void Add(string entityId, Guid device, string? payload, string? hash, SyncEntityType type = SyncEntityType.FinalizedPassdown, bool deleted = false) => conflicts.UpsertAsync(new SyncConflictRecord(
            type, entityId, device, 1, DateTimeOffset.UnixEpoch, deleted, 1, payload, hash, DateTimeOffset.UnixEpoch.AddDays(1), Other, 7, DateTimeOffset.UnixEpoch)).Wait();
        static string Id(FinalizedPassdown record) => SyncEntityIdentity.ForFinalizedPassdown(record.Id);
        Add(Id(waiting), Other, Json(waiting), waiting.ContentHash);
        Add(Id(forgotten), Guid.Empty, Json(forgotten), forgotten.ContentHash);
        Add(Id(damaged), Other, Json(damaged).Replace("damaged", "changed", StringComparison.Ordinal), damaged.ContentHash);
        Add(SyncEntityIdentity.ForFinalizedPassdown(Guid.NewGuid()), Other, Json(foreign), foreign.ContentHash); // another id than its text
        Add(SyncEntityIdentity.ForFinalizedPassdown(Guid.NewGuid()), Other, "{ cut off", "x");
        Add(SyncEntityIdentity.ForFinalizedPassdown(Guid.NewGuid()), Other, "null", "x");
        Add(SyncEntityIdentity.ForFinalizedPassdown(Guid.NewGuid()), Other, null, null);
        Add("2026-09-09", Other, """{"draft":"synthetic"}""", "y", SyncEntityType.AssociateDraft);
        SqliteConnection.ClearAllPools();
        return (Rc8ProfileBuilder.Dump(Database), waiting, forgotten);
    }

    private static FinalizedPassdown Finalized(string text) => FinalizedVersionPreservationTests.Finalized(text);

    private static string Json(FinalizedPassdown record) => FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(record));

    private void AssertStillAt18(string before)
    {
        SqliteConnection.ClearAllPools();
        Assert.Equal(18, Rc8ProfileBuilder.SchemaVersion(Database));
        Assert.Equal(before, Rc8ProfileBuilder.Dump(Database));
    }

    [Fact]
    public async Task TheUpgrade_BacksUpFirst_ChangesNoExistingRow_AndCopiesTheUsableTexts()
    {
        var (before, waiting, forgotten) = CreateRc17Profile();
        Assert.Contains(Convert.ToHexString(Rc8ProfileBuilder.HistoryPdf), before, StringComparison.Ordinal);
        Assert.Equal(19, Runner(Database, New).Run());

        var backup = Assert.Single(Backups());
        Assert.Equal(before, Rc8ProfileBuilder.Dump(backup));
        Assert.Equal(
            Rc8ProfileBuilder.Dump(backup, "schema_version"),
            Rc8ProfileBuilder.Dump(Database, "schema_version", "finalized_passdown_versions"));

        var store = new SqliteFinalizedPassdownVersionRepository(new SqliteConnectionFactory(Database));
        var versions = await store.ListAsync();
        Assert.Equal(2, versions.Count);
        foreach (var (record, computer) in new[] { (waiting, (Guid?)Other), (forgotten, null) })
        {
            var version = Assert.Single(versions, item => item.Identity.RecordId == record.Id);
            Assert.Equal(
                new FinalizedVersionSummary(version.VersionId, FinalizedPassdownSyncPayload.FromDomain(record).ToIdentity(), FinalizedVersionPdfState.Missing, computer, DateTimeOffset.UnixEpoch.AddDays(1), false),
                version);
            var full = (await store.GetAsync(version.VersionId))!;
            Assert.Null(full.PdfBytes); // none is made up
            Assert.Equal((Json(record), 1), (full.PayloadJson, full.PayloadSchemaVersion));
        }

        // A second start does nothing, and makes no further backup.
        var upgraded = Rc8ProfileBuilder.Dump(Database);
        Assert.Equal(19, Runner(Database, New).Run());
        Assert.Equal(upgraded, Rc8ProfileBuilder.Dump(Database));
        Assert.Single(Backups());
    }

    [Fact]
    public void Rc17_RefusesTheUpgradedDatabase_AndOpensTheRestoredBackup()
    {
        var (before, _, _) = CreateRc17Profile();
        Runner(Database, New).Run();
        var refused = Assert.Throws<UnsupportedSchemaVersionException>(() => Runner(Database, Rc17).Run());
        Assert.Equal((19, 18), (refused.DatabaseVersion, refused.HighestKnownVersion));

        SqliteConnection.ClearAllPools();
        File.Copy(Assert.Single(Backups()), Database, overwrite: true);
        Assert.Equal(18, Runner(Database, Rc17).Run());
        AssertStillAt18(before);
        Assert.Equal(19, Runner(Database, New).Run()); // and it can be upgraded again
    }

    [Theory]
    [InlineData("no space")]
    [InlineData("folder unusable")]
    public void WithoutABackup_ThereIsNoUpgrade(string reason)
    {
        var (before, _, _) = CreateRc17Profile();
        var folder = Path.Combine(_profile, SqliteDatabaseBackup.BackupDirectoryName);
        if (reason == "folder unusable")
        {
            Directory.Delete(folder, recursive: true); // the test's own backups of the older steps
            File.WriteAllText(folder, "a file where the folder should be");
        }

        var error = Assert.Throws<PreMigrationBackupException>(() => Runner(Database, New, reason == "no space" ? new SqliteDatabaseBackup(_ => 1024) : null).Run());
        Assert.Equal((18, 19), (error.FromVersion, error.ToVersion));
        AssertStillAt18(before);
    }

    [Theory]
    [InlineData("error at the end")]
    [InlineData("disk full")]
    public void AFailedUpgrade_LeavesTheOldDatabase_AndALaterStartSucceeds(string failure)
    {
        var (before, _, _) = CreateRc17Profile();
        var broken = new Around(
            connection => { if (failure == "disk full") { Execute(connection, "PRAGMA max_page_count = 1;"); } }, // SQLite takes it as: not one page more
            _ => { if (failure != "disk full") { throw new InvalidOperationException("synthetic"); } });
        var error = Assert.ThrowsAny<Exception>(() => Runner(Database, [.. Rc17, broken]).Run());
        Assert.Equal(failure == "disk full", error is SqliteException { SqliteErrorCode: 13 });
        AssertStillAt18(before);
        Assert.Equal(19, Runner(Database, New).Run());
    }

    /// <summary>The files as a power loss would leave them in the middle of the upgrade.</summary>
    [Fact]
    public void AnEndInTheMiddle_LeavesTheOldDatabase()
    {
        var (before, _, _) = CreateRc17Profile();
        var copy = Path.Combine(_profile, "after-the-end", "carowinds-passdown.db");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        var journal = false;
        Runner(Database, [.. Rc17, new Around(connection => Execute(connection, "PRAGMA cache_size = 1; PRAGMA cache_spill = 1;"), _ =>
        {
            CopyShared(Database, copy);
            journal = File.Exists(Database + "-journal");
            if (journal)
            {
                CopyShared(Database + "-journal", copy + "-journal");
            }
        })]).Run();
        Assert.True(journal); // otherwise this proves nothing
        var unfinished = Assert.Throws<SqliteException>(() => Rc8ProfileBuilder.Dump(copy)); // read-only can't undo the half-done step ...
        Assert.Equal(8, unfinished.SqliteErrorCode);
        using (var connection = new SqliteConnectionFactory(copy).OpenConnection())
        {
            Execute(connection, "SELECT count(*) FROM finalized_passdowns;"); // ... any normal start does
        }

        Assert.Equal(before, Rc8ProfileBuilder.Dump(copy));
        Assert.Equal(18, Rc8ProfileBuilder.SchemaVersion(copy));
        Assert.Equal(19, Runner(copy, New).Run());
    }

    private static void CopyShared(string from, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            // .NET takes a lock of its own on a file it reads, which the database's lock refuses.
            using var process = System.Diagnostics.Process.Start("/bin/cp", [from, to]);
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            return;
        }

        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = File.Create(to);
        source.CopyTo(target);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>The real upgrade step with something before and after it, inside the same transaction.</summary>
    private sealed class Around(Action<SqliteConnection> before, Action<SqliteConnection> after) : IMigration
    {
        private readonly Migration0019CreateFinalizedPassdownVersionsTable _real = new();

        public int Version => _real.Version;

        public string Description => _real.Description;

        public void Apply(SqliteConnection connection)
        {
            before(connection);
            _real.Apply(connection);
            after(connection);
        }
    }
}
