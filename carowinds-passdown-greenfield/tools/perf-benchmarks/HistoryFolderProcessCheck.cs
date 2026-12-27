using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Data.Sqlite;

namespace PerfBenchmarks;

/// <summary>
/// The check of the finalized files with real, separate processes that share one database, settings file, local file and sync folder, as two
/// windows of the app do: many at once, one killed in the middle, and a sync beside them. Made-up records below the scratch folder, deleted at
/// the end. Says what happened and returns 1 if something is not as it must be. On Windows this is still to be run.
/// </summary>
internal static class HistoryFolderProcessCheck
{
    internal const string ChildCommand = "folder-check-child";
    private const int Records = 40;
    private static readonly Guid Device = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static bool _isWrong;

    public static int Run(string scratch)
    {
        var root = Path.Combine(scratch, $"folder-check-processes-{Guid.NewGuid():N}");
        var folder = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        try
        {
            RunAsync(root, folder).GetAwaiter().GetResult();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true); // made above
        }

        Console.WriteLine(_isWrong ? "NOT AS IT MUST BE" : "everything as it must be");
        return _isWrong ? 1 : 0;
    }

    private static async Task RunAsync(string root, string folder)
    {
        var pc = HistoryFolderCheckBenchmark.Computer(root, folder, new HistoryFolderCheckBenchmark.Clock(), "a", Device);
        for (var i = 0; i < Records; i++)
        {
            await pc.Records.AddAsync(HistoryFolderCheckBenchmark.Record(i, "own"));
        }

        await pc.Sync.RunAsync();
        File.WriteAllText(Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(folder), "*.pdf")[0], "wrong");
        var before = Fingerprint(folder);
        var memoryFile = Path.Combine(root, "check.json");
        var store = new HistoryFolderCheckStore(memoryFile);

        // Many at once. Every finished check counts one up from what it had read: a stale one would lose a number.
        var children = Enumerable.Range(0, 4).Select(_ => Start(root, checks: 15, slowMs: 1)).ToList();
        var lines = (await Task.WhenAll(children.Select(child => child.StandardOutput.ReadToEndAsync()))).SelectMany(text => text.Split('\n')).Where(line => line.StartsWith("check ", StringComparison.Ordinal)).Select(line => line.Split(' ')).ToList();
        children.ForEach(child => child.WaitForExit());
        var spans = lines.Where(line => line[1] == "own").Select(line => (From: long.Parse(line[2], CultureInfo.InvariantCulture), To: long.Parse(line[3], CultureInfo.InvariantCulture))).Order().ToList();
        var overlaps = spans.Zip(spans.Skip(1)).Count(pair => pair.Second.From < pair.First.To);
        var memory = store.Load(out var problem);
        Say($"4 processes, 60 checks asked for: {spans.Count} done, {lines.Count - spans.Count} left to another process, {overlaps} at the same time; the stored number is {memory?.CheckNumber}",
            overlaps == 0 && problem == HistoryFolderMemoryProblem.None && memory!.CheckNumber == spans.Count && children.All(child => child.ExitCode == 0) && lines.Count == 60);
        Say($"the wrong PDF: {memory!.Report!.ProblemDateCount} counted, {memory.Report.WaitingDateCount} waiting (all in one moment, so it must wait)", memory.Report is { ProblemDateCount: 0, WaitingDateCount: 1 });

        // A sync beside a check of another process.
        var alone = await TimeAsync(() => pc.Sync.RunAsync());
        using (var slow = Start(root, checks: 1, slowMs: 100))
        {
            await WaitUntilHeldAsync(store);
            var beside = await TimeAsync(() => pc.Sync.RunAsync());
            store.TryLock(out var isStillHeld)?.Dispose();
            Say($"a sync with nothing to do: alone {alone:F0} ms, while another process checks {beside:F0} ms", isStillHeld);
            slow.Kill();
            slow.WaitForExit();
        }

        // Killed at different moments, also while writing.
        var number = memory.CheckNumber;
        var (unusable, blocked, lost) = (0, 0, 0);
        for (var i = 0; i < 25; i++)
        {
            using var child = Start(root, checks: 1000, slowMs: 0);
            await WaitUntilHeldAsync(store);
            await Task.Delay(7 * i);
            child.Kill();
            child.WaitForExit();
            var after = store.Load(out var what);
            unusable += what != HistoryFolderMemoryProblem.None || after is null ? 1 : 0;
            lost += after?.CheckNumber < number ? 1 : 0;
            number = after?.CheckNumber ?? number;
            using var free = store.TryLock(out var isBusy);
            blocked += isBusy || free is null ? 1 : 0;
        }

        Say($"25 processes killed while checking: local file unusable {unusable} times, an older one {lost} times, the next check blocked {blocked} times; {Directory.GetFiles(root, "check.json.tmp-*").Length} unfinished files left beside it",
            unusable + blocked + lost == 0);
        using (var last = Start(root, checks: 1, slowMs: 0))
        {
            var text = await last.StandardOutput.ReadToEndAsync();
            Say("a check afterwards is done at once", text.Contains("check own", StringComparison.Ordinal));
        }

        Say("no check changed the shared folder", before.SequenceEqual(Fingerprint(folder)));

        void Say(string what, bool isRight)
        {
            _isWrong |= !isRight;
            Console.WriteLine($"{(isRight ? "ok   " : "WRONG")} {what}");
        }
    }

    /// <summary>One window of the app: its own services on the files of <paramref name="root"/>.</summary>
    public static async Task<int> RunChildAsync(string root, int checks, int slowMs)
    {
        var folder = Path.Combine(root, "shared");
        var pc = HistoryFolderCheckBenchmark.Computer(root, folder, new HistoryFolderCheckBenchmark.Clock(), "a", Device, isNew: false);
        for (var i = 0; i < checks; i++)
        {
            var reader = new SlowReader(slowMs);
            var service = new HistoryFolderCheckService(
                pc.Config, pc.Gate, new HistoryFolderCheckBenchmark.Id(Device), pc.Records, pc.Versions, pc.States, new HistoryFolderCheckBenchmark.Clock(), new HistoryFolderCheckStore(Path.Combine(root, "check.json")),
                null, reader, new HistoryFolderCheckLimits { WhileCheckedElsewhere = (TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(30)) }, () => 1_000_000);
            await service.CheckNowAsync();
            Console.WriteLine(reader.First is { } first ? $"check own {first} {reader.Last}" : "check other");
        }

        return 0;
    }

    private static Process Start(string root, int checks, int slowMs)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet")
        {
            start.ArgumentList.Add(typeof(HistoryFolderProcessCheck).Assembly.Location);
        }

        foreach (var argument in new[] { ChildCommand, root, checks.ToString(CultureInfo.InvariantCulture), slowMs.ToString(CultureInfo.InvariantCulture) })
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private static async Task WaitUntilHeldAsync(HistoryFolderCheckStore store)
    {
        for (var i = 0; i < 2000; i++)
        {
            store.TryLock(out var isBusy)?.Dispose();
            if (isBusy)
            {
                return;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException("The other process didn't begin a check.");
    }

    private static async Task<double> TimeAsync(Func<Task> action)
    {
        var watch = Stopwatch.StartNew();
        await action();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static List<string> Fingerprint(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => $"{path}|{File.GetLastWriteTimeUtc(path):O}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}").ToList();

    /// <summary>Slows the lists too, because an unchanged file isn't read again; notes when the folder was first and last looked at.</summary>
    private sealed class SlowReader(int slowMs) : HistoryFolderReader, IHistoryFolderReader
    {
        public long? First { get; private set; }

        public long Last { get; private set; }

        HistoryFolderListing IHistoryFolderReader.List(string root)
        {
            First ??= Stopwatch.GetTimestamp();
            Thread.Sleep(slowMs * 10);
            var listing = List(root);
            Last = Stopwatch.GetTimestamp();
            return listing;
        }

        HistoryFileLook IHistoryFolderReader.Look(string root, HistoryFolderFile file, CancellationToken cancellationToken, MemoryStream? content)
        {
            Thread.Sleep(slowMs);
            return Look(root, file, cancellationToken, content);
        }
    }
}
