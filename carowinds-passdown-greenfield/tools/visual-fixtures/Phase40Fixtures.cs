using Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40: an in-memory Admissions placement with synthetic names (never the real profile's file).</summary>
internal static class Phase40Fixtures
{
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

        public Task SaveAsync(AdmissionsRoster updated, CancellationToken cancellationToken = default)
        {
            _roster = updated;
            return Task.CompletedTask;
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

        public Task SaveAsync(PlacementRuleSet rules, CancellationToken cancellationToken = default)
        {
            _rules = rules;
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryPlacementStore : IPlacementStore
    {
        public Dictionary<DateOnly, PlacementDay> Days { get; } = [];

        private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;

        public Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_locations);

        public Task SaveLocationsAsync(IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default)
        {
            _locations = locations;
            return Task.CompletedTask;
        }

        public Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default) => Task.FromResult(Days.GetValueOrDefault(date) ?? PlacementDay.Empty);

        public Task SaveDayAsync(DateOnly date, PlacementDay day, CancellationToken cancellationToken = default)
        {
            Days[date] = day;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DateOnly>> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DateOnly>>([]);

        public Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementDay>>(Days.Where(p => p.Key >= from && p.Key <= to).ToDictionary(p => p.Key, p => p.Value));

        public Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult<(DateOnly, PlacementDay)?>(null);

        public Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["Synthetic Rivera", "Synthetic Lopez", "Synthetic Patel"]);
    }
}
