using System.Diagnostics;
using System.Runtime.InteropServices;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.PlacementSyncCheck;

/// <summary>Runs the real engine and stores for simulated computers in a scratch folder and prints one PASS or FAIL line per check.</summary>
internal static class Program
{
    private static readonly DateOnly Day = new(2026, 10, 17);
    private static readonly PlacementField Open = PlacementField.Open("guest-services");

    private static readonly List<string> Notes = [];

    public static async Task<int> Main(string[] args)
    {
        if (args is ["pass", var folder, var count])
        {
            // A second process over the same computer's data.
            var same = new Computer(folder);
            for (var i = 0; i < int.Parse(count, null); i++)
            {
                await same.Engine.SyncAsync(same.Folder);
            }

            return 0;
        }

        if (args is ["restore", var where, var backup])
        {
            // A second process that restores a backup; it is killed part-way.
            Console.WriteLine("restoring");
            await new Computer(where).Workflow.RestoreAsync(backup);
            return 0;
        }

        if (args is ["read", var file, var share])
        {
            // Another program that reads a published file.
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, Enum.Parse<FileShare>(share), bufferSize: 1));
            Console.WriteLine("reading");
            Console.ReadLine();
            Console.Write(reader.ReadToEnd());
            return 0;
        }

        Console.WriteLine("Placement synchronization engine check, version 5 (Phase 43D4A)");
        Console.WriteLine($"System:   {RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}");
        Console.WriteLine($"Program:  built for {RuntimeInformation.RuntimeIdentifier}, file is {ProgramMachine()}, process runs as {RuntimeInformation.ProcessArchitecture}"
            + (RuntimeInformation.ProcessArchitecture == RuntimeInformation.OSArchitecture ? " (native)" : " (emulated by the system)") + $", .NET {Environment.Version}");
        Console.WriteLine("Synthetic names in a temporary folder. No app data, no OneDrive, no network.");
        var root = Directory.CreateTempSubdirectory("placement-sync-check-").FullName;
        Console.WriteLine($"Disk:     {DiskFormat(root)}");
        Console.WriteLine();
        Probe(Path.Combine(root, "probe"));
        Console.WriteLine();
        var failed = 0;
        var checks = new (string Name, Func<string, Task> Run)[]
        {
            ("publish and receive everything", PublishAndReceiveAsync),
            ("replace a published file while another program is reading it", ReplaceWhileReadAsync),
            ("a published file held open without sharing is retried", RetryLockedFileAsync), // was one reader; now two kinds
            ("separate changes on two computers merge", MergeAsync),
            ("the same field on two computers: lasting conflict, then a decision", ConflictAsync),
            ("a cleared name stays cleared when an old file arrives late", ClearAsync),
            ("a half-arrived file is skipped, then used when complete", PartialAsync),
            ("two processes over the same data lose nothing", TwoProcessesAsync),
            ("a pass killed at any moment is finished by the next", KilledAsync),
            ("one blocked file does not hold back the others", OneBlockedFileAsync),
            ("two locations combined by choice: nothing lost, a late file does not split them", LocationsAsync),
            ("a folder that can't be verified is neither read in nor written to", UnverifiedFolderAsync),
            ("five usable backups and one damaged one are kept", BackupsAsync),
            ("a restore killed at any moment is noticed and finished", RestoreKilledAsync),
            ("temporary files of a cut-off write go; files in use or not ours stay", LeftoversAsync),
            ("a restore no backup can finish: kept only when the files belong together", NoBackupAsync),
        };
        try
        {
            for (var i = 0; i < checks.Length; i++)
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    await checks[i].Run(Path.Combine(root, $"{i + 1}"));
                    Console.WriteLine($"PASS  {i + 1}. {checks[i].Name} ({watch.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"FAIL  {i + 1}. {checks[i].Name}: {ex.GetType().Name}{(ex is IOException or UnauthorizedAccessException ? $", system error {SharedFileReplace.ErrorOf(ex)}" : "")}: {ex.Message.Replace(root, "<test folder>", StringComparison.OrdinalIgnoreCase)}");
                }

                foreach (var note in Notes)
                {
                    Console.WriteLine($"         check {i + 1}: {note}");
                }

                Notes.Clear();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        Console.WriteLine(failed == 0 ? $"All {checks.Length} checks passed." : $"{failed} of {checks.Length} checks FAILED.");
        if (args.Length == 0 && !Console.IsInputRedirected)
        {
            Console.WriteLine("Press Enter to close.");
            Console.ReadLine();
        }

        return failed == 0 ? 0 : 1;
    }

    /// <summary>What the system itself answers when a file is replaced while something has it open. Information, not a check.</summary>
    private static void Probe(string folder)
    {
        Directory.CreateDirectory(folder);
        Console.WriteLine("Replacing a file that another handle has open for reading:");
        foreach (var (name, share) in new (string, FileShare?)[]
        {
            ("nobody has it open", null),
            ("reader shares everything", FileShare.ReadWrite | FileShare.Delete),
            ("reader doesn't share deleting", FileShare.ReadWrite),
            ("reader shares nothing", FileShare.None),
        })
        {
            var ordinary = Try(folder, share, (source, target) =>
            {
                try
                {
                    File.Move(source, target, overwrite: true);
                    return 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return SharedFileReplace.ErrorOf(ex);
                }
            });
            var posix = OperatingSystem.IsWindows() ? Try(folder, share, SharedFileReplace.PosixRename) : "not used on this system";
            Console.WriteLine($"  {name}: ordinary replace {ordinary}; POSIX rename {posix}");
        }
    }

    private static string Try(string folder, FileShare? share, Func<string, string, int> replace)
    {
        var (source, target) = (Path.Combine(folder, $"{Guid.NewGuid():N}"), Path.Combine(folder, $"{Guid.NewGuid():N}"));
        File.WriteAllText(source, "new");
        File.WriteAllText(target, "old");
        int error;
        var kept = "old";
        using (var reader = share is { } s ? new FileStream(target, FileMode.Open, FileAccess.Read, s) : null)
        {
            error = replace(source, target);
            if (reader is not null)
            {
                kept = new StreamReader(reader).ReadToEnd();
            }
        }

        var whole = kept == "old" && File.ReadAllText(target) == (error == 0 ? "new" : "old") && File.Exists(source) == (error != 0);
        return SharedFileReplace.Describe(error) + (whole ? "" : ", AND THE CONTENTS ARE NOT AS EXPECTED");
    }

    private static string ProgramMachine()
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(Environment.ProcessPath!));
            if (reader.ReadUInt16() != 0x5A4D)
            {
                return "not a Windows program";
            }

            reader.BaseStream.Position = 0x3C;
            reader.BaseStream.Position = reader.ReadInt32() + 4;
            return reader.ReadUInt16() switch { 0x8664 => "x64 (8664)", 0xAA64 => "Arm64 (AA64)", var other => $"{other:X4}" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    private static string DiskFormat(string root)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(root)!).DriveFormat;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    private static async Task<(Computer A, Computer B)> TwoAsync(string root)
    {
        var (a, b) = (new Computer(Path.Combine(root, "a")), new Computer(Path.Combine(root, "b")));
        await a.JoinAsync();
        a.SendTo(b);
        await b.JoinAsync();
        b.SendTo(a);
        await SettleAsync(a, b);
        return (a, b);
    }

    private static async Task SettleAsync(Computer a, Computer b)
    {
        for (var i = 0; i < 4; i++)
        {
            Equal(PlacementSyncStatus.Completed, (await a.Engine.SyncAsync(a.Folder)).Status);
            a.SendTo(b);
            Equal(PlacementSyncStatus.Completed, (await b.Engine.SyncAsync(b.Folder)).Status);
            b.SendTo(a);
        }
    }

    private static async Task PublishAndReceiveAsync(string root)
    {
        var (a, b) = (new Computer(Path.Combine(root, "a")), new Computer(Path.Combine(root, "b")));
        for (var i = 0; i < 60; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, $"Synthetic {i}");
        }

        await a.Roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember("p1", "Synthetic One", AdmissionsRosterGroup.TeamLead, true))]));
        await a.JoinAsync();
        a.SendTo(b);
        await b.JoinAsync();
        Equal("Synthetic 59", await b.GetAsync(Day.AddDays(59), Open));
        Equal(1, (await b.Roster.LoadAsync()).Roster.Members.Count);
        Equal(0, Directory.GetFiles(root, "*.tmp-*", SearchOption.AllDirectories).Length);
    }

    private static Task ReplaceWhileReadAsync(string root) => PublishWhileReadAsync(root, FileShare.ReadWrite | FileShare.Delete, "shares reading, writing and deleting", _ => false);

    /// <summary>.NET keeps "shares nothing" on every system; not sharing deleting only matters on Windows.</summary>
    private static async Task RetryLockedFileAsync(string root)
    {
        await PublishWhileReadAsync(Path.Combine(root, "delete"), FileShare.ReadWrite, "doesn't share deleting", windows => windows);
        await PublishWhileReadAsync(Path.Combine(root, "none"), FileShare.None, "shares nothing", _ => true);
    }

    /// <summary>A second program has the published file open while a newer version is published, twice, with a restart.</summary>
    private static async Task PublishWhileReadAsync(string root, FileShare share, string reader, Func<bool, bool> blockedOn)
    {
        var isBlocked = blockedOn(OperatingSystem.IsWindows());
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        var file = a.OwnFile("2026-10.json");
        var old = await File.ReadAllTextAsync(file);
        using var other = Start("read", file, $"{share}");
        Equal("reading", await other.StandardOutput.ReadLineAsync());
        Notes.Add($"another program has the file open and {reader}");

        await a.SetAsync(Day, Open, "Synthetic B");
        var first = await a.Engine.SyncAsync(a.Folder);
        Notes.Add($"pass while it is open: {first.Status}, {first.Published} published");
        a = new Computer(a.Root); // a restart
        await a.SetAsync(Day, PlacementField.Close("guest-services"), "Synthetic C");
        var second = await a.Engine.SyncAsync(a.Folder);
        Notes.Add($"restart, another edit, next pass: {second.Status}, {second.Published} published");

        await other.StandardInput.WriteLineAsync();
        var seen = await other.StandardOutput.ReadToEndAsync();
        await other.WaitForExitAsync();
        var isPrevious = await File.ReadAllTextAsync(file) == old;
        var isPending = a.IsPending("2026-10");
        Notes.Add($"the other program read the whole previous file: {YesNo(seen == old)}; the folder has the previous file, whole: {YesNo(isPrevious)}; newer one still pending: {YesNo(isPending)}");
        var expected = isBlocked ? (PlacementSyncStatus.Interrupted, 0) : (PlacementSyncStatus.Completed, 1);
        Equal(expected, (first.Status, first.Published));
        Equal(expected, (second.Status, second.Published));
        Equal((true, isBlocked, isBlocked), (seen == old, isPrevious, isPending));
        Equal(0, Directory.GetFiles(root, "*.tmp-*", SearchOption.AllDirectories).Length);

        a = new Computer(a.Root);
        var third = await a.Engine.SyncAsync(a.Folder);
        Notes.Add($"pass after it was closed: {third.Status}, {third.Published} published; still pending: {YesNo(a.IsPending("2026-10"))}");
        Equal((PlacementSyncStatus.Completed, isBlocked ? 1 : 0, false), (third.Status, third.Published, a.IsPending("2026-10")));
        await SettleAsync(a, b);
        Equal("Synthetic B/Synthetic C/0", $"{await b.GetAsync(Day, Open)}/{await b.GetAsync(Day, PlacementField.Close("guest-services"))}/{(await b.Engine.GetConflictsAsync())!.Count}");
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static async Task OneBlockedFileAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SetAsync(Day.AddMonths(1), Open, "Synthetic A");
        await a.SyncAsync();
        using (new FileStream(a.OwnFile("setup.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(a.OwnFile("2026-10.json"), FileMode.Open, FileAccess.Read, OperatingSystem.IsWindows() ? FileShare.ReadWrite : FileShare.None))
        {
            await a.SetAsync(Day, Open, "Synthetic B");
            await a.SetAsync(Day.AddMonths(1), Open, "Synthetic B");
            await a.Roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember("p1", "Synthetic One", AdmissionsRosterGroup.TeamLead, true))]));
            var held = await a.Engine.SyncAsync(a.Folder);
            Notes.Add($"setup and October blocked, November free: {held.Status}, {held.Published} published; November still pending: {YesNo(a.IsPending("2026-11"))}");
            Equal((PlacementSyncStatus.Interrupted, 1), (held.Status, held.Published));
            Equal(false, a.IsPending("2026-11"));
        }

        // Asked after closing: a locked file can't be read.
        Notes.Add($"both closed; still pending: setup {YesNo(a.IsPending("setup"))}, October {YesNo(a.IsPending("2026-10"))}");
        Equal((true, true), (a.IsPending("setup"), a.IsPending("2026-10")));

        var freed = await a.Engine.SyncAsync(a.Folder);
        Notes.Add($"pass after both were closed: {freed.Status}, {freed.Published} published");
        Equal((PlacementSyncStatus.Completed, 2), (freed.Status, freed.Published));
        await SettleAsync(a, b);
        Equal("Synthetic B/Synthetic B/1", $"{await b.GetAsync(Day, Open)}/{await b.GetAsync(Day.AddMonths(1), Open)}/{(await b.Roster.LoadAsync()).Roster.Members.Count}");
    }

    private static async Task MergeAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic A");
        await b.SetAsync(Day, PlacementField.Close("guest-services"), "Synthetic B");
        await a.SyncAsync();
        await b.SyncAsync();
        a.SendTo(b);
        b.SendTo(a);
        await SettleAsync(a, b);
        Equal("Synthetic A/Synthetic B", $"{await b.GetAsync(Day, Open)}/{await a.GetAsync(Day, PlacementField.Close("guest-services"))}");
    }

    private static async Task ConflictAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic 111");
        await b.SetAsync(Day, Open, "Synthetic 222");
        await a.SyncAsync();
        await b.SyncAsync();
        var old = a.Copy();
        a.SendTo(b);
        b.SendTo(a);
        await SettleAsync(a, b);
        a = new Computer(a.Root); // a restart
        var conflict = (await a.Engine.GetConflictsAsync())!.Single();
        Equal(2, conflict.Candidates.Count);
        Equal("Synthetic 111/Synthetic 222", $"{await a.GetAsync(Day, Open)}/{await b.GetAsync(Day, Open)}");
        Equal(PlacementSyncDecisionStatus.Decided, (await a.Engine.DecideAsync(a.Folder, conflict.Id, conflict.Token, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic 222"))).Status);
        a.SendTo(b);
        await SettleAsync(a, b);
        a.SendTo(b, old);
        await b.SyncAsync();
        Equal("Synthetic 222/Synthetic 222/0", $"{await a.GetAsync(Day, Open)}/{await b.GetAsync(Day, Open)}/{(await b.Engine.GetConflictsAsync())!.Count}");
    }

    private static async Task ClearAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic A");
        await SettleAsync(a, b);
        var old = a.Copy();
        await a.SetAsync(Day, Open, "");
        await SettleAsync(a, b);
        a.SendTo(b, old);
        await b.SyncAsync();
        Equal("", await b.GetAsync(Day, Open));
    }

    private static async Task PartialAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        a.SendTo(b, a.Copy().ToDictionary(f => f.Key, f => f.Key.StartsWith("2026", StringComparison.Ordinal) ? f.Value[..(f.Value.Length / 2)] : f.Value));
        Equal(PlacementSyncFileStatus.Incomplete, (await b.Engine.SyncAsync(b.Folder)).Skipped.Single().Status);
        Equal("", await b.GetAsync(Day, Open));
        a.SendTo(b);
        await b.SyncAsync();
        Equal("Synthetic A", await b.GetAsync(Day, Open));
    }

    private static async Task TwoProcessesAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        using var other = Start("pass", a.Root, "25");
        for (var i = 0; i < 25; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, $"Synthetic {i}");
            await a.Engine.SyncAsync(a.Folder);
        }

        await other.WaitForExitAsync();
        Equal(0, other.ExitCode);
        await SettleAsync(a, b);
        for (var i = 0; i < 25; i++)
        {
            Equal($"Synthetic {i}", await b.GetAsync(Day.AddDays(i), Open));
        }
    }

    private static async Task KilledAsync(string root)
    {
        var (a, b) = await TwoAsync(root);
        for (var i = 0; i < 8; i++)
        {
            await b.SetAsync(Day.AddDays(i), Open, $"Synthetic {i}");
            await b.SyncAsync();
            b.SendTo(a);
            using var process = Start("pass", a.Root, "1000");
            await Task.Delay(150 + (i * 31));
            process.Kill();
            await process.WaitForExitAsync();
        }

        await SettleAsync(a, b);
        Equal("Synthetic 7", await a.GetAsync(Day.AddDays(7), Open));
        Equal(0, (await a.Engine.GetConflictsAsync())!.Count);
    }

    private static async Task LocationsAsync(string root)
    {
        var (a, b) = (new Computer(Path.Combine(root, "a")), new Computer(Path.Combine(root, "b")));
        var (mine, theirs) = ("custom-" + new string('a', 32), "custom-" + new string('b', 32));
        foreach (var (computer, id, name) in new[] { (a, mine, "Synthetic A"), (b, theirs, "Synthetic B") })
        {
            await computer.AddLocationAsync(id, "Synthetic Kiosk");
            await computer.SetAsync(Day, PlacementField.Open(id), name);
        }

        await a.SetAsync(Day.AddDays(1), PlacementField.Open(mine), "Synthetic C");
        await b.SetAsync(Day.AddDays(2), PlacementField.Open(theirs), "Synthetic D");
        await a.ConfirmAsync(a.Folder);
        var late = a.Copy();
        a.SendTo(b);
        await b.ConfirmAsync(b.Folder);
        Equal(2, await b.CountAsync("Synthetic Kiosk")); // the same name decides nothing
        var merge = (await b.Workflow.GetReviewAsync())!.SamePlaces.Single();
        Equal(PlacementSyncStatus.Completed, (await b.Workflow.CombineAsync(b.Folder, merge)).Status);
        b.SendTo(a);
        await SettleAsync(a, b);
        a.SendTo(b, late);
        await b.SyncAsync();
        a.SendTo(b);
        await SettleAsync(a, b);
        foreach (var computer in new[] { a, b })
        {
            Equal(1, await computer.CountAsync("Synthetic Kiosk"));
            var row = await computer.IdOfAsync("Synthetic Kiosk");
            Equal("Synthetic C/Synthetic D", $"{await computer.GetAsync(Day.AddDays(1), PlacementField.Open(row))}/{await computer.GetAsync(Day.AddDays(2), PlacementField.Open(row))}");
            var conflict = (await computer.Engine.GetConflictsAsync())!.Single();
            Equal("Synthetic A/Synthetic B", string.Join('/', conflict.Candidates.Select(c => c.Value).Order(StringComparer.Ordinal)));
        }
    }

    private static async Task UnverifiedFolderAsync(string root)
    {
        var a = new Computer(Path.Combine(root, "a"));
        await a.SetAsync(Day, Open, "Synthetic A");
        var drive = Path.Combine(root, "drive");
        var original = Directory.CreateDirectory(Path.Combine(drive, "sync")).FullName;
        await a.ConfirmAsync(original);
        var moved = Path.Combine(drive, "renamed");
        Directory.Move(original, moved);
        Equal(PlacementSyncStatus.Completed, (await a.Workflow.FinishAsync(moved)).Status); // seen to be gone from its own place: a move

        var copy = Path.Combine(root, "copy");
        foreach (var file in Directory.GetFiles(moved, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(moved, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        Equal(PlacementSyncDestinationStatus.Copy, (await a.Workflow.LookAsync(copy)).Destination.Status);
        Directory.Move(drive, drive + "-disconnected");
        Equal(PlacementSyncDestinationStatus.Unverified, (await a.Workflow.LookAsync(copy)).Destination.Status);
        Equal(PlacementSyncDestinationStatus.Unavailable, (await a.Workflow.LookAsync(moved)).Destination.Status);
        await a.SetAsync(Day, Open, "Synthetic B");
        var before = Content(copy);
        var refused = await a.Workflow.FinishAsync(copy);
        Notes.Add($"pass without confirming: {refused.Status}");
        Equal((false, before), (refused.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted, Content(copy)));
        await a.ConfirmAsync(copy);
        Equal(false, before == Content(copy));
    }

    private static async Task BackupsAsync(string root)
    {
        var a = new Computer(Path.Combine(root, "a"));
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.ConfirmAsync(a.Folder);
        for (var i = 0; i < 8; i++)
        {
            await a.SetAsync(Day, Open, $"Synthetic {i}");
            Equal(PlacementRestoreStatus.Restored, await a.Workflow.RestoreAsync((await a.Workflow.ListBackupsAsync()).First(b => b.IsUsable).Id));
            if (i is 3 or 5)
            {
                await File.AppendAllTextAsync(Path.Combine(a.Backups, (await a.Workflow.ListBackupsAsync()).Last(b => b.IsUsable).Id, "admissions-placement.json"), " ");
            }
        }

        var list = await a.Workflow.ListBackupsAsync();
        Equal((5, 1), (list.Count(b => b.IsUsable), list.Count(b => !b.IsUsable)));
        Equal(PlacementRestoreStatus.BackupUnusable, await a.Workflow.RestoreAsync(list.Single(b => !b.IsUsable).Id));
    }

    private static async Task RestoreKilledAsync(string root)
    {
        var a = new Computer(Path.Combine(root, "a"));
        for (var i = 0; i < 400; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, "Synthetic Old");
        }

        await a.ConfirmAsync(a.Folder);
        var backup = (await a.Workflow.ListBackupsAsync()).Single().Id;
        var kept = Path.Combine(root, "backup");
        Directory.CreateDirectory(kept);
        foreach (var file in Directory.GetFiles(Path.Combine(a.Backups, backup)))
        {
            File.Copy(file, Path.Combine(kept, Path.GetFileName(file)));
        }

        var unfinished = 0;
        for (var i = 0; i < 12; i++)
        {
            // The same starting point each time: newer names and a roster that the backup doesn't have, and the first backup.
            await a.SetAsync(Day, Open, $"Synthetic New {i}");
            await a.Roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember($"p{i}", $"Synthetic {i}", AdmissionsRosterGroup.TeamLead, true))]));
            if (!Directory.Exists(Path.Combine(a.Backups, backup)))
            {
                Directory.CreateDirectory(Path.Combine(a.Backups, backup));
                foreach (var file in Directory.GetFiles(kept))
                {
                    File.Copy(file, Path.Combine(a.Backups, backup, Path.GetFileName(file)));
                }
            }

            using var process = Start("restore", a.Root, backup);
            await process.StandardOutput.ReadLineAsync();
            var note = Path.Combine(a.Root, "local", "placement-sync-state", "restore.json"); // written just before the first file is replaced
            var watch = Stopwatch.StartNew();
            while (!File.Exists(note) && !process.HasExited && watch.ElapsedMilliseconds < 10_000)
            {
                Thread.SpinWait(200);
            }

            for (watch.Restart(); watch.ElapsedMilliseconds < i % 6;)
            {
                Thread.SpinWait(200);
            }

            process.Kill();
            await process.WaitForExitAsync();
            a = new Computer(a.Root);
            if (a.Recovery.Check() != PlacementRestoreState.None)
            {
                unfinished++;
                Equal(PlacementSyncStatus.RestoreUnfinished, (await a.Workflow.CompareAsync(a.Folder)).Status);
                Equal(PlacementRestoreStatus.Restored, await a.Recovery.FinishAsync());
                Equal(PlacementRestoreState.None, a.Recovery.Check());
            }

            // Wholly from before or wholly restored; never some of each.
            var (name, people) = (await a.GetAsync(Day, Open), (await a.Roster.LoadAsync()).Roster.Members.Count);
            Equal(true, (name == "Synthetic Old" && people == 0) || (name == $"Synthetic New {i}" && people > 0));
            Equal("Synthetic Old", await a.GetAsync(Day.AddDays(399), Open));
        }

        Notes.Add($"12 restores killed; {unfinished} were unfinished, noticed and then finished");
        Equal(true, unfinished > 0); // otherwise nothing was tested
    }

    /// <summary>Phase 43D4A. Waits a little over ten seconds, as long as the app does before it removes a leftover beside its own data.</summary>
    private static async Task LeftoversAsync(string root)
    {
        var a = new Computer(Path.Combine(root, "a"));
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.ConfirmAsync(a.Folder);
        var state = Path.GetDirectoryName(Directory.GetFiles(Path.Combine(a.Root, "local", "placement-sync-state"), "2026-10.json", SearchOption.AllDirectories).Single())!;
        var local = Path.Combine(a.Root, "local");
        string[] ours = [Path.Combine(local, Leftover("admissions-placement.json")), Path.Combine(state, Leftover("2026-10.json")), a.OwnFile(Leftover("2026-10.json"))];
        string[] foreign = [Path.Combine(local, "notes.tmp-1"), Path.Combine(state, Leftover("notes.json")), a.OwnFile("2026-10.json.tmp-short")];
        var inUse = Path.Combine(state, Leftover("setup.json"));
        foreach (var file in ours.Concat(foreign).Append(inUse))
        {
            await File.WriteAllTextAsync(file, "{");
        }

        a = new Computer(a.Root); // the app was started again
        await a.GetAsync(Day, Open);
        using (var other = Start("read", inUse, nameof(FileShare.None)))
        {
            await other.StandardOutput.ReadLineAsync();
            await Task.Delay(10_500);
            await a.SetAsync(Day, Open, "Synthetic B");
            await a.SyncAsync();
            Equal((0, foreign.Length, true), (ours.Count(File.Exists), foreign.Count(File.Exists), File.Exists(inUse)));
            await other.StandardInput.WriteLineAsync();
            await other.WaitForExitAsync();
        }

        a = new Computer(a.Root);
        await a.SetAsync(Day, Open, "Synthetic C");
        await a.SyncAsync();
        Equal((foreign.Length, false, "Synthetic C"), (foreign.Count(File.Exists), File.Exists(inUse), await a.GetAsync(Day, Open)));
        Notes.Add("three leftovers removed, three other files kept; one in use kept, then removed after it was closed");

        static string Leftover(string name) => $"{name}.tmp-{Guid.NewGuid():N}";
    }

    /// <summary>Phase 43D4A.</summary>
    private static async Task NoBackupAsync(string root)
    {
        var (kept, refused) = (0, 0);
        for (var i = 0; i < 9; i++)
        {
            var a = new Computer(Path.Combine(root, $"{i}"));
            await a.SetAsync(Day, Open, "Synthetic Old");
            await a.ConfirmAsync(a.Folder);
            await a.SetAsync(Day, Open, "Synthetic New");
            await a.Roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember("p", "Synthetic P", AdmissionsRosterGroup.TeamLead, true))]));
            var note = Path.Combine(a.Root, "local", "placement-sync-state", "restore.json");
            using (var process = Start("restore", a.Root, (await a.Workflow.ListBackupsAsync()).Single().Id))
            {
                await process.StandardOutput.ReadLineAsync();
                var watch = Stopwatch.StartNew();
                while (!File.Exists(note) && !process.HasExited && watch.ElapsedMilliseconds < 10_000)
                {
                    Thread.SpinWait(50);
                }

                process.Kill();
                await process.WaitForExitAsync();
            }

            a = new Computer(a.Root);
            if (a.Recovery.Check() == PlacementRestoreState.None)
            {
                continue; // finished before it was stopped
            }

            if (i == 8)
            {
                await a.Roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, new AdmissionsRosterMember("q", "Synthetic Q", AdmissionsRosterGroup.TeamLead, true))])); // from no saved state
            }

            foreach (var file in Directory.GetFiles(a.Backups, "admissions-*.json", SearchOption.AllDirectories))
            {
                await File.WriteAllTextAsync(file, "{");
            }

            var belong = i < 8 && await a.GetAsync(Day, Open) == "Synthetic Old" == ((await a.Roster.LoadAsync()).Roster.Members.Count == 0);
            var (folder, before) = (Content(a.Folder), await a.GetAsync(Day, Open));
            var found = await a.Workflow.CheckCurrentDataAsync();
            Equal(belong ? PlacementCurrentDataStatus.Ready : PlacementCurrentDataStatus.NotConsistent, found.Status);
            if (belong)
            {
                kept++;
                Equal(PlacementRestoreStatus.CurrentKept, await a.Workflow.KeepCurrentDataAsync(found.Token!));
            }
            else
            {
                refused++;
            }

            Equal((belong ? PlacementRestoreState.None : PlacementRestoreState.Unfinished, before, folder), (a.Recovery.Check(), await a.GetAsync(Day, Open), Content(a.Folder)));
        }

        Notes.Add($"{kept} kept, {refused} refused because the files don't belong together");
        Equal(true, kept > 0 && refused > 0); // otherwise nothing was tested
    }

    private static string Content(string folder) => string.Join('\n', Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => Path.GetRelativePath(folder, f) + File.ReadAllText(f)));

    private static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
        {
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Carowinds.PlacementSyncCheck.dll"));
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"expected {expected}, found {actual}");
        }
    }

    private sealed class Computer
    {
        private readonly FilePlacementStore _placement;

        public Computer(string root)
        {
            Root = root;
            var local = Path.Combine(root, "local");
            Directory.CreateDirectory(local);
            Directory.CreateDirectory(Folder);
            _placement = new FilePlacementStore(Path.Combine(local, "admissions-placement.json"));
            Roster = new FileAdmissionsRosterStore(Path.Combine(local, "admissions-roster.json"));
            var rules = new FilePlacementRulesStore(Path.Combine(local, "admissions-placement-rules.json"));
            Engine = new PlacementSyncEngine(_placement, rules, Roster, local, Path.Combine(local, "placement-sync-state"), logger: new NoteLogger());
            Workflow = new PlacementSyncWorkflow(_placement, rules, Roster, local, Path.Combine(local, "placement-sync-state"), Backups);
            Recovery = new PlacementRestoreRecovery(Path.Combine(local, "placement-sync-state"), (startAgain, stop) => Workflow.FinishRestoreAsync(startAgain, stop));
        }

        public string Root { get; }

        public string Folder => Path.Combine(Root, "folder");

        public FileAdmissionsRosterStore Roster { get; }

        public PlacementSyncEngine Engine { get; }

        public PlacementSyncWorkflow Workflow { get; }

        public PlacementRestoreRecovery Recovery { get; }

        public string Backups => Path.Combine(Root, "local", "placement-backups");

        private string Exchange => Path.Combine(Folder, "Carowinds Operations Sync", "admissions-placement");

        private string Reference => PlacementSyncStateFormat.Read(File.ReadAllText(Path.Combine(Root, "local", "placement-sync-state", "computer.json"))).State!.Computer;

        /// <summary>Whether the engine's record has a newer version of the file than the folder.</summary>
        public bool IsPending(string part)
        {
            var state = PlacementSyncStateFormat.Read(File.ReadAllText(Path.Combine(Root, "local", "placement-sync-state", "computer.json"))).State!;
            return state.Published[part][^1].Hash != PlacementSyncFileFormat.PublicationOf(File.ReadAllText(OwnFile(part + ".json")));
        }

        public string OwnFile(string name) => Path.Combine(Exchange, Reference, name);

        public async Task SetAsync(DateOnly date, PlacementField field, string value) =>
            await _placement.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, await GetAsync(date, field), value)]));

        public async Task<string> GetAsync(DateOnly date, PlacementField field) => (await _placement.LoadDayAsync(date)).Value(field);

        public async Task AddLocationAsync(string id, string name)
        {
            var before = await _placement.LoadLocationsAsync();
            await _placement.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, [.. before, new PlacementLocation(id, name)]));
        }

        public async Task<int> CountAsync(string name) => (await _placement.LoadLocationsAsync()).Count(l => l.Name == name);

        public async Task<string> IdOfAsync(string name) => (await _placement.LoadLocationsAsync()).Single(l => l.Name == name).Id;

        public async Task ConfirmAsync(string folder) => Equal(PlacementSyncStatus.Completed, (await Workflow.ConfirmAsync(await Workflow.CompareAsync(folder))).Status);

        public async Task JoinAsync() =>
            Equal(PlacementSyncStatus.Completed, (await Engine.JoinAsync(Folder, (await Engine.CompareAsync(Folder)).Comparison!.Token)).Status);

        public async Task SyncAsync() => Equal(PlacementSyncStatus.Completed, (await Engine.SyncAsync(Folder)).Status);

        public Dictionary<string, string> Copy() => Directory.GetFiles(Path.Combine(Exchange, Reference), "*.json").ToDictionary(f => Path.GetFileName(f), File.ReadAllText);

        public void SendTo(Computer other, Dictionary<string, string>? files = null)
        {
            var to = Path.Combine(other.Exchange, Reference);
            Directory.CreateDirectory(to);
            foreach (var (name, text) in files ?? Copy())
            {
                File.WriteAllText(Path.Combine(to, name), text);
            }
        }
    }

    /// <summary>Shows the engine's own warnings (states and system error codes; it logs no names).</summary>
    private sealed class NoteLogger : ILogger<PlacementSyncEngine>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Notes.Add($"engine: {formatter(state, exception)}");
            }
        }
    }
}
