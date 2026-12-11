using Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40: an in-memory Admissions placement with synthetic names (never the real profile's file).</summary>
internal static class Phase40Fixtures
{
    public static IPlacementStore Store(bool empty = false)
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
        }

        return store;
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
