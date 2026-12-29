using System.Diagnostics;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Phase 43D4: what Placement Sync adds while the app runs — starting with it off and on, a pass with nothing new, publishing one saved
/// edit, taking in one received change, showing it on an open Day, and the closing contribution. Two simulated computers with a 200-date
/// season over real files; the timers never fire by themselves. Synthetic; nothing asserted.
/// </summary>
internal static class PlacementSyncCoordinatorBenchmark
{
    private static readonly DateOnly First = new(2026, 3, 14);
    private static readonly PlacementField Field = PlacementField.Close("guest-services");

    public static void Run(string scratch, int rounds)
    {
        var root = Path.Combine(scratch, $"placement-sync-coordinator-{Guid.NewGuid():N}");
        try
        {
            Console.WriteLine("== 200-date season, two computers ==");
            var a = new Computer(Path.Combine(root, "a"), 200);
            var b = new Computer(Path.Combine(root, "b"), 200);
            a.Confirm();
            Copy(a.Folder, b.Folder);
            b.Confirm();
            Copy(b.Folder, a.Folder);
            Get(a.Workflow.FinishAsync(a.Folder));

            PlacementFilesBenchmark.Time("start with Placement Sync off", rounds, _ => Stop(Start(b, on: false)));
            PlacementFilesBenchmark.Time("start with it on, through the first pass (nothing new)", rounds, _ => Stop(Start(b, on: true, untilDone: true)));
            var coordinator = Start(b, on: true, untilDone: true);
            PlacementFilesBenchmark.Time("a pass with nothing new (Sync Now)", rounds, _ => PlacementFilesBenchmark.Wait(coordinator.SyncNowAsync()));
            PlacementFilesBenchmark.Time("save one name and publish it (Sync Now)", rounds, i =>
            {
                b.Save(First.AddDays(i % 150), $"Synthetic Local {i}");
                PlacementFilesBenchmark.Wait(coordinator.SyncNowAsync());
            });
            PlacementFilesBenchmark.Time("take in one name from the other computer", rounds, i =>
            {
                a.Save(First.AddDays(160 + (i % 30)), $"Synthetic Received {i}");
                Get(a.Workflow.FinishAsync(a.Folder));
                Copy(a.Folder, b.Folder);
                PlacementFilesBenchmark.Wait(coordinator.SyncNowAsync());
            });
            Stop(coordinator);

            // An open Day shows a received name in place.
            var day = First.AddDays(199);
            var placement = new PlacementViewModel(
                b.Store, null, null, null,
                _ => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(new Dictionary<DateOnly, PlacementParkDay> { [day] = new(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM") }),
                () => day, delay: (_, token) => Task.Delay(Timeout.Infinite, token), renderPng: _ => [1]);
            PlacementFilesBenchmark.Wait(placement.ActivateAsync());
            PlacementFilesBenchmark.Time("[UI thread] an open Day shows a received name", rounds, i =>
            {
                var name = $"Synthetic Shown {i}";
                var saved = Get(b.Store.LoadDayAsync(day)).Value(Field);
                Get(new FilePlacementStore(b.StorePath).ApplyEditAsync(new PlacementDayEdit(day, [new PlacementFieldEdit(Field, saved, name)])));
                placement.Receive(new PlacementSyncReceivedEventArgs([$"day/{day:yyyy-MM-dd}/x"]));
                var row = placement.DayEditor!.Rows.Single(r => r.LocationId == Field.LocationId);
                var started = Stopwatch.StartNew();
                while (row.Close != name && started.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Yield();
                }
            });

            var closing = Enumerable.Range(0, Math.Min(rounds, 10)).Select(i =>
            {
                var c = Start(b, on: true, untilDone: true);
                b.Save(First.AddDays(i), $"Synthetic Closing {i}");
                return c;
            }).ToArray();
            PlacementFilesBenchmark.Time("closing with one saved change waiting (limit 2 s)", closing.Length, i => PlacementFilesBenchmark.Wait(closing[i].StopAsync(PlacementSyncCoordinator.ClosingLimit)));
            var idle = Enumerable.Range(0, rounds).Select(_ => Start(b, on: true, untilDone: true)).ToArray();
            PlacementFilesBenchmark.Time("closing with nothing waiting", rounds, i => PlacementFilesBenchmark.Wait(idle[i].StopAsync(PlacementSyncCoordinator.ClosingLimit)));
            Corrections(b, rounds);
            Recovery(Path.Combine(root, "c"), rounds);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Phase 43D4A: what the corrections add — the Admissions One check at the save, one date's conflicts, leftovers, turning off.</summary>
    private static void Corrections(Computer c, int rounds)
    {
        Console.WriteLine("== Phase 43D4A corrections, same 200-date season ==");
        var records = new PlacementSyncRecordReader(c.State);
        var roster = new FileAdmissionsRosterStore(Path.Combine(c.Local, "admissions-roster.json"), records: records);
        Get(roster.ApplyEditAsync(AdmissionsRosterEdit.Between(AdmissionsRoster.Empty, Enumerable.Range(0, 80).Aggregate(AdmissionsRoster.Empty, (r, i) => r.Add($"Synthetic Person {i}", AdmissionsRosterGroup.TeamLead)))));
        var one = PlacementField.Open(PlacementEligibility.AdmissionsOneId);
        void Save(IPlacementStore store, PlacementField field, int i, string prefix)
        {
            var saved = Get(store.LoadDayAsync(First.AddDays(i))).Value(field);
            Get(store.ApplyEditAsync(new PlacementDayEdit(First.AddDays(i), [new PlacementFieldEdit(field, saved, $"{prefix} {(saved.EndsWith(" 1", StringComparison.Ordinal) ? 2 : 1)}")])));
        }

        var plain = new FilePlacementStore(c.StorePath);
        var guarded = new FilePlacementStore(c.StorePath, roster: roster);
        PlacementFilesBenchmark.Time("load a date and save one name, no eligibility check", rounds, i => Save(plain, Field, i, "Synthetic Person"));
        PlacementFilesBenchmark.Time("load a date and save one name, as the app does", rounds, i => Save(guarded, Field, i, "Synthetic Person"));
        PlacementFilesBenchmark.Time("load a date and save Admissions One, checked at the save", rounds, i => Save(guarded, one, i, "Synthetic Person"));

        var dates = new PlacementSyncDateIssueReader(records, plain);
        PlacementFilesBenchmark.Time("what is open about one date (Morning Message)", rounds, i => Get(dates.LoadAsync(First.AddDays(i))));

        PlacementFilesBenchmark.Time("a pass that removes 20 leftover temporary files", rounds, i =>
        {
            for (var n = 0; n < 20; n++)
            {
                File.WriteAllText(Path.Combine(Directory.GetDirectories(c.State)[0], $"2026-03.json.tmp-{Guid.NewGuid():N}"), "{");
            }

            Get(c.Workflow.FinishAsync(c.Folder));
        });

        var on = Enumerable.Range(0, rounds * 2).Select(_ => Start(c, on: true, untilDone: true)).ToArray();
        PlacementFilesBenchmark.Time("turning off, nothing running", rounds, i => PlacementFilesBenchmark.Wait(on[i].DisableAsync()));
        PlacementFilesBenchmark.Time("turning off while a pass runs, until it is over", rounds, i =>
        {
            _ = on[rounds + i].SyncNowAsync();
            PlacementFilesBenchmark.Wait(on[rounds + i].DisableAsync());
            while (on[rounds + i].Current.Activity == PlacementSyncActivity.TurningOff)
            {
                Thread.Yield();
            }
        });
        foreach (var coordinator in on)
        {
            Stop(coordinator);
        }
    }

    /// <summary>Phase 43D4A: a restore that no backup can finish, over a 200-date season: the check (with its copy) and keeping the data.</summary>
    private static void Recovery(string root, int rounds)
    {
        var computers = Enumerable.Range(0, Math.Min(rounds, 10)).Select(i =>
        {
            var c = new Computer(Path.Combine(root, $"{i}"), 200);
            c.Confirm();
            var backups = Path.Combine(c.Local, "placement-backups");
            var backup = Directory.GetDirectories(backups).Single();

            // As a restore that stopped before it replaced a file leaves it: its note, and a backup whose contents are damaged.
            File.WriteAllText(Path.Combine(c.State, "restore.json"), $$"""{"Version":1,"Backup":"{{Path.GetFileName(backup)}}","Safety":"{{Path.GetFileName(backup)}}"}""");
            File.WriteAllText(Path.Combine(backup, "admissions-placement.json"), "{");
            return c;
        }).ToArray();
        var tokens = new string[computers.Length];
        PlacementFilesBenchmark.Time("recovery without a backup: copy and check", computers.Length, i =>
        {
            var found = Get(computers[i].Workflow.CheckCurrentDataAsync());
            Expect(PlacementCurrentDataStatus.Ready, found.Status);
            tokens[i] = found.Token!;
        });
        PlacementFilesBenchmark.Time("recovery without a backup: keep the current data", computers.Length, i => Expect(PlacementRestoreStatus.CurrentKept, Get(computers[i].Workflow.KeepCurrentDataAsync(tokens[i]))));
    }

    private static void Expect<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"The benchmark could not be prepared: {actual}.");
        }
    }

    private static PlacementSyncCoordinator Start(Computer c, bool on, bool untilDone = false)
    {
        PlacementFilesBenchmark.Wait(c.Settings.SaveAsync(new PlacementSyncSettings(on, c.Folder)));
        var coordinator = new PlacementSyncCoordinator(
            c.Workflow, c.Settings, new PlacementRestoreRecovery(c.State, (_, _) => Task.FromResult(PlacementRestoreStatus.NothingToFinish)), c.Changes,
            new PlacementOpenEntries(), new Clock(), delay: (_, token) => Task.Delay(Timeout.Infinite, token));
        PlacementFilesBenchmark.Wait(coordinator.StartAsync());
        while (untilDone && coordinator.Current.Activity is PlacementSyncActivity.Ready or PlacementSyncActivity.Synchronizing)
        {
            Thread.Yield();
        }

        return coordinator;
    }

    private static void Stop(PlacementSyncCoordinator coordinator) => PlacementFilesBenchmark.Wait(coordinator.StopAsync(TimeSpan.Zero));

    private static T Get<T>(Task<T> task)
    {
        PlacementFilesBenchmark.Wait(task);
        return task.Result;
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    private sealed class Computer
    {
        private readonly NotifyingPlacementStore _saving;

        public Computer(string root, int dates)
        {
            Local = Path.Combine(root, "local");
            Folder = Path.Combine(root, "folder");
            Directory.CreateDirectory(Local);
            Directory.CreateDirectory(Folder);
            Store = new FilePlacementStore(StorePath);
            PlacementFilesBenchmark.Wait(Store.SaveDaysIfEmptyAsync(Enumerable.Range(0, dates).ToDictionary(
                d => First.AddDays(d),
                d => new PlacementDay(PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic Opener {(d + n) % 80}", $"Synthetic Closer {(d * n) % 80}", false)).ToArray(), ["Synthetic 1", "", "", ""]))));
            _saving = new NotifyingPlacementStore(Store, Changes);
            Workflow = new PlacementSyncWorkflow(Store, new FilePlacementRulesStore(Path.Combine(Local, "admissions-placement-rules.json")), new FileAdmissionsRosterStore(Path.Combine(Local, "admissions-roster.json")),
                Local, State, Path.Combine(Local, "placement-backups"));
            Settings = new FilePlacementSyncSettingsStore(Path.Combine(Local, "placement-sync.json"));
        }

        public string Local { get; }

        public string Folder { get; }

        public string StorePath => Path.Combine(Local, "admissions-placement.json");

        public string State => Path.Combine(Local, "placement-sync-state");

        public FilePlacementStore Store { get; }

        public PlacementLocalChanges Changes { get; } = new();

        public PlacementSyncWorkflow Workflow { get; }

        public FilePlacementSyncSettingsStore Settings { get; }

        public void Confirm()
        {
            var preview = Get(Workflow.CompareAsync(Folder));
            if (Get(Workflow.ConfirmAsync(preview)).Status != PlacementSyncStatus.Completed)
            {
                throw new InvalidOperationException("The benchmark could not be prepared.");
            }
        }

        public void Save(DateOnly date, string name)
        {
            var saved = Get(_saving.LoadDayAsync(date)).Value(Field);
            Get(_saving.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(Field, saved, name)])));
        }
    }
}
