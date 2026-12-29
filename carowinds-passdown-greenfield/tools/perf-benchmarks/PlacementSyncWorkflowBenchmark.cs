using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Phase 43D3: comparing, confirming with a backup, reviewing and restoring, and the view models of those screens, between two simulated
/// computers that have a different opening name at every location on the first <c>conflicts / 11</c> dates. Synthetic; nothing asserted.
/// </summary>
internal static class PlacementSyncWorkflowBenchmark
{
    private static readonly DateOnly First = new(2026, 3, 14);

    public static void Run(string scratch, int rounds)
    {
        foreach (var (name, dates, conflictDates) in new[] { ("200-date season, 22 conflicts", 200, 2), ("200-date season, 1,100 conflicts", 200, 100), ("five seasons, 1,000 dates, 2,200 conflicts", 1000, 200) })
        {
            var root = Path.Combine(scratch, $"placement-sync-workflow-{Guid.NewGuid():N}");
            try
            {
                Console.WriteLine($"== {name} ==");
                var (a, folderA, _) = Create(Path.Combine(root, "a"), dates, 0);
                var (b, folderB, localB) = Create(Path.Combine(root, "b"), dates, conflictDates);
                Confirm(a, folderA);
                foreach (var file in Directory.GetFiles(folderA, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(folderB, Path.GetRelativePath(folderA, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to);
                }

                PlacementSyncPreview preview = null!;
                PlacementFilesBenchmark.Time("look at the folder", rounds, _ => Get(b.LookAsync(folderB)));
                PlacementFilesBenchmark.Time("compare", rounds, _ => preview = Get(b.CompareAsync(folderB)));
                var comparison = preview.Comparison!;
                PlacementFilesBenchmark.Time($"[UI thread] build the review of {comparison.Conflicts.Count:N0}", rounds, i => GC.KeepAlive(new PlacementSyncReviewViewModel(comparison.Conflicts, comparison.Labels!)));
                var review = new PlacementSyncReviewViewModel(comparison.Conflicts, comparison.Labels!);
                PlacementFilesBenchmark.Time("[UI thread] next conflict", Math.Min(rounds * 5, review.Items.Count - 1), _ => review.NextCommand.Execute(null));
                PlacementFilesBenchmark.Time("[UI thread] filter and back", rounds, _ =>
                {
                    review.Filter = review.Filters[^1];
                    review.Filter = review.Filters[0];
                });
                PlacementFilesBenchmark.Time("backup, combine and publish", 1, _ => preview = Confirm(b, folderB));
                PlacementFilesBenchmark.Time("list the open conflicts", rounds, _ => Get(b.GetReviewAsync()));
                PlacementFilesBenchmark.Time("save one answer (a full pass)", rounds, _ =>
                {
                    var conflict = Get(b.GetReviewAsync())!.Conflicts[0];
                    var result = Get(b.DecideAsync(folderB, conflict, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, conflict.Candidates[0].Value)));
                    if (result.Status != PlacementSyncDecisionStatus.Decided)
                    {
                        throw new InvalidOperationException(result.Status.ToString());
                    }
                });
                PlacementFilesBenchmark.Time("list and check the backups", rounds, _ => Get(b.ListBackupsAsync()));
                var backup = Get(b.ListBackupsAsync())[0];
                PlacementFilesBenchmark.Time("restore (with a backup first)", 1, _ => Check(Get(b.RestoreAsync(backup.Id)) == PlacementRestoreStatus.Restored));
                var bytes = Directory.GetFiles(Path.Combine(localB, "placement-backups", backup.Id), "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                Console.WriteLine($"    one backup {bytes / 1024:N0} KB");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>
    /// Phase 43D3A: the same place added on two computers, each with a name on every date and different ones on <c>conflicts</c> of them;
    /// the preview, combining them, and what the other computer does with it, a late file included.
    /// </summary>
    public static void RunLocations(string scratch, int rounds)
    {
        foreach (var (name, dates, conflicts) in new[] { ("one season, 200 dates each, 100 differ", 200, 100), ("five seasons, 1,000 dates each, 500 differ", 1000, 500) })
        {
            var root = Path.Combine(scratch, $"placement-sync-locations-{Guid.NewGuid():N}");
            try
            {
                Console.WriteLine($"== two locations with one name, {name} ==");
                var (a, folderA, localA) = Create(Path.Combine(root, "a"), dates, 0, "custom-" + new string('a', 32));
                var (b, folderB, _) = Create(Path.Combine(root, "b"), dates, 0, "custom-" + new string('b', 32), conflicts);
                Confirm(a, folderA);
                var late = Path.Combine(root, "late");
                Copy(folderA, late);
                Copy(folderA, folderB);
                PlacementSyncPreview preview = null!;
                PlacementFilesBenchmark.Time("compare, with the preview of combining", rounds, _ => preview = Get(b.CompareAsync(folderB)));
                Check(Get(b.ConfirmAsync(preview)).Status == PlacementSyncStatus.Completed);
                var merge = Get(b.GetReviewAsync())!.SamePlaces.Single();
                PlacementFilesBenchmark.Time("later: list conflicts and preview combining", rounds, _ => merge = Get(b.GetReviewAsync())!.SamePlaces.Single());
                PlacementFilesBenchmark.Time($"combine, with a backup ({merge.Conflicts.Count:N0} conflicts)", 1, _ => Check(Get(b.CombineAsync(folderB, merge)).Status == PlacementSyncStatus.Completed));
                Copy(folderB, folderA);
                PlacementFilesBenchmark.Time("the other computer takes it in", 1, _ => Check(Get(a.FinishAsync(folderA)).Status == PlacementSyncStatus.Completed));
                Copy(late, folderB); // a file from before arrives again
                PlacementFilesBenchmark.Time("a late file from before", 1, _ => Check(Get(b.FinishAsync(folderB)).Status == PlacementSyncStatus.Completed));
                PlacementFilesBenchmark.Time("a pass with nothing new", rounds, _ => Get(b.FinishAsync(folderB)));
                PlacementFilesBenchmark.Time("check for an unfinished restore", rounds * 20, _ => new PlacementRestoreRecovery(Path.Combine(localA, "placement-sync-state"), (_, _) => Task.FromResult(PlacementRestoreStatus.NothingToFinish)).Check());
                var moved = folderA + " moved";
                Directory.Move(folderA, moved);
                PlacementFilesBenchmark.Time("check a folder that was moved", rounds, _ => Check(Get(a.LookAsync(moved)).Destination.Status == PlacementSyncDestinationStatus.Confirmed));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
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

    private static T Get<T>(Task<T> task)
    {
        PlacementFilesBenchmark.Wait(task);
        return task.Result;
    }

    private static PlacementSyncPreview Confirm(PlacementSyncWorkflow workflow, string folder)
    {
        var preview = Get(workflow.CompareAsync(folder));
        Check(Get(workflow.ConfirmAsync(preview)).Status == PlacementSyncStatus.Completed);
        return preview;
    }

    private static void Check(bool isRight)
    {
        if (!isRight)
        {
            throw new InvalidOperationException("The benchmark could not be prepared.");
        }
    }

    private static (PlacementSyncWorkflow Workflow, string Folder, string Local) Create(string root, int dates, int differentDates, string? kiosk = null, int differentKiosk = 0)
    {
        var (local, folder) = (Path.Combine(root, "local"), Path.Combine(root, "folder"));
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(folder);
        var placement = new FilePlacementStore(Path.Combine(local, "admissions-placement.json"));
        PlacementDay Day(int d) => new(PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic Opener {(d + n) % 80}{(d < differentDates ? " B" : string.Empty)}", $"Synthetic Closer {(d * n) % 80}", false)).ToArray(), ["Synthetic 1", "Synthetic 2", "Synthetic 3", "Synthetic 4"]);
        Func<int, PlacementDay> day = Day;
        if (kiosk is not null)
        {
            var before = Get(placement.LoadLocationsAsync());
            PlacementFilesBenchmark.Wait(placement.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, [.. before, new PlacementLocation(kiosk, "Synthetic Kiosk")])));
            Func<int, PlacementDay> plain = Day;
            day = d => new([.. plain(d).Assignments, new PlacementAssignment(kiosk, $"Synthetic Kiosk {d % 80}{(d < differentKiosk ? " B" : string.Empty)}", string.Empty, false)], ["Synthetic 1", "Synthetic 2", "Synthetic 3", "Synthetic 4"]);
        }

        PlacementFilesBenchmark.Wait(placement.SaveDaysIfEmptyAsync(Enumerable.Range(0, dates).ToDictionary(d => First.AddDays(d + (d / 200 * 165)), d => day(d))));
        return (new PlacementSyncWorkflow(placement, new FilePlacementRulesStore(Path.Combine(local, "admissions-placement-rules.json")), new FileAdmissionsRosterStore(Path.Combine(local, "admissions-roster.json")),
            local, Path.Combine(local, "placement-sync-state"), Path.Combine(local, "placement-backups")), folder, local);
    }
}
