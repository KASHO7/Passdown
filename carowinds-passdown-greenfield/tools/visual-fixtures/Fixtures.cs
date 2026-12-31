using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.Diagnostics;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Domain.Hours;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Ui.Tests.TestSupport;

// Every value here is invented for screenshots. Nothing is copied from a real profile, draft, note or
// official response; show names are prefixed "Synthetic".
// Synthetic, non-production fixtures (Phase 22C–22D busy operating day: Dashboard and Associate).
internal static class BusyDayFixtures
{
    public static readonly DateTimeOffset Verified = new(2026, 10, 17, 6, 5, 0, TimeSpan.FromHours(-4)); // 6:05 AM EDT
    private static AssociateVerificationInfo Ok => new(AssociateVerificationState.Verified, Verified, null, null);

    private static AssociateParkHoursView Hours() => new(
        ParkHoursCalculator.Calculate(false, new TimeOnly(10, 0), new TimeOnly(22, 0), false, null, null, false, null, null),
        Ok, OfficialIsClosed: false, OfficialOpening: new TimeOnly(10, 0), OfficialClosing: new TimeOnly(22, 0));

    private static readonly ScheduledShow[] ShowList =
    [
        new("s1", "Synthetic Midway Revue", "Midway Stage", [new TimeOnly(13, 0), new TimeOnly(16, 30)]),
        new("s2", "Synthetic Starlight Spectacular", "Planet Snoopy", [new TimeOnly(18, 0)]),
        new("s3", "Synthetic Carolina Nights", "Harmony Hall", [new TimeOnly(19, 30), new TimeOnly(21, 0)]),
        new("s4", "Synthetic Drumline", null, [new TimeOnly(15, 15)]),
        // Phase 35D: a long schedule (16 times, "+12 more") and a long name, for the Shows redesign.
        new("s5", "Synthetic Character Meet and Greet With A Deliberately Long Name That Wraps", "Gathering Spot",
            [.. new[] { "11:15", "11:30", "11:45", "12:15", "12:30", "12:45", "14:00", "14:15", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00", "17:30", "17:45" }.Select(TimeOnly.Parse)]),
    ];

    private static ShowScheduleView Shows(DateOnly date) => new(date, ShowScheduleState.Scheduled, ShowList, false, Verified, Verified);

    private static AssociateProduct P(DateOnly date, string name, SourceCategory c, decimal? price, PriceKind kind = PriceKind.ExactDated, decimal? compare = null, string? qualifier = null, AssociateVerificationInfo? v = null, decimal? over = null) =>
        new($"syn|{c}|{name}", name, c, false, price, null, compare, qualifier, kind == PriceKind.ExactDated, date, v ?? Ok, true, over, kind);

    private static AssociateProduct Pass(DateOnly date, PassOffer offer, decimal? price, decimal? compare = null, string? qualifier = null) =>
        P(date, offer.DisplayName, SourceCategory.SeasonPasses, price, compare is null ? PriceKind.StandardCatalog : PriceKind.Sale, compare, qualifier,
            new AssociateVerificationInfo(AssociateVerificationState.Verified, Verified, null, "Verified 3 Season Passes, 2 renewal offers, 2 Memberships (1 not available). Official note: *Synthetic processing fee disclosure."))
        with { PassOffer = offer, OfficialSourceUrl = new Uri("https://www.sixflags.com/carowinds/memberships-and-season-passes") };

    public static void ApplyBusyAssociate(FakeAssociatePassdownService service, bool partialFailure = true)
    {
        service.WorkspaceFactory = date =>
        {
            var stale = new AssociateVerificationInfo(AssociateVerificationState.Stale, Verified.AddDays(-3), TimeSpan.FromDays(3), null);
            var draft = AssociateDraftPayload.CreateDefault() with
            {
                ProjectedAttendance = 38500,
                PreSolds = 21240,
                DailyFeatureType = DailyFeatureType.QuestionOfTheDay,
                DailyFeatureText = @"If the drop is \(325\) ft, how long is the free fall? \(t = \sqrt{\frac{2h}{g}}\)",
                OperationalNotes = ["Synthetic: water ride closed until 2 PM for testing.", "Synthetic: extra staffing at Gate 1 after 6 PM."],
                Shows = new AssociateShowsSelection(true, [
                    new AssociateShowSelection("s1", ShowList[0].Name, ShowList[0].Venue, ShowList[0].Times, Verified),
                    new AssociateShowSelection("s3", ShowList[2].Name, ShowList[2].Venue, ShowList[2].Times, Verified)]),
            };
            List<AssociateProduct> products =
            [
                P(date, "Park Ticket", SourceCategory.DatedAdmissionTickets, 64.99m, compare: 89.99m),
                P(date, "2-Day Park Ticket", SourceCategory.DatedAdmissionTickets, 89.99m),
                P(date, "Military/First Responder", SourceCategory.MilitaryFirstResponder, 40m, PriceKind.StartingFrom, qualifier: "Valid ID required"),
                P(date, "Fast Lane", SourceCategory.DatedFastLane, 65m, v: partialFailure ? stale : null),
                P(date, "Fast Lane Plus", SourceCategory.DatedFastLane, 109m, v: partialFailure ? stale : null, over: 99m),
                // Phase 25: Season Passes and Memberships as separate groups (synthetic values).
                Pass(date, PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027), 69.99m, 99.99m),
                Pass(date, PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027), 129.99m, 149.99m) with { RenewalPriceAmount = 119.99m },
                Pass(date, PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027), 239.99m) with { RenewalPriceAmount = 229.99m },
                Pass(date, PassOffer.Membership("Silver", PassPriceType.MonthlyRate), null),
                Pass(date, PassOffer.Membership("Gold", PassPriceType.MonthlyRate), 9.99m, qualifier: "Auto-renews after 12 months") with { InitiationFeeAmount = 24.99m },
                Pass(date, PassOffer.Membership("Prestige", PassPriceType.MonthlyRate), 21.99m, qualifier: "Auto-renews after 12 months") with { InitiationFeeAmount = 24.99m },
                P(date, "All Season Dining", SourceCategory.AddOns, 159.99m, PriceKind.StandardCatalog),
            ];
            List<AssociateProductCategoryStatus> statuses = partialFailure
                ? [new(SourceCategory.DatedFastLane, AssociateVerificationState.Stale, Verified.AddDays(-3), "Could not reach the official Fast Lane page this morning.")]
                : [];
            var draftWithSections = draft with { };
            return new AssociateWorkspace(date, draftWithSections, Hours(), products, statuses, AssociateSaveStatus.NeverSaved,
                EarlyRideTime: new EffectiveErt(EffectiveErtKind.Configured, EffectiveErtSource.Monthly, new TimeOnly(9, 0), ["Fury 325", "Copperhead Strike"], null)) { ShowSchedule = Shows(date) };
        };
    }

    public static void ApplyBusyDay(FakeOperationsDashboardService service)
    {
        service.SnapshotFactory = date =>
        {
            var categories = new[] { SourceCategory.ParkHours, SourceCategory.DatedAdmissionTickets, SourceCategory.DatedFastLane, SourceCategory.HauntedAttractions, SourceCategory.SeasonPasses, SourceCategory.AddOns, SourceCategory.Promotions };
            var sources = categories.Select(c => c switch
            {
                SourceCategory.DatedFastLane => new DashboardSourceStatusEntry(c, DashboardSourceStatus.Unavailable, Verified.AddDays(-1), Verified),
                SourceCategory.HauntedAttractions => new DashboardSourceStatusEntry(c, DashboardSourceStatus.NotApplicable, null, Verified),
                SourceCategory.Promotions => new DashboardSourceStatusEntry(c, DashboardSourceStatus.Stale, Verified.AddDays(-3), Verified),
                _ => new DashboardSourceStatusEntry(c, DashboardSourceStatus.Current, Verified, Verified),
            }).ToList();
            var health = new DashboardDataHealthSummary(DashboardOverallDataStatus.SomeUnavailable, CurrentCount: 4, StaleCount: 1, UnavailableCount: 1, VerificationIssueCount: 0, NotPublishedCount: 0, NotCheckedCount: 0, sources, Verified, NotApplicableCount: 1);
            var opNotes = new DashboardOperationalNotesSummary(3, 1,
            [
                new(Guid.NewGuid(), "Synthetic: coaster queue extended to Plaza", OperationalNoteCategory.General, OperationalNotePriority.Important, date, date),
                new(Guid.NewGuid(), "Gate 3 turnstile maintenance", OperationalNoteCategory.General, OperationalNotePriority.Normal, date.AddDays(-2), date.AddDays(3)),
                new(Guid.NewGuid(), "Season pass processing at Guest Services", OperationalNoteCategory.General, OperationalNotePriority.Normal, date, null),
            ], false);
            return new OperationsDashboardSnapshot(
                date,
                new DashboardParkStatusSummary(DashboardParkStatus.Open, Hours()),
                new DashboardPassdownStatusSummary(DashboardPassdownStatus.DraftInProgress, Verified.AddHours(2), null),
                ProjectedAttendance: 38500,
                PreSolds: 21240,
                EarlyRideTime: new EffectiveErt(EffectiveErtKind.Configured, EffectiveErtSource.Monthly, new TimeOnly(9, 0), ["Fury 325", "Copperhead Strike"], null),
                DailyFeatureType: DailyFeatureType.QuestionOfTheDay,
                DailyFeatureText: @"If Fury drops \(325\) ft, how long is the free fall? \(t = \sqrt{\frac{2h}{g}}\)",
                Notes: new DashboardNotesSummary(true, ["Tidal Wave closed until 2 PM for testing.", "Extra staffing at Gate 1 after 6 PM."], 2),
                ActiveOperationalNotes: opNotes,
                DataHealth: health,
                LatestFinalized: null,
                GeneratedAt: Verified.AddHours(3)) { TodayShows = Shows(date), Admission = Phase22CDashboardFixtures.ExactAdmission(date, Verified) };
        };
    }
}

// Synthetic, non-production fixtures (Phase 22E Calendar / Notes / History; extended in Phase 22F).
internal static partial class Fixtures
{
    public static readonly DateOnly Today = new(2026, 10, 17);
    public static readonly DateTimeOffset Now = new(2026, 10, 17, 15, 0, 0, TimeSpan.Zero); // 11:00 AM ET
    public static readonly DateTimeOffset Checked = new(2026, 10, 17, 14, 32, 0, TimeSpan.Zero);

    public static readonly DateOnly Busy = new(2026, 10, 24);
    public static readonly DateOnly Other = new(2026, 10, 25);
    public static readonly DateOnly NoShows = new(2026, 10, 22);
    public static readonly DateOnly Error = new(2026, 10, 23);
    public static readonly DateOnly NotPublished = new(2026, 10, 29);
    public static readonly DateOnly Stale = new(2026, 10, 31);
    public static readonly DateOnly Past = new(2026, 10, 10);

    private static TimeOnly T(int h, int m = 0) => new(h, m);

    public static readonly ScheduledShow[] BusyShows =
    [
        new("r1", "Synthetic Resurgence", "Plaza Stage", [T(18, 30)]),
        new("r2", "Synthetic Wake the Night", "Carowinds Theatre", [T(19), T(20), T(21, 30), T(22, 30)]),
        new("r3", "Synthetic Monster Stomp Revue Featuring the Entire Midway Ensemble", "Midway Stage", [T(12), T(14), T(16), T(18), T(20)]),
        new("r4", "Synthetic Drumline", null, [T(13, 15), T(15, 15), T(17, 15)]),
        new("r5", "Synthetic Street Creatures", "Harmony Hall", [T(19, 30), T(20, 30), T(21, 30), T(22, 30), T(23, 30)]),
        new("r6", "Synthetic Late Night Howl", "County Fair Stage", [T(21), T(22, 15), T(23, 30), T(0, 30)]),
    ];

    public static readonly ScheduledShow[] OtherShows =
    [
        new("o1", "Synthetic Sunday Brass", "Plaza Stage", [T(13), T(15)]),
        new("o2", "Synthetic Fall Harvest Revue", "Carowinds Theatre", [T(14, 30), T(16, 30), T(18, 30)]),
    ];

    private static AssociateVerificationInfo Ok => new(AssociateVerificationState.Verified, Checked, null, null);

    private static AssociateParkHoursView Open(int open, int close) => new(
        ParkHoursCalculator.Calculate(false, T(open), T(close), false, null, null, false, null, null),
        Ok, OfficialIsClosed: false, OfficialOpening: T(open), OfficialClosing: T(close));

    private static ShowScheduleView ShowsFor(DateOnly date) => date switch
    {
        _ when date == Busy => new(date, ShowScheduleState.Scheduled, BusyShows, false, Checked, Checked),
        _ when date == Other => new(date, ShowScheduleState.Scheduled, OtherShows, false, Checked, Checked),
        _ when date == Stale => new(date, ShowScheduleState.Scheduled, OtherShows, true, Checked.AddDays(-2), Checked),
        _ when date == NoShows => new(date, ShowScheduleState.NoShows, [], false, Checked, Checked),
        _ when date == Error => new(date, ShowScheduleState.CouldNotCheck, [], true, null, Checked),
        _ when date == NotPublished => new(date, ShowScheduleState.NotPublished, [], false, Checked, Checked),
        _ when date < Today => new(date, ShowScheduleState.HistoricalNotAvailable, [], false, null, null),
        _ => ShowScheduleView.NotCheckedFor(date),
    };

    public static readonly DateOnly WinterFest = new(2026, 12, 5);
    public static readonly DateOnly NewYearsEve = new(2026, 12, 31);
    public static readonly DateOnly Historical = new(2026, 9, 12);
    public static readonly DateOnly FutureNotPublished = new(2027, 3, 13);

    private static AssociateParkHoursView Stamped(int open, int close, AssociateVerificationInfo info) => new(
        ParkHoursCalculator.Calculate(false, T(open), T(close), false, null, null, false, null, null),
        info, OfficialIsClosed: false, OfficialOpening: T(open), OfficialClosing: T(close));

    private static AssociateParkHoursView ClosedHours => new(
        ParkHoursCalculator.Calculate(true, null, null, false, null, null, false, null, null),
        new AssociateVerificationInfo(AssociateVerificationState.Closed, Checked, null, null), OfficialIsClosed: true, OfficialOpening: null, OfficialClosing: null);

    private static AssociateParkHoursView NotPublishedHours => new(
        ParkHoursCalculator.Calculate(false, null, null, false, null, null, false, null, null),
        new AssociateVerificationInfo(AssociateVerificationState.NotPublished, Checked, null, null), OfficialIsClosed: false, OfficialOpening: null, OfficialClosing: null);

    /// <summary>
    /// Synthetic operating calendar: past weekends open 10–6 (recorded history), October weekends 6 PM–midnight,
    /// WinterFest weekends and Dec 21–31 noon–9 PM, New Year's Eve 3 PM–1 AM, Jan 1–2 and everything from
    /// February 2027 on not published, every other date verified closed. Oct 31 is open with stale data.
    /// </summary>
    private static (OperationsCalendarOperatingState State, AssociateParkHoursView Hours) DayState(DateOnly d)
    {
        // A changed day shows its final hours, as the application does.
        if (ChangeOf(d) is { } change)
        {
            return change.Revised.IsClosed
                ? (OperationsCalendarOperatingState.Closed, ClosedHours)
                : (OperationsCalendarOperatingState.Open, Open(change.Revised.Opens!.Value.Hour, change.Revised.Closes!.Value.Hour));
        }

        var weekend = d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;
        var open = OperationsCalendarOperatingState.Open;
        if (d == Stale) return (open, Stamped(18, 0, new AssociateVerificationInfo(AssociateVerificationState.Stale, Checked.AddDays(-3), TimeSpan.FromDays(3), null)));
        if (d == NoShows || d == Error) return (open, Open(18, 0));
        if (d == NotPublished || d >= new DateOnly(2027, 2, 1) || d == new DateOnly(2027, 1, 1) || d == new DateOnly(2027, 1, 2)) return (OperationsCalendarOperatingState.NotPublished, NotPublishedHours);
        if (d == NewYearsEve) return (open, Stamped(15, 1, Ok));
        if (d.Month == 12 && d.Year == 2026 && (weekend || d.Day >= 21)) return (open, Stamped(12, 21, Ok));
        if (d < Today) return weekend ? (open, Stamped(10, 18, Ok)) : (OperationsCalendarOperatingState.Closed, ClosedHours);
        return weekend ? (open, Open(18, 0)) : (OperationsCalendarOperatingState.Closed, ClosedHours);
    }

    /// <summary>RC.19 Stage 5: synthetic changes in October 2026 beside the three known dates.</summary>
    public static readonly DateOnly MissingFinal = new(2026, 10, 9);

    public static Carowinds.Passdown.Application.HoursHistory.ParkHoursChange? ChangeOf(DateOnly d) =>
        d == new DateOnly(2026, 10, 10) ? FakeOfficialHistoryLookup.Observed(d, 14)
        : d == new DateOnly(2026, 10, 11) ? FakeOfficialHistoryLookup.Observed(d, 22)
        : Carowinds.Passdown.Application.HoursHistory.KnownParkHoursChanges.All.SingleOrDefault(c => c.Date == d);

    public static void ApplyCalendar(FakeOperationsCalendarService service)
    {
        service.SnapshotFactory = (month, selected) =>
        {
            var monthEnd = month.AddMonths(1).AddDays(-1);
            var gridStart = month.AddDays(-(int)month.DayOfWeek);
            var gridEnd = monthEnd.AddDays(6 - (int)monthEnd.DayOfWeek);
            var days = new List<OperationsCalendarDay>();
            for (var d = gridStart; d <= gridEnd; d = d.AddDays(1))
            {
                var (state, hours) = DayState(d);
                var isOpen = state == OperationsCalendarOperatingState.Open;
                days.Add(new OperationsCalendarDay(d, d.Month == month.Month, d == Today, d < Today && isOpen && d != MissingFinal, d == Today, isOpen && d >= Today.AddDays(-7) && d <= Today.AddDays(7) ? 1 : 0,
                    state, hours, ImportantOperationalNoteCount: d == Today ? 1 : 0) { HoursChange = ChangeOf(d), IsMissingFinalPassdown = d == MissingFinal });
            }

            var (selectedState, selectedHours) = DayState(selected);
            var selectedOpen = selectedState == OperationsCalendarOperatingState.Open;
            var summary = new OperationsCalendarSelectedDateSummary(selected, selected == Today,
                selected < Today && selectedOpen ? OperationsCalendarPassdownStatus.Finalized : selected == Today ? OperationsCalendarPassdownStatus.DraftInProgress : OperationsCalendarPassdownStatus.NoDraft,
                selected == Today ? Now.AddHours(-1) : null,
                selected < Today && selectedOpen ? new DateTimeOffset(selected.AddDays(1).ToDateTime(T(10, 2)), TimeSpan.Zero) : null,
                selected == Today ? 3 : 1, selectedState, selectedHours, selected == Today ? 1 : 0,
                selected < Today
                    ? null
                    : selectedOpen
                        ? new OperationsCalendarDailyAdmissionPrice(OperationsCalendarDailyAdmissionStatus.Available, "Park Ticket", 49.99m, PriceKind.ExactDated, null)
                        : null)
            {
                Shows = ShowsFor(selected),
                HoursHistory = ChangeOf(selected) is { } change
                    ? new(selected, Carowinds.Passdown.Application.HoursHistory.ParkHoursHistoryState.Changed, change)
                    : new(selected, Carowinds.Passdown.Application.HoursHistory.ParkHoursHistoryState.NoChangeRecorded, Since: FakeOfficialHistoryLookup.Since),
            };
            return new OperationsCalendarSnapshot(month, Today, selected, days, summary, Now);
        };
    }

    public static void SeedNotes(FakeOperationalNotesService service)
    {
        OperationalNote N(string title, OperationalNoteCategory c, OperationalNotePriority p, int from, int? through, string? body = null, bool resolved = false) =>
            new(Guid.NewGuid(), title, body, c, p, Today.AddDays(from), through is { } t ? Today.AddDays(t) : null,
                resolved ? OperationalNoteStatus.Resolved : OperationalNoteStatus.Active,
                Now.AddDays(-5 + from), Now.AddHours(-3 + from), resolved ? Now.AddHours(-1) : null);

        var categories = Enum.GetValues<OperationalNoteCategory>();
        OperationalNoteCategory Cat(int i) => categories[i % categories.Length];
        service.Seed(
            N("Synthetic: South Gate scanner #3 out of service", Cat(0), OperationalNotePriority.Important, -2, 3, "Use scanners 1, 2 and 4."),
            N("Synthetic: Coaster queue extended toward Plaza", Cat(1), OperationalNotePriority.Normal, -1, null),
            N("Synthetic: Season pass processing moved to Guest Services window 4", Cat(2), OperationalNotePriority.Normal, 0, 0),
            N("Synthetic: Extra staffing at Gate 1 after 6 PM", Cat(3), OperationalNotePriority.Important, 0, 7),
            N("Synthetic: Stroller rental relocated for SCarowinds", Cat(0), OperationalNotePriority.Normal, -10, 20),
            N("Synthetic: Parking lot C closed for paving", Cat(1), OperationalNotePriority.Normal, -3, 1),
            N("Synthetic: Radio channel 6 static near the waterpark", Cat(2), OperationalNotePriority.Normal, -4, null),
            N("Synthetic: Locker kiosk firmware update", Cat(3), OperationalNotePriority.Normal, 2, 4),
            // Phase 35F: a resolved note and one with several paragraphs, for the Resolved filter and the detail text.
            N("Synthetic: Prior equipment check", Cat(3), OperationalNotePriority.Normal, -12, null, "Synthetic: checked every handheld scanner; two were sent for repair.", resolved: true),
            N("Synthetic: December admission briefing", Cat(1), OperationalNotePriority.Normal, 5, null,
                "Synthetic: prepare a short summary for associates ahead of the December operating dates.\nCover WinterFest hours, the Avenue entrance and the new season pass desk."));
    }

    private static FinalizedPassdownSnapshot Snapshot(DateOnly date) => new(
        FinalizedPassdownSnapshot.CurrentSchemaVersion, date, date.ToString("dddd, MMMM d, yyyy"),
        new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "6:00 PM - 12:00 AM", "Open", "6:00 PM", "6:15 PM", "Verified", null),
        new FinalizedAttendanceSnapshot(38500, 21240),
        new FinalizedEarlyRideTimeSnapshot(false, null, []),
        new FinalizedDailyFeatureSnapshot("Question of the Day", "Synthetic: how tall is the tallest coaster?"),
        ["Synthetic: South Gate scanner #3 out of service."],
        [
            new FinalizedProductCategorySnapshot("Daily Admission", FinalizedProductSectionTier.KeySelling,
            [
                new FinalizedProductRowSnapshot("Park Ticket", "$49.99", null, null, null),
                new FinalizedProductRowSnapshot("Military / First Responder", "From $40.00", null, null, null),
            ]),
            new FinalizedProductCategorySnapshot("Fast Lane", FinalizedProductSectionTier.KeySelling,
                [new FinalizedProductRowSnapshot("Fast Lane", "$65.00", null, null, null)]),
        ],
        false, date.AddDays(1).ToString("M/d/yyyy") + " 6:00 AM")
    {
        Shows = [new FinalizedShowSnapshot("Synthetic Wake the Night", "Carowinds Theatre", "7:00, 8:00, 9:30, 10:30 PM")],
    };

    public static void SeedHistory(FakePassdownHistoryService service)
    {
        for (var i = 1; i <= 9; i++)
        {
            var date = Today.AddDays(-i);
            var summary = new FinalizedPassdownSummary(date, new DateTimeOffset(date.AddDays(1).ToDateTime(T(10, 2)), TimeSpan.Zero),
                i == 4 ? FinalizationOrigin.Manual : FinalizationOrigin.Scheduled, i != 6, i != 6 ? 182_000 : null);
            service.Summaries.Add(summary);
            service.Details[date] = new PassdownHistoryDetail(summary, i == 2 ? Snapshot(date) with { OperationalNotes = [] } : Snapshot(date), null);
        }
    }
}

// Finalized versions of other computers (docs/finalized-history-preservation.md), one date for each case.
internal static partial class Fixtures
{
    private static readonly Guid ComputerA = new("7c41e0b2-0000-4000-8000-000000000001");
    private static readonly Guid ComputerB = new("a90d3f55-0000-4000-8000-000000000002");

    /// <summary>The same, but the date without a record and one with a record also have a version whose record number belongs to another date.</summary>
    public static FakeFinalizedVersionReviewService VersionsWithTakenNumber()
    {
        var service = Versions(waiting: false);
        service.Add(Snapshot(Today.AddDays(-10)) with { OperationalNotes = ["Synthetic: finalized on the other computer only."] }, computer: ComputerA,
            finalizedAtUtc: new(Today.AddDays(-9).ToDateTime(T(10, 3)), TimeSpan.Zero), numberUsedOn: Today.AddDays(-6));
        service.Add(service.Own[Today.AddDays(-4)], computer: ComputerB, finalizedAtUtc: new(Today.AddDays(-3).ToDateTime(T(10, 4)), TimeSpan.Zero), numberUsedOn: Today.AddDays(-7));
        return service;
    }

    /// <summary>Results of the sync folder check (Stage 3A): 212 synthetic dates with a record file and a PDF each.</summary>
    public static HistoryFolderReport FolderFine(params HistoryFolderFinding[] findings) => new(HistoryFolderCheckState.Done)
    {
        CheckedAtUtc = Now.AddMinutes(-10), FileCount = 424, CheckedFileCount = 424, KnownRecordCount = 212, Findings = findings,
    };

    public static HistoryFolderReport FolderMissing() => FolderFine(
        Found(1, HistoryFolderProblem.RecordMissing), Found(4, HistoryFolderProblem.PdfMissing), Found(9, HistoryFolderProblem.PdfMissing) with { Computer = ComputerA, IsPdfHere = false })
        with { FileCount = 420, CheckedFileCount = 420, MissingRecordCount = 1 };

    public static HistoryFolderReport FolderMismatch() => FolderFine(
        Found(1, HistoryFolderProblem.PdfUnknown) with { LooksComplete = true }, Found(3, HistoryFolderProblem.PdfOfOtherVersion) with { Owners = [new(Today.AddDays(-3), ComputerB)] },
        Found(6, HistoryFolderProblem.PdfIncomplete), Found(8, HistoryFolderProblem.EmptyFile));

    /// <summary>For <see cref="FolderMismatch"/>: one refused before the confirmation, one that changes afterwards.</summary>
    public static FakeHistoryFolderRepairService Repair() => new(FakeHistoryFolderRepairService.Plan(
        Send(1, HistoryRepairAction.KeepThenReplace), Send(3, HistoryRepairAction.KeepThenReplace), Send(6, HistoryRepairAction.Replace),
        new HistoryRepairItem("8", Today.AddDays(-8), [], HistoryRepairReason.CloudOnly)))
    {
        Kept = new KeptHistoryFilesInfo("/synthetic", 3, 551_000, 50L * 1024 * 1024),
        Answer = item => item.Name == "3" ? new HistoryRepairResult(item, HistoryRepairOutcome.Refused, HistoryRepairReason.Changed, [], 0)
            : new HistoryRepairResult(item, HistoryRepairOutcome.Repaired, null, item.Files.Select(file => file.Name).ToList(), item.Name == "1" ? 1 : 0),
    };

    public static HistoryFolderReport FolderPartlyRepaired() => FolderFine(FolderMismatch().Findings.Where(finding => finding.Date == Today.AddDays(-3) || finding.Date == Today.AddDays(-8)).ToArray());

    private static HistoryRepairItem Send(int daysBefore, HistoryRepairAction action) => new($"{daysBefore}", Today.AddDays(-daysBefore), [new HistoryRepairFile($"{daysBefore}.pdf", action, "00", 1)]);

    public static HistoryFolderReport FolderUnavailable() => FolderFine(
        Found(1, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.ConfirmedNotCheckable) with { Reason = HistoryFileUnchecked.Unavailable },
        Found(2, null, HistoryFolderFindingStatus.Unavailable) with { Reason = HistoryFileUnchecked.Unavailable, SinceUtc = Now.AddHours(-1) },
        Found(5, null, HistoryFolderFindingStatus.Unavailable) with { Reason = HistoryFileUnchecked.TooSlow, SinceUtc = Now.AddHours(-1) }) with { CheckedFileCount = 421 };

    public static HistoryFolderReport FolderWaiting() => FolderFine(Found(1, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting) with { IsOwnerChecked = false, SinceUtc = Now.AddMinutes(-10) });

    public static HistoryFolderReport FolderPartial() => FolderFine() with { CheckedFileCount = 236, CloudOnlyCount = 150, TooLargeCount = 1 };

    public static HistoryFolderReport FolderMostMissing() => FolderFine([.. Enumerable.Range(1, 187).Select(day => Found(day, HistoryFolderProblem.RecordMissing))])
        with { FileCount = 50, CheckedFileCount = 50, MissingRecordCount = 187 };

    private static HistoryFolderFinding Found(int daysBefore, HistoryFolderProblem? problem, HistoryFolderFindingStatus status = HistoryFolderFindingStatus.Confirmed) =>
        new(Today.AddDays(-daysBefore), problem, status, Now.AddHours(-2), IsAboutPdf: problem != HistoryFolderProblem.RecordMissing, IsPdfHere: true,
            Files: problem == HistoryFolderProblem.RecordMissing ? [$"{daysBefore}.json", $"{daysBefore}.pdf"] : [$"{daysBefore}.pdf"], IsPdfGone: problem == HistoryFolderProblem.RecordMissing);

    /// <summary>Gone before the first check, another computer's among them, and a file whose name says nothing.</summary>
    public static HistoryFolderReport FolderNeverSeen() => FolderFine(
        Found(3, null, HistoryFolderFindingStatus.NeverSeen), Found(11, null, HistoryFolderFindingStatus.NeverSeen) with { Computer = ComputerA }) with { FileCount = 420, CheckedFileCount = 420, UnknownNames = ["Synthetic copy.pdf"] };

    /// <summary>150 counted dates, all older than 100 that can't be checked at present.</summary>
    public static HistoryFolderReport FolderManyDates() => FolderFine([
        .. Enumerable.Range(1, 100).Select(day => Found(day, null, HistoryFolderFindingStatus.Unavailable) with { Reason = HistoryFileUnchecked.Unavailable }),
        .. Enumerable.Range(101, 150).Select(day => Found(day, day % 3 == 0 ? HistoryFolderProblem.RecordMissing : HistoryFolderProblem.PdfUnknown))]) with { FileCount = 700, CheckedFileCount = 600, KnownRecordCount = 400 };

    public static FakeFinalizedVersionReviewService Versions(bool reviewed = false, bool waiting = true)
    {
        var service = new FakeFinalizedVersionReviewService();
        for (var i = 1; i <= 9; i++)
        {
            service.Own[Today.AddDays(-i)] = i == 2 ? Snapshot(Today.AddDays(-i)) with { OperationalNotes = [] } : Snapshot(Today.AddDays(-i));
        }

        DateTimeOffset At(int daysBefore, int hour, int minute) => new(Today.AddDays(1 - daysBefore).ToDateTime(T(hour, minute)), TimeSpan.Zero);
        DateTimeOffset? Mark() => reviewed ? Now.AddHours(-1) : null;
        var yesterday = service.Own[Today.AddDays(-1)];
        // Yesterday: several versions. 1 to review, 2 to review without its PDF, 3 the same content, 4 reviewed.
        service.Add(yesterday with { Attendance = yesterday.Attendance with { ProjectedAttendance = 41000 }, OperationalNotes = ["Synthetic: South Gate scanner #3 works again.", "Synthetic: extra cart at gate 1."] },
            computer: ComputerA, finalizedAtUtc: At(1, 10, 5), reviewedAtUtc: Mark());
        service.Add(yesterday with { HasUnverifiedProductPricing = true }, FinalizedVersionPdfState.Missing, ComputerB, FinalizationOrigin.Recovery, At(1, 13, 40), reviewedAtUtc: Mark());
        service.Add(yesterday with { GeneratedAtText = "later" }, computer: ComputerB, finalizedAtUtc: At(1, 10, 9));
        service.Add(yesterday with { DailyFeature = yesterday.DailyFeature with { Text = "Synthetic: another question." } }, computer: ComputerA, origin: FinalizationOrigin.Manual,
            finalizedAtUtc: At(1, 15, 0), reviewedAtUtc: Now.AddHours(-1));
        // Two days ago: one with the same content. Three: a PDF that isn't the declared one. Five: reviewed, and its PDF came a day later.
        service.Add(service.Own[Today.AddDays(-2)] with { GeneratedAtText = "later" }, computer: ComputerA, finalizedAtUtc: At(2, 10, 7));
        service.Add(service.Own[Today.AddDays(-3)] with { Shows = [] }, FinalizedVersionPdfState.Unverified, ComputerB, finalizedAtUtc: At(3, 10, 4), reviewedAtUtc: Mark());
        service.Add(service.Own[Today.AddDays(-5)] with { OperationalNotes = ["Synthetic: gate 2 opened late."] }, computer: ComputerA, finalizedAtUtc: At(5, 10, 6), pdfArrivedUtc: Now.AddHours(1), reviewedAtUtc: Now.AddHours(-1));
        if (!waiting)
        {
            return service;
        }

        // A date this computer has no record of.
        service.Add(Snapshot(Today.AddDays(-10)) with { OperationalNotes = ["Synthetic: finalized on the other computer only."] }, FinalizedVersionPdfState.Missing, ComputerA, finalizedAtUtc: At(10, 10, 3));
        return service;
    }
}

// Phase 22F: Settings (Personal Sync) and Season Price History fixtures.
internal static partial class Fixtures
{
    public const string GoldPassKey = "syn|SeasonPasses|Gold Season Pass";

    public static (FakePersonalSyncSettingsService Settings, FakePersonalSyncCoordinator Coordinator, FakePersonalSyncConflictResolutionService Conflicts) Sync(SyncFixture kind)
    {
        var deviceId = new Guid("3f2a9c1e-5b7d-4e8a-9c6f-1d2e3a4b5c6d");
        const string root = @"C:\Users\associate\OneDrive - Personal\Carowinds Operations Sync";
        var settings = new FakePersonalSyncSettingsService { DeviceId = deviceId, SuggestedRoots = [@"C:\Users\associate\OneDrive - Personal"] };
        var coordinator = new FakePersonalSyncCoordinator();
        var conflicts = new FakePersonalSyncConflictResolutionService();
        var lastSync = Now.AddMinutes(-12);
        switch (kind)
        {
            case SyncFixture.UpToDate:
                settings.PersonalSyncEnabled = true; settings.SyncRootPath = root; settings.Status = PersonalSyncStatus.Ready;
                coordinator.CurrentStatus = PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate, LastSuccessfulSyncUtc = lastSync, LastAttemptUtc = lastSync };
                break;
            case SyncFixture.Conflict:
                settings.PersonalSyncEnabled = true; settings.SyncRootPath = root; settings.Status = PersonalSyncStatus.Ready;
                coordinator.CurrentStatus = PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.ConflictAttention, ConflictCount = 2, LastSuccessfulSyncUtc = lastSync, LastAttemptUtc = Now };
                conflicts.NextConflicts =
                [
                    new SyncConflictSummary(SyncEntityType.AssociateDraft, "2026-10-17", "Passdown draft — Saturday, October 17, 2026", false, false, Guid.NewGuid(), 4, Now.AddMinutes(-30), Now.AddMinutes(-12), false),
                    new SyncConflictSummary(SyncEntityType.OperationalNote, Guid.NewGuid().ToString(), "Operational note — Synthetic: South Gate scanner #3 out of service", false, false, Guid.NewGuid(), 2, Now.AddHours(-2), Now.AddMinutes(-12), false),
                ];
                var draft = AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = 38_500, OperationalNotes = ["Synthetic: open gate 2 at 5:30 PM"] };
                conflicts.NextDraftDetail = new DraftConflictDetail(Today, draft, draft with { ProjectedAttendance = 41_000, PreSolds = 12_400, OperationalNotes = ["Synthetic: open gate 2 at 6:00 PM", "Synthetic: extra cart at gate 1"] }, false, false, conflicts.NextConflicts[0].RemoteDeviceId, Now.AddMinutes(-30), HasNewerRemoteActivity: true);
                break;
            case SyncFixture.LongPath:
                // Phase 35G: a deep synthetic folder path, to check that Settings wraps or trims it without overflow.
                settings.PersonalSyncEnabled = true; settings.Status = PersonalSyncStatus.Ready;
                settings.SyncRootPath = @"C:\Users\associate.with.a.long.synthetic.account.name\OneDrive - Synthetic Organisation Name For Layout Testing\Shared Operations Folders\Admissions\Guest Services Team Records\Carowinds Operations Sync";
                coordinator.CurrentStatus = PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate, LastSuccessfulSyncUtc = lastSync, LastAttemptUtc = lastSync };
                break;
            case SyncFixture.PausedMissing or SyncFixture.PausedUnknown or SyncFixture.PausedOther:
                // The texts of PersonalSyncSettingsService.
                const string missing = "The file that identifies this sync folder (manifest.json) is missing. Nothing is sent, received or changed until it is back. OneDrive may still be loading it; sync then continues by itself.";
                var (pause, reason) = kind switch
                {
                    SyncFixture.PausedMissing => (SyncFolderPause.IdentityCanBeRestored, missing),
                    SyncFixture.PausedUnknown => (SyncFolderPause.IdentityUnknown, missing
                        + " This computer can't tell for certain which identity belongs to this folder. If the file doesn't come back, restore it on a computer that has synced with this folder, or choose another folder."),
                    _ => (SyncFolderPause.OtherIdentity,
                        "This sync folder has a different identity from the one this computer last synced with. Nothing is sent, received or changed until you choose. It can also stay paused."),
                };
                settings.PersonalSyncEnabled = true; settings.SyncRootPath = root;
                settings.SnapshotFactory = () => new PersonalSyncSettingsSnapshot(true, root, PersonalSyncStatus.Paused, reason, settings.SuggestedRoots, deviceId, Guid.Empty, Pause: pause);
                coordinator.CurrentStatus = PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.Paused, LastSuccessfulSyncUtc = lastSync, LastAttemptUtc = Now };
                break;
            case SyncFixture.Error:
                settings.PersonalSyncEnabled = true; settings.SyncRootPath = root; settings.Status = PersonalSyncStatus.FolderUnavailable;
                settings.StatusDetail = "The sync folder can't be reached. Work is saved on this computer and will sync once the folder is back.";
                coordinator.CurrentStatus = PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.Error, LastSuccessfulSyncUtc = Now.AddDays(-1), LastAttemptUtc = Now, LastErrorMessage = "Couldn't write to the sync folder (access denied)." };
                break;
        }

        return (settings, coordinator, conflicts);
    }

    public static void SeedPriceHistory(FakeSeasonPriceHistoryService service)
    {
        service.Products.Add(new PriceHistoryProduct(GoldPassKey, "Gold Season Pass", PriceHistoryFamily.SeasonPass, true, 3));
        service.Products.Add(new PriceHistoryProduct("syn|SeasonPasses|Prestige Season Pass", "Prestige Season Pass", PriceHistoryFamily.SeasonPass, true, 1));
        service.Products.Add(new PriceHistoryProduct("syn|AddOns|All Season Dining", "All Season Dining", PriceHistoryFamily.SeasonPassAddOn, true, 2));
        SeasonPriceHistoryInterval I(string key, int seq, decimal amount, PriceKind kind, string name, int fromDay, int toDay) =>
            new(key, seq, amount, kind, null, null, name, "Official season passes page", Now.AddDays(fromDay), Now.AddDays(toDay), SeasonPriceHistoryOrigin.Observed);
        service.Intervals[GoldPassKey] =
        [
            I(GoldPassKey, 1, 109.99m, PriceKind.StandardCatalog, "Gold Season Pass", -60, -31),
            I(GoldPassKey, 2, 99.99m, PriceKind.Sale, "Gold Season Pass", -30, -8),
            I(GoldPassKey, 3, 129.99m, PriceKind.StandardCatalog, "Gold Season Pass", -7, 0),
        ];
    }
}
