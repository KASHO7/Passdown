using Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40: an in-memory Admissions placement with synthetic names (never the real profile's file).</summary>
internal static class Phase40Fixtures
{
    /// <summary>RC.19 Stage 9: what a synthetic workbook gave, for the import preview.</summary>
    internal sealed class Workbook : IPlacementWorkbookReader
    {
        public Task<PlacementWorkbookReadResult> ReadAsync(string path, string? sheetName, IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementWorkbookReadResult("2026",
                Enumerable.Range(1, 40).ToDictionary(i => new DateOnly(2027, 1, 1).AddDays(i), _ => new PlacementDay([new PlacementAssignment("sales", "Synthetic Rivera", "", false)], [])),
                ["Festival of Music"], ["2026", "2025"])
            {
                Locations = [.. locations.Where(l => l.Id != "training").Select((l, i) => new PlacementWorkbookLocation(l.Id, l.Name, $"{(char)('D' + (2 * i))}", l.Id == "sales" ? null : $"{(char)('E' + (2 * i))}", 40 - i, 38 - i))],
                BreakerColumns = "Z–AC",
                BreakerDates = 22,
                SkippedColumns = [new("AE", "Festival of Music", 12)],
                RowsWithoutDate = [44, 71],
            });
    }

    internal sealed class WorkbookPicker : Carowinds.Passdown.Desktop.Services.IPlacementWorkbookPicker
    {
        public Task<string?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("synthetic.xlsx");
    }

    /// <summary>A synthetic name the Overview search fixture looks for.</summary>
    public const string SearchName = "Synthetic Hayes";

    /// <summary>Phase 40D: a synthetic roster — four Supervisor &amp; Above (one inactive), seven Team Leads (one inactive).</summary>
    public static AdmissionsRoster Roster(bool lopezIsTeamLead = false)
    {
        var roster = AdmissionsRoster.Empty;
        foreach (var name in new[] { "Synthetic Rivera", "Synthetic Patel", "Synthetic Lopez", "Synthetic Avery" })
        {
            roster = roster.Add(name, AdmissionsRosterGroup.SupervisorAndAbove);
        }

        foreach (var name in new[] { "Synthetic Nguyen", "Synthetic Carter", "Synthetic Kim", "Synthetic Brooks", "Synthetic Evans", "Synthetic Foster", "Synthetic Hayes", "Synthetic Dale" })
        {
            roster = roster.Add(name, AdmissionsRosterGroup.TeamLead);
        }

        roster = roster.SetActive(roster.Find("Synthetic Avery")!.Id, false).SetActive(roster.Find("Synthetic Dale")!.Id, false);
        return lopezIsTeamLead ? roster.Move(roster.Find("Synthetic Lopez")!.Id, AdmissionsRosterGroup.TeamLead) : roster;
    }

    /// <summary>Phase 40D: an in-memory roster store (never the real profile's file).</summary>
    public sealed class MemoryRosterStore(AdmissionsRoster roster) : IAdmissionsRosterStore
    {
        private AdmissionsRoster _roster = roster;

        public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdmissionsRosterLoadResult(_roster, IsReadable: true, Existed: true));

        public Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_roster);
            _roster = result.Roster;
            return Task.FromResult(result);
        }
    }

    public static IPlacementStore Store(bool empty = false, bool conflict = false)
    {
        var store = new MemoryPlacementStore();
        if (!empty)
        {
            // The fixture's week (Mon Oct 12 – Sun Oct 18, 2026; today is Saturday Oct 17) with a few gaps left on purpose.
            var monday = Fixtures.Today.AddDays(-5);
            string[] open = ["Synthetic Rivera", "Synthetic Rivera", "Synthetic Patel", "Synthetic Rivera", "Synthetic Rivera", "Synthetic Rivera"];
            for (var i = 0; i < 6; i++)
            {
                store.Days[monday.AddDays(i)] = new PlacementDay(
                    [
                        new PlacementAssignment("admissions-one", open[i], "Synthetic Lopez", false),
                        new PlacementAssignment("access-control", i == 4 ? "" : "Synthetic Nguyen", "Synthetic Carter/Synthetic Kim", false),
                        new PlacementAssignment("guest-services", "Synthetic Patel", i == 2 ? "Synthetic Hayes" : "Synthetic Patel", false),
                        new PlacementAssignment("waterpark-gate", "", "", true),
                        new PlacementAssignment("toll-plaza", "Synthetic Brooks", i == 5 ? "" : "Synthetic Evans", false),
                        new PlacementAssignment("sales", "", "", true),
                        new PlacementAssignment("south-gate", "Synthetic Foster", "Synthetic Foster", false),
                        new PlacementAssignment("guest-experience", "Synthetic Kim", "Synthetic Hayes", false),
                        new PlacementAssignment("lost-and-found", "", "", true),
                        new PlacementAssignment("training", "", "", true),
                        new PlacementAssignment("administration", "Synthetic Office", "Synthetic Office", false),
                    ],
                    [i % 2 == 0 ? "Synthetic Foster" : "", "", "Synthetic Hayes", ""]);
            }

            if (conflict)
            {
                // Phase 42A (UX-05): names kept on Waterpark Gate on Wednesday, after its season rule has closed it.
                var day = store.Days[monday.AddDays(2)];
                store.Days[monday.AddDays(2)] = new PlacementDay(
                    [.. day.Assignments.Select(a => a.LocationId == "waterpark-gate" ? new PlacementAssignment("waterpark-gate", "Synthetic Morgan", "", false) : a)],
                    day.Breakers);
            }
        }

        return store;
    }

    /// <summary>RC.19 Stage 4: the Dashboard fixture's own date, with one open location still without names and one with an opening name only.</summary>
    public static IPlacementStore DashboardStore()
    {
        var store = (MemoryPlacementStore)Store();
        var day = store.Days[Fixtures.Today];
        store.Days[Fixtures.Today] = new PlacementDay([.. day.Assignments.Where(a => a.LocationId != "guest-services")], day.Breakers);
        return store;
    }

    /// <summary>Phase 40C: in-memory location rules — the initial rules plus a two-range Waterpark season (synthetic dates).</summary>
    public static IPlacementRulesStore Rules() => new MemoryRulesStore(PlacementRuleSet.Defaults.WithRule(
        "waterpark-gate",
        new PlacementLocationRule(PlacementRuleKind.Seasonal, [],
        [
            new PlacementSeason(new DateOnly(2026, 5, 23), new DateOnly(2026, 8, 9), []),
            new PlacementSeason(new DateOnly(2026, 8, 10), new DateOnly(2026, 9, 7), [DayOfWeek.Saturday, DayOfWeek.Sunday]),
        ]),
        DateOnly.MinValue));

    private sealed class MemoryRulesStore(PlacementRuleSet rules) : IPlacementRulesStore
    {
        private PlacementRuleSet _rules = rules;

        public Task<PlacementRulesLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementRulesLoadResult(_rules, IsReadable: true, Existed: true));

        public Task<PlacementRulesEditResult> ApplyEditAsync(PlacementRulesEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_rules);
            _rules = result.Rules;
            return Task.FromResult(result);
        }
    }

    /// <summary>Phase 43D1: the store the latest fixture uses, so a scenario can change a saved value behind the screen.</summary>
    internal static MemoryPlacementStore? LastStore { get; private set; }

    internal sealed class MemoryPlacementStore : IPlacementStore
    {
        public MemoryPlacementStore() => LastStore = this;

        public void ChangeElsewhere(DateOnly date, string locationId, string open) =>
            Days[date] = (Days.GetValueOrDefault(date) ?? PlacementDay.Empty).With([(PlacementField.Open(locationId), open)]);

        public Dictionary<DateOnly, PlacementDay> Days { get; } = [];

        private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;

        public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_locations);

        public Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(PlacementFileStatus.Valid);

        public Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(_locations);
            _locations = result.Locations;
            return Task.FromResult(result);
        }

        public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) => Task.FromResult(Days.GetValueOrDefault(date) ?? PlacementDay.Empty);

        public Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default)
        {
            var result = edit.ApplyTo(Days.GetValueOrDefault(edit.Date) ?? PlacementDay.Empty);
            if (result.Day.IsEmpty)
            {
                Days.Remove(edit.Date);
            }
            else
            {
                Days[edit.Date] = result.Day;
            }

            return Task.FromResult(result);
        }

        public Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlacementDaysSaved([], []));

        public Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementDay>>(Days.Where(p => p.Key >= from && p.Key <= to).ToDictionary(p => p.Key, p => p.Value));

        public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult<(DateOnly, PlacementDay)?>(null);

        public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["Synthetic Rivera", "Synthetic Lopez", "Synthetic Patel"]);
    }
}
