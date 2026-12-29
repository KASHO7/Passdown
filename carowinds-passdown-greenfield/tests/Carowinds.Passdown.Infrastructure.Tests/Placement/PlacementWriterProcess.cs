using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>
/// Phase 43D2A: what a test's second process runs (the test runner never uses this entry point):
/// <c>roster|days &lt;folder&gt; &lt;label&gt; &lt;count&gt;</c> saves that many changes; <c>hold &lt;folder&gt;</c> takes the
/// writer lock and keeps it until it is killed; <c>sync-hold</c> and <c>sync</c> do the same for, and run, synchronization passes;
/// <c>read &lt;file&gt; &lt;share&gt;</c> opens a file, waits for a line, then writes out what it reads. Only ever given a scratch folder.
/// </summary>
internal static class PlacementWriterProcess
{
    public static async Task<int> Main(string[] args)
    {
        if (args is not [var mode, var folder, ..])
        {
            return 2;
        }

        var placement = Path.Combine(folder, "admissions-placement.json");
        switch (mode)
        {
            case "hold":
                using (PlacementFileLock.TryAcquire(placement) ?? throw new IOException("busy"))
                {
                    Console.WriteLine("held");
                    await Task.Delay(Timeout.Infinite);
                }

                return 0;

            case "roster":
                var roster = new FileAdmissionsRosterStore(Path.Combine(folder, "admissions-roster.json"));
                for (var i = 0; i < int.Parse(args[3], null); i++)
                {
                    var member = new AdmissionsRosterMember($"{args[2]}-{i}", $"Synthetic {args[2]} {i}", AdmissionsRosterGroup.TeamLead, true);
                    await roster.ApplyEditAsync(new AdmissionsRosterEdit([new AdmissionsRosterChange(null, member)]));
                }

                return 0;

            case "days":
                var store = new FilePlacementStore(placement);
                for (var i = 0; i < int.Parse(args[3], null); i++)
                {
                    // Both processes write the same dates, each in its own location.
                    await store.ApplyEditAsync(new PlacementDayEdit(new DateOnly(2026, 10, 1).AddDays(i), [new PlacementFieldEdit(PlacementField.Open(args[2]), "", $"Synthetic {i}")]));
                }

                return 0;

            case "sync-hold":
                using (PlacementFileLock.TryAcquire(Path.Combine(folder, "local", "placement-sync-state", "computer.json")) ?? throw new IOException("busy"))
                {
                    Console.WriteLine("held");
                    await Task.Delay(Timeout.Infinite);
                }

                return 0;

            case "sync":
                // Phase 43D2B: passes over a simulated computer's data while the test edits and passes over the same data.
                var computer = new Sync.SimulatedComputer(folder);
                for (var i = 0; i < int.Parse(args[2], null); i++)
                {
                    if ((await computer.SyncAsync()).Status is not (PlacementSyncStatus.Completed or PlacementSyncStatus.Busy or PlacementSyncStatus.Interrupted))
                    {
                        return 1;
                    }
                }

                return 0;

            case "read":
                using (var reader = new StreamReader(new FileStream(folder, FileMode.Open, FileAccess.Read, Enum.Parse<FileShare>(args[2]), bufferSize: 1)))
                {
                    Console.WriteLine("reading");
                    Console.ReadLine();
                    Console.Write(reader.ReadToEnd());
                }

                return 0;

            default:
                return 2;
        }
    }
}
