using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>Phase 43D4A: leftovers of a write that was cut off go only with proof that they are ours and nobody uses them. Synthetic names.</summary>
public sealed class Phase43D4ATemporaryFileTests : IDisposable
{
    private const string Left = "{ \"cut off\": \"Synthetic Leftover\"";
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");

    private readonly SyncSimulation _cloud = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("placement-temp-").FullName;

    public void Dispose()
    {
        _cloud.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static string Leave(string final, char id = 'a')
    {
        var path = final + AtomicFileWriter.TempMarker + new string(id, 32);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Left);
        return path;
    }

    // ----- The local files, whether synchronization is on or off -----

    private sealed record Content(int? Version, string? Text);

    private string FilePath => Path.Combine(_folder, "admissions-placement.json");

    private PlacementJsonFile<Content> File_(ManualTime time, ILogger? logger = null) => new(FilePath, "The placement file", 1, c => c.Version, logger, time);

    private static Task SaveAsync(PlacementJsonFile<Content> file, string text) => file.UpdateAsync(_ => new Content(1, text), default);

    [Fact]
    public async Task What_an_earlier_run_left_beside_a_local_file_goes_with_a_later_save()
    {
        var (time, left) = (new ManualTime(), Leave(FilePath));
        var file = File_(time);
        await file.ReadAsync(default);
        await SaveAsync(file, "one");
        Assert.True(File.Exists(left)); // an earlier version of the app could just be putting it in place
        time.Now += PlacementTemporaryFileCleanup.Settle;
        var newer = Leave(FilePath, 'b'); // not there when the run began: not known to be left over
        await SaveAsync(file, "two");
        Assert.False(File.Exists(left));
        Assert.True(File.Exists(newer));
        Assert.Equal("two", (await file.ReadAsync(default)).Content!.Text);

        var next = File_(time); // the next run
        await next.ReadAsync(default);
        time.Now += PlacementTemporaryFileCleanup.Settle;
        await SaveAsync(next, "three");
        Assert.False(File.Exists(newer));
        Assert.Equal([FilePath], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_save_that_fails_removes_nothing_and_keeps_the_file()
    {
        var time = new ManualTime();
        var file = File_(time);
        await SaveAsync(file, "one");
        var left = Leave(FilePath);
        file = File_(time);
        await file.ReadAsync(default);
        time.Now += PlacementTemporaryFileCleanup.Settle;
        await Assert.ThrowsAsync<InvalidOperationException>(() => file.UpdateAsync(Content? (_) => throw new InvalidOperationException(), default));
        Assert.True(File.Exists(left));
        Assert.Equal("one", (await file.ReadAsync(default)).Content!.Text);
        await SaveAsync(file, "two");
        Assert.False(File.Exists(left));
    }

    [Fact]
    public async Task Everything_that_is_not_exactly_a_leftover_of_this_file_stays()
    {
        var hex = new string('a', 32);
        string[] others =
        [
            Path.Combine(_folder, "placement-unsaved-" + hex + ".json"), // entries that weren't saved
            Path.Combine(_folder, "placement-unsaved-" + hex + ".json.tmp-" + hex), // and one being written: may be the only copy
            Path.Combine(_folder, "my notes.json.tmp-" + hex),
            FilePath + ".tmp-" + hex[1..],
            FilePath + ".tmp-" + hex.ToUpperInvariant(),
            FilePath + ".tmp-" + hex + ".txt",
            FilePath + ".damaged-" + hex,
            Path.Combine(_folder, "placement-backups", "20261220-120000-aaaaaaaa", "admissions-placement.json.tmp-" + hex),
        ];
        foreach (var other in others)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            await File.WriteAllTextAsync(other, Left);
        }

        var time = new ManualTime();
        var file = File_(time);
        await file.ReadAsync(default);
        time.Now += PlacementTemporaryFileCleanup.Settle;
        await SaveAsync(file, "one");
        Assert.All(others, o => Assert.Equal(Left, File.ReadAllText(o)));
    }

    [Fact]
    public async Task A_file_someone_has_open_stays_and_is_not_tried_again_and_again()
    {
        var (time, left) = (new ManualTime(), Leave(FilePath));
        var other = Leave(FilePath, 'b');
        var log = new ListedLog();
        var file = File_(time, log);
        await file.ReadAsync(default);
        time.Now += PlacementTemporaryFileCleanup.Settle;
        using (new FileStream(left, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // as its writer has it
        {
            await SaveAsync(file, "one");
            await SaveAsync(file, "two");
        }

        Assert.True(File.Exists(left));
        Assert.False(File.Exists(other)); // one that stays doesn't keep the others
        Assert.Equal("two", (await file.ReadAsync(default)).Content!.Text);
        var line = Assert.Single(log.Lines);
        Assert.DoesNotContain("Synthetic", line, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Links_are_not_followed_and_not_removed()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // links need a privilege there; the rule is the same code
        }

        var outside = Path.Combine(_folder, "outside.txt");
        await File.WriteAllTextAsync(outside, "keep");
        var link = FilePath + ".tmp-" + new string('a', 32);
        File.CreateSymbolicLink(link, outside);
        var real = Directory.CreateDirectory(Path.Combine(_folder, "real")).FullName;
        var inside = Leave(Path.Combine(real, "2026-10.json"));
        Directory.CreateSymbolicLink(Path.Combine(_folder, "linked"), real);

        Assert.Empty(PlacementTemporaryFiles.Find(_folder, _ => true));
        Assert.Empty(PlacementTemporaryFiles.Find(Path.Combine(_folder, "linked"), _ => true));
        Assert.Equal(0, PlacementTemporaryFiles.Remove([link]));
        Assert.True(File.Exists(link) && File.Exists(inside));
        Assert.Equal("keep", await File.ReadAllTextAsync(outside));
    }

    [Fact]
    public void Without_permission_it_stays_and_nothing_fails()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "closed")).FullName;
        var left = Leave(Path.Combine(folder, "2026-10.json"));
        File.SetUnixFileMode(left, UnixFileMode.UserRead);
        Assert.Equal(1, PlacementTemporaryFiles.Remove([left]));
        Assert.True(File.Exists(left));
        File.SetUnixFileMode(folder, UnixFileMode.None);
        Assert.Empty(PlacementTemporaryFiles.Find(folder, _ => true));
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Equal(0, PlacementTemporaryFiles.Remove([left + "-gone"]));
    }

    // ----- The folder and the records: only this computer's, only during a pass -----

    [Fact]
    public async Task A_pass_removes_only_what_this_computer_left_and_publishes_as_always()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        await a.JoinAsync();
        await a.SyncAsync();
        SyncSimulation.Deliver(a, b);
        await b.JoinAsync();
        await b.SyncAsync();
        SyncSimulation.Deliver(b, a);

        string[] ours =
        [
            Leave(Path.Combine(a.Exchange, a.Id, "2026-10.json")),
            Leave(Path.Combine(a.Exchange, a.Id, "setup.json")),
            Leave(Path.Combine(a.State, "computer.json")),
            Leave(Path.Combine(a.State, a.Id, "2026-10.json")),
        ];
        string[] stays =
        [
            Leave(Path.Combine(a.Exchange, b.Id, "2026-10.json")), // the other computer's, maybe being delivered
            Leave(Path.Combine(a.Exchange, a.Id, "my notes.json")),
            Leave(Path.Combine(a.Exchange, "2026-10.json")),
            Leave(Path.Combine(a.State, "something.json")),
        ];
        var published = a.Outbox();

        // Another process has the pass: nothing is looked at.
        using (PlacementFileLock.TryAcquire(Path.Combine(a.State, "computer.json")))
        {
            Assert.Equal(PlacementSyncStatus.Busy, (await a.SyncAsync()).Status);
            Assert.All(ours, f => Assert.True(File.Exists(f)));
        }

        Assert.Equal(PlacementSyncStatus.Completed, (await a.SyncAsync()).Status);
        Assert.All(ours, f => Assert.False(File.Exists(f)));
        Assert.All(stays, f => Assert.True(File.Exists(f)));
        Assert.All(published.Where(p => !p.Key.Contains(AtomicFileWriter.TempMarker, StringComparison.Ordinal)), p => Assert.Equal(p.Value, a.Outbox()[p.Key]));
    }

    [Fact]
    public async Task One_in_use_keeps_nothing_from_being_published_and_goes_with_a_later_pass()
    {
        var a = _cloud.Add("a");
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        await a.JoinAsync();
        await a.SyncAsync();
        var left = Leave(Path.Combine(a.Exchange, a.Id, "2026-10.json"));
        await a.SetAsync(Day, Open, "Synthetic Patel");
        using (new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.None)) // the cloud service uploads it
        {
            var pass = await a.SyncAsync();
            Assert.Equal(PlacementSyncStatus.Completed, pass.Status);
            Assert.True(pass.Published > 0);
        }

        Assert.True(File.Exists(left));
        Assert.Contains(a.Outbox(), f => !f.Key.Contains(AtomicFileWriter.TempMarker, StringComparison.Ordinal) && f.Value.Contains("Synthetic Patel", StringComparison.Ordinal));
        await a.SyncAsync();
        Assert.False(File.Exists(left));
    }

    [Fact]
    public async Task A_publication_cut_off_by_the_end_of_the_app_is_done_again_and_leaves_nothing()
    {
        var a = _cloud.Add("a");
        await a.SetAsync(Day, Open, "Synthetic Rivera");
        await a.JoinAsync();
        await a.SyncAsync();
        await a.SetAsync(Day, Open, "Synthetic Patel");
        var path = Path.Combine(a.Exchange, a.Id, "2026-10.json");
        var before = await File.ReadAllTextAsync(path);
        string? cutOff = null;
        a.Engine.Replace = (from, to) =>
        {
            if (to == path)
            {
                cutOff = from + "x"; // what a process that ends here leaves; the writer itself removes its own on an error
                File.Copy(from, cutOff);
                throw new StopException();
            }

            File.Move(from, to, overwrite: true);
        };
        await Assert.ThrowsAsync<StopException>(() => a.SyncAsync());
        var left = path + AtomicFileWriter.TempMarker + new string('c', 32);
        File.Move(cutOff!, left);
        Assert.Equal(before, await File.ReadAllTextAsync(path)); // never emptied or removed first

        a.Restart();
        Assert.Equal(PlacementSyncStatus.Completed, (await a.SyncAsync()).Status);
        Assert.False(File.Exists(left));
        Assert.Contains("Synthetic Patel", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
    }

    private sealed class ManualTime : TimeProvider
    {
        public TimeSpan Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }

    private sealed class ListedLog : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}
