using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace PerfBenchmarks;

/// <summary>
/// Finalized versions of other computers: the count (what Settings adds), opening History in a realized view, choosing a date and a version,
/// marking, and reading again after a sync, over a real database in the scratch folder with a synthetic PDF for every record. The database is
/// deleted at the end. Nothing asserted.
/// </summary>
internal static class FinalizedVersionBenchmark
{
    private const int PdfBytes = 180_000;

    public static int Run(string scratch, int rounds)
    {
        // As in the app: what follows a read in the background continues on the thread of the window.
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        foreach (var (name, records, versions) in new[]
        {
            ("one season, no other versions", 200, 0), ("one season, 40 other versions", 200, 40),
            ("five seasons, 200 other versions", 1000, 200), ("five seasons, 1200 other versions", 1000, 1200),
        })
        {
            Console.WriteLine();
            Console.WriteLine($"## {name}: {records} records");
            var path = Path.Combine(scratch, $"versions-{Guid.NewGuid():N}.db");
            try
            {
                Measure(path, records, versions, rounds);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                {
                    File.Delete(file);
                }
            }
        }

        return 0;
    }

    private static void Measure(string path, int records, int versions, int rounds)
    {
        var db = new SqliteConnectionFactory(path);
        var migrations = typeof(IMigration).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IMigration).IsAssignableFrom(type))
            .Select(type => (IMigration)Activator.CreateInstance(type)!).OrderBy(migration => migration.Version).ToList();
        new MigrationRunner(db, migrations, NullLogger<MigrationRunner>.Instance).Run();
        var history = new SqliteFinalizedPassdownRepository(db);
        var kept = new SqliteFinalizedPassdownVersionRepository(db);
        for (var i = 0; i < records; i++)
        {
            history.AddAsync(Record(i, "own")).GetAwaiter().GetResult();
        }

        // Every date in turn, so dates get several; one in ten has the same content and one in ten waits for its PDF.
        for (var i = 0; i < versions; i++)
        {
            Keep(kept, Record(i % records, i % 10 == 0 ? "own" : $"other {i}"), withPdf: i % 10 != 1);
        }

        for (var id = 1; id <= versions; id += 3)
        {
            kept.SetReviewedAsync(id, DateTimeOffset.UnixEpoch).GetAwaiter().GetResult();
        }

        SqliteConnection.ClearAllPools();
        Console.WriteLine($"database: {new FileInfo(path).Length / 1_048_576.0:F0} MB");
        FinalizedVersionReviewService Reviews() => new(kept, kept, new Fixed());

        Report("count, first time after the start (reads and compares every text)", rounds, _ => { var reviews = Reviews(); return () => reviews.GetOverviewAsync().GetAwaiter().GetResult(); });
        var warm = Reviews();
        warm.GetOverviewAsync().GetAwaiter().GetResult();
        Report("count, again (Settings opened, or a sync ended)", rounds * 3, _ => () => warm.GetOverviewAsync().GetAwaiter().GetResult());
        var allocated = GC.GetTotalAllocatedBytes(true);
        warm.GetOverviewAsync().GetAwaiter().GetResult();
        Console.WriteLine($"  memory used by one count: {(GC.GetTotalAllocatedBytes(true) - allocated) / 1024.0:F0} KB");

        PassdownHistoryViewModel vm = null!;
        Window window = null!;
        void Open(IFinalizedVersionReviewService? reviews)
        {
            vm = new PassdownHistoryViewModel(new PassdownHistoryService(history), new FinalizedPassdownPdfRetrievalService(history), versionReviews: reviews);
            window = new Window { Width = 1280, Height = 860, Content = new HistoryView { DataContext = vm } };
            window.Show();
            Finish(vm, window);
        }

        Report("open History without this function (as before)", rounds, _ => () => Open(null), () => window.Close());
        Open(null);
        Report("choose a date without this function (as before)", rounds * 2, i => () => { vm.SelectedItem = vm.HistoryItems[i % 20]; Finish(vm, window); });
        window.Close();
        Report("open History, first time after the start", rounds, _ => { var reviews = Reviews(); return () => Open(reviews); }, () => window.Close());
        Report("open History, again", rounds, _ => () => Open(warm), () => window.Close());
        Open(warm);
        Report("choose a date", rounds * 2, i => () => { vm.SelectedItem = vm.HistoryItems[i % 20]; Finish(vm, window); });
        if (versions > 0)
        {
            vm.SelectedItem = vm.HistoryItems.First(item => item.HasOtherVersions);
            Finish(vm, window);
            Report("choose a version", rounds * 2, i => () => { vm.SelectedVersion = vm.Versions[i % 2]; Finish(vm, window); });
            vm.ToggleOnlyToReviewCommand.Execute(null);
            vm.SelectedItem = vm.HistoryItems.First(item => item.ToReviewCount > 0);
            Finish(vm, window);
            vm.SelectedVersion = vm.Versions.First(version => version.IsToReview);
            Finish(vm, window);
            vm.ToggleOnlyToReviewCommand.Execute(null);
            Finish(vm, window);
            Report("mark as reviewed or not reviewed, until shown", rounds * 2, _ => () =>
            {
                var before = vm.MarkText ?? throw new InvalidOperationException("Nothing to mark.");
                var marking = vm.ToggleReviewedCommand.ExecuteAsync(null);
                while (!marking.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Yield();
                }

                Finish(vm, window);
                if (vm.MarkText is null || vm.MarkText == before)
                {
                    throw new InvalidOperationException("Not marked.");
                }
            });
        }

        Report("read again after a sync, nothing new", rounds * 2, _ => () => { vm.Refresh(); Finish(vm, window); });
        var added = 0;
        Report("read again after a sync, one new version", rounds, _ =>
        {
            Keep(kept, Record(0, $"new {added++}"), withPdf: true);
            return () => { vm.Refresh(); Finish(vm, window); };
        });
        window.Close();
    }

    private static void Finish(PassdownHistoryViewModel vm, Window window)
    {
        while (!vm.PendingLoad.IsCompleted || !vm.PendingDetailLoad.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Yield();
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Report(string name, int rounds, Func<int, Action> prepare, Action? after = null)
    {
        var times = new List<double>();
        for (var i = 0; i < rounds; i++)
        {
            var action = prepare(i);
            var watch = Stopwatch.StartNew();
            action();
            times.Add(watch.Elapsed.TotalMilliseconds);
            after?.Invoke();
        }

        times.Sort();
        Console.WriteLine($"{name}: median {times[times.Count / 2]:F1} ms, slowest {times[^1]:F1} ms");
    }

    private static void Keep(SqliteFinalizedPassdownVersionRepository kept, FinalizedPassdown record, bool withPdf)
    {
        var payload = FinalizedPassdownSyncPayload.FromDomain(record);
        kept.KeepAsync(new FinalizedVersionToKeep(
            payload.ToIdentity(), FinalizedPassdownSyncPayload.CurrentSchemaVersion, FinalizedPassdownSyncPayloadSerializer.Serialize(payload), Guid.NewGuid(), DateTimeOffset.UnixEpoch,
            withPdf ? FinalizedVersionPdfState.Kept : FinalizedVersionPdfState.Missing, withPdf ? record.PdfBytes : null)).GetAwaiter().GetResult();
    }

    /// <summary>A text of ordinary size: 60 prices, 12 shows, 8 notes.</summary>
    private static FinalizedPassdown Record(int day, string note)
    {
        var date = new DateOnly(2026, 10, 1).AddDays(-day);
        var text = new FinalizedPassdownSnapshot(
            FinalizedPassdownSnapshot.CurrentSchemaVersion, date, "Synthetic day",
            new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "10:00 AM - 9:00 PM", "Open", "10:00 AM", "10:15 AM", null, null), new FinalizedAttendanceSnapshot(12000, 500),
            new FinalizedEarlyRideTimeSnapshot(false, null, []), new FinalizedDailyFeatureSnapshot("Feature", "Synthetic"),
            [note, .. Enumerable.Range(0, 7).Select(i => $"Synthetic operational note number {i} with a sentence of ordinary length.")],
            [.. Enumerable.Range(0, 6).Select(c => new FinalizedProductCategorySnapshot($"Category {c}", FinalizedProductSectionTier.KeySelling,
                [.. Enumerable.Range(0, 10).Select(p => new FinalizedProductRowSnapshot($"Synthetic product {p}", "$49.99", null, null, null))]))],
            false, "6:00 AM")
        {
            Shows = [.. Enumerable.Range(0, 12).Select(s => new FinalizedShowSnapshot($"Synthetic show {s}", "Theatre", "1:00, 3:00, 5:00 PM"))],
        };
        var json = FinalizedPassdownSnapshotSerializer.Serialize(text);
        var pdf = RandomNumberGenerator.GetBytes(PdfBytes);
        return new FinalizedPassdown(Guid.NewGuid(), date, DateTimeOffset.UnixEpoch, text.SchemaVersion, json, FinalizedPassdownSnapshotSerializer.ComputeContentHash(json),
            FinalizationOrigin.Scheduled, pdf, Convert.ToHexStringLower(SHA256.HashData(pdf)), pdf.LongLength);
    }

    private sealed class Fixed : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }
}
