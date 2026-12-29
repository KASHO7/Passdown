using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Infrastructure.Placement;

namespace PerfBenchmarks;

/// <summary>
/// Placement navigation in a realized view (1280×860, headless Skia): activation (cold and returning), Day and Week
/// steps, view switches, Show closed days, a typed edit and an Overview search; plus the number of controls a Week
/// realizes and the cost of one read of a year of placements from the real file store. Synthetic names, hours and
/// placements only; in-memory stores (the file read uses a scratch file that is deleted); no network; nothing asserted.
/// </summary>
internal static class PlacementBenchmark
{
    private static readonly DateOnly Today = new(2026, 7, 15); // a Wednesday in a seven-day operating month

    public static async Task<int> RunAsync(string scratch, int rounds)
    {
        if (rounds == 0)
        {
            await FileStoreAsync(scratch); // only the file store
            return 0;
        }

        foreach (var sevenDay in new[] { true, false })
        {
            Console.WriteLine();
            Console.WriteLine(sevenDay ? "## Seven-day operation (every date open)" : "## Mon–Tue closed every week (closed days hidden)");
            Realized(sevenDay, rounds);
        }

        Console.WriteLine();
        Console.WriteLine("## File store (one year of synthetic placements)");
        await FileStoreAsync(scratch);
        return 0;
    }

    /// <summary>Phase 44B2: Insights over three years and a large made-up roster, in a realized view.</summary>
    public static int RunInsights(int people, int rounds)
    {
        var members = Enumerable.Range(0, people).Select(i => new AdmissionsRosterMember($"p{i}", $"Synthetic Person {i:000}", i % 4 == 0 ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead, true)).ToArray();
        var random = new Random(44);
        string Name() => members[random.Next(people)].DisplayName;
        var days = Enumerable.Range(1, 1095).ToDictionary(i => Today.AddDays(-i), _ => new PlacementDay(
            [.. PlacementDefaults.Locations.Select(l => new PlacementAssignment(l.Id, Name() + "/" + Name(), Name(), false))], [Name(), Name(), Name(), Name()]));
        var insights = new PlacementInsightsViewModel(_ => Task.CompletedTask, () => Today);
        var window = new Window { Width = 1072, Height = 730, Content = new PlacementInsightsView { DataContext = insights } };
        window.Show();
        var roster = new AdmissionsRoster(members);
        Console.WriteLine($"## Insights: {people} people, 1,095 dates, {days.Values.Sum(d => (d.Assignments.Count * 3) + 4):N0} assignments");
        Time("load and count everything, People shown", rounds, _ => insights.Load(days, PlacementDefaults.Locations, PlacementRuleSet.Empty, roster, true), window);
        foreach (var page in new[] { PlacementInsightsPage.Matrix, PlacementInsightsPage.Gaps, PlacementInsightsPage.Locations, PlacementInsightsPage.People })
        {
            Time($"open {page}", rounds, _ => insights.ShowCommand.Execute(page), window, untimed: () => { insights.ShowCommand.Execute(page == PlacementInsightsPage.Names ? PlacementInsightsPage.People : PlacementInsightsPage.Names); Pump(window); });
        }

        insights.ShowCommand.Execute(PlacementInsightsPage.Matrix);
        Pump(window);
        Time("Matrix: change the period", rounds, i => insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[i % 4], window);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "MatrixList");
        Time("Matrix: scroll one page", rounds, i => list.ScrollIntoView(i * 20 % people), window);
        window.Width = 760;
        Pump(window);
        var bar = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().Single(b => b.Name == "MatrixScroll");
        Time("Matrix: scroll sideways", rounds, i => bar.Value = i % 2 == 0 ? bar.Maximum : 0, window);
        Time("Matrix: draw nothing new (the cost of measuring)", rounds, _ => { }, window);
        Console.WriteLine($"Matrix realizes {window.GetVisualDescendants().OfType<Carowinds.Passdown.Desktop.Controls.PlacementMatrixLine>().Count(l => l.IsEffectivelyVisible)} lines of {insights.MatrixRows.Count}");
        window.Close();
        return 0;
    }

    private static void Realized(bool sevenDay, int rounds)
    {
        var store = new MemoryStore(Year());
        var hoursCalls = 0;
        var placement = new PlacementViewModel(
            store, null, null, null,
            month =>
            {
                hoursCalls++;
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = !sevenDay && d.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday
                        ? new PlacementParkDay(OperationsCalendarOperatingState.Closed)
                        : new PlacementParkDay(OperationsCalendarOperatingState.Open, "10:00 AM – 10:00 PM", "9:30 AM", "9:45 AM");
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: _ => [1],
            rulesStore: new MemoryRules(),
            displayStore: new MemoryDisplay());
        var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Pump(window);

        var sw = Stopwatch.StartNew();
        placement.ActivateAsync().GetAwaiter().GetResult();
        Pump(window);
        Console.WriteLine($"cold activation (Day, first realization): {sw.Elapsed.TotalMilliseconds:F1} ms");

        Time("Day: next / previous date", rounds * 2, i => Run(i % 2 == 0 ? placement.NextCommand : placement.PreviousCommand), window);

        sw.Restart();
        placement.ShowWeekCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Pump(window);
        Console.WriteLine($"first switch to Week (first realization of the grid): {sw.Elapsed.TotalMilliseconds:F1} ms");
        Console.WriteLine($"Week realizes {Count<AutoCompleteBox>(window)} AutoCompleteBox, {Count<TextBox>(window)} TextBox, {Count<Button>(window)} Button, {window.GetVisualDescendants().Count()} visuals ({placement.WeekColumnCount} dates shown)");

        Time("Week: next / previous week", rounds, i => Run(i % 2 == 0 ? placement.NextCommand : placement.PreviousCommand), window);
        if (!sevenDay)
        {
            Time("Week: Show / Hide closed days", rounds, _ => placement.ToggleClosedDaysCommand.Execute(null), window);
        }

        Time("Week: type a name into a cell (+ save)", rounds, i =>
        {
            placement.WeekRows[i % placement.WeekRows.Count].Cells[i % placement.WeekColumnCount].Open = "Synthetic Typed " + i;
            placement.FlushAsync().GetAwaiter().GetResult();
        }, window);

        // Phase 40D (Milestone F): each direction on its own (the combined line mixes two different costs).
        Time("switch Week → Day", rounds, _ => Run(placement.ShowDayCommand), window, untimed: () => { Run(placement.ShowWeekCommand); Pump(window); });
        Time("switch Day → Week", rounds, _ => Run(placement.ShowWeekCommand), window, untimed: () => { Run(placement.ShowDayCommand); Pump(window); });
        Time("switch Day/Week → Overview and back", rounds, i => Run(i % 2 == 0 ? placement.ShowOverviewCommand : placement.ShowWeekCommand), window);

        Run(placement.ShowOverviewCommand);
        Pump(window);
        Time("Overview: search keystroke (whole history)", rounds, i =>
        {
            placement.Overview.SearchText = i % 2 == 0 ? "Synthetic Riv" : "Synthetic Rive";
        }, window);
        placement.Overview.SearchText = string.Empty;
        Run(placement.ShowWeekCommand);
        Pump(window);

        hoursCalls = 0;
        Time("returning to Placement (Deactivate + Activate, Week shown)", rounds, _ =>
        {
            placement.DeactivateAsync().GetAwaiter().GetResult();
            placement.ActivateAsync().GetAwaiter().GetResult();
        }, window);
        Console.WriteLine($"park-hours month reads during {rounds} returns: {hoursCalls} (each one is a Calendar month load in the app)");

        if (sevenDay)
        {
            Soak(placement, window, cycles: Math.Max(20, rounds * 30));
        }

        Console.WriteLine($"store reads during this run: {store.Reads} (each one is a whole-file read and parse in the app)");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Console.WriteLine($"managed heap after the run: {GC.GetTotalMemory(true) / (1024.0 * 1024.0):F1} MB");
        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Phase 40D (Milestone F): a soak — many cycles of what a planner does (week steps, Day and its steps, typing and saving,
    /// leaving and returning) — then the retained managed heap and the window's visual count compared with before. Growth
    /// would mean something is kept alive by the reuse (subscriptions, rows, editors).
    /// </summary>
    private static void Soak(PlacementViewModel placement, Window window, int cycles)
    {
        static double Heap()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        }

        Run(placement.ShowWeekCommand);
        Pump(window);
        var visualsBefore = window.GetVisualDescendants().Count();
        var heapBefore = Heap();
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < cycles; i++)
        {
            Run(placement.NextCommand);
            Pump(window);
            Run(placement.PreviousCommand);
            Pump(window);
            placement.WeekRows[i % placement.WeekRows.Count].Cells[i % placement.WeekColumnCount].Close = "Synthetic Soak " + (i % 7);
            placement.FlushAsync().GetAwaiter().GetResult();
            Run(placement.ShowDayCommand);
            Pump(window);
            Run(placement.NextCommand);
            Pump(window);
            Run(placement.PreviousCommand);
            Pump(window);
            Run(placement.ShowWeekCommand);
            Pump(window);
            placement.DeactivateAsync().GetAwaiter().GetResult();
            placement.ActivateAsync().GetAwaiter().GetResult();
            Pump(window);
        }

        var elapsed = sw.Elapsed.TotalSeconds;
        var heapAfter = Heap();
        Console.WriteLine($"soak: {cycles} cycles ({cycles * 8} operations) in {elapsed:F1} s; managed heap {heapBefore:F1} → {heapAfter:F1} MB; window visuals {visualsBefore} → {window.GetVisualDescendants().Count()}");
    }

    private static void Run(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command) => command.ExecuteAsync(null).GetAwaiter().GetResult();

    private static void Time(string label, int count, Action<int> step, Window window, Action? untimed = null)
    {
        var samples = new List<double>();
        var models = new List<double>();
        for (var i = 0; i < count; i++)
        {
            untimed?.Invoke();
            var sw = Stopwatch.StartNew();
            step(i);
            models.Add(sw.Elapsed.TotalMilliseconds);
            Pump(window);
            samples.Add(sw.Elapsed.TotalMilliseconds);
        }

        var skip = Math.Min(2, count / 4);
        Console.WriteLine($"{label}: {Stats.Summary(samples.Skip(skip).ToArray())}");
        // Phase 40D Milestone F: how much of it is the view models (loading, building rows) before layout and rendering.
        var model = models.Skip(skip).Order().ToArray();
        Console.WriteLine($"    of which view models (before layout and render): median {model[model.Length / 2]:F2} ms");
    }

    private static void Pump(Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        _ = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
    }

    private static int Count<T>(Window window) => window.GetVisualDescendants().OfType<T>().Count();

    private static Dictionary<DateOnly, PlacementDay> Year()
    {
        string[] names = ["Synthetic Rivera", "Synthetic Lopez", "Synthetic Kim", "Synthetic Patel", "Synthetic Brooks", "Synthetic Evans", "Synthetic Foster", "Synthetic Hayes", "Synthetic Carter", "Synthetic Nguyen"];
        var days = new Dictionary<DateOnly, PlacementDay>();
        for (var i = 0; i < 365; i++)
        {
            var date = Today.AddDays(-300 + i);
            days[date] = new PlacementDay(
                PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, names[(i + n) % names.Length], names[(i + n + 3) % names.Length], false)).ToArray(),
                [names[i % names.Length], "", names[(i + 5) % names.Length], ""]);
        }

        return days;
    }

    private static async Task FileStoreAsync(string scratch)
    {
        var path = Path.Combine(scratch, $"placement-benchmark-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FilePlacementStore(path);
            foreach (var (date, day) in Year())
            {
                await store.ApplyEditAsync(PlacementDayEdit.Between(date, PlacementDay.Empty, day));
            }

            Console.WriteLine($"file size: {new FileInfo(path).Length / 1024.0:F0} KB for 365 dates");
            var samples = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                var sw = Stopwatch.StartNew();
                _ = await new FilePlacementStore(path).LoadRangeAsync(Today, Today.AddDays(6));
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }

            Console.WriteLine($"one LoadRangeAsync (whole file read + parse): {Stats.Summary(samples.Skip(5).ToArray())}");
            samples.Clear();
            for (var i = 0; i < 20; i++)
            {
                var sw = Stopwatch.StartNew();
                _ = await new FilePlacementStore(path).LoadKnownNamesAsync();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }

            Console.WriteLine($"one LoadKnownNamesAsync: {Stats.Summary(samples.Skip(3).ToArray())}");
        }
        finally
        {
            File.Delete(path);
        }

        // Phase 43D1: one save of a typed name, and of six fields at once, against files of growing size.
        foreach (var (label, dates, isQuiet) in new[] { ("1 quiet date", 1, true), ("1 busy date", 1, false), ("4 weeks", 28, false), ("a season of 200 dates", 200, false), ("1,000 dates", 1000, false) })
        {
            try
            {
                var busy = Year().Values.First();
                var day = isQuiet ? new PlacementDay([.. busy.Assignments.Take(2)], []) : busy;
                await new FilePlacementStore(path).SaveDaysIfEmptyAsync(Enumerable.Range(0, dates).ToDictionary(i => Today.AddDays(-i), _ => day));
                var store = new FilePlacementStore(path);
                foreach (var fields in new[] { 1, 6 })
                {
                    var samples = new List<double>();
                    for (var i = 0; i < 60; i++)
                    {
                        var changed = new PlacementDay([.. day.Assignments.Select((a, n) => n * 2 < fields ? a with { Open = $"Synthetic {i}", Close = fields > 1 ? $"Synthetic {i}" : a.Close } : a)], day.Breakers);
                        var sw = Stopwatch.StartNew();
                        await SaveAsync(store, day, changed);
                        samples.Add(sw.Elapsed.TotalMilliseconds);
                        day = changed;
                    }

                    Console.WriteLine($"save {fields} field(s), {label} ({new FileInfo(path).Length / 1024.0:F0} KB): {Stats.Summary(samples.Skip(10).ToArray())}");
                }
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    private static Task SaveAsync(FilePlacementStore store, PlacementDay before, PlacementDay after) => store.ApplyEditAsync(PlacementDayEdit.Between(Today, before, after));

    private sealed class MemoryStore(Dictionary<DateOnly, PlacementDay> days) : IPlacementStore
    {
        public int Reads { get; private set; }

        private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;

        public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) { Reads++; return Task.FromResult(_locations); }

        public Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(PlacementFileStatus.Valid);

        public Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_locations);
            _locations = result.Locations;
            return Task.FromResult(result);
        }

        public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) { Reads++; return Task.FromResult(days.GetValueOrDefault(date) ?? PlacementDay.Empty); }

        public Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(days.GetValueOrDefault(edit.Date) ?? PlacementDay.Empty);
            if (result.Day.IsEmpty)
            {
                days.Remove(edit.Date);
            }
            else
            {
                days[edit.Date] = result.Day;
            }

            return Task.FromResult(result);
        }

        public Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> toSave, DateOnly checkedFrom = default, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementDaysSaved([], []));

        public Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementDay>>(days.Where(p => p.Key >= from && p.Key <= to).ToDictionary());
        }

        public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult<(DateOnly, PlacementDay)?>(null);

        public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<string>>(days.Values.SelectMany(d => d.Assignments.SelectMany(a => new[] { a.Open, a.Close })).Where(n => n.Length > 0).Distinct().ToArray());
        }
    }

    private sealed class MemoryRules : IPlacementRulesStore
    {
        private PlacementRuleSet _rules = PlacementRuleSet.Defaults;

        public Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementRulesLoadResult(_rules, IsReadable: true, Existed: true));

        public Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_rules);
            _rules = result.Rules;
            return Task.FromResult(result);
        }
    }

    private sealed class MemoryDisplay : IPlacementDisplayPreferenceStore
    {
        public Task<PlacementDisplayPreferences> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(PlacementDisplayPreferences.BuiltIn);

        public Task SaveAsync(PlacementDisplayPreferences preferences, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
