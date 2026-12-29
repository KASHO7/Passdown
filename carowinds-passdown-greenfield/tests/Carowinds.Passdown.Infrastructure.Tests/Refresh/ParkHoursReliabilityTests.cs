using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Concurrency;
using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Freshness;
using Carowinds.Passdown.Application.HistoricalBackfill;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Infrastructure.Retrieval.Browser;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;
using Carowinds.Passdown.Infrastructure.Retrieval.Sources;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.Refresh;

/// <summary>
/// docs/park-hours-pricing-reliability.md, from the official answer (made up) to every reader of the hours, with the real
/// adapters, refresh, finalization rules and SQLite. The day is 2026-08-20: 10 AM to 7 PM, daily ticket $49.00.
/// </summary>
public class ParkHoursReliabilityTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 8, 20);
    private SqliteRepositoryTestFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static DateTimeOffset Eastern(int day, int hour, int minute = 0) => new DateTimeOffset(2026, 8, day, hour, minute, 0, TimeSpan.FromHours(-4)).ToUniversalTime();

    private sealed class Official : IRetrievalHttpClient
    {
        /// <summary>What the source says about <see cref="Day"/>: "open", "blank", "closed", "offline", "404" or "hangs".</summary>
        public string Answer { get; set; } = "open";
        public string Closing { get; set; } = "19:00";
        public bool SalesEnded { get; set; }
        public List<string> Hours { get; } = [];
        public int PriceRequests { get; private set; }

        public async Task<RetrievalHttpResponse> GetAsync(Uri requestUri, CancellationToken cancellationToken)
        {
            var date = Regex.Match(requestUri.Query, @"(\d{4})(\d\d)(\d\d)$");
            Hours.Add(date.Value);
            var answer = date.Value == "20260820" || Answer is "offline" ? Answer : "open";
            switch (answer)
            {
                case "offline": throw new HttpRequestException("offline");
                case "404": return new RetrievalHttpResponse(HttpStatusCode.NotFound, "application/json", """{"error":"Not Found","message":"none"}""");
                case "hangs": await new TaskCompletionSource().Task; break; // doesn't even react to its cancellation
            }

            var gate = answer == "open"
                ? $$"""{"operatingTypeId":24,"operatingTypeName":"Park","items":[{"timeFrom":"10:00","timeTo":"{{(date.Value == "20260820" ? Closing : "19:00")}}"}]}"""
                : "";
            return new RetrievalHttpResponse(HttpStatusCode.OK, "application/json",
                $$"""{"parkId":30,"dates":[{"date":"{{date.Groups[2]}}/{{date.Groups[3]}}/{{date.Groups[1]}}","isParkClosed":{{(answer == "closed" ? "true" : "false")}},"operatings":[{{gate}}]}]}""");
        }

        public Task<RetrievalHttpResponse> PostJsonAsync(Uri requestUri, string jsonBody, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        {
            PriceRequests++;
            return Task.FromResult(new RetrievalHttpResponse(HttpStatusCode.OK, "application/json",
                FixtureFile.ReadText(SalesEnded ? "dated-admission/after-closing-window.json" : "dated-admission/published-window.json")));
        }
    }

    private sealed class RecordingFinalization : IFinalizedPassdownFinalizationService
    {
        public Dictionary<DateOnly, AssociateWorkspace> Frozen { get; } = [];

        public Task<FinalizationResult> FinalizeAsync(DateOnly passdownDate, AssociateWorkspace workspace, FinalizationOrigin origin, DateTimeOffset finalizedAtUtc, CancellationToken cancellationToken = default)
        {
            Frozen.Add(passdownDate, workspace);
            return Task.FromResult(new FinalizationResult(FinalizationOutcome.Created, null!));
        }
    }

    private sealed class App
    {
        public required Official Official { get; init; }
        public required FakeClock Clock { get; init; }
        public required SqliteDatedResultRepository Dated { get; init; }
        public required SqliteAssociateDraftRepository Drafts { get; init; }
        public required SqliteFinalizedPassdownRepository Records { get; init; }
        public required RefreshOrchestrator Orchestrator { get; init; }
        public required OfficialDataRefreshCoordinator Coordinator { get; init; }
        public required ParkHoursSource HoursSource { get; init; }
        public required OfficialRefreshGate Gate { get; init; }
        public required ParkHoursCheck Check { get; init; }
        public required AssociatePassdownService Passdown { get; init; }
        public required OperationalNotesService Notes { get; init; }
        public List<OfficialRefreshActivity> Activities { get; } = [];

        public async Task At(DateTimeOffset now)
        {
            Clock.UtcNow = now;
            await Coordinator.RunDueCheckAsync();
        }

        public async Task<string> StoredAsync()
        {
            var workspace = await Passdown.LoadAssociateDateForFinalizationAsync(Day);
            var ticket = workspace.Products.FirstOrDefault(p => p.OfficialPriceAmount is not null)?.OfficialPriceAmount;
            return $"{workspace.ParkHours.Effective.Status} {workspace.ParkHours.Effective.Closing:HH:mm} ${ticket}";
        }

        public Task SaveDraftAsync(ManualHoursOverride? manual = null) => Drafts.SaveAsync(new AssociateDraft(
            Day, AssociateDraftPayload.CurrentSchemaVersion,
            JsonSerializer.Serialize(AssociateDraftPayload.CreateDefault() with { ManualHoursOverride = manual ?? ManualHoursOverride.Disabled }), Clock.UtcNow));

        public async Task<AssociateWorkspace> FinalizeAsync(IParkHoursCheck? check)
        {
            var frozen = new RecordingFinalization();
            var summary = await new ScheduledPassdownFinalizer(Drafts, Passdown, Records, frozen, Clock, NullLogger<ScheduledPassdownFinalizer>.Instance, parkHoursCheck: check)
                .FinalizeEligibleAsync();
            Assert.Equal(1, summary.FinalizedCount);
            return frozen.Frozen[Day];
        }
    }

    /// <summary>The app at 9:00 AM after its startup check. Its clock moves only when a test says so.</summary>
    private async Task<App> OpenAsync(int finalizationLimitMs = 15_000)
    {
        var official = new Official();
        var clock = new FakeClock(Eastern(20, 9));
        var dated = new SqliteDatedResultRepository(_fixture.ConnectionFactory);
        var states = new SqliteSourceStateRepository(_fixture.ConnectionFactory);
        var drafts = new SqliteAssociateDraftRepository(_fixture.ConnectionFactory);
        var hours = new ParkHoursSource(official, clock);
        SourceRegistration[] registrations =
        [
            new DatedSourceRegistration<ParkHoursPayload>(hours, dated),
            new DatedSourceRegistration<DatedAdmissionPayload>(new DatedAdmissionSource(official, clock), dated),
        ];
        var policies = FreshnessPolicyCatalog.Build(new FreshnessOptions());
        var orchestrator = new RefreshOrchestrator(registrations, new FreshnessPlanner(states, clock, policies), new RollingDatePlanner(clock, new RollingWindowOptions()),
            states, policies, new UnavailableJobBrowserSessionFactory(), clock, new RefreshOrchestratorOptions());
        var gate = new OfficialRefreshGate();
        var check = new ParkHoursCheck(registrations, dated, clock, finalizationTimeLimit: TimeSpan.FromMilliseconds(finalizationLimitMs));
        var notes = new OperationalNotesService(new SqliteOperationalNoteRepository(_fixture.ConnectionFactory), clock);
        var app = new App
        {
            Official = official, Clock = clock, Dated = dated, Drafts = drafts, Orchestrator = orchestrator, HoursSource = hours, Gate = gate, Check = check, Notes = notes,
            Records = new SqliteFinalizedPassdownRepository(_fixture.ConnectionFactory),
            Coordinator = new OfficialDataRefreshCoordinator(orchestrator, registrations, states, dated, policies, gate, clock,
                delayAsync: (_, token) => Task.Delay(Timeout.Infinite, token), parkHoursCheck: check),
            Passdown = new AssociatePassdownService(drafts, dated, new SqliteCatalogProductRepository(_fixture.ConnectionFactory), orchestrator, notes, clock),
        };
        await app.Coordinator.RunStartupAsync();
        gate.Completed += (_, activity) => app.Activities.Add(activity);
        Assert.Equal("Open 19:00 $49.00", await app.StoredAsync());
        return app;
    }

    [Theory]
    [InlineData("15:00")] // closes early
    [InlineData("22:00")] // stays open longer
    public async Task ChangedHoursOfToday_ArriveWithin30Minutes_WithoutAskingForPrices(string closing)
    {
        var app = await OpenAsync();
        await app.At(Eastern(20, 13)); // the four-hour check
        app.Official.Closing = closing;
        app.Official.SalesEnded = true;
        var prices = app.Official.PriceRequests;
        app.Official.Hours.Clear();

        await app.At(Eastern(20, 13, 29));
        Assert.Empty(app.Official.Hours);
        await app.At(Eastern(20, 13, 30));

        Assert.Equal(["20260820"], app.Official.Hours);
        Assert.Equal(prices, app.Official.PriceRequests);
        Assert.Equal($"Open {closing} $49.00", await app.StoredAsync());
        Assert.Equal(new OfficialRefreshActivity(OfficialRefreshKind.ParkHours, Day), app.Activities[^1]);
    }

    [Fact]
    public async Task HoursChecks_LeaveTheFourHourPriceScheduleAlone()
    {
        var app = await OpenAsync();
        var priceTimes = new List<string>();
        for (var now = Eastern(20, 9, 5); now <= Eastern(20, 21, 0); now = now.AddMinutes(5))
        {
            var before = app.Official.PriceRequests;
            await app.At(now);
            if (app.Official.PriceRequests > before)
            {
                priceTimes.Add(now.AddHours(-4).ToString("HH:mm"));
            }
        }

        Assert.Equal(["13:00", "17:00", "21:00"], priceTimes);
        Assert.Equal(1 + 24, app.Official.Hours.Count(date => date == "20260820")); // 9:00 AM, then every half hour, never twice at 1, 5 and 9 PM
    }

    [Fact]
    public async Task CheckOnlineAndTheFourHourCheck_CountAsTheHoursCheck()
    {
        var app = await OpenAsync();
        app.Clock.UtcNow = Eastern(20, 9, 20);
        await app.Orchestrator.RunUserForcedRefreshAsync(Day);
        app.Official.Hours.Clear();
        await app.At(Eastern(20, 9, 30));
        await app.At(Eastern(20, 9, 49));
        Assert.Empty(app.Official.Hours);
        await app.At(Eastern(20, 9, 50));
        Assert.Single(app.Official.Hours);
    }

    [Fact]
    public async Task TheLoopWakesUpInTimeForTheNextHoursCheck()
    {
        var app = await OpenAsync();
        app.Clock.UtcNow = Eastern(20, 9, 27);
        Assert.Equal(TimeSpan.FromMinutes(3), await app.Coordinator.RunDueCheckAsync());
        app.Clock.UtcNow = Eastern(20, 23, 40);
        await app.Coordinator.RunDueCheckAsync();
        app.Clock.UtcNow = Eastern(21, 0, 3);
        Assert.Equal(TimeSpan.FromMinutes(2), await app.Coordinator.RunDueCheckAsync());
    }

    [Fact]
    public async Task AnotherProcessHoldingTheLock_OnlyPostponesTheCheck()
    {
        var app = await OpenAsync();
        app.Official.Closing = "15:00";
        var free = false;
        var gate = new OfficialRefreshGate(() => new OtherProcess(() => free));
        var coordinator = new OfficialDataRefreshCoordinator(app.Orchestrator, [], new SqliteSourceStateRepository(_fixture.ConnectionFactory), app.Dated,
            FreshnessPolicyCatalog.Build(new FreshnessOptions()), gate, app.Clock, parkHoursCheck: app.Check);
        app.Clock.UtcNow = Eastern(20, 10);
        await coordinator.RunDueCheckAsync();
        Assert.Equal("Open 19:00 $49.00", await app.StoredAsync());
        free = true;
        app.Clock.UtcNow = Eastern(20, 10, 5);
        await coordinator.RunDueCheckAsync();
        Assert.Equal("Open 15:00 $49.00", await app.StoredAsync());
    }

    private sealed class OtherProcess(Func<bool> free) : IScheduledRefreshLock
    {
        public bool TryAcquire() => free();

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task ACorrectionAfterTheLastCheckOfTheDay_IsFetchedOnceAfterMidnight()
    {
        var app = await OpenAsync();
        await app.At(Eastern(20, 23, 45));
        app.Official.Closing = "21:30";
        app.Official.SalesEnded = true;
        app.Official.Hours.Clear();

        await app.At(Eastern(21, 0, 4));
        Assert.DoesNotContain("20260820", app.Official.Hours);
        await app.At(Eastern(21, 0, 5));
        Assert.Equal("Open 21:30 $49.00", await app.StoredAsync());

        for (var now = Eastern(21, 0, 10); now < Eastern(21, 12); now = now.AddMinutes(5))
        {
            await app.At(now);
        }

        Assert.Single(app.Official.Hours, "20260820");
        var backfill = new HistoricalBackfillService(app.HoursSource, app.Dated, app.Gate, app.Clock, delayAsync: (_, _) => Task.CompletedTask);
        await backfill.RunSessionAsync();
        Assert.Single(app.Official.Hours, "20260820");
    }

    [Fact]
    public async Task AFailedLastCheck_IsRepeatedWithTheNextHalfHourlyChecks()
    {
        var app = await OpenAsync();
        await app.At(Eastern(20, 23, 45));
        app.Official.Closing = "21:30";
        app.Official.Answer = "offline";
        app.Official.Hours.Clear();
        for (var now = Eastern(21, 0, 5); now <= Eastern(21, 1, 0); now = now.AddMinutes(5))
        {
            await app.At(now);
        }

        Assert.Equal(2, app.Official.Hours.Count(date => date == "20260820")); // 12:05, then with today's check at 12:45
        Assert.Equal("Open 19:00 $49.00", await app.StoredAsync());
        app.Official.Answer = "open";
        await app.At(Eastern(21, 1, 15));
        Assert.Equal("Open 21:30 $49.00", await app.StoredAsync());
    }

    [Fact]
    public async Task AnAppOpenedTwoDaysLater_StillGetsTheLastHours()
    {
        var app = await OpenAsync();
        app.Official.Closing = "15:00";
        await app.At(Eastern(22, 8));
        Assert.Equal("Open 15:00 $49.00", await app.StoredAsync());
    }

    [Theory]
    [InlineData("blank", "Open 19:00 $49.00", AssociateVerificationState.PreviouslyVerified)]
    [InlineData("404", "Open 19:00 $49.00", AssociateVerificationState.Stale)]
    [InlineData("offline", "Open 19:00 $49.00", AssociateVerificationState.Stale)]
    [InlineData("closed", "Closed  $49.00", AssociateVerificationState.Closed)]
    [InlineData("open", "Open 19:00 $49.00", AssociateVerificationState.Verified)] // after closing the source simply keeps the day's hours
    public async Task OtherAnswers_AfterClosing_AndOnTheNextDay(string answer, string expected, AssociateVerificationState state)
    {
        foreach (var (checkedAt, byHand) in new[] { (Eastern(20, 20), true), (Eastern(20, 20, 30), false), (Eastern(21, 0, 5), false), (Eastern(21, 10), true) })
        {
            _fixture.Dispose();
            _fixture = new SqliteRepositoryTestFixture();
            var app = await OpenAsync();
            app.Official.Answer = answer;
            app.Official.SalesEnded = true;
            app.Clock.UtcNow = checkedAt;
            if (byHand)
            {
                await app.Orchestrator.RunUserForcedRefreshAsync(Day);
            }
            else
            {
                await app.Coordinator.RunDueCheckAsync();
            }

            Assert.Equal(expected, await app.StoredAsync());
            Assert.Equal(state, (await app.Passdown.LoadAssociateDateAsync(Day)).ParkHours.Verification.State);

            app.Official.Answer = "open"; // valid hours always win again
            app.Official.Closing = "18:00";
            await app.Orchestrator.RunUserForcedRefreshAsync(Day);
            Assert.Equal("Open 18:00 $49.00", await app.StoredAsync());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConfirmedClosure_IsNotErasedByAnAnswerWithoutHours_BeforeItIsFinalized(bool afterMidnight)
    {
        var app = await OpenAsync();
        await app.SaveDraftAsync();
        app.Official.Answer = "closed";
        await app.At(Eastern(20, 9, 30));
        app.Official.Answer = "blank";
        await app.At(Eastern(20, 10));
        Assert.Equal("Closed  $49.00", await app.StoredAsync());
        if (afterMidnight)
        {
            await app.At(Eastern(21, 0, 5));
        }

        app.Clock.UtcNow = Eastern(21, 6);
        var frozen = (await app.FinalizeAsync(app.Check)).ParkHours;
        Assert.Equal("Closed", frozen.Effective.Status.ToString());
        Assert.Equal(AssociateVerificationState.PreviouslyVerified, frozen.Verification.State);
    }

    [Fact]
    public async Task AFailedHoursCheck_DoesNotMakeSelectingTodayAskForPrices()
    {
        var app = await OpenAsync();
        app.Coordinator.Start();
        await app.Coordinator.StartupCompletion;
        app.Official.Answer = "offline";
        app.Clock.UtcNow = Eastern(20, 9, 30);
        await app.Check.CheckAsync([Day]);
        var prices = app.Official.PriceRequests;
        Assert.Equal(DateCheckOutcome.SkippedFresh, await app.Coordinator.CheckDateIfStaleAsync(Day));
        Assert.Equal(prices, app.Official.PriceRequests);
        await app.Coordinator.StopAsync();
    }

    /// <summary>Owner's decision of 2026-12-29: verified hours of a future date stay too, as older information, until the source says something new.</summary>
    [Fact]
    public async Task HoursOfAFutureDate_SurviveAnAnswerWithoutHours_ButNotNewHoursOrAClosure()
    {
        var app = await OpenAsync();
        app.Clock.UtcNow = Eastern(18, 12);
        async Task<AssociateParkHoursView> AnswerAsync(string answer, string closing = "19:00")
        {
            (app.Official.Answer, app.Official.Closing) = (answer, closing);
            app.Clock.UtcNow = app.Clock.UtcNow.AddMinutes(10);
            await app.Orchestrator.RunUserForcedRefreshAsync(Day);
            return (await app.Passdown.LoadAssociateDateAsync(Day)).ParkHours;
        }

        var verified = await AnswerAsync("open");
        var kept = await AnswerAsync("blank");
        Assert.Equal((new TimeOnly(10, 0), new TimeOnly(19, 0)), (kept.OfficialOpening, kept.OfficialClosing));
        Assert.Equal((AssociateVerificationState.PreviouslyVerified, verified.Verification.LastVerifiedAt), (kept.Verification.State, kept.Verification.LastVerifiedAt));
        Assert.Equal("Open 19:00 $49.00", await app.StoredAsync());

        var revised = await AnswerAsync("open", "17:00");
        Assert.Equal((new TimeOnly(17, 0), AssociateVerificationState.Verified), (revised.OfficialClosing, revised.Verification.State));

        await AnswerAsync("blank");
        var closed = await AnswerAsync("closed");
        Assert.Equal((null, AssociateVerificationState.Closed), (closed.OfficialClosing, closed.Verification.State));

        var stillClosed = await AnswerAsync("blank"); // a missing schedule doesn't open the park again
        Assert.Equal(("Closed", AssociateVerificationState.PreviouslyVerified), (stillClosed.Effective.Status.ToString(), stillClosed.Verification.State));
    }

    [Fact]
    public async Task AFutureDateThatNeverHadHours_IsStillNotPublished()
    {
        var app = await OpenAsync();
        _fixture.Dispose();
        _fixture = new SqliteRepositoryTestFixture();
        var dated = new SqliteDatedResultRepository(_fixture.ConnectionFactory);
        app.Official.Answer = "blank";
        app.Clock.UtcNow = Eastern(18, 12);
        await new DatedSourceRegistration<ParkHoursPayload>(app.HoursSource, dated).ExecuteAsync(Day, default);
        var stored = await dated.GetAsync(new DatedResultKey(SourceCategory.ParkHours, Day));
        Assert.Equal(RetrievalStatus.NotPublished, stored!.SuccessEvidence!.Status);
        Assert.Null(stored.SuccessPayloadJson);
    }

    [Fact]
    public async Task ManualHours_StayInEffect_AndTheOfficialHoursStillUpdate()
    {
        var app = await OpenAsync();
        await app.SaveDraftAsync(new ManualHoursOverride(true, new TimeOnly(11, 0), new TimeOnly(16, 0)));
        app.Official.Closing = "15:00";
        await app.At(Eastern(20, 9, 30));
        var hours = (await app.Passdown.LoadAssociateDateAsync(Day)).ParkHours;
        Assert.Equal((new TimeOnly(16, 0), new TimeOnly(15, 0)), (hours.Effective.Closing, hours.OfficialClosing));

        app.Official.Closing = "14:00";
        app.Clock.UtcNow = Eastern(21, 6);
        var frozen = (await app.FinalizeAsync(app.Check)).ParkHours;
        Assert.True(frozen.Effective.IsManualOverrideApplied);
        Assert.Equal(new TimeOnly(16, 0), frozen.Effective.Closing);
    }

    [Fact]
    public async Task Finalization_AsksForTheHoursFirst_AndOnlyForTheHours()
    {
        var app = await OpenAsync();
        await app.SaveDraftAsync();
        await app.At(Eastern(21, 0, 5));
        app.Official.Closing = "15:00"; // corrected at 2 AM
        app.Official.SalesEnded = true;
        app.Official.Hours.Clear();
        var prices = app.Official.PriceRequests;
        app.Clock.UtcNow = Eastern(21, 6);

        var frozen = await app.FinalizeAsync(app.Check);

        Assert.Equal(new TimeOnly(15, 0), frozen.ParkHours.Effective.Closing);
        Assert.Contains(frozen.Products, product => product.OfficialPriceAmount == 49.00m);
        Assert.Equal(["20260820"], app.Official.Hours);
        Assert.Equal(prices, app.Official.PriceRequests);

        await app.Check.CheckBeforeFinalizationAsync([Day]); // already asked since 6 AM
        Assert.Single(app.Official.Hours);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("404")]
    [InlineData("blank")]
    [InlineData("hangs")]
    public async Task Finalization_GoesOnWithTheStoredHours_WhenTheSourceDoesNotHelp(string answer)
    {
        var app = await OpenAsync(answer == "hangs" ? 300 : 15_000);
        await app.SaveDraftAsync();
        app.Official.Answer = answer;
        app.Clock.UtcNow = Eastern(21, 6);

        var frozen = await app.FinalizeAsync(app.Check).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(new TimeOnly(19, 0), frozen.ParkHours.Effective.Closing);
        Assert.Contains(frozen.Products, product => product.OfficialPriceAmount == 49.00m);
    }

    [Fact]
    public async Task ClosingTheAppDuringTheCheck_StopsFinalization_InsteadOfFreezingOldHours()
    {
        var app = await OpenAsync();
        await app.SaveDraftAsync();
        app.Official.Answer = "hangs";
        app.Clock.UtcNow = Eastern(21, 6);
        using var closing = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var frozen = new RecordingFinalization();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScheduledPassdownFinalizer(app.Drafts, app.Passdown, app.Records, frozen, app.Clock, NullLogger<ScheduledPassdownFinalizer>.Instance, parkHoursCheck: app.Check)
                .FinalizeEligibleAsync(closing.Token));
        Assert.Empty(frozen.Frozen);
    }

    [Fact]
    public async Task AnAlreadyFinalizedDate_IsNeitherAskedForNorChanged()
    {
        var app = await OpenAsync();
        await app.SaveDraftAsync();
        app.Clock.UtcNow = Eastern(21, 6);
        var original = new FinalizedPassdown(Guid.NewGuid(), Day, app.Clock.UtcNow, 2, "{}", "hash", FinalizationOrigin.Scheduled, [1, 2, 3], "sha", 3);
        await app.Records.AddAsync(original);
        app.Official.Closing = "15:00";
        app.Official.Hours.Clear();

        var summary = await new ScheduledPassdownFinalizer(app.Drafts, app.Passdown, app.Records, new RecordingFinalization(), app.Clock, NullLogger<ScheduledPassdownFinalizer>.Instance, parkHoursCheck: app.Check)
            .FinalizeEligibleAsync();
        Assert.Equal((1, 0), (summary.AlreadyFinalizedCount, summary.FinalizedCount));
        Assert.Empty(app.Official.Hours);

        await app.Coordinator.RunDueCheckAsync(); // the Calendar still learns the late hours
        Assert.Equal("Open 15:00 $49.00", await app.StoredAsync());
        var kept = (await app.Records.GetByIdAsync(original.Id))!;
        Assert.Equal((original.SnapshotJson, original.ContentHash), (kept.SnapshotJson, kept.ContentHash));
        Assert.Equal(original.PdfBytes, kept.PdfBytes);
    }

    [Theory]
    [InlineData("open", "Open", "15:00")]
    [InlineData("blank", "Open", "19:00")]
    [InlineData("closed", "Closed", "")]
    public async Task EveryScreenShowsTheSameHours(string answer, string status, string closing)
    {
        var app = await OpenAsync();
        app.Official.Closing = "15:00";
        app.Official.Answer = answer;
        await app.At(Eastern(20, 9, 30));

        var passdown = (await app.Passdown.LoadAssociateDateAsync(Day)).ParkHours; // also the PDF, the weather outlook and the Morning Message
        var dashboard = (await new OperationsDashboardService(app.Passdown, app.Records, app.Notes, app.Clock).GetTodayAsync()).ParkStatus;
        var calendar = (await new OperationsCalendarService(app.Passdown, app.Drafts, app.Dated, app.Records, app.Notes, app.Clock).LoadAsync(new DateOnly(2026, 8, 1), Day))
            .Days.Single(day => day.Date == Day); // Placement reads the Calendar's days

        Assert.Equal((status, closing), (passdown.Effective.Status.ToString(), $"{passdown.Effective.Closing:HH:mm}"));
        Assert.Equal(passdown, dashboard.Hours);
        Assert.Equal(passdown, calendar.ParkHours);
        Assert.Equal(status, dashboard.Status.ToString());
        Assert.Equal(status, calendar.OperatingState.ToString());
    }
}
