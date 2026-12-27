using System.Security.Cryptography;
using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// A sync folder whose manifest.json is missing, damaged or another one must not be taken for a new folder (AGENT_BUILD_SPEC §16.4).
/// Simulated computers with real databases, settings files and local folders; everything made up.
/// </summary>
public sealed partial class SyncFolderIdentityTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 9, 9);
    private static readonly Guid Note = Guid.Parse("11111111-0000-4000-8000-000000000001");
    private const string WithoutIdentity = """{"SyncSchemaVersion":1,"Product":"Carowinds Passdown Personal Sync","CreatedUtc":"2026-09-10T12:00:00+00:00"}""";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-folder-identity-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ----- The confirmed ways to lose data -----

    [Fact]
    public async Task ManifestMissing_AnotherPdfBesideTheOwnRecord_IsNotReplaced()
    {
        var a = Start(1);
        var record = FinalizedVersionReviewTests.Record(FinalizedVersionReviewTests.Text());
        await a.History.AddAsync(record);
        await a.Sync.RunAsync();
        var pdf = SyncPathService.GetHistoryPdfFilePath(a.Folder, record.PassdownDate, record.Id);
        File.WriteAllText(pdf, "%PDF-1.4 something nobody else has");
        TakeManifest(a);

        await a.Sync.RunAsync();
        await a.Sync.RunAsync();

        Assert.Equal("%PDF-1.4 something nobody else has", File.ReadAllText(pdf));
    }

    /// <summary>Also when everything is compared anew: a folder with another identity that already holds the record.</summary>
    [Fact]
    public async Task AnotherFolderHoldsTheRecordWithAnotherPdf_ItIsNotReplaced_AndTheRecordIsHeldBack()
    {
        var a = Start(1);
        var record = FinalizedVersionReviewTests.Record(FinalizedVersionReviewTests.Text());
        await a.History.AddAsync(record);
        await a.Sync.RunAsync();
        var other = Folder("other");
        CopyFolder(a.Folder, other);
        WriteManifest(other, Guid.NewGuid());
        var pdf = SyncPathService.GetHistoryPdfFilePath(other, record.PassdownDate, record.Id);
        File.WriteAllText(pdf, "%PDF-1.4 something nobody else has");
        await a.Settings.SetSyncRootAsync(other);

        var result = await a.Sync.RunAsync();

        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
        Assert.Equal("%PDF-1.4 something nobody else has", File.ReadAllText(pdf));
        Assert.Equal(1, result.HeldBackCount);

        File.Delete(pdf); // a missing one is still completed
        Assert.Equal(0, (await a.Sync.RunAsync()).HeldBackCount);
        Assert.Equal(record.PdfBytes, File.ReadAllBytes(pdf));
    }

    [Fact]
    public async Task ManifestMissing_ADeletionNotSentYet_IsKeptAndSentAfterwards_AndTheNoteStaysDeleted()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await NoteAsync(a);
        await a.Sync.RunAsync();
        await b.Sync.RunAsync();
        await b.Notes.DeleteAsync(Note);
        await ChangedAsync(b, SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(Note));
        var manifest = TakeManifest(b);

        await b.Sync.RunAsync();
        Assert.Null(await b.Notes.GetByIdAsync(Note)); // it came back before the correction
        File.WriteAllText(Manifest(b), manifest);
        await b.Sync.RunAsync();
        await a.Sync.RunAsync();

        Assert.Null(await b.Notes.GetByIdAsync(Note));
        Assert.Null(await a.Notes.GetByIdAsync(Note));
    }

    [Fact]
    public async Task ManifestMissingAndBackAgain_NothingIsSentAgain()
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        await a.Sync.RunAsync();
        var manifest = TakeManifest(a);
        var before = Files(a.Folder);

        await a.Sync.RunAsync();
        Assert.Equal(before, Files(a.Folder));
        File.WriteAllText(Manifest(a), manifest);
        before = Files(a.Folder);
        var result = await a.Sync.RunAsync();

        Assert.Equal((PersonalSyncOutcome.Completed, 0), (result.Outcome, result.ExportedCount));
        Assert.Equal(before, Files(a.Folder));
    }

    [Fact]
    public async Task ManifestMissing_EarlyRideTime_KeepsItsDeletionAndItsEdit()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await MonthAsync(a, "Synthetic Coaster");
        await DayAsync(a);
        await a.Sync.RunAsync();
        await b.Sync.RunAsync();
        await b.Days.DeleteAsync(Day);
        await ChangedAsync(b, SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(Day));
        await MonthAsync(b, "Synthetic Swing");
        var manifest = TakeManifest(b);

        await b.Sync.RunAsync();
        Assert.Null(await b.Days.GetAsync(Day));
        File.WriteAllText(Manifest(b), manifest);
        await b.Sync.RunAsync();
        await a.Sync.RunAsync();

        Assert.Equal((null, null), (await a.Days.GetAsync(Day), await b.Days.GetAsync(Day)));
        Assert.Equal(["Synthetic Swing"], (await a.Months.GetAsync(Day.Year, Day.Month))!.Rides);
        Assert.Empty(await a.Conflicts.ListAsync());
    }

    [Fact]
    public async Task ManifestMissing_PriceHistoryWaits_AndGoesOnWhenItIsBack()
    {
        var a = Start(1);
        await a.Sync.RunAsync();
        Assert.Equal(1, a.Prices.Runs);
        var manifest = TakeManifest(a);
        await DraftAsync(a, 1); // so that the folder isn't a new one in any reading

        await a.Sync.RunAsync();
        Assert.Equal(1, a.Prices.Runs);
        File.WriteAllText(Manifest(a), manifest);
        await a.Sync.RunAsync();

        Assert.Equal(2, a.Prices.Runs);
    }

    [Theory]
    [InlineData("open Settings")]
    [InlineData("switch on")]
    [InlineData("choose the folder")]
    public async Task Settings_NeverCreateAnIdentity(string what)
    {
        var a = Start(1);
        await a.Config.SaveAsync(new SyncConfiguration(what == "open Settings", what == "choose the folder" ? null : a.Folder));
        switch (what)
        {
            case "switch on":
                await a.Settings.SetEnabledAsync(true);
                break;
            case "choose the folder":
                await a.Settings.SetEnabledAsync(true);
                await a.Settings.SetSyncRootAsync(a.Folder);
                break;
        }

        var shown = await a.Settings.LoadAsync();

        Assert.Equal(PersonalSyncStatus.Ready, shown.Status); // a new, empty folder; the first sync sets it up
        Assert.False(File.Exists(Manifest(a)));
        Assert.Equal(PersonalSyncOutcome.Completed, (await a.Sync.RunAsync()).Outcome);
        Assert.True(File.Exists(Manifest(a)));
    }

    [Fact]
    public async Task DataWithoutAManifest_UnknownToThisComputer_GetsNoNewIdentity()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await DraftAsync(a, 1);
        await a.Sync.RunAsync();
        TakeManifest(a);
        await DraftAsync(b, 5);
        var before = Files(b.Folder);

        await b.Sync.RunAsync();

        Assert.Equal(before, Files(b.Folder));
    }

    [Fact]
    public async Task AnotherIdentityInTheSameFolder_IsNotAcceptedSilently()
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        await a.Notes.DeleteAsync(Note);
        await ChangedAsync(a, SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(Note));
        var known = (await a.Config.LoadAsync()).LastKnownSyncSpaceId;
        WriteManifest(a.Folder, Guid.NewGuid());
        var before = Files(a.Folder);

        await a.Sync.RunAsync();

        Assert.Equal(before, Files(a.Folder));
        Assert.Equal(known, (await a.Config.LoadAsync()).LastKnownSyncSpaceId);
        Assert.Null(await a.Notes.GetByIdAsync(Note));
    }

    /// <summary>A readable manifest that has lost its identity is a damaged one for a computer that knows it.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData(WithoutIdentity)]
    public async Task AManifestThatLostItsIdentity_IsNotGivenAnotherOne(string content)
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        File.WriteAllText(Manifest(a), content);
        var before = Files(a.Folder);

        await a.Sync.RunAsync();

        Assert.Equal(before, Files(a.Folder));
    }

    /// <summary>The same file where no identity is known: with data in the folder none is made up; a computer that knows the identity can write it back.</summary>
    [Fact]
    public async Task AManifestWithoutIdentity_BesideData_UnknownToThisComputer_GetsNone()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await DraftAsync(a, 1);
        await a.Sync.RunAsync();
        var identity = Identity(a.Folder);
        File.WriteAllText(Manifest(a), WithoutIdentity);
        await NoteAsync(b);
        var before = Files(b.Folder);

        await b.Sync.RunAsync();
        var shown = await b.Settings.LoadAsync();

        Assert.Equal(before, Files(b.Folder));
        Assert.Equal((PersonalSyncStatus.Paused, SyncFolderPause.IdentityUnknown), (shown.Status, shown.Pause));
        Assert.Null((await b.Config.LoadAsync()).LastKnownSyncSpaceId);

        await a.Settings.RestoreIdentityAsync(a.Folder);
        Assert.Equal(PersonalSyncOutcome.Completed, (await b.Sync.RunAsync()).Outcome);
        Assert.Equal(identity, Identity(b.Folder));
        Assert.NotNull(await b.Drafts.GetAsync(Day));
    }

    [Theory]
    [InlineData("price-history/x.json")]
    [InlineData("of-a-later-version/x")]
    [InlineData("manifest-LAPTOP.json")]
    public async Task AManifestWithoutIdentity_BesideAnyOtherFile_GetsNone(string file)
    {
        var a = Start(1);
        await FillAsync(a);
        WriteEarly(a, file);
        var before = Files(a.Folder);

        await a.Sync.RunAsync();

        Assert.Equal(before, Files(a.Folder));
        Assert.Equal(SyncFolderPause.IdentityUnknown, (await a.Settings.LoadAsync()).Pause);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("desktop.ini")]
    public async Task AManifestWithoutIdentity_InAFolderWithNothingElse_IsCompletedByTheFirstSync(string? file)
    {
        var a = Start(1);
        await FillAsync(a);
        WriteEarly(a, file);

        Assert.Equal(PersonalSyncStatus.Ready, (await a.Settings.LoadAsync()).Status);
        Assert.Equal(WithoutIdentity, File.ReadAllText(Manifest(a))); // Settings only look

        var result = await a.Sync.RunAsync();

        Assert.Equal((PersonalSyncOutcome.Completed, 5), (result.Outcome, result.ExportedCount));
        Assert.NotEqual(Guid.Empty, Identity(a.Folder));
        Assert.Equal(Identity(a.Folder), (await a.Config.LoadAsync()).LastKnownSyncSpaceId);
    }

    [Fact]
    public async Task ANewEmptyFolder_IsSetUpByTheFirstSync()
    {
        var a = Start(1);
        await FillAsync(a);

        var result = await a.Sync.RunAsync();

        Assert.Equal((PersonalSyncOutcome.Completed, 5), (result.Outcome, result.ExportedCount));
        Assert.Equal(Identity(a.Folder), (await a.Config.LoadAsync()).LastKnownSyncSpaceId);
    }

    // ----- The simulated computers -----

    private sealed record Pc(
        string Folder, FileSyncConfigurationStore Config, PersonalSyncSettingsService Settings, PersonalSyncService Sync, SqliteAssociateDraftRepository Drafts, SqliteOperationalNoteRepository Notes,
        SqliteFinalizedPassdownRepository History, SqliteMonthlyErtRepository Months, SqliteErtDateOverrideRepository Days, SqliteSyncEntityStateRepository States, SqliteSyncConflictRepository Conflicts, Prices Prices,
        PersonalSyncConflictResolutionService Decisions, Guid Id);

    private sealed class Id(Guid id) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => id;
    }

    private sealed class None : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }

    private sealed class Prices : IOfficialPriceHistorySync
    {
        public int Runs { get; private set; }

        public Task<OfficialPriceHistorySyncResult> RunAsync(
            string selectedRootPath, Guid deviceId, DateTimeOffset nowUtc, Func<CancellationToken, Task<IDisposable>>? beforeTransfer = null, CancellationToken cancellationToken = default)
        {
            Runs++;
            return Task.FromResult(new OfficialPriceHistorySyncResult(0, 0, 0, 0, 0, 0, false));
        }
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private Pc Start(int number, string? folder = null)
    {
        var clock = new FakeClock(Now);
        var root = Folder(folder ?? $"folder-{number}");
        var db = new SqliteConnectionFactory(Path.Combine(_root, $"{number}.db"));
        new MigrationRunner(db, FinalizedVersionPreservationTests.AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        var config = new FileSyncConfigurationStore(Path.Combine(Folder($"local-{number}"), "sync-config.json"));
        config.SaveAsync(new SyncConfiguration(true, root)).Wait();
        var ids = new Id(Guid.Parse($"{number:D8}-0000-4000-8000-000000000001"));
        var gate = new SyncTransferGate(config);
        var settings = new PersonalSyncSettingsService(config, new SyncFolderValidator(), new None(), ids, clock, gate, new SqliteSyncEntityStateRepository(db));
        var (drafts, notes, history) = (new SqliteAssociateDraftRepository(db), new SqliteOperationalNoteRepository(db), new SqliteFinalizedPassdownRepository(db));
        var (months, days) = (new SqliteMonthlyErtRepository(db), new SqliteErtDateOverrideRepository(db));
        var (states, conflicts, prices) = (new SqliteSyncEntityStateRepository(db), new SqliteSyncConflictRepository(db), new Prices());
        var sync = new PersonalSyncService(settings, config, ids, drafts, notes, history, states, conflicts, clock, months, days, new SqliteUnitOfWorkFactory(db),
            officialPriceHistorySync: prices, transferGate: gate, finalizedVersionRepository: new SqliteFinalizedPassdownVersionRepository(db));
        var decisions = new PersonalSyncConflictResolutionService(settings, ids, drafts, notes, states, conflicts, new SqliteUnitOfWorkFactory(db), clock, months, days, transferGate: gate);
        return new Pc(root, config, settings, sync, drafts, notes, history, months, days, states, conflicts, prices, decisions, ids.GetOrCreateDeviceId());
    }

    private static Task ChangedAsync(Pc pc, SyncEntityType type, string id) => new SyncChangeTracker(pc.States, new FakeClock(Now)).MarkLocalChangeAsync(type, id, unitOfWork: null);

    private static async Task DraftAsync(Pc pc, int attendance)
    {
        await pc.Drafts.SaveAsync(new AssociateDraft(Day, AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = attendance }), Now));
        await ChangedAsync(pc, SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day));
    }

    private static async Task NoteAsync(Pc pc)
    {
        await pc.Notes.AddAsync(new OperationalNote(Note, "Synthetic note", null, default, default, Day, null, OperationalNoteStatus.Active, Now, Now, null));
        await ChangedAsync(pc, SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(Note));
    }

    private static async Task MonthAsync(Pc pc, string ride)
    {
        await pc.Months.UpsertAsync(new MonthlyErtConfiguration(Day.Year, Day.Month, ErtConfigurationState.Configured, new TimeOnly(9, 30), [ride], null, Now));
        await ChangedAsync(pc, SyncEntityType.MonthlyErt, SyncEntityIdentity.ForMonthlyErt(Day.Year, Day.Month));
    }

    private static async Task DayAsync(Pc pc)
    {
        await pc.Days.UpsertAsync(new ErtDateOverride(Day, ErtConfigurationState.Configured, new TimeOnly(10, 0), ["Synthetic Carousel"], null, Now));
        await ChangedAsync(pc, SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(Day));
    }

    private static async Task FillAsync(Pc pc)
    {
        await DraftAsync(pc, 1);
        await NoteAsync(pc);
        await MonthAsync(pc, "Synthetic Coaster");
        await DayAsync(pc);
        await pc.History.AddAsync(FinalizedVersionReviewTests.Record(FinalizedVersionReviewTests.Text()));
    }

    private static string Manifest(Pc pc) => SyncPathService.GetManifestFilePath(pc.Folder);

    private static void WriteEarly(Pc pc, string? besides)
    {
        var folder = Directory.CreateDirectory(SyncPathService.GetSyncFolderPath(pc.Folder)).FullName;
        File.WriteAllText(Manifest(pc), WithoutIdentity);
        if (besides is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, besides))!);
            File.WriteAllText(Path.Combine(folder, besides), "x");
        }
    }

    private static string TakeManifest(Pc pc)
    {
        var content = File.ReadAllText(Manifest(pc));
        File.Delete(Manifest(pc));
        return content;
    }

    private static void WriteManifest(string folder, Guid identity) =>
        File.WriteAllText(SyncPathService.GetManifestFilePath(folder), SyncManifestSerializer.Serialize(new SyncManifest(1, SyncManifest.ProductName, Now, identity)));

    private static Guid Identity(string folder) => JsonSerializer.Deserialize<SyncManifest>(File.ReadAllText(SyncPathService.GetManifestFilePath(folder)))!.SyncSpaceId;

    private static SortedDictionary<string, string> Files(string folder) => new(Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(folder, file), file => $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))} {File.GetLastWriteTimeUtc(file):O}"), StringComparer.Ordinal);

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }
}
