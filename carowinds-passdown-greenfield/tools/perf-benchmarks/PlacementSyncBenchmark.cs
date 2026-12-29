using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Phase 43D2B: the Placement synchronization engine with two simulated computers, each with its own scratch copy of the folder.
/// Synthetic names; no cloud service; nothing asserted. The engine is not used by the app.
/// </summary>
internal static class PlacementSyncBenchmark
{
    private static readonly DateOnly First = new(2026, 3, 14);

    public static void Run(string scratch, int rounds)
    {
        foreach (var (name, dates, people) in new[] { ("quiet day", 1, 10), ("several weeks", 42, 40), ("200-date season", 200, 80), ("five seasons, 1,000 dates", 1000, 150) })
        {
            var root = Path.Combine(scratch, $"placement-sync-{Guid.NewGuid():N}");
            try
            {
                Console.WriteLine($"== {name}: {dates} dates, {people} people ==");
                var (a, b, c) = (new Computer(Path.Combine(root, "a")), new Computer(Path.Combine(root, "b")), new Computer(Path.Combine(root, "c")));
                a.Fill(dates, people);
                PlacementFilesBenchmark.Time("compare (nothing in the folder)", rounds, _ => PlacementFilesBenchmark.Wait(a.Engine.CompareAsync(a.Folder)));
                PlacementFilesBenchmark.Time("first publication", 1, _ => a.Join());
                a.SendTo(b);
                PlacementFilesBenchmark.Time("compare with the folder", rounds, _ => PlacementFilesBenchmark.Wait(b.Engine.CompareAsync(b.Folder)));
                PlacementFilesBenchmark.Time("first receipt of everything", 1, _ => b.Join());
                b.SendTo(a);
                a.Sync();
                PlacementFilesBenchmark.Time("pass with nothing new", rounds, _ => a.Sync());
                PlacementFilesBenchmark.Time("pass after one local edit", rounds, i =>
                {
                    a.Edit($"Synthetic {i}");
                    a.Sync();
                });
                PlacementFilesBenchmark.Time("pass that receives one edit", rounds, i =>
                {
                    a.Edit($"Synthetic Received {i}");
                    a.Sync();
                    a.SendTo(b);
                    b.Sync();
                });
                Console.WriteLine("    (the last one includes the edit and a pass on the other computer)");
                a.Edit("Synthetic 111");
                b.Edit("Synthetic 222");
                a.Sync();
                b.Sync();
                a.SendTo(b);
                PlacementFilesBenchmark.Time("pass that finds a conflict", 1, _ => b.Sync());
                PlacementFilesBenchmark.Time("list the open conflicts", rounds, _ => PlacementFilesBenchmark.Wait(b.Engine.GetConflictsAsync()));
                a.SendTo(c);
                b.SendTo(c);
                PlacementFilesBenchmark.Time("a third computer joins", 1, _ => c.Join());
                File.Delete(Path.Combine(a.Local, "state", a.Reference, "setup.json"));
                PlacementFilesBenchmark.Time("rebuild lost setup records", 1, _ => a.Sync());
                Console.WriteLine($"    local Placement files {Kilobytes(a.Local, "admissions-*.json"):N0} KB, records {Kilobytes(Path.Combine(a.Local, "state"), "*.json"):N0} KB, "
                    + $"published {Kilobytes(Path.Combine(a.Exchange, a.Reference), "*.json"):N0} KB in {Directory.GetFiles(Path.Combine(a.Exchange, a.Reference)).Length} files");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static long Kilobytes(string folder, string pattern) => Directory.GetFiles(folder, pattern, SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024;

    private sealed class Computer
    {
        private readonly FilePlacementStore _placement;
        private readonly FileAdmissionsRosterStore _roster;

        public Computer(string root)
        {
            (Local, Folder) = (Path.Combine(root, "local"), Path.Combine(root, "folder"));
            Directory.CreateDirectory(Local);
            Directory.CreateDirectory(Folder);
            _placement = new FilePlacementStore(Path.Combine(Local, "admissions-placement.json"));
            _roster = new FileAdmissionsRosterStore(Path.Combine(Local, "admissions-roster.json"));
            Engine = new PlacementSyncEngine(_placement, new FilePlacementRulesStore(Path.Combine(Local, "admissions-placement-rules.json")), _roster, Local, Path.Combine(Local, "state"));
        }

        public string Local { get; }

        public string Folder { get; }

        public string Exchange => Path.Combine(Folder, "Carowinds Operations Sync", "admissions-placement");

        public string Reference => PlacementSyncStateFormat.Read(File.ReadAllText(Path.Combine(Local, "state", "computer.json"))).State!.Computer;

        public PlacementSyncEngine Engine { get; }

        public void Fill(int dates, int people)
        {
            PlacementDay Day(int d) => new(PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic Opener {(d + n) % people}", $"Synthetic Closer {(d * n) % people}", false)).ToArray(), ["Synthetic 1", "Synthetic 2", "Synthetic 3", "Synthetic 4"]);
            PlacementFilesBenchmark.Wait(_placement.SaveDaysIfEmptyAsync(Enumerable.Range(0, dates).ToDictionary(d => First.AddDays(d + (d / 200 * 165)), Day)));
            PlacementFilesBenchmark.Wait(_roster.ApplyEditAsync(new AdmissionsRosterEdit([.. Enumerable.Range(0, people).Select(p => new AdmissionsRosterChange(null, new AdmissionsRosterMember($"p{p}", $"Synthetic Person {p}", AdmissionsRosterGroup.TeamLead, true)))])));
        }

        public void Edit(string name)
        {
            var saved = _placement.LoadDayAsync(First).GetAwaiter().GetResult().Value(PlacementField.Open("sales"));
            PlacementFilesBenchmark.Wait(_placement.ApplyEditAsync(new PlacementDayEdit(First, [new PlacementFieldEdit(PlacementField.Open("sales"), saved, name)])));
        }

        public void Join()
        {
            var compared = Engine.CompareAsync(Folder).GetAwaiter().GetResult();
            Check(Engine.JoinAsync(Folder, compared.Comparison!.Token).GetAwaiter().GetResult());
        }

        public void Sync() => Check(Engine.SyncAsync(Folder).GetAwaiter().GetResult());

        public void SendTo(Computer other)
        {
            var to = Path.Combine(other.Exchange, Reference);
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(Path.Combine(Exchange, Reference)))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
            }
        }

        private static void Check(PlacementSyncPassResult result)
        {
            if (result.Status != PlacementSyncStatus.Completed)
            {
                throw new InvalidOperationException(result.Status.ToString());
            }
        }
    }
}
