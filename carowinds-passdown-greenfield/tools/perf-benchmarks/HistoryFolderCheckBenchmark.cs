using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Threading;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace PerfBenchmarks;

/// <summary>
/// The check of the finalized files in the sync folder: the checks until everything was read once, unchanged, after a few changes, with mixed
/// problems, beside a sync, and what Settings and History cost with its result. A real database and folder below the scratch folder, with a
/// synthetic 180 KB PDF for every record; both are deleted at the end. Nothing asserted.
/// </summary>
internal static class HistoryFolderCheckBenchmark
{
    private const int PdfBytes = 180_000;
    private static readonly DateOnly First = new(2026, 12, 31);

    public static int Run(string scratch, string size)
    {
        var (records, versions) = size switch { "season" => (200, 0), "seasons" => (600, 60), "large" => (1000, 1000), _ => throw new ArgumentException("season, seasons or large") };
        var root = Path.Combine(scratch, $"folder-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            ShowOnScreen(MeasureAsync(root, records, versions).GetAwaiter().GetResult());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true); // made above
        }

        return 0;
    }

    private static async Task<HistoryFolderReport> MeasureAsync(string root, int records, int versions)
    {
        Console.WriteLine($"## {records} records, {versions} versions of another computer");
        var folder = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        var clock = new Clock();
        var uptime = 1_000_000L;
        var setup = Stopwatch.StartNew();
        var (own, other) = (Guid.NewGuid(), Guid.NewGuid());
        var b = Computer(root, folder, clock, "b", other);
        for (var i = 0; i < versions; i++)
        {
            await b.Records.AddAsync(Record(i, $"other {i}"));
        }

        await b.Sync.RunAsync();
        var a = Computer(root, folder, clock, "a", own);
        for (var i = 0; i < records; i++)
        {
            await a.Records.AddAsync(Record(i, "own"));
        }

        await a.Sync.RunAsync();
        Console.WriteLine($"prepared in {setup.Elapsed.TotalSeconds:F0} s; kept versions: {(await a.Versions.ListAsync()).Count}");

        var reader = new CountingReader();
        var memoryFile = Path.Combine(root, "check.json");
        var service = new HistoryFolderCheckService(a.Config, a.Gate, new Id(own), a.Records, a.Versions, a.States, clock, new HistoryFolderCheckStore(memoryFile), null, reader, null, () => uptime);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        HistoryFolderReport report;
        do
        {
            report = await CheckAsync("first checks");
        }
        while (!report.IsComplete);
        Console.WriteLine($"  kept in memory by the check: {(GC.GetTotalMemory(forceFullCollection: true) - before) / 1048576.0:F1} MB; file of the check: {new FileInfo(memoryFile).Length / 1024} KB");
        await CheckAsync("unchanged");
        await CheckAsync("unchanged");

        var files = Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(folder), "*.pdf").Order(StringComparer.Ordinal).ToList();
        foreach (var file in files.Take(5))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-3));
        }

        await CheckAsync("5 files changed");
        for (var i = 5; i < files.Count; i += 20)
        {
            switch (i / 20 % 4)
            {
                case 0:
                    File.Move(files[i], Path.Combine(root, Path.GetFileName(files[i])));
                    break;
                case 1:
                    File.WriteAllBytes(files[i], RandomNumberGenerator.GetBytes(PdfBytes));
                    break;
                case 2:
                    File.WriteAllBytes(files[i], File.ReadAllBytes(files[i])[..90_000]);
                    break;
                default:
                    reader.Unreadable.Add(Path.GetFileName(files[i]));
                    File.SetLastWriteTimeUtc(files[i], DateTime.UtcNow);
                    break;
            }
        }

        await CheckAsync("1 in 20 PDFs missing, wrong, cut off or unreadable");
        uptime += 900_000;
        report = await CheckAsync("the same, 15 minutes later");
        Console.WriteLine($"  counted dates: {report.ProblemDateCount}, waiting: {report.WaitingDateCount}, unavailable: {report.UnavailableDateCount}");

        // Beside a sync, which takes its turn between two files.
        await a.Sync.RunAsync();
        var alone = await TimeAsync(() => a.Sync.RunAsync());
        clock.UtcNow += TimeSpan.FromDays(95); // everything is due again
        var check = service.CheckNowAsync();
        await Task.Delay(30);
        var isBeside = !check.IsCompleted;
        var beside = await TimeAsync(() => a.Sync.RunAsync());
        await check;
        Console.WriteLine($"sync with nothing to do: alone {alone:F0} ms, while the check reads {beside:F0} ms{(isBeside ? "" : " (the check was already over)")}; a sync waits for one file at most: median {Median(reader.Times):F1} ms, longest {reader.Times.Max():F0} ms");

        var lockTimes = Times(200, () => new HistoryFolderCheckStore(memoryFile).TryLock(out _)?.Dispose());
        Console.WriteLine($"lock of the check, taken and given back: median {Median(lockTimes):F3} ms, longest {lockTimes.Max():F1} ms; reading the stored result: {Median(Times(20, () => new HistoryFolderCheckStore(memoryFile).Load(out _))):F1} ms");

        report = await service.GetReportAsync();
        Console.WriteLine($"result for the screen: {Median([.. await TimesAsync(20, () => service.GetReportAsync())]):F2} ms; findings: {report.Findings.Count}");
        Console.WriteLine($"  text of the first five dates {Median(Times(20, () => HistoryFolderCheckPresentation.Build(report, clock.UtcNow))):F2} ms, of a page of 100 {Median(Times(20, () => HistoryFolderCheckPresentation.Build(report, clock.UtcNow, showAll: true))):F2} ms");
        return report;

        async Task<HistoryFolderReport> CheckAsync(string what)
        {
            (reader.Looks, reader.Bytes) = (0, 0);
            var allocated = GC.GetTotalAllocatedBytes();
            var time = await TimeAsync(service.CheckNowAsync);
            var result = await service.GetReportAsync();
            Console.WriteLine($"{what}: {time:F0} ms, {reader.Looks} files and {reader.Bytes / 1048576.0:F1} MB read, {result.CheckedFileCount} of {result.FileCount} checked, {(GC.GetTotalAllocatedBytes() - allocated) / 1048576.0:F0} MB allocated in passing");
            return result;
        }
    }

    /// <summary>One computer: its database and settings below <paramref name="root"/>, and the shared folder.</summary>
    internal static (SqliteFinalizedPassdownRepository Records, SqliteFinalizedPassdownVersionRepository Versions, SqliteSyncEntityStateRepository States, FileSyncConfigurationStore Config, SyncTransferGate Gate, PersonalSyncService Sync) Computer(string root, string folder, IClock clock, string name, Guid device, bool isNew = true)
    {
        var db = new SqliteConnectionFactory(Path.Combine(root, $"{name}.db"));
        if (isNew)
        {
            var migrations = typeof(IMigration).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IMigration).IsAssignableFrom(type))
                .Select(type => (IMigration)Activator.CreateInstance(type)!).OrderBy(migration => migration.Version).ToList();
            new MigrationRunner(db, migrations, NullLogger<MigrationRunner>.Instance).Run();
        }

        var config = new FileSyncConfigurationStore(Path.Combine(root, $"{name}.json"));
        if (isNew)
        {
            config.SaveAsync(new SyncConfiguration(true, folder)).Wait();
        }

        var gate = new SyncTransferGate(config);
        var (history, kept, states) = (new SqliteFinalizedPassdownRepository(db), new SqliteFinalizedPassdownVersionRepository(db), new SqliteSyncEntityStateRepository(db));
        var sync = new PersonalSyncService(
            new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), new Id(device), clock, transferGate: gate), config, new Id(device), new SqliteAssociateDraftRepository(db),
            new SqliteOperationalNoteRepository(db), history, states, new SqliteSyncConflictRepository(db), clock, new SqliteMonthlyErtRepository(db), new SqliteErtDateOverrideRepository(db),
            new SqliteUnitOfWorkFactory(db), transferGate: gate, finalizedVersionRepository: kept);
        return (history, kept, states, config, gate, sync);
    }

    /// <summary>On the thread of the window, as in the app.</summary>
    private static void ShowOnScreen(HistoryFolderReport report)
    {
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        foreach (var with in new[] { false, true })
        {
            IHistoryFolderCheckService? shown = with ? new FakeHistoryFolderCheckService(report) : null;
            Console.WriteLine($"open Settings {(with ? "with" : "without")} the result: {Median(Times(7, () => Show(Settings(shown), vm => new PersonalSyncSettingsView { DataContext = vm }))):F0} ms");
        }

        var all = Settings(new FakeHistoryFolderCheckService(report));
        Show(all, vm => new PersonalSyncSettingsView { DataContext = vm }, () =>
        {
            Console.WriteLine($"  first page of {report.Findings.Select(finding => finding.Date).Distinct().Count()} dates: {Execute(all.ToggleAllFolderDatesCommand)} ms");
            while (all.NextFolderDatesCommand.CanExecute(null))
            {
                Console.WriteLine($"  next page, {all.FolderCheck!.PageText} before: {Execute(all.NextFolderDatesCommand)} ms");
            }
        });
        Console.WriteLine($"line in History: {Median(Times(20, () => HistoryFolderCheckPresentation.HistoryLine(report))):F2} ms, note of a date: {Median(Times(20, () => HistoryFolderCheckPresentation.DateNote(report, First))):F2} ms");

        static string Execute(System.Windows.Input.ICommand command) => $"{Times(1, () => { command.Execute(null); Dispatcher.UIThread.RunJobs(); })[0]:F0}";
    }

    private static PersonalSyncSettingsViewModel Settings(IHistoryFolderCheckService? check)
    {
        var vm = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(),
            new FakePersonalSyncCoordinator(), uiDispatcher: new ImmediateUiDispatcher(), folderCheck: check);
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    private static void Show(PersonalSyncSettingsViewModel vm, Func<PersonalSyncSettingsViewModel, Control> view, Action? then = null)
    {
        var window = new Window { Width = 1280, Height = 860, Content = view(vm) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        then?.Invoke();
        window.Close();
    }

    private static async Task<double> TimeAsync(Func<Task> action)
    {
        var watch = Stopwatch.StartNew();
        await action();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static async Task<List<double>> TimesAsync(int rounds, Func<Task> action)
    {
        var times = new List<double>();
        for (var i = 0; i < rounds; i++)
        {
            times.Add(await TimeAsync(action));
        }

        return times;
    }

    private static List<double> Times(int rounds, Action action) => Enumerable.Range(0, rounds).Select(_ =>
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed.TotalMilliseconds;
    }).ToList();

    private static double Median(List<double> times) => times.Count == 0 ? 0 : times.Order().ElementAt(times.Count / 2);

    internal static FinalizedPassdown Record(int daysBefore, string note)
    {
        var date = First.AddDays(-daysBefore);
        var text = new FinalizedPassdownSnapshot(
            FinalizedPassdownSnapshot.CurrentSchemaVersion, date, "Synthetic day", new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "10:00 AM - 9:00 PM", "Open", null, null, null, null),
            new FinalizedAttendanceSnapshot(12000, 500), new FinalizedEarlyRideTimeSnapshot(false, null, []), new FinalizedDailyFeatureSnapshot(null, null), [note], [], false, "later");
        var json = FinalizedPassdownSnapshotSerializer.Serialize(text);
        var pdf = RandomNumberGenerator.GetBytes(PdfBytes);
        return new FinalizedPassdown(Guid.NewGuid(), date, DateTimeOffset.UnixEpoch, text.SchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json),
            FinalizationOrigin.Scheduled, pdf, Convert.ToHexStringLower(SHA256.HashData(pdf)), pdf.LongLength);
    }

    private sealed class CountingReader : HistoryFolderReader, IHistoryFolderReader
    {
        public int Looks { get; set; }

        public long Bytes { get; set; }

        public List<double> Times { get; } = [];

        public HashSet<string> Unreadable { get; } = [];

        HistoryFileLook IHistoryFolderReader.Look(string root, HistoryFolderFile file, CancellationToken cancellationToken, MemoryStream? content)
        {
            var watch = Stopwatch.StartNew();
            var look = Look(root, file, cancellationToken, content);
            Times.Add(watch.Elapsed.TotalMilliseconds);
            Looks++;
            Bytes += look.BytesRead;
            return look;
        }

        protected override Stream Open(string path) => Unreadable.Contains(Path.GetFileName(path)) ? throw new IOException("Synthetic") : base.Open(path);
    }

    internal sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    }

    internal sealed class Id(Guid id) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => id;
    }

    private sealed class NoSuggestions : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }
}
