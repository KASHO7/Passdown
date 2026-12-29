using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Phase 43D2A: the cost of keeping unsaved entries (written only when a save fails or conflicts) and of the next opening of
/// Placement that settles them, against a file of 200 dates. Scratch folder, synthetic names; nothing asserted.
/// </summary>
internal static class PlacementRecoveryBenchmark
{
    private static readonly DateOnly Today = new(2026, 7, 15);

    public static void Run(string scratch, int rounds)
    {
        var folder = Path.Combine(scratch, $"placement-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var store = new FilePlacementStore(Path.Combine(folder, "admissions-placement.json"));
            var day = new PlacementDay(PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic {n}", "", false)).ToArray(), []);
            PlacementFilesBenchmark.Wait(store.SaveDaysIfEmptyAsync(Enumerable.Range(0, 200).ToDictionary(i => Today.AddDays(i - 150), _ => day)));

            PlacementDayEdit[] Unsaved(int dates, int i) => [.. Enumerable.Range(0, dates).Select(d => new PlacementDayEdit(Today.AddDays(d), [new PlacementFieldEdit(PlacementField.Breaker(0), i == 0 ? "" : $"Synthetic {i - 1}", $"Synthetic {i}")]))];

            using (var keeping = new FilePlacementRecoveryStore(folder))
            {
                PlacementFilesBenchmark.Time("keep one unsaved entry", rounds, i => PlacementFilesBenchmark.Wait(keeping.SaveAsync(Unsaved(1, i))));
                PlacementFilesBenchmark.Wait(keeping.SaveAsync([]));
            }

            foreach (var dates in new[] { 0, 1, 7 })
            {
                var left = 0;
                PlacementFilesBenchmark.Time($"open Placement with unsaved entries on {dates} dates (incl. writing them)", rounds, i =>
                {
                    if (dates > 0)
                    {
                        using var earlier = new FilePlacementRecoveryStore(folder);
                        PlacementFilesBenchmark.Wait(earlier.SaveAsync(Unsaved(dates, i)));
                    }

                    using var recovery = new FilePlacementRecoveryStore(folder);
                    var screen = new PlacementViewModel(store, null, null, null, null, () => Today, delay: (_, token) => Task.Delay(Timeout.Infinite, token), renderPng: _ => [1], recovery: recovery);
                    PlacementFilesBenchmark.Wait(screen.ActivateAsync());
                    left += Directory.GetFiles(folder, FilePlacementRecoveryStore.FilePattern).Length;
                });
                Console.WriteLine($"    files left over: {left}");
                for (var d = 0; d < dates; d++)
                {
                    PlacementFilesBenchmark.Wait(store.ApplyEditAsync(new PlacementDayEdit(Today.AddDays(d), [new PlacementFieldEdit(PlacementField.Breaker(0), $"Synthetic {rounds - 1}", "")])));
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
