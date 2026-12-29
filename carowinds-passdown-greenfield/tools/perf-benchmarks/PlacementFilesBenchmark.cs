using System.Diagnostics;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Phase 43D2A: Placement's everyday actions through the real screens' view models over real files in a scratch folder (200
/// saved dates, 40 people), without layout. Uses only what existed before that phase, so the same file runs on either side
/// of the change. Synthetic names; nothing asserted.
/// </summary>
internal static class PlacementFilesBenchmark
{
    private static readonly DateOnly Today = new(2026, 7, 15);

    public static void Run(string scratch, int rounds)
    {
        var folder = Path.Combine(scratch, $"placement-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var store = new FilePlacementStore(Path.Combine(folder, "admissions-placement.json"));
            var day = new PlacementDay(PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic {n}", $"Synthetic {n + 3}", false)).ToArray(), ["Synthetic 1", "", "Synthetic 2", ""]);
            Wait(store.SaveDaysIfEmptyAsync(Enumerable.Range(0, 200).ToDictionary(i => Today.AddDays(i - 150), _ => day)));
            var rosterStore = new FileAdmissionsRosterStore(Path.Combine(folder, "admissions-roster.json"));
            var roster = new AdmissionsRosterSettingsViewModel(new AdmissionsRosterState(rosterStore));
            Wait(roster.PendingLoad);
            for (var i = 0; i < 40; i++)
            {
                roster.NewName = $"Synthetic {i}";
                Wait(roster.AddCommand.ExecuteAsync(null));
            }

            PlacementViewModel Open() => new(
                store, null, null, null,
                month => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                    .ToDictionary(i => month.AddDays(i), _ => new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 8:00 PM"))),
                () => Today,
                delay: (_, token) => Task.Delay(Timeout.Infinite, token),
                renderPng: _ => [1],
                rulesStore: new FilePlacementRulesStore(Path.Combine(folder, "admissions-placement-rules.json")),
                roster: new AdmissionsRosterState(rosterStore));

            Wait(Open().ActivateAsync()); // the one-time colour save
            Time("open Placement (new screen)", rounds, _ => Wait(Open().ActivateAsync()));
            var placement = Open();
            Wait(placement.ActivateAsync());
            Time("assignment typed and saved", rounds, i =>
            {
                placement.DayEditor!.Rows[1].Open = $"Synthetic T{i}";
                Wait(placement.FlushAsync());
            });
            Time("six assignments typed at once and saved", rounds, i =>
            {
                for (var n = 1; n < 7; n++)
                {
                    placement.DayEditor!.Rows[n].Close = $"Synthetic U{i}";
                }

                Wait(placement.FlushAsync());
            });
            Time("another date", rounds, i => Wait((i % 2 == 0 ? placement.NextCommand : placement.PreviousCommand).ExecuteAsync(null)));
            Wait(placement.ShowWeekCommand.ExecuteAsync(null));
            Time("another week", rounds, i => Wait((i % 2 == 0 ? placement.NextCommand : placement.PreviousCommand).ExecuteAsync(null)));
            Time("close with nothing unsaved", rounds, _ => Wait(placement.FlushAsync()));
            Wait(placement.ShowDayCommand.ExecuteAsync(null));
            Time("rename a location and save", rounds, i =>
            {
                Wait(placement.EditLocationsCommand.ExecuteAsync(null));
                placement.LocationEditors[2].Name = $"Synthetic Place {i}";
                Wait(placement.SaveLocationsCommand.ExecuteAsync(null));
            });
            Time("change an operating rule and save", rounds, i =>
            {
                Wait(placement.EditLocationsCommand.ExecuteAsync(null));
                placement.LocationEditors[3].SelectedRule = PlacementRuleOption.For(i % 2 == 0 ? PlacementRuleKind.ClosedUntilReopened : PlacementRuleKind.FollowsPark);
                Wait(placement.SaveLocationsCommand.ExecuteAsync(null));
            });
            Time("change a person's role", rounds, _ => Wait(roster.Supervisors.Concat(roster.TeamLeads).First().MoveCommand.ExecuteAsync(null)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The headless dispatcher is idle here, so continuations that need it are pumped while waiting.</summary>
    internal static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Yield();
        }

        task.GetAwaiter().GetResult();
    }

    internal static void Time(string label, int count, Action<int> step)
    {
        var samples = new double[count];
        for (var i = 0; i < count; i++)
        {
            var started = Stopwatch.GetTimestamp();
            step(i);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        Console.WriteLine($"{label}: {Stats.Summary(samples[Math.Min(5, count / 4)..])}");
    }
}
