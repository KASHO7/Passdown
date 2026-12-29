using Carowinds.Passdown.Application.Placement;

/// <summary>Phase 44B2: a season of made-up placements and a made-up roster for Insights (never the real profile's files).</summary>
internal static class Phase44Fixtures
{
    private static readonly string[] Names =
    [
        "Rivera", "Patel", "Lopez", "Avery", "Nguyen", "Carter", "Kim", "Brooks", "Evans", "Foster", "Hayes", "Dale", "Quinn", "Moreno", "Whitaker", "Ellison",
        "Barrett", "Castillo", "Donovan", "Everhart", "Fitzgerald", "Granger", "Holloway", "Iverson", "Jennings", "Kowalski", "Lancaster", "Montgomery", "Northcutt", "Okafor",
        "Pemberton", "Quigley", "Rutherford", "Santiago", "Thornton", "Underwood", "Vasquez", "Winthrop", "Xiong", "Yarborough", "Zimmerman", "Ashworth",
    ];

    public static AdmissionsRoster Roster(int people = 14)
    {
        var roster = AdmissionsRoster.Empty;
        for (var i = 0; i < people; i++)
        {
            roster = roster.Add("Synthetic " + Names[i % Names.Length] + (i < Names.Length ? "" : $" {i}"), i % 4 == 0 ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead);
        }

        return roster.SetActive(roster.Find("Synthetic Dale")!.Id, false);
    }

    public static IPlacementStore Store(int people = 14)
    {
        var store = (Phase40Fixtures.MemoryPlacementStore)Phase40Fixtures.Store(empty: true);
        var random = new Random(44);
        var roster = Roster(people);
        string[] open = ["admissions-one", "access-control", "guest-services", "toll-plaza", "south-gate", "guest-experience", "lost-and-found", "administration"];
        for (var ago = -2; ago < 400; ago++)
        {
            var date = Fixtures.Today.AddDays(-ago);
            if (date.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Wednesday || random.Next(9) == 0)
            {
                continue;
            }

            string Someone(string place, int half)
            {
                if (random.Next(7) == 0)
                {
                    return "";
                }

                if (random.Next(60) == 0)
                {
                    return new[] { "Synthetic Riv", "S. Nguyen", "TBD", "Synthetic Morgan" }[random.Next(4)];
                }

                // Everyone keeps mostly to a few places, so frequencies differ as they do in life.
                var pool = roster.Members.Where((m, i) => (place != "admissions-one" || m.IsSupervisor) && (place == "admissions-one" || random.Next(150) == 0 || ((i * 7) + place.Length + half) % 5 == 0)).ToArray();
                var name = pool[random.Next(pool.Length)].DisplayName;
                return random.Next(8) == 0 && place != "admissions-one" ? name + "/" + pool[random.Next(pool.Length)].DisplayName : name;
            }

            store.Days[date] = new PlacementDay(
                [
                    .. open.Select(p => new PlacementAssignment(p, Someone(p, 0), Someone(p, 1), false)),
                    new PlacementAssignment("waterpark-gate", ago > 60 && ago < 120 ? Someone("waterpark-gate", 0) : "", "", ago is <= 60 or >= 120),
                    new PlacementAssignment("sales", "", "", true),
                    new PlacementAssignment("training", ago % 14 == 0 ? Someone("training", 0) : "", "", ago % 14 != 0),
                ],
                [Someone("b", 0), random.Next(2) == 0 ? Someone("b", 1) : "", Someone("b", 0), ""]);
        }

        return store;
    }
}
