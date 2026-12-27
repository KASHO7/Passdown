using System.Reflection;
using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using static Carowinds.Passdown.Infrastructure.Tests.PersonalSync.FinalizedVersionReviewTests;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>Finalized records this computer sent, after its database was lost or replaced by an older copy. Number, settings and folder stay.</summary>
public sealed partial class HistoryFolderCheckTests
{
    [Fact]
    public async Task AfterALostDatabase_RecordsComeBackWithTheirPdfs_AndNothingIsSentAgain()
    {
        var pc = await SentAsync(days: 3);
        var sent = await AllAsync(pc);
        var files = Files(pc.Folder);
        var again = WithoutDatabase(pc);

        var first = await again.Sync.RunAsync();
        Assert.Equal((3, 0, 0), (first.HistoryImportedCount, first.ExportedCount, first.ConflictCount));
        Assert.Equal(sent, await AllAsync(again));

        var second = await again.Sync.RunAsync();
        Assert.Equal((0, 0, 3), (second.HistoryImportedCount, second.ExportedCount, second.HistoryUnchangedCount));
        Assert.Equal((sent.Count, 0), ((await again.Records.ListAsync()).Count, (await again.Versions.ListAsync()).Count));
        Assert.DoesNotContain(Files(pc.Folder).Except(files), entry => !entry.EndsWith("|folder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AfterAnOlderCopyOfTheDatabase_OnlyTheLaterRecordsComeBack()
    {
        var pc = await SentAsync(days: 2);
        var copy = Path.Combine(_root, "older.db");
        Execute(pc.Database, $"VACUUM INTO '{copy}';");
        await pc.Records.AddAsync(Record(Text(2), 2));
        await SyncAsync(pc);
        var sent = await AllAsync(pc);

        var again = WithoutDatabase(pc, copy);
        var result = await again.Sync.RunAsync();

        Assert.Equal((1, 0, 0), (result.HistoryImportedCount, result.ExportedCount, result.ConflictCount));
        Assert.Equal(sent, await AllAsync(again));
    }

    [Fact]
    public async Task TheDateIsTakenMeanwhile_BothAreKept_AndTheRecordInHistoryStays()
    {
        var pc = await SentAsync(days: 1);
        var original = (await AllAsync(pc))[0];
        var again = WithoutDatabase(pc);
        var recreated = Record(Text() with { OperationalNotes = ["finalized again"] });
        await again.Records.AddAsync(recreated);

        await SyncAsync(again);
        await SyncAsync(again);

        Assert.Equal(recreated.Id, Assert.Single(await AllAsync(again)).Id);
        var kept = Assert.Single(await again.Versions.ListAsync());
        Assert.Equal((original.Id, FinalizedVersionPdfState.Kept, (Guid?)A), (kept.Identity.RecordId, kept.PdfState, kept.PublishedByDeviceId));
        Assert.True(Assert.Single((await new FinalizedVersionReviewService(again.Versions, again.Versions, again.Clock, new FixedDeviceId(A)).GetOverviewAsync()).Versions) is { IsFromThisComputer: true, IsToReview: true });
        Assert.Equal(4, Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder)).Length); // both pairs
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheRightPdf_TheTextIsKept_AndTheRecordFollowsWhenThePdfIsThere(bool isMissing)
    {
        var pc = await SentAsync(days: 1);
        var sent = await AllAsync(pc);
        var pdf = Pdf(pc, 0);
        var right = File.ReadAllBytes(pdf);
        if (isMissing)
        {
            File.Delete(pdf);
        }
        else
        {
            File.WriteAllBytes(pdf, "%PDF-1.4 something else"u8.ToArray());
        }

        var again = WithoutDatabase(pc);
        await SyncAsync(again);
        await SyncAsync(again);
        Assert.Empty(await again.Records.ListAsync());
        Assert.Equal(isMissing ? FinalizedVersionPdfState.Missing : FinalizedVersionPdfState.Unverified, Assert.Single(await again.Versions.ListAsync()).PdfState);

        File.WriteAllBytes(pdf, right);
        await SyncAsync(again);
        Assert.Equal(sent, await AllAsync(again));
    }

    [Fact]
    public async Task ADamagedRecord_IsNotTakenBack_AndTheOthersAre()
    {
        var pc = await SentAsync(days: 2);
        File.WriteAllText(Json(pc, 0), File.ReadAllText(Json(pc, 0)).Replace("Synthetic note", "Changed by hand", StringComparison.Ordinal));
        var again = WithoutDatabase(pc);

        var result = await again.Sync.RunAsync();

        Assert.Equal((1, 1), (result.HistoryImportedCount, result.MalformedCount));
        Assert.Equal(Day.AddDays(1), Assert.Single(await again.Records.ListAsync()).PassdownDate);
    }

    // ----- Automatic finalization meanwhile -----

    [Theory]
    [InlineData("lost")]
    [InlineData("older copy")]
    public async Task UntilTheFirstSync_DatesOfThatTimeAreNotFinalizedAgain_AndLaterOnesAre(string what)
    {
        var pc = await SentAsync(days: 1);
        var copy = Path.Combine(_root, "older.db");
        Execute(pc.Database, $"VACUUM INTO '{copy}';");
        await pc.Records.AddAsync(Record(Text(1), 1));
        Pass(pc, TimeSpan.FromDays(1));
        await SyncAsync(pc); // September 11, 8:00 AM in the park: the last sync of the lost database
        var sent = await AllAsync(pc);
        var again = WithoutDatabase(pc, what == "lost" ? null : copy);
        Pass(again, TimeSpan.FromDays(1));
        await DraftsAsync(again, 0, 1, 2);
        Directory.Move(again.Folder, again.Folder + "-away"); // no sync is possible, for however long

        Assert.Equal([Day.AddDays(2)], await FinalizeAsync(again));
        Pass(again, TimeSpan.FromDays(30));
        Assert.Empty(await FinalizeAsync(again));

        Directory.Move(again.Folder + "-away", again.Folder);
        await SyncAsync(again);
        Assert.Empty(await FinalizeAsync(again));
        Assert.Equal(sent, (await AllAsync(again))[..2]); // the originals
        Assert.Empty(await again.Versions.ListAsync());
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("no pdf")]
    [InlineData("gone, but seen by an earlier check")]
    public async Task ARecordThatCannotBeTakenBack_KeepsOnlyItsOwnDateOpen_AndIsNamed(string what)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var (json, right) = (Json(pc, 0), File.ReadAllBytes(Json(pc, 0)));
        var (pdf, rightPdf) = (Pdf(pc, 0), File.ReadAllBytes(Pdf(pc, 0)));
        if (what == "damaged")
        {
            File.WriteAllText(json, "{");
        }
        else
        {
            File.Delete(pdf);
            if (what != "no pdf")
            {
                File.Delete(json);
            }
        }

        var again = WithoutDatabase(pc);
        await DraftsAsync(again, 0, 1);
        await SyncAsync(again);
        await SyncAsync(again);

        Assert.Empty(await FinalizeAsync(again));
        var report = await CheckAsync(again, changesTheFolder: false);
        Assert.Equal((1, Day), (report.RecoveredCount, Assert.Single(report.DatesHeld)));

        File.WriteAllBytes(json, right);
        File.WriteAllBytes(pdf, rightPdf);
        await SyncAsync(again);
        Assert.Equal(2, (await again.Records.ListAsync()).Count);
        report = await LaterAsync(again);
        Assert.Equal((2, 0), (report.RecoveredCount, report.DatesHeld.Count));
    }

    [Fact]
    public async Task WithoutALoss_NothingWaits()
    {
        var pc = await SentAsync(days: 1);
        Pass(pc, TimeSpan.FromDays(5));
        await DraftsAsync(pc, 1, 2);
        Directory.Move(pc.Folder, pc.Folder + "-away");
        Assert.Equal(2, (await FinalizeAsync(pc)).Count);
        Directory.Move(pc.Folder + "-away", pc.Folder);
    }

    /// <summary>A change of the folder clears what the sync had noted. Interrupted right after that, it must not look like a loss.</summary>
    [Fact]
    public async Task AnInterruptedChangeOfTheFolder_IsNoLoss()
    {
        var pc = await SentAsync(days: 1);
        await DraftsAsync(pc, 1);
        Pass(pc, TimeSpan.FromDays(1));
        Execute(pc.Database, "CREATE TRIGGER interrupted BEFORE INSERT ON sync_entity_state WHEN NEW.entity_type = 'AssociateDraft' BEGIN SELECT RAISE(ABORT, 'interrupted'); END;");
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        await pc.Config.UpdateAsync(settings => settings with { SyncRootPath = other, LastKnownSyncRootPath = SyncConfiguration.AnotherFolder });

        await Assert.ThrowsAsync<SqliteException>(() => pc.Sync.RunAsync());
        Assert.Equal(other, (await pc.Config.LoadAsync()).LastKnownSyncRootPath);

        Assert.Equal([Day.AddDays(1)], await FinalizeAsync(pc));
        Assert.Null((await pc.Config.LoadAsync()).RecoverUntilUtc);
    }

    /// <summary>
    /// The finalization reads the database in the middle of a folder change and the settings only after that sync has ended. It may take that for a
    /// loss, but a draft deleted under the other folder, whose file wasn't there in that sync, still doesn't return without a question.
    /// </summary>
    [Fact]
    public async Task AFolderChangeTakenForALossByTheFinalization_BringsNothingDeletedBack()
    {
        var pc = await SentAsync(days: 1);
        var (first, deleted) = (pc.Folder, Day.AddDays(1));
        await UseAnotherFolderAsync(pc, deleted, isDeletedThere: true);
        var file = SyncPathService.GetDraftFilePath(first, deleted);
        File.Move(file, file + ".away");
        Execute(pc.Database, "CREATE TRIGGER interrupted BEFORE INSERT ON sync_entity_state WHEN NEW.entity_type = 'FinalizedPassdown' BEGIN SELECT RAISE(ABORT, 'interrupted'); END;");
        await ChooseAsync(pc, first);
        await Assert.ThrowsAnyAsync<Exception>(() => pc.Sync.RunAsync());
        Execute(pc.Database, "DROP TRIGGER interrupted;"); // the middle of the change: what was noted is cleared, and nothing is noted yet

        var settings = At<ISyncConfigurationStore>.Wrap(pc.Config);
        var syncs = 0;
        ((At<ISyncConfigurationStore>)(object)settings).Before = method =>
        {
            if (method == nameof(ISyncConfigurationStore.LoadAsync) && syncs++ == 0)
            {
                Assert.Equal(PersonalSyncOutcome.Completed, Task.Run(() => pc.Sync.RunAsync()).GetAwaiter().GetResult().Outcome);
            }
        };
        await FinalizeAsync(pc, settings);
        Assert.NotNull((await pc.Config.LoadAsync()).RecoverUntilUtc); // the mistake did happen

        File.Move(file + ".away", file);
        Assert.Equal(1, (await pc.Sync.RunAsync()).ConflictCount);
        Assert.Null(await DraftAsync(pc, deleted));
        Assert.Null((await pc.Config.LoadAsync()).RecoverUntilUtc);
    }

    /// <summary>A real loss that the finalization notices before the sync does: the new database deleted nothing, so drafts return by themselves.</summary>
    [Fact]
    public async Task ALossNoticedByTheFinalization_LetsTheSyncTakeDraftsBackUnasked()
    {
        var pc = await SentAsync(days: 1);
        var (first, sent) = (pc.Folder, Day.AddDays(1));
        await UseAnotherFolderAsync(pc, sent, isDeletedThere: false);
        await ChooseAsync(pc, first);
        await SyncAsync(pc);
        Assert.True((await pc.Config.LoadAsync()).OwnFilesMayBeDeleted);

        var again = WithoutDatabase(pc);
        await DraftsAsync(again, 0);
        Assert.Empty(await FinalizeAsync(again));
        Assert.NotNull((await again.Config.LoadAsync()).RecoverUntilUtc);

        await again.Sync.RunAsync();
        Assert.NotNull(await DraftAsync(again, sent));
        Assert.False((await again.Config.LoadAsync()).OwnFilesMayBeDeleted);
        Assert.Single(await again.Records.ListAsync());
    }

    private async Task UseAnotherFolderAsync(Computer pc, DateOnly draft, bool isDeletedThere)
    {
        await DraftsAsync(pc, 0, draft.DayNumber - Day.DayNumber);
        await SyncAsync(pc);
        await ChooseAsync(pc, Directory.CreateDirectory(Path.Combine(_root, "other")).FullName);
        await SyncAsync(pc);
        if (isDeletedThere)
        {
            await new SqliteAssociateDraftRepository(new SqliteConnectionFactory(pc.Database)).DeleteAsync(draft);
        }
    }

    private static Task ChooseAsync(Computer pc, string folder) =>
        pc.Config.UpdateAsync(settings => settings with { SyncRootPath = folder, LastKnownSyncRootPath = SyncConfiguration.AnotherFolder });

    private static Task<AssociateDraft?> DraftAsync(Computer pc, DateOnly date) =>
        new SqliteAssociateDraftRepository(new SqliteConnectionFactory(pc.Database)).GetAsync(date);

    /// <summary>Settings of RC.17 don't say when the sync last noted a record. A database that knows of none waits for one sync, not longer.</summary>
    [Fact]
    public async Task WithSettingsOfRc17_AnEmptyDatabaseWaitsForOneSync()
    {
        var pc = await SentAsync(days: 1);
        await pc.Config.UpdateAsync(settings => settings with { NewestHistoryStateUtc = null });
        var again = WithoutDatabase(pc);
        Pass(again, TimeSpan.FromDays(1));
        await DraftsAsync(again, 0, 1);
        Assert.Empty(await FinalizeAsync(again));

        await SyncAsync(again);
        Assert.Equal([Day.AddDays(1)], await FinalizeAsync(again));
    }

    [Fact]
    public async Task WithSyncSwitchedOff_NothingWaits()
    {
        var pc = await SentAsync(days: 1);
        var again = WithoutDatabase(pc);
        await DraftsAsync(again, 0);
        Assert.Empty(await FinalizeAsync(again));
        await again.Config.UpdateAsync(settings => settings with { PersonalSyncEnabled = false });
        Assert.Equal([Day], await FinalizeAsync(again));
    }

    private static async Task DraftsAsync(Computer pc, params int[] days)
    {
        foreach (var day in days)
        {
            await new SqliteAssociateDraftRepository(new SqliteConnectionFactory(pc.Database)).SaveAsync(new AssociateDraft(
                Day.AddDays(day), AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(AssociateDraftPayload.CreateDefault()), pc.Clock.UtcNow));
        }
    }

    /// <summary>The real rules with the real database; only the text and PDF of a record are made up.</summary>
    private static async Task<List<DateOnly>> FinalizeAsync(Computer pc, ISyncConfigurationStore? settings = null)
    {
        var db = new SqliteConnectionFactory(pc.Database);
        var summary = await new ScheduledPassdownFinalizer(
            new SqliteAssociateDraftRepository(db), DispatchProxy.Create<IAssociatePassdownService, NoWorkspaces>(), pc.Records, new MadeUpRecords(pc.Records), pc.Clock,
            NullLogger<ScheduledPassdownFinalizer>.Instance, settings ?? pc.Config, new SqliteSyncEntityStateRepository(db)).FinalizeEligibleAsync();
        return [.. summary.Finalized.Select(entry => entry.PassdownDate)];
    }

    private Computer WithoutDatabase(Computer pc, string? database = null)
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_root, Path.GetFileName(pc.Database) + "*"))
        {
            File.Move(file, Path.Combine(_root, $"lost-{Guid.NewGuid():N}"));
        }

        if (database is not null)
        {
            File.Move(database, pc.Database);
        }

        return Restart(pc);
    }

    private static async Task<List<(Guid Id, DateOnly Date, string Content, string? Pdf, DateTimeOffset At)>> AllAsync(Computer pc)
    {
        var all = new List<(Guid, DateOnly, string, string?, DateTimeOffset)>();
        foreach (var record in await pc.Records.ListForSyncAsync())
        {
            var full = (await pc.Records.GetByIdAsync(record.Id))!;
            all.Add((full.Id, full.PassdownDate, full.ContentHash, Convert.ToHexString(full.PdfBytes ?? []), full.FinalizedAtUtc));
        }

        return [.. all.OrderBy(record => record.Item2)];
    }

    private static void Execute(string database, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>Finalizing needs a workspace only to make the text, which is made up here.</summary>
public class NoWorkspaces : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Task.FromResult<AssociateWorkspace>(null!);
}

internal sealed class MadeUpRecords(IFinalizedPassdownRepository records) : IFinalizedPassdownFinalizationService
{
    public async Task<FinalizationResult> FinalizeAsync(
        DateOnly passdownDate, AssociateWorkspace workspace, FinalizationOrigin origin, DateTimeOffset finalizedAt, CancellationToken cancellationToken = default)
    {
        var record = Record(Text(passdownDate.DayNumber - new DateOnly(2026, 9, 9).DayNumber), passdownDate.DayNumber - new DateOnly(2026, 9, 9).DayNumber);
        await records.AddAsync(record, cancellationToken);
        return new FinalizationResult(FinalizationOutcome.Created, record);
    }
}
