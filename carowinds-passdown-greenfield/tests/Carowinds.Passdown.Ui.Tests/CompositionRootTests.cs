using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Concurrency;
using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Verifies the Desktop composition root (Phase 3G Part K) can actually resolve
/// <see cref="IRefreshOrchestrator"/> and everything it depends on. Resolving every singleton
/// registered in <c>App.BuildServiceProvider</c> does no I/O by itself (no repository opens a
/// SQLite connection, no adapter makes an HTTP call, no browser factory launches Playwright, until
/// something actually calls one of them) — so this stays a fast, offline test rather than a live
/// smoke test.
/// </summary>
public class CompositionRootTests
{
    [Fact]
    public void BuildServiceProvider_ResolvesRefreshOrchestrator()
    {
        var provider = App.BuildServiceProvider();

        var orchestrator = provider.GetRequiredService<IRefreshOrchestrator>();

        Assert.NotNull(orchestrator);
    }

    [Fact]
    public void BuildServiceProvider_RegistersThirteenSourceRegistrations()
    {
        var provider = App.BuildServiceProvider();

        var registrations = provider.GetRequiredService<IReadOnlyList<SourceRegistration>>();

        // Phase 13C added 2: dated-bring-a-friend-duo.official and military-first-responder.official.
        // Phase 15A added 1 more: dated-bring-a-friend.official.
        // Phase 21A added 1 more: dated-military-first-responder.official.
        // Phase 21C added 1 more: show-schedule.official.
        // Phase 31 added 1 more: operating-events.official (official event schedule).
        Assert.Equal(15, registrations.Count); // Phase 32: + Pass Perks
        Assert.Equal(15, registrations.Select(r => r.SourceId).Distinct().Count());
    }

    /// <summary>The hours-only check is an optional parameter of the coordinator and the finalizer, so a lost registration would silently bring the late hours back.</summary>
    [Fact]
    public void BuildServiceProvider_RegistersTheParkHoursCheck()
    {
        var provider = App.BuildServiceProvider();
        Assert.IsType<ParkHoursCheck>(provider.GetRequiredService<IParkHoursCheck>());
    }

    /// <summary>
    /// The review of other finalized versions is an optional parameter of both screens, so a lost registration would silently show no count. The
    /// screens themselves aren't made here: that would read the real database.
    /// </summary>
    [Fact]
    public void BuildServiceProvider_GivesHistoryAndSettingsTheReviewOfFinalizedVersions()
    {
        var provider = App.BuildServiceProvider();
        Assert.IsType<FinalizedVersionReviewService>(provider.GetRequiredService<IFinalizedVersionReviewService>());
        Assert.Same(provider.GetRequiredService<IFinalizedVersionReviewService>(), provider.GetRequiredService<IFinalizedVersionReviewService>());
        foreach (var screen in new[] { typeof(PassdownHistoryViewModel), typeof(PersonalSyncSettingsViewModel) })
        {
            Assert.Contains(Assert.Single(screen.GetConstructors()).GetParameters(), parameter => parameter.ParameterType == typeof(IFinalizedVersionReviewService));
        }

        Assert.NotNull(provider.GetRequiredService<Carowinds.Passdown.Application.PersonalSync.IPersonalSyncCoordinator>());
    }

    /// <summary>Phase 31: the season and deals read services resolve, and the Associate screen receives the deals service.</summary>
    [Fact]
    public void BuildServiceProvider_ResolvesPhase31SeasonAndDealsServices()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<Carowinds.Passdown.Application.Seasons.IOperatingSeasonService>());
        Assert.NotNull(provider.GetRequiredService<Carowinds.Passdown.Application.Seasons.IOfficialDealsService>());
        Assert.NotNull(provider.GetRequiredService<Carowinds.Passdown.Application.Persistence.IOfficialReferenceDocumentRepository>());
    }

    /// <summary>
    /// Phase 13B Part F/Y source-coverage matrix: fails the build if a currently-supported source
    /// family is ever accidentally dropped from the registration list — the exact list
    /// <see cref="RefreshOrchestrator.RunUserForcedRefreshAsync"/> force-refreshes end to end,
    /// since it iterates every registration with no category filtering.
    /// </summary>
    [Fact]
    public void BuildServiceProvider_SourceRegistrations_CoverEveryExpectedFamily()
    {
        var provider = App.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IReadOnlyList<SourceRegistration>>();

        var datedCategories = registrations.Where(r => r.Scope == SourceScope.Dated).Select(r => r.Category).ToHashSet();
        var catalogCategories = registrations.Where(r => r.Scope == SourceScope.Catalog).Select(r => r.Category).ToList();

        Assert.Equal(
            new HashSet<SourceCategory>
            {
                SourceCategory.ParkHours,
                SourceCategory.DatedAdmissionTickets,
                SourceCategory.DatedFastLane,
                SourceCategory.HauntedAttractions,
                SourceCategory.BringAFriendDuo,
                SourceCategory.DatedBringAFriend,
                SourceCategory.DatedMilitaryFirstResponder,
                SourceCategory.ShowSchedule,
            },
            datedCategories);

        // AddOns appears twice — season-pass add-ons and general add-ons are independent source ids
        // sharing one category/freshness policy (spec §6.2) — both registrations must still exist.
        Assert.Equal(
            new[]
            {
                SourceCategory.Promotions, SourceCategory.SeasonPasses, SourceCategory.AddOns, SourceCategory.AddOns,
                SourceCategory.MilitaryFirstResponder,
                SourceCategory.OperatingEvents, // Phase 31: date-independent official event schedule
                SourceCategory.PassPerks, // Phase 32: date-independent official Pass Perks
            }.OrderBy(c => c),
            catalogCategories.OrderBy(c => c));
    }

    /// <summary>Phase 13B Part K: the overlap-lock factory <c>AssociatePassdownService</c> uses to guard <c>RefreshMode.UserForced</c> resolves from the same composition root.</summary>
    [Fact]
    public void BuildServiceProvider_GivesTheDashboardServiceTheCacheOnlyPassPerksReader()
    {
        // Phase 35E Dashboard: the optional IPassPerksService dependency must be wired, or the Pass Perks card
        // would always read "not checked". The service only reads the stored official document.
        var provider = App.BuildServiceProvider();

        var dashboard = provider.GetRequiredService<Carowinds.Passdown.Application.Dashboard.IOperationsDashboardService>();
        var captured = dashboard.GetType()
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => f.FieldType == typeof(Carowinds.Passdown.Application.PassPerks.IPassPerksService))
            .GetValue(dashboard);

        Assert.Same(provider.GetRequiredService<Carowinds.Passdown.Application.PassPerks.IPassPerksService>(), captured);
    }

    [Fact]
    public void BuildServiceProvider_ResolvesScheduledRefreshLockFactory()
    {
        var provider = App.BuildServiceProvider();

        var factory = provider.GetRequiredService<Func<IScheduledRefreshLock>>();

        Assert.NotNull(factory);
        using var scheduledLock = factory();
        Assert.NotNull(scheduledLock);
    }

    // Phase 6A Part L #19/#14: the normal launch path still resolves MigrationRunner/MainViewModel
    // from the same composition root a scheduled-refresh launch reuses, proving Phase 6A's headless
    // addition left normal startup behavior unchanged. Deliberately does not resolve MainWindow
    // itself here: constructing a Window requires running on the headless dispatcher's own thread
    // (see AssociateViewTests' remarks on Window vs. UserControl construction) — App.axaml.cs's
    // registration of MainWindow is unchanged by Phase 6A, and MainWindow's own construction is
    // exercised by the app's normal interactive startup, not by this offline unit test. Also
    // deliberately does not call MigrationRunner.Run() here: doing so would write to the real
    // per-user AppPaths database during an offline unit test — Phase 6A's own
    // migration-runs-before-refresh coverage uses an isolated temp database instead
    // (ScheduledRefreshHostTests).
    /// <summary>Phase 35D: the navy title bar is wired through the Windows DWM caption styler (inert off Windows).</summary>
    [Fact]
    public void BuildServiceProvider_ResolvesTheWindowsCaptionStyler()
    {
        var provider = App.BuildServiceProvider();

        Assert.IsType<Carowinds.Passdown.Infrastructure.Windowing.WindowsCaptionStyler>(
            provider.GetRequiredService<Carowinds.Passdown.Application.Windowing.IWindowCaptionStyler>());
    }

    [Fact]
    public void BuildServiceProvider_NormalMode_ResolvesMigrationRunnerAndMainViewModel()
    {
        var provider = App.BuildServiceProvider();

        var migrationRunner = provider.GetRequiredService<MigrationRunner>();
        var mainViewModel = provider.GetRequiredService<MainViewModel>();

        Assert.NotNull(migrationRunner);
        Assert.NotNull(mainViewModel);
    }

    // Phase 40 (spec §24A.2): the app's MainViewModel gets the one Placement section (a singleton, so its view and date
    // survive section changes); resolving it does no I/O (the store is read only when the section is first shown).
    [Fact]
    public void BuildServiceProvider_GivesTheShellItsPlacementSection()
    {
        var provider = App.BuildServiceProvider();

        var mainViewModel = provider.GetRequiredService<MainViewModel>();

        Assert.True(mainViewModel.HasPlacement);
        Assert.Same(provider.GetRequiredService<PlacementViewModel>(), mainViewModel.Placement);
    }

    // Phase 9D: the History screen's Application/Desktop seams resolve from the same composition
    // root — proves IPassdownHistoryService/IFinalizedPdfLauncher/PassdownHistoryViewModel are wired,
    // without doing any I/O (registering a singleton/transient does none by itself).
    [Fact]
    public void BuildServiceProvider_ResolvesPassdownHistoryServices()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IPassdownHistoryService>());
        Assert.NotNull(provider.GetRequiredService<IFinalizedPdfLauncher>());
        Assert.NotNull(provider.GetRequiredService<PassdownHistoryViewModel>());
    }

    // Phase 10A: the Dashboard's Application/Desktop seams resolve from the same composition root —
    // proves IOperationsDashboardService/OperationsDashboardViewModel are wired, and that
    // MainViewModel now resolves with its third (Dashboard) constructor argument satisfied.
    [Fact]
    public void BuildServiceProvider_ResolvesOperationsDashboardServices()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOperationsDashboardService>());
        Assert.NotNull(provider.GetRequiredService<OperationsDashboardViewModel>());
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }

    // Phase 11A: the persistent Operational Notes foundation's Application-layer seams resolve from
    // the same composition root.
    [Fact]
    public void BuildServiceProvider_ResolvesOperationalNotesServices()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOperationalNoteRepository>());
        Assert.NotNull(provider.GetRequiredService<IOperationalNotesService>());
    }

    // Phase 11B: the Operational Notes Manager screen's Desktop-layer seam resolves from the same
    // composition root, and MainViewModel now resolves with its fourth (Notes) constructor argument
    // satisfied.
    [Fact]
    public void BuildServiceProvider_ResolvesOperationalNotesViewModel()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<OperationalNotesViewModel>());
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }

    // Phase 12A: the Operations Calendar foundation's Application/Desktop seams resolve from the same
    // composition root, and MainViewModel now resolves with its fifth (Calendar) constructor argument
    // satisfied.
    [Fact]
    public void BuildServiceProvider_ResolvesOperationsCalendarServices()
    {
        var provider = App.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOperationsCalendarService>());
        Assert.NotNull(provider.GetRequiredService<OperationsCalendarViewModel>().Lookup); // RC.19 Stage 5
        Assert.NotNull(provider.GetRequiredService<Carowinds.Passdown.Application.HoursHistory.IParkHoursHistoryService>());
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }
}
