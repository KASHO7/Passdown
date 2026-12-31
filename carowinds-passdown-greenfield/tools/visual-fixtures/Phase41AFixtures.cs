using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;

/// <summary>Phase 41A: a synthetic busy show schedule for the Print Shows overlay (never real or official data).</summary>
internal static class Phase41AFixtures
{
    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    public static ShowScheduleView Busy(DateOnly date) => Busy(date, 18);

    /// <summary>RC.19 Stage 8: with 30, more than fits one page in readable text.</summary>
    public static ShowScheduleView Busy(DateOnly date, int count)
    {
        var shows = Enumerable.Range(1, count)
            .Select(i => new ScheduledShow(
                $"SYN-{i:000}",
                i % 6 == 0 ? $"Synthetic Seasonal Showcase With An Unusually Long Title {i:00}" : $"Synthetic Show {i:00}",
                i % 4 == 0 ? null : $"Synthetic Venue {i:00}",
                Enumerable.Range(0, 1 + (i % 6)).Select(k => T(10 + (2 * k) % 12, (i * 5) % 60)).ToList()))
            .ToList();
        return new ShowScheduleView(date, ShowScheduleState.Scheduled, shows, false, Fixtures.Now.AddHours(-2), Fixtures.Now.AddHours(-2));
    }
}
