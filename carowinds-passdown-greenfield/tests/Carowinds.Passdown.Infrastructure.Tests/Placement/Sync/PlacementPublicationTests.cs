using System.Diagnostics;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D2B1: publishing while another program has the published file open. Tests named "Real_" use a second process and the
/// operating system's own sharing rules, and state what each system does. Tests named "Simulated_" make the replace step answer as
/// Windows did for the owner, so the engine's handling of a refusal runs on every system. Neither is Windows evidence when run elsewhere.
/// </summary>
public sealed class PlacementPublicationTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly DateOnly NextMonth = SyncSimulation.Day.AddMonths(1);
    private static readonly PlacementField Open = PlacementField.Open("guest-services");

    private readonly SyncSimulation _cloud = new();
    private readonly HashSet<string> _blocked = [];
    private SimulatedComputer _a = null!;
    private SimulatedComputer _b = null!;

    public void Dispose() => _cloud.Dispose();

    private async Task JoinedAsync()
    {
        (_a, _b) = (_cloud.Add("a"), _cloud.Add("b"));
        foreach (var computer in new[] { _a, _b })
        {
            await computer.JoinAsync();
            _cloud.DeliverAll();
        }

        await _a.SetAsync(Day, Open, "Synthetic First");
        await _cloud.SettleAsync();
    }

    private string Own(string part) => Path.Combine(_a.Exchange, _a.Id, part + ".json");

    /// <summary>A restart of A, whose replace step is refused for the blocked files, both ways, like Windows with a reader that doesn't share deleting.</summary>
    private void RestartA(int error = 32)
    {
        _a.Restart();
        _a.Engine.Replace = (source, target) => SharedFileReplace.Replace(
            source,
            target,
            (s, t) =>
            {
                if (_blocked.Contains(t))
                {
                    throw error == 5 ? new UnauthorizedAccessException() : new IOException("in use", unchecked((int)0x80070000) | error);
                }

                File.Move(s, t, overwrite: true);
            },
            (_, _) => error);
    }

    /// <summary>Whether the state remembers a newer publication than the one in the folder.</summary>
    private bool IsPending(string part)
    {
        var state = PlacementSyncStateFormat.Read(File.ReadAllText(Path.Combine(_a.State, "computer.json"))).State!;
        return !File.Exists(Own(part)) || state.Published[part][^1].Hash != PlacementSyncFileFormat.PublicationOf(File.ReadAllText(Own(part)));
    }

    private void AssertNoTemporaryFiles() => Assert.Empty(Directory.GetFiles(_a.Root, "*.tmp-*", SearchOption.AllDirectories));

    private static Process Read(string path, FileShare share)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { typeof(PlacementWriterProcess).Assembly.Location, "read", path, $"{share}" })
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)!;
        Assert.Equal("reading", process.StandardOutput.ReadLine());
        return process;
    }

    private static async Task<string> FinishAsync(Process reader)
    {
        reader.StandardInput.WriteLine();
        var text = await reader.StandardOutput.ReadToEndAsync();
        await reader.WaitForExitAsync();
        Assert.Equal(0, reader.ExitCode);
        return text;
    }

    // ---- Real files and a reader in another process ----

    [Fact]
    public async Task Real_a_reader_that_shares_everything_does_not_stop_publishing_and_reads_one_whole_version()
    {
        await JoinedAsync();
        var old = await File.ReadAllTextAsync(Own("2026-10"));
        using var reader = Read(Own("2026-10"), FileShare.ReadWrite | FileShare.Delete);
        await _a.SetAsync(Day, Open, "Synthetic Second");
        var result = await _a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Completed, 1), (result.Status, result.Published));
        Assert.False(IsPending("2026-10"));

        // Someone who opens it now gets the new version, whole; the reader that was there before gets the old one, whole.
        var (status, _) = PlacementSyncFileFormat.Read(await File.ReadAllTextAsync(Own("2026-10")), _a.Id);
        Assert.Equal(PlacementSyncFileStatus.Valid, status);
        Assert.Equal(old, await FinishAsync(reader));
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic Second", await _b.GetAsync(Day, Open));
    }

    [Theory]
    [InlineData(FileShare.ReadWrite)] // doesn't share deleting
    [InlineData(FileShare.None)]
    public async Task Real_a_reader_that_does_not_share_never_loses_an_edit(FileShare share)
    {
        await JoinedAsync();
        var old = await File.ReadAllTextAsync(Own("2026-10"));
        using var reader = Read(Own("2026-10"), share);
        await _a.SetAsync(Day, Open, "Synthetic Second");
        var result = await _a.SyncAsync();

        // Windows refuses both. macOS and Linux have no such rule; there only "shares nothing" counts, because .NET keeps it when reading.
        var isBlocked = OperatingSystem.IsWindows() || share == FileShare.None;
        Assert.Equal(isBlocked ? (PlacementSyncStatus.Interrupted, 0) : (PlacementSyncStatus.Completed, 1), (result.Status, result.Published));
        Assert.Equal(old, await FinishAsync(reader));
        Assert.Equal(isBlocked, IsPending("2026-10"));
        AssertNoTemporaryFiles();

        _a.Restart();
        Assert.Equal(isBlocked ? 1 : 0, (await _a.SyncAsync()).Published);
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic Second", await _b.GetAsync(Day, Open));
        Assert.Empty(await _b.ConflictsAsync());
    }

    // ---- A refused replace ----

    [Theory]
    [InlineData(5)]
    [InlineData(32)]
    public async Task Simulated_many_edits_and_restarts_while_blocked_are_published_once_it_is_free(int error)
    {
        await JoinedAsync();
        var old = await File.ReadAllTextAsync(Own("2026-10"));
        _blocked.Add(Own("2026-10"));

        // More than the publications a computer remembers: its own old file must still be known as its own.
        for (var i = 0; i < PlacementSyncState.PublicationsKept + 5; i++)
        {
            RestartA(error);
            await _a.SetAsync(Day, Open, $"Synthetic {i}");
            var result = await _a.SyncAsync();
            Assert.Equal((PlacementSyncStatus.Interrupted, 0, 1), (result.Status, result.Published, result.LocalEdits));
            var again = await _a.SyncAsync();
            Assert.Equal((PlacementSyncStatus.Interrupted, 0, 0), (again.Status, again.Published, again.LocalEdits));
        }

        await _a.SetAsync(Day, PlacementField.Close("guest-services"), "Synthetic Closer");
        await _a.SetAsync(Day, Open, ""); // an intentional clear while blocked
        await _a.SyncAsync();
        Assert.Equal(old, await File.ReadAllTextAsync(Own("2026-10")));
        Assert.True(IsPending("2026-10"));
        AssertNoTemporaryFiles();

        _blocked.Clear();
        var id = _a.Id;
        RestartA(error);
        var published = await _a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Completed, 1, id), (published.Status, published.Published, _a.Id));
        Assert.False(IsPending("2026-10"));
        Assert.Equal(0, (await _a.SyncAsync()).Published);
        await _cloud.SettleAsync();
        Assert.Equal(("", "Synthetic Closer"), (await _b.GetAsync(Day, Open), await _b.GetAsync(Day, PlacementField.Close("guest-services"))));
        Assert.Empty(await _b.ConflictsAsync());
    }

    [Theory]
    [InlineData("setup")]
    [InlineData("2026-10")]
    [InlineData("2026-11")]
    public async Task Simulated_one_blocked_file_does_not_keep_the_others_from_being_published(string blocked)
    {
        await JoinedAsync();
        await _a.SetAsync(NextMonth, Open, "Synthetic Before");
        await _cloud.SettleAsync();
        _blocked.Add(Own(blocked));
        RestartA();
        await _a.EditLocationsAsync(l => [.. l, new PlacementLocation("custom-new", "Synthetic Booth")]);
        await _a.SetAsync(Day, PlacementField.Open("custom-new"), "Synthetic October");
        await _a.SetAsync(NextMonth, Open, "Synthetic November");
        var result = await _a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Interrupted, 2), (result.Status, result.Published));
        string[] parts = ["setup", "2026-10", "2026-11"];
        Assert.Equal(parts.Select(p => p == blocked), parts.Select(IsPending));

        // The other computer takes what it can; a name for a location it doesn't know yet waits and is not lost.
        _cloud.DeliverAll();
        Assert.Equal(PlacementSyncStatus.Completed, (await _b.SyncAsync()).Status);
        Assert.Equal(blocked == "2026-11" ? "Synthetic Before" : "Synthetic November", await _b.GetAsync(NextMonth, Open));

        _blocked.Clear();
        RestartA();
        Assert.Equal(1, (await _a.SyncAsync()).Published);
        await _cloud.SettleAsync();
        Assert.Equal(await _a.ShownAsync(), await _b.ShownAsync());
        Assert.Equal("Synthetic October", await _b.GetAsync(Day, PlacementField.Open("custom-new")));
        Assert.Empty(await _b.ConflictsAsync());
    }

    [Fact]
    public async Task Simulated_receiving_goes_on_and_a_conflict_stays_a_conflict_while_publishing_is_blocked()
    {
        await JoinedAsync();
        _blocked.Add(Own("2026-10"));
        RestartA();
        await _a.SetAsync(Day, Open, "Synthetic 111");
        await _b.SetAsync(Day, Open, "Synthetic 222");
        await _b.SetAsync(Day, PlacementField.Close("sales"), "Synthetic Other");
        await _b.SyncAsync();
        _cloud.DeliverAll();
        Assert.Equal(PlacementSyncStatus.Interrupted, (await _a.SyncAsync()).Status);
        Assert.Equal("Synthetic Other", await _a.GetAsync(Day, PlacementField.Close("sales")));
        Assert.Equal(2, Assert.Single(await _a.ConflictsAsync()).Candidates.Count);
        Assert.Equal(("Synthetic 111", "Synthetic 222"), (await _a.GetAsync(Day, Open), await _b.GetAsync(Day, Open)));

        // B can't know yet. It must not have been told otherwise, and learns of it once A can publish.
        _cloud.DeliverAll();
        await _b.SyncAsync();
        Assert.Empty(await _b.ConflictsAsync());
        _blocked.Clear();
        RestartA();
        await _cloud.SettleAsync();
        Assert.Equal((await _a.ConflictsAsync()).Single().Id, Assert.Single(await _b.ConflictsAsync()).Id);
        await _a.DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic 222"));
        await _cloud.SettleAsync();
        Assert.Equal(("Synthetic 222", "Synthetic 222"), (await _a.GetAsync(Day, Open), await _b.GetAsync(Day, Open)));
        Assert.Empty(await _b.ConflictsAsync());
    }

    /// <summary>The process ends right where a blocked replace would have been answered: after the temporary file, before anything else.</summary>
    [Fact]
    public async Task Simulated_a_process_that_ends_while_blocked_leaves_the_old_file_and_the_next_one_publishes()
    {
        await JoinedAsync();
        var old = await File.ReadAllTextAsync(Own("2026-10"));
        await _a.SetAsync(Day, Open, "Synthetic Second");
        _a.Engine.Replace = (source, target) =>
        {
            if (target == Own("2026-10"))
            {
                File.Copy(source, source[..^32] + $"{Guid.NewGuid():N}"); // what a killed process can't clean up
                throw new StopException();
            }

            File.Move(source, target, overwrite: true);
        };
        await Assert.ThrowsAsync<StopException>(() => _a.SyncAsync());
        Assert.Equal(old, await File.ReadAllTextAsync(Own("2026-10")));
        Assert.True(IsPending("2026-10"));

        _a.Restart();
        Assert.Equal(1, (await _a.SyncAsync()).Published);
        AssertNoTemporaryFiles();
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic Second", await _b.GetAsync(Day, Open));
        Assert.Empty(await _b.ConflictsAsync());
    }

    /// <summary>The engine's own reading must never be what stops a writer.</summary>
    [Fact]
    public async Task Real_a_file_can_be_replaced_at_any_moment_while_the_engine_reads_and_is_never_half_seen()
    {
        await JoinedAsync();
        using var stop = new CancellationTokenSource();
        var reading = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var compared = await _b.Engine.CompareAsync(_a.Folder);
                Assert.Equal((PlacementSyncStatus.Completed, 0), (compared.Status, compared.Comparison!.Skipped.Count));
            }
        });
        for (var i = 0; i < 40; i++)
        {
            await _a.SetAsync(Day, Open, $"Synthetic {i}");
            Assert.Equal((PlacementSyncStatus.Completed, 1), ((await _a.SyncAsync()) is var r ? r.Status : default, r.Published));
        }

        await stop.CancelAsync();
        await reading;
    }
}
