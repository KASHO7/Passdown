using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Concurrency;
using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.Diagnostics;
using Carowinds.Passdown.Application.HistoricalBackfill;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Infrastructure.Clipboard;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Freshness;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Preferences;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Retrieval.Browser;
using Carowinds.Passdown.Application.ProductDetails;
using Carowinds.Passdown.Application.PassPerks;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Application.SpellCheck;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Application.Updates;
using Carowinds.Passdown.Application.Weather;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Promotions;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Domain.Weather;
using Carowinds.Passdown.Domain.Updates;
using Carowinds.Passdown.Infrastructure;
using Carowinds.Passdown.Infrastructure.Concurrency;
using Carowinds.Passdown.Infrastructure.Diagnostics;
using Carowinds.Passdown.Infrastructure.Files;
using Carowinds.Passdown.Infrastructure.Logging;
using Carowinds.Passdown.Infrastructure.PdfOutput;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Accessibility;
using Carowinds.Passdown.Infrastructure.Preferences;
using Carowinds.Passdown.Infrastructure.Retrieval.Browser;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;
using Carowinds.Passdown.Infrastructure.Retrieval.Sources;
using Carowinds.Passdown.Infrastructure.SpellCheck;
using Carowinds.Passdown.Infrastructure.Updates;
using Carowinds.Passdown.Infrastructure.Updates.Installation;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Time;
using Carowinds.Passdown.Infrastructure.Weather;
using Carowinds.Passdown.Infrastructure.Weather.Nws;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Carowinds.Passdown.Ui.Tests")]

namespace Carowinds.Passdown.Desktop;

public partial class App : global::Avalonia.Application
{
    private IServiceProvider? _services;

    /// <summary>
    /// Phase 15D: process creation time, used as the fixed zero-point for the startup checkpoints
    /// logged below. Captured once, as early as this type is first touched (<see cref="Initialize"/>
    /// is the first thing <see cref="Program.Main"/>'s Avalonia branch calls), so the resulting
    /// deltas include CLR/self-contained-runtime startup cost that happens before <c>Main</c>'s own
    /// first line runs — the one phase of startup that cannot be measured any other way from managed
    /// code, and the one the Phase 15D investigation needed evidence for (see
    /// docs/phase13-hardening.md's Phase 15D section: "packaged EXE vs dotnet run").
    /// </summary>
    private static readonly DateTime ProcessStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    private double _xamlLoadedMs;
    private double _serviceProviderBuiltMs;

    private static double ElapsedSinceProcessStartMs() => (DateTime.UtcNow - ProcessStartUtc).TotalMilliseconds;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        _xamlLoadedMs = ElapsedSinceProcessStartMs();

        _services = BuildServiceProvider();
        _serviceProviderBuiltMs = ElapsedSinceProcessStartMs();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = _services ?? throw new InvalidOperationException(
                $"{nameof(_services)} was not initialized; {nameof(Initialize)} must run first.");

            // Phase 18B REL-005: the interactive app's own persistent log (app-yyyyMMdd.log). Added
            // here, on the real desktop-lifetime path only — not in BuildServiceProvider, which the
            // --scheduled-refresh host and headless tests also use — so the two logs never mix.
            AttachInteractiveFileLog(services);

            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
            // Phase 18D: full version (+commit) and the executable path, so the app log proves which
            // copy was launched (e.g. by Windows Search vs. the current release folder).
            var build = BuildIdentity.FromAssembly(typeof(App).Assembly, Environment.ProcessPath);
            logger.LogInformation(
                "Carowinds Operations starting (version {Version}, executable {ExecutablePath}, OS {OS}, 64-bit {Is64Bit}).",
                build.FullVersion, build.ExecutablePath ?? "unknown", Environment.OSVersion.VersionString, Environment.Is64BitProcess);

            // Phase 23C: the saved appearance (System/Light/Dark) is applied before anything else that
            // could create a window — and before migrations, which it does not depend on — so a saved
            // Light or Dark is the first theme ever drawn. One tiny local file read; never throws.
            ApplySavedAppearance(services, logger);
            ApplySavedInterfaceMotion(services, logger);

            // Storage must be ready (spec §17 Phase 1: "establish ... storage
            // migrations before building the production UI") before any
            // view model touches the database.
            try
            {
                var schemaVersion = services.GetRequiredService<MigrationRunner>().Run();
                logger.LogInformation("Database ready at schema version {SchemaVersion}.", schemaVersion);
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Database migration failed during startup.");
                throw;
            }

            var migrationsRunMs = ElapsedSinceProcessStartMs();

            // Phase 20A: advisory spell checking for free-text fields. Independent of storage and
            // retrieval — if it cannot be set up the app simply runs without underlines.
            try
            {
                Spelling.SpellCheck.Service = services.GetRequiredService<ISpellCheckService>();
            }
            catch (Exception ex)
            {
                logger.LogWarning("Spell checking is unavailable ({ExceptionType}).", ex.GetType().Name);
            }

            // Phase 21D: Daily Feature math logs renderer status values only (never the text or formula).
            Carowinds.Passdown.Documents.DailyFeatureMath.MathRenderDiagnostics.Logger =
                services.GetRequiredService<ILoggerFactory>().CreateLogger("DailyFeatureMath");

            var mainWindow = services.GetRequiredService<MainWindow>();
            var mainViewModel = services.GetRequiredService<MainViewModel>();
            mainWindow.DataContext = mainViewModel;

            // Phase 35D: the navy title bar — the native Windows title bar keeps every window behaviour; only its
            // caption/text colours change (Windows 11+, never over a high-contrast theme). Logged once per result.
            var captionLogged = new HashSet<Carowinds.Passdown.Application.Windowing.CaptionStyleResult>();
            mainWindow.CaptionStyleApplied += (_, result) =>
            {
                if (captionLogged.Add(result))
                {
                    logger.LogInformation("Title bar colour: {CaptionStyleResult}", result);
                }
            };
            mainWindow.CaptionStyler = services.GetRequiredService<Carowinds.Passdown.Application.Windowing.IWindowCaptionStyler>();
            var mainViewModelResolvedMs = ElapsedSinceProcessStartMs();

            var syncCoordinator = services.GetRequiredService<IPersonalSyncCoordinator>();
            var placementSync = services.GetRequiredService<IPlacementSyncCoordinator>();
            var refreshCoordinator = services.GetRequiredService<IOfficialDataRefreshCoordinator>();
            var historicalBackfill = services.GetRequiredService<IHistoricalBackfillService>();
            var updateCoordinator = services.GetRequiredService<IApplicationUpdateCoordinator>();
            var weatherMonitor = services.GetRequiredService<IWeatherMonitor>();
            var shutdown = AttachShutdownFlush(desktop, mainViewModel, syncCoordinator, refreshCoordinator, historicalBackfill, logger, updateCoordinator, weatherMonitor, placementSync);

            // Phase 23D: Install Update saves through the same Phase 23A flush as closing the window, then closes
            // as soon as both synchronizations have stopped within their limits, once the external updater is running.
            var restartHost = services.GetRequiredService<DesktopUpdateRestartHost>();
            restartHost.SaveWork = () => FlushPendingAutosaveBeforeShutdownAsync(mainViewModel, logger, isForUpdate: true);
            restartHost.Unsaved = () => mainViewModel.UnsavedPlaces;
            restartHost.Close = shutdown.CloseForUpdateAsync;

            // Phase 15D: the closest available cross-platform proxy for "the shell became visible" —
            // Window.Opened fires once the platform has actually shown the window, well after
            // desktop.MainWindow is merely assigned below. Debug-level only (see the class doc above)
            // so this never appears in a normal Information-level launch; a developer/tester
            // investigating a slow launch can temporarily raise Logging:LogLevel:Default to see it.
            mainWindow.Opened += (_, _) => logger.LogDebug(
                "Startup: MainWindow.Opened fired at {ElapsedMs:F1}ms since process start", ElapsedSinceProcessStartMs());

            // Phase 23D: once the window is actually showing, confirm an in-app update's launch to the waiting
            // updater and open What's New if (and only if) the update is recorded as a confirmed success.
            mainWindow.Opened += (_, _) => StartPostUpdateLaunch(services, mainViewModel, updateCoordinator, logger);

            // Phase 34B-2: once the window is showing and the UI has gone idle, pay the PDF engine's one-time
            // start-up cost on one low-priority background thread (synthetic document, nothing displayed or
            // written), so the first preview, Create PDF or Print is not delayed by it. Skipped on shutdown.
            var pdfWarmUp = services.GetRequiredService<PdfEngineWarmUp>();
            mainWindow.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => pdfWarmUp.TryStart(), Avalonia.Threading.DispatcherPriority.ApplicationIdle);
            desktop.ShutdownRequested += (_, _) => pdfWarmUp.Cancel();

            desktop.MainWindow = mainWindow;
            var mainWindowAssignedMs = ElapsedSinceProcessStartMs();

            logger.LogDebug(
                "Startup checkpoints (ms since process start): xamlLoaded={XamlLoadedMs:F1} " +
                "serviceProviderBuilt={ServiceProviderBuiltMs:F1} migrationsRun={MigrationsRunMs:F1} " +
                "mainViewModelResolved={MainViewModelResolvedMs:F1} mainWindowAssigned={MainWindowAssignedMs:F1}",
                _xamlLoadedMs, _serviceProviderBuiltMs, migrationsRunMs, mainViewModelResolvedMs, mainWindowAssignedMs);

            // Phase 16F §3: started after the window is already assigned/visible, before the catch-up
            // refresh below (whose own finalization step may call IPersonalSyncCoordinator.RequestSync)
            // — Start() itself returns immediately (the startup sync pass runs in the background), so
            // this can never delay the first usable window the way a blocking bootstrap would.
            syncCoordinator.Start();

            // Phase 43D4: Placement Sync reads its own setting (off unless the user turned it on) and only then begins, in the
            // background. It is independent of Personal Sync above; the headless --scheduled-refresh host never starts it.
            StartPlacementSync(placementSync, logger);

            // Phase 19A: replaces the Phase 6B startup catch-up. Started once, after the window is
            // assigned, for the interactive app's whole lifetime: it finalizes/catches up a missed daily
            // maintenance run, makes sure official data is fresh (skipping that when it was just checked),
            // then keeps it fresh every four hours — all on a background task, so cached data is usable
            // immediately. Never started by the headless --scheduled-refresh host.
            refreshCoordinator.Start();
            logger.LogInformation(
                "Automatic official-data refresh started (interval {IntervalHours}h, startup grace {GraceMinutes}min).",
                OfficialRefreshPolicy.AutomaticInterval.TotalHours, OfficialRefreshPolicy.StartupFreshnessGrace.TotalMinutes);

            // Phase 20C: current-year historical park hours, lowest priority — it waits for the startup
            // work above to finish (today, the next days, month-ahead coverage) and yields to every other
            // refresh. Interactive only; the headless --scheduled-refresh host never starts it.
            historicalBackfill.Start();

            // Phase 23D: update checks start 90 s after launch on a background task (never blocking the window,
            // never sharing anything with official-data retrieval); nothing happens when updates are not set up.
            updateCoordinator.Start();
            StartUpdateCleanup(services, logger);

            // Phase 37C: weather (NWS) for the Dashboard card — one monitor for the interactive session, started here
            // after the window is assigned. Start() returns at once: the cached weather is read on the thread pool and
            // the first NWS request waits WeatherMonitor.StartupDelay, so startup never waits for it. The headless
            // --scheduled-refresh host never starts it, so no weather request is made while the app is closed.
            weatherMonitor.Start();
            logger.LogInformation("Weather (National Weather Service) monitor started; alerts are checked about every {Minutes} min while the app is open.",
                new WeatherRefreshPolicy().Alerts.Target?.TotalMinutes);

            StartTempPdfCleanup(logger);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Phase 23C: loads the local appearance preference and shows the matching palette. A failure here
    /// (which the store itself already guards against) leaves the XAML default — follow the operating
    /// system — and never blocks startup.
    /// </summary>
    private static void ApplySavedAppearance(IServiceProvider services, ILogger logger)
    {
        try
        {
            var appearance = services.GetRequiredService<AppearanceThemeController>();
            appearance.Initialize();
            logger.LogInformation("Appearance: {Preference} (showing {Effective}).", appearance.Preference, appearance.EffectiveAppearance);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Appearance preference could not be applied ({ExceptionType}); following the system theme.", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Phase 35A: loads the local "Interface animations" choice (On when nothing is saved) and reads the
    /// operating system's reduced-motion setting before the first window. Never blocks startup: on failure
    /// the controller keeps its defaults.
    /// </summary>
    private static void ApplySavedInterfaceMotion(IServiceProvider services, ILogger logger)
    {
        try
        {
            var motion = services.GetRequiredService<InterfaceMotionController>();
            motion.Initialize();
            logger.LogInformation("Interface animations: {Preference} (OS reduced motion {System}; motion {Effective}).",
                motion.Preference, motion.SystemReducedMotion, motion.IsMotionEffective ? "shown" : "off");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Interface animations preference could not be applied ({ExceptionType}).", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Phase 15D: a committed edit made shortly before the window closes must not be silently lost
    /// waiting on the Associate screen's 800ms autosave debounce (the audit found no flush-on-shutdown
    /// path existed). The first <c>ShutdownRequested</c> is cancelled so the pending/in-flight save
    /// can drain via <see cref="FlushPendingAutosaveBeforeShutdownAsync"/> — the same
    /// <see cref="AssociateViewModel.FlushPendingAutosaveAsync"/> a date switch or Check Online
    /// already uses — then <see cref="IClassicDesktopStyleApplicationLifetime.Shutdown"/> is called
    /// again to actually close; that request is let through. The order is in <see cref="AppShutdownSequence"/>,
    /// which an update being installed uses too (Phase 43D4A).
    ///
    /// Phase 23A: when the flush could not save (storage failure or timeout), the first close is held
    /// back once — the window stays open on the Associate screen with an honest "could not be saved"
    /// message and Retry Save. The next close request flushes once more and then exits regardless, unless the
    /// text has changed since the warning, so two closes in a row always end the app. Overlapping close
    /// requests while a flush is running are ignored rather than starting another flush.
    /// </summary>
    internal static AppShutdownSequence AttachShutdownFlush(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel mainViewModel, IPersonalSyncCoordinator syncCoordinator, IOfficialDataRefreshCoordinator refreshCoordinator, IHistoricalBackfillService historicalBackfill, ILogger logger, IApplicationUpdateCoordinator? updateCoordinator = null, IWeatherMonitor? weatherMonitor = null, IPlacementSyncCoordinator? placementSync = null)
    {
        var sequence = new AppShutdownSequence(
            async isForUpdate =>
            {
                var saved = await FlushPendingAutosaveBeforeShutdownAsync(mainViewModel, logger, isForUpdate: isForUpdate).ConfigureAwait(true);
                if (isForUpdate)
                {
                    return saved;
                }

                // RC.19 Stage 3: what was typed into a field while the save was running counts too.
                (desktop.MainWindow as MainWindow)?.TakeOverFocusedText();
                return saved && !mainViewModel.HasTextToLose;
            },
            () => StopPlacementSyncAsync(placementSync, logger),
            () => StopPersonalSyncAsync(syncCoordinator, logger),
            StopOthersAsync,
            mainViewModel.HoldCloseForUnsavedText,
            () =>
            {
                syncCoordinator.Start();
                _ = placementSync?.StartAsync();
            },
            () => desktop.Shutdown(),
            logger,
            mainViewModel.StopInput);
        desktop.ShutdownRequested += (_, e) =>
        {
            (desktop.MainWindow as MainWindow)?.TakeOverFocusedText();
            if (sequence.OnRequested())
            {
                e.Cancel = true;
            }
        };
        return sequence;

        async Task StopOthersAsync()
        {
            // Phase 19A: cancels any automatic official-data check in flight (cancelled operations never
            // overwrite last-known-good data or source state) — bounded, so a slow network can never hold
            // the window open.
            // Phase 20C: the historical backfill stops alongside it (an interrupted request writes nothing;
            // the remaining dates resume next start), within the same bound.
            try
            {
                // Phase 23D: an update check or download in progress is cancelled too (a partial download is
                // deleted by the next attempt; nothing installed is touched).
                mainViewModel.Settings.Updates.CancelBackgroundWork();
                // Phase 37C: the weather monitor stops too (a cancelled NWS request writes nothing; the cache keeps its last-known-good weather).
                var stop = Task.WhenAll(refreshCoordinator.StopAsync(), historicalBackfill.StopAsync(), updateCoordinator?.StopAsync() ?? Task.CompletedTask, weatherMonitor?.StopAsync() ?? Task.CompletedTask);
                await Task.WhenAny(stop, Task.Delay(RefreshStopTimeout)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to stop automatic official-data refresh during shutdown; closing anyway.");
            }
        }
    }

    /// <summary>
    /// Phase 16F §23, bounded since Phase 43S2: ends every timer, cancels a running pass between two records and waits at most two seconds. The
    /// second limit is for a file operation the system doesn't return from. Pending changes go out at the next start (§24); no final pass is added.
    /// </summary>
    internal static async Task StopPersonalSyncAsync(IPersonalSyncCoordinator syncCoordinator, ILogger logger)
    {
        try
        {
            await Task.WhenAny(Task.Run(syncCoordinator.StopAsync), Task.Delay(PersonalSyncCoordinator.ClosingLimit)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to stop the Personal Sync coordinator during shutdown; closing anyway.");
        }
    }

    private static void StartPlacementSync(IPlacementSyncCoordinator placementSync, ILogger logger) => _ = Task.Run(async () =>
    {
        try
        {
            await placementSync.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError("Placement synchronization could not be started ({ExceptionType}); it is off.", ex.GetType().Name);
        }
    });

    /// <summary>Phase 43D4: bounded by itself; the second limit is for a file operation the system doesn't return from. The next start continues.</summary>
    internal static async Task StopPlacementSyncAsync(IPlacementSyncCoordinator? placementSync, ILogger logger)
    {
        if (placementSync is null)
        {
            return;
        }

        try
        {
            await Task.WhenAny(Task.Run(() => placementSync.StopAsync(PlacementSyncCoordinator.ClosingLimit)), Task.Delay(PlacementSyncCoordinator.ClosingLimit)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Placement synchronization could not be stopped cleanly ({ExceptionType}); closing anyway.", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Phase 43D4: Placement Sync. Everything here is inert until the user turns it on in Settings: the coordinator does nothing
    /// before its own setting says so, and that setting is written only after a confirmed comparison.
    /// </summary>
    private static void AddPlacementSync(IServiceCollection services)
    {
        services.AddSingleton<PlacementOpenEntries>();
        services.AddSingleton<IPlacementSyncSettingsStore>(provider => new FilePlacementSyncSettingsStore(
            FilePlacementSyncSettingsStore.DefaultPath, provider.GetRequiredService<ILogger<FilePlacementSyncSettingsStore>>()));
        services.AddSingleton<IPlacementSyncCoordinator>(provider =>
        {
            var workflow = new PlacementSyncWorkflow(
                provider.GetRequiredService<FilePlacementStore>(),
                provider.GetRequiredService<FilePlacementRulesStore>(),
                provider.GetRequiredService<FileAdmissionsRosterStore>(),
                FilePlacementRecoveryStore.DefaultDirectory,
                PlacementRestoreRecovery.DefaultStateDirectory,
                PlacementRestoreRecovery.DefaultBackupDirectory,
                provider.GetRequiredService<PlacementOpenEntries>(),
                logger: provider.GetRequiredService<ILogger<PlacementSyncWorkflow>>(),
                engineLogger: provider.GetRequiredService<ILogger<PlacementSyncEngine>>());
            return new PlacementSyncCoordinator(
                workflow,
                provider.GetRequiredService<IPlacementSyncSettingsStore>(),
                new PlacementRestoreRecovery(PlacementRestoreRecovery.DefaultStateDirectory, workflow.FinishRestoreAsync),
                provider.GetRequiredService<PlacementLocalChanges>(),
                provider.GetRequiredService<PlacementOpenEntries>(),
                provider.GetRequiredService<IClock>(),
                provider.GetRequiredService<ILogger<PlacementSyncCoordinator>>());
        });
        services.AddSingleton(provider => new PlacementSyncSettingsViewModel(
            provider.GetRequiredService<IPlacementSyncCoordinator>(),
            provider.GetRequiredService<ISyncFolderPicker>(),
            provider.GetRequiredService<IUiDispatcher>(),
            SyncFolderValidator.IsLocalAppData,
            provider.GetRequiredService<AdmissionsRosterState>(),
            provider.GetRequiredService<ILogger<PlacementSyncSettingsViewModel>>(),
            new PlacementSyncDateIssueReader(provider.GetRequiredService<PlacementSyncRecordReader>(), provider.GetRequiredService<FilePlacementStore>())));
    }

    /// <summary>
    /// Same busy-timeout budget <see cref="SqliteConnectionFactory"/> already gives a single stuck
    /// write (see its own doc comment) — reused here as the ceiling for the whole shutdown flush, not
    /// because the two are the same operation, but because it is already the codebase's established
    /// answer to "how long is a database allowed to look stuck before this app stops waiting on it."
    /// </summary>
    private static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Phase 19A: the most shutdown waits for an in-flight automatic official-data check to observe cancellation.</summary>
    private static readonly TimeSpan RefreshStopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The actual drain-before-exit work, split out from <see cref="AttachShutdownFlush"/> so it can
    /// be exercised directly against a real <see cref="AssociateViewModel"/> without needing a real
    /// Avalonia desktop lifetime (see <c>AppShutdownFlushTests</c>). Bounded by
    /// <see cref="ShutdownFlushTimeout"/>: <see cref="AssociateViewModel.FlushPendingAutosaveAsync"/>'s
    /// retry loop only stops once a save actually succeeds — a persistently unavailable database
    /// (§13's "DB busy/locked" scenario, hit at exactly the wrong moment) would otherwise retry with
    /// no backoff forever, making the app impossible to close. Timing out here still loses that one
    /// last unsaved edit if the database genuinely never recovers, but an app the user cannot close no
    /// matter how many times they click X is a strictly worse outcome for a case this rare. A flush
    /// failure that throws directly (rather than timing out) is logged and swallowed the same way.
    /// <paramref name="timeout"/> defaults to <see cref="ShutdownFlushTimeout"/>; the override exists
    /// so a test can prove the timeout path itself without a real 5-second wait.
    ///
    /// Phase 23A: returns true only when the edits on screen are confirmed saved. Before 23A a
    /// persistent failure never even reached the timeout: the flush retried synchronously forever
    /// inside <see cref="AssociateViewModel.FlushPendingAutosaveAsync"/>, before this method could
    /// await anything. The flush now makes at most one attempt after a failure and reports it.
    /// </summary>
    internal static async Task<bool> FlushPendingAutosaveBeforeShutdownAsync(MainViewModel mainViewModel, ILogger logger, TimeSpan? timeout = null, bool isForUpdate = false)
    {
        var effectiveTimeout = timeout ?? ShutdownFlushTimeout;

        try
        {
            var flush = mainViewModel.FlushPendingEditsAsync(isForUpdate);
            var completed = await Task.WhenAny(flush, Task.Delay(effectiveTimeout)).ConfigureAwait(true);

            if (completed != flush)
            {
                logger.LogWarning("Flush-on-shutdown timed out after {TimeoutSeconds}s; not waiting any longer.", effectiveTimeout.TotalSeconds);
                return false;
            }

            var saved = await flush.ConfigureAwait(true); // also observes a faulted flush task.
            if (!saved)
            {
                logger.LogWarning("Flush-on-shutdown could not save everything.");
            }

            return saved;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Flush-on-shutdown failed; not waiting any longer.");
            return false;
        }
    }

    /// <summary>
    /// Phase 18B REL-005: adds the file logger for the interactive app, runs its startup retention
    /// pruning (first line written), and records otherwise-invisible failures: an unhandled exception
    /// that is about to terminate the process, and a faulted task nobody observed. Logging only — the
    /// runtime's existing behavior for both is unchanged.
    /// </summary>
    private static void AttachInteractiveFileLog(IServiceProvider services)
    {
        var loggerFactory = services.GetRequiredService<ILoggerFactory>();
        loggerFactory.AddProvider(new FileLoggerProvider(FileLoggerOptions.ForInteractiveApp()));

        var logger = loggerFactory.CreateLogger("Unhandled");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating}).", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            logger.LogError(e.Exception, "Unobserved task exception.");
    }

    /// <summary>
    /// Phase 23D: confirms a just-installed update and decides whether What's New opens. Runs in the background;
    /// the dialog is opened on the UI thread. Never throws.
    /// </summary>
    private static void StartPostUpdateLaunch(IServiceProvider services, MainViewModel mainViewModel, IApplicationUpdateCoordinator coordinator, ILogger logger) =>
        _ = Task.Run(async () =>
        {
            try
            {
                var postUpdate = services.GetRequiredService<PostUpdateLaunch>();
                var outcome = await postUpdate.ConfirmAsync().ConfigureAwait(false);
                if (postUpdate.ShouldShowWhatsNew(outcome, coordinator.LastAcknowledgedReleaseNotesVersion))
                {
                    logger.LogInformation("Showing What's New after a successful update.");
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => mainViewModel.WhatsNew.OpenCurrent(mainViewModel.Settings.Updates.InstalledVersionText));
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning("Post-update startup check failed ({ExceptionType}).", ex.GetType().Name);
            }
        });

    /// <summary>Phase 23D: removes obsolete update downloads/staged versions and old install records. Best-effort, off the UI thread.</summary>
    private static void StartUpdateCleanup(IServiceProvider services, ILogger logger) =>
        _ = Task.Run(() =>
        {
            try
            {
                services.GetRequiredService<IUpdatePackageStager>().CleanObsolete();
                services.GetRequiredService<UpdateInstallRecordStore>().Prune();
            }
            catch (Exception ex)
            {
                logger.LogDebug("Update cleanup skipped ({ExceptionType}).", ex.GetType().Name);
            }
        });

    /// <summary>
    /// Phase 18B PRIV-002: removes "Open Final PDF" temp copies left by earlier sessions (older than
    /// <see cref="HistoryPdfTempFileStore.StaleAfter"/>), off the UI thread. Best-effort; never throws.
    /// </summary>
    private static void StartTempPdfCleanup(ILogger logger) =>
        _ = Task.Run(() =>
        {
            var deleted = new HistoryPdfTempFileStore(HistoryPdfTempFileStore.DefaultDirectory).CleanStale();
            if (deleted > 0)
            {
                logger.LogInformation("Removed {Count} stale temporary history PDF(s).", deleted);
            }
        });

    /// <summary>
    /// Phase 15F: appsettings.json is an embedded resource (Carowinds.Passdown.Desktop.csproj),
    /// not a physical file read via AppContext.BaseDirectory — see the csproj comment for why a
    /// single-file publish makes the physical-file approach unreliable. Caller disposes the stream
    /// via <see cref="ConfigurationBuilder.Build"/>'s underlying JSON provider.
    /// </summary>
    private static Stream OpenEmbeddedAppSettings()
    {
        var assembly = typeof(App).Assembly;
        const string resourceName = "Carowinds.Passdown.Desktop.appsettings.json";
        return assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' not found in assembly '{assembly.FullName}'.");
    }

    /// <summary>Phase 33: the main window's native handle, owner of the Windows print dialog (UI thread only).</summary>
    private static IntPtr MainWindowHandle() =>
        global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }
            ? window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero
            : IntPtr.Zero;

    internal static IServiceProvider BuildServiceProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(OpenEmbeddedAppSettings())
            .Build();

        var services = new ServiceCollection();

        services.AddLogging(builder => builder
            .AddConfiguration(configuration.GetSection("Logging"))
            .AddConsole());

        services.Configure<StorageOptions>(configuration.GetSection("Storage"));

        services.AddSingleton(provider =>
        {
            var storageOptions = provider.GetRequiredService<IOptions<StorageOptions>>().Value;
            var databasePath = Path.Combine(AppPaths.LocalApplicationDataDirectory, storageOptions.DatabaseFileName);
            return new SqliteConnectionFactory(databasePath);
        });

        services.AddSingleton<IReadOnlyList<IMigration>>([
            new Migration0001CreateSchemaVersionTable(),
            new Migration0002CreateSourceStateTable(),
            new Migration0003CreateDatedResultsTable(),
            new Migration0004CreateCatalogProductsTable(),
            new Migration0005CreateProductHistoryTable(),
            new Migration0006CreateAssociateDraftsTable(),
            new Migration0007CreateManagerDraftsTable(),
            new Migration0008CreateFinalizedPassdownsTable(),
            new Migration0009AddFinalizedPassdownPdfColumns(),
            new Migration0010CreateOperationalNotesTable(),
            new Migration0011CreateDeepRefreshStatusTable(),
            new Migration0012CreateSyncEntityStateTable(),
            new Migration0013CreateSyncConflictsTable(),
            new Migration0014CreateMonthlyErtConfigurationsTable(),
            new Migration0015CreateErtDateOverridesTable(),
            new Migration0016CreateSeasonPriceHistoryTable(),
            new Migration0017CreateSyncedPriceObservationsTable(),
            // Phase 31: official event schedule + deals last-known-good documents (additive).
            new Migration0018CreateOfficialReferenceDocumentsTable(),
            new Migration0019CreateFinalizedPassdownVersionsTable(),
        ]);
        services.AddSingleton<MigrationRunner>();

        AddRefreshOrchestration(services, configuration);

        // Phase 4B: the Associate Passdown screen (Part J). Reuses the same
        // IAssociateDraftRepository/IDatedResultRepository/ICatalogProductRepository/
        // IRefreshOrchestrator/IClock singletons AddRefreshOrchestration already registered above —
        // nothing here is a new storage or retrieval path.
        services.AddSingleton<IAssociateDraftRepository, SqliteAssociateDraftRepository>();

        // Phase 13B Part K/L: AssociatePassdownService.CheckAssociateDateOnlineAsync (the sole
        // RefreshMode.UserForced entry point, shared by Dashboard and Associate's own Check Online
        // actions) uses this factory to guard against running concurrently with a scheduled refresh
        // or startup catch-up already holding the same file lock. A fresh FileScheduledRefreshLock
        // instance per attempt is deliberate (mirrors ScheduledRefreshHost/OfficialRefreshGate's own
        // pattern) — OS-level exclusive file access is what actually enforces the single-holder
        // guarantee, not shared C# instance state.
        services.AddSingleton<Func<IScheduledRefreshLock>>(_ => () => new FileScheduledRefreshLock(FileScheduledRefreshLock.DefaultPath));

        // Phase 19A: the one in-process gate every online refresh passes through (automatic checks,
        // Check Online, Deep Refresh) — it also holds the cross-process lock above while held — and the
        // one local data-change signal (draft/ERT/notes saves, Personal Sync imports, finished refreshes)
        // the Dashboard and Associate screens react to without any network traffic.
        services.AddSingleton<IOfficialRefreshGate>(provider => new OfficialRefreshGate(provider.GetRequiredService<Func<IScheduledRefreshLock>>()));
        services.AddSingleton<IDataChangeNotifier, DataChangeNotifier>();

        // Phase 17B: the persistent monthly Early Ride Time foundation, registered ahead of
        // IAssociatePassdownService so its IEffectiveErtResolver constructor dependency resolves.
        // IErtConfigurationService (save/remove, used by the Associate screen's Configure/Override
        // actions) depends on IClock/ISyncChangeTracker only, mirroring IOperationalNotesService.
        services.AddSingleton<IMonthlyErtRepository, SqliteMonthlyErtRepository>();
        services.AddSingleton<IErtDateOverrideRepository, SqliteErtDateOverrideRepository>();
        services.AddSingleton<IEffectiveErtResolver, EffectiveErtResolver>();
        services.AddSingleton<IErtConfigurationService, ErtConfigurationService>();

        services.AddSingleton<IAssociatePassdownService, AssociatePassdownService>();

        // Phase 4F Part I: the Associate PDF export pipeline (Documents project) plus the native
        // save-file picker seam (Desktop-only integration; see IPdfSaveFilePicker).
        services.AddSingleton<IAssociatePassdownPdfGenerator, AssociatePassdownPdfGenerator>();
        services.AddSingleton<IAssociatePassdownPdfExportService, AssociatePassdownPdfExportService>();
        services.AddSingleton<IPdfSaveFilePicker, AvaloniaPdfSaveFilePicker>();

        // Phase 33: live PDF preview (PDFium renders the generated bytes, offline), direct printing (the
        // Windows print dialog + GDI spooling; Windows only — other hosts get a "use Save PDF" message),
        // and the preview's local, never-synced layout preferences (one JSON file, no migration).
        services.AddSingleton<IPdfRasterizer, PdfiumPdfRasterizer>();
        services.AddSingleton(provider => new PdfEngineWarmUp(
            provider.GetRequiredService<IAssociatePassdownPdfGenerator>(),
            provider.GetRequiredService<IPdfRasterizer>(),
            provider.GetRequiredService<IAssociatePassdownTemplatePreferenceStore>(),
            isRasterizerWarm: () => PdfiumPdfRasterizer.IsLibraryLoaded,
            logger: provider.GetRequiredService<ILogger<PdfEngineWarmUp>>()));
        services.AddSingleton<IPdfPrintService>(provider => OperatingSystem.IsWindows()
            ? new WindowsPdfPrintService(MainWindowHandle, provider.GetRequiredService<ILogger<WindowsPdfPrintService>>())
            : new UnsupportedPlatformPdfPrintService());
        services.AddSingleton<IPdfPreviewLayoutPreferenceStore>(provider => new FilePdfPreviewLayoutPreferenceStore(
            FilePdfPreviewLayoutPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FilePdfPreviewLayoutPreferenceStore>>()));

        // Phase 18F: plain-text clipboard seam for the Associate screen's Teams "Copy" actions.
        services.AddSingleton<IClipboardService, AvaloniaClipboardService>();

        // Phase 39 (spec §24): Morning Message — formatted clipboard copy (Windows; plain text elsewhere) and its local,
        // never-synchronized store (a new file; the retired Builder's files are never touched).
        services.AddSingleton<WindowsFormattedClipboardWriter>(_ => new WindowsFormattedClipboardWriter(MainWindowHandle));
        services.AddSingleton<IFormattedClipboardWriter>(provider => provider.GetRequiredService<WindowsFormattedClipboardWriter>());

        // Phase 40 (spec §24A): Admissions Placement — local file, workbook import, picture copy (PNG + CF_DIB on Windows).
        services.AddSingleton<IImageClipboardWriter>(provider => provider.GetRequiredService<WindowsFormattedClipboardWriter>());
        // Phase 43D4: the screens use the stores through the Notifying… decorators, so a saved change is noticed; synchronization uses
        // the stores themselves, so it never triggers itself.
        services.AddSingleton<PlacementLocalChanges>();
        // Phase 43D4A: open conflicts about people decide who may be placed at Admissions One, also while synchronization is off.
        services.AddSingleton(_ => new PlacementSyncRecordReader(PlacementRestoreRecovery.DefaultStateDirectory));
        services.AddSingleton(provider => new FilePlacementStore(
            FilePlacementStore.DefaultPath, provider.GetRequiredService<ILogger<FilePlacementStore>>(), provider.GetRequiredService<FileAdmissionsRosterStore>()));
        services.AddSingleton<IPlacementStore>(provider => new NotifyingPlacementStore(
            provider.GetRequiredService<FilePlacementStore>(), provider.GetRequiredService<PlacementLocalChanges>()));
        // Phase 40C (spec §24A.12): location operating rules, colours and exceptions in their own file beside the placements.
        services.AddSingleton(provider => new FilePlacementRulesStore(
            FilePlacementRulesStore.DefaultPath, provider.GetRequiredService<ILogger<FilePlacementRulesStore>>()));
        services.AddSingleton<IPlacementRulesStore>(provider => new NotifyingPlacementRulesStore(
            provider.GetRequiredService<FilePlacementRulesStore>(), provider.GetRequiredService<PlacementLocalChanges>()));
        // Phase 40D (owner decision R1): the Admissions roster in its own local file; one shared in-memory copy
        // for Settings → Admissions Roster and Placement.
        services.AddSingleton(provider => new FileAdmissionsRosterStore(
            FileAdmissionsRosterStore.DefaultPath, provider.GetRequiredService<ILogger<FileAdmissionsRosterStore>>(), provider.GetRequiredService<PlacementSyncRecordReader>()));
        services.AddSingleton<IAdmissionsRosterStore>(provider => new NotifyingAdmissionsRosterStore(
            provider.GetRequiredService<FileAdmissionsRosterStore>(), provider.GetRequiredService<PlacementLocalChanges>()));
        services.AddSingleton(provider => new AdmissionsRosterState(
            provider.GetRequiredService<IAdmissionsRosterStore>(), provider.GetRequiredService<ILogger<AdmissionsRosterState>>()));
        services.AddSingleton<AdmissionsRosterSettingsViewModel>();
        // Phase 43D2A: typed placement entries that aren't saved yet, kept for the next start (local only).
        services.AddSingleton<IPlacementRecoveryStore>(provider => new FilePlacementRecoveryStore(
            FilePlacementRecoveryStore.DefaultDirectory, provider.GetRequiredService<ILogger<FilePlacementRecoveryStore>>()));
        // Phase 43D3A: notices a backup that is only partly restored, for Placement, its picture and the Morning Message. It starts nothing.
        // Phase 43D4: finishing it takes its turn with synchronization, and leaves that off.
        services.AddSingleton<IPlacementRestoreRecovery>(provider => new PlacementRestoreRecovery(
            PlacementRestoreRecovery.DefaultStateDirectory,
            (startAgain, stop) => provider.GetRequiredService<IPlacementSyncCoordinator>().Workflow.FinishRestoreAsync(startAgain, stop)));
        AddPlacementSync(services);
        services.AddSingleton<IPlacementDisplayPreferenceStore>(provider => new FilePlacementDisplayPreferenceStore(
            FilePlacementDisplayPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FilePlacementDisplayPreferenceStore>>()));
        services.AddSingleton<IPlacementWorkbookReader>(provider => new XlsxPlacementWorkbookReader(
            provider.GetRequiredService<ILogger<XlsxPlacementWorkbookReader>>()));
        services.AddSingleton<IPlacementWorkbookPicker, AvaloniaPlacementWorkbookPicker>();
        services.AddSingleton<PlacementHoursSource>();
        services.AddSingleton(provider => new PlacementDayStatusReader(
            provider.GetRequiredService<IPlacementStore>(), provider.GetRequiredService<IPlacementRulesStore>(),
            provider.GetRequiredService<PlacementHoursSource>(), provider.GetRequiredService<IPlacementRestoreRecovery>()));
        services.AddSingleton(provider =>
        {
            var clock = provider.GetRequiredService<IClock>();
            var writer = provider.GetRequiredService<IImageClipboardWriter>();
            return new PlacementViewModel(
                provider.GetRequiredService<IPlacementStore>(),
                new AvaloniaPlacementImageCopier(writer),
                provider.GetRequiredService<IPlacementWorkbookReader>(),
                provider.GetRequiredService<IPlacementWorkbookPicker>(),
                provider.GetRequiredService<PlacementHoursSource>().LoadMonthAsync,
                () => DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(clock.UtcNow).DateTime),
                provider.GetRequiredService<ILogger<PlacementViewModel>>(),
                rulesStore: provider.GetRequiredService<IPlacementRulesStore>(),
                displayStore: provider.GetRequiredService<IPlacementDisplayPreferenceStore>(),
                roster: provider.GetRequiredService<AdmissionsRosterState>(),
                recovery: provider.GetRequiredService<IPlacementRecoveryStore>(),
                restore: provider.GetRequiredService<IPlacementRestoreRecovery>(),
                openEntries: provider.GetRequiredService<PlacementOpenEntries>());
        });
        services.AddSingleton<IMorningMessageStore>(provider => new FileMorningMessageStore(
            FileMorningMessageStore.DefaultPath, provider.GetRequiredService<ILogger<FileMorningMessageStore>>()));

        // Phase 17C §15/§39: the local Associate Passdown template preference (Classic/Compact/
        // Modern) — one flat JSON file, mirroring the PersonalSync file-based stores below. Consumed
        // by both AssociateViewModel (Create PDF and the Phase 33 preview/Print/Save PDF) and FinalizedPassdownFinalizationService (so a
        // scheduled finalization freezes whatever template was selected at that moment).
        services.AddSingleton<IAssociatePassdownTemplatePreferenceStore>(_ => new FileAssociatePassdownTemplatePreferenceStore(FileAssociatePassdownTemplatePreferenceStore.DefaultPath));

        // Phase 31D: Settings → Passdown Preferences — which sections start checked for a date with no
        // saved draft. One flat local JSON file beside the template preference, never synced, no table.
        // AssociatePassdownService reads it only when composing a date that has no saved draft.
        services.AddSingleton<IPassdownDefaultsPreferenceStore>(provider => new FilePassdownDefaultsPreferenceStore(
            FilePassdownDefaultsPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FilePassdownDefaultsPreferenceStore>>()));
        services.AddTransient<PassdownPreferencesSettingsViewModel>();
        // Phase 32: Calendar display preference (Show Pass Perks on Calendar) — one local file, never synced.
        // A singleton so the Settings checkbox and the Calendar share one live value.
        services.AddSingleton<ICalendarDisplayPreferenceStore>(provider => new FileCalendarDisplayPreferenceStore(
            FileCalendarDisplayPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FileCalendarDisplayPreferenceStore>>()));
        services.AddSingleton<CalendarDisplaySettingsViewModel>();
        // Phase 37F follow-up: "Include Weather Outlook" for Passdown PDFs — one local file, never synced.
        services.AddSingleton<IPassdownWeatherOutlookPreferenceStore>(provider => new FilePassdownWeatherOutlookPreferenceStore(
            FilePassdownWeatherOutlookPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FilePassdownWeatherOutlookPreferenceStore>>()));
        // Phase 37D: one shared owner of that value, so Settings → Passdown Defaults and the Passdown's Weather Outlook
        // checkbox read and write the same preference (one load, one save per change).
        services.AddSingleton<PassdownWeatherOutlookSettingsViewModel>();

        // Phase 9A: the immutable finalized-passdown foundation.
        services.AddSingleton<IFinalizedPassdownRepository, SqliteFinalizedPassdownRepository>();
        services.AddSingleton<IFinalizedPassdownSnapshotBuilder, FinalizedPassdownSnapshotBuilder>();
        services.AddSingleton<IFinalizedPassdownFinalizationService, FinalizedPassdownFinalizationService>();

        // Phase 9C Part V: the smallest seam a future History UI needs to retrieve an already-frozen
        // PDF. Reads IFinalizedPassdownRepository only — never invokes the PDF generator. Not wired
        // to any UI yet.
        services.AddSingleton<IFinalizedPassdownPdfRetrievalService, FinalizedPassdownPdfRetrievalService>();

        // Phase 9B: the 6:00 AM automatic finalization coordinator, invoked by ScheduledRefreshHost
        // and the interactive startup catch-up (OfficialDataRefreshCoordinator) before either runs a source refresh.
        services.AddSingleton<IScheduledPassdownFinalizer, ScheduledPassdownFinalizer>();

        // Only the park hours: every 30 minutes for today, once after midnight, and before finalization.
        services.AddSingleton<IParkHoursCheck, ParkHoursCheck>();

        // Phase 9D: the read-only Passdown History screen. IPassdownHistoryService reads
        // IFinalizedPassdownRepository/FinalizedPassdownSnapshotSerializer only — it never generates a
        // PDF or touches the current Associate draft/catalog. IFinalizedPdfLauncher is the "Open Final
        // PDF" seam; Save PDF Copy reuses the already-registered IPdfSaveFilePicker.
        services.AddSingleton<IPassdownHistoryService, PassdownHistoryService>();
        services.AddSingleton<IFinalizedPdfLauncher, TempFileFinalizedPdfLauncher>();
        services.AddTransient<OfficialHistoryViewModel>();
        services.AddTransient<PassdownHistoryViewModel>();

        // Phase 10A: the Operations Dashboard foundation. IOperationsDashboardService reads
        // IAssociatePassdownService/IFinalizedPassdownRepository only (both already registered
        // above) for GetTodayAsync/LoadAsync — those never perform HTTP/Playwright retrieval and
        // never load a finalized PDF blob. Phase 13D Part O adds the manual "Run Deep Refresh"
        // action, which does need IRefreshOrchestrator/IDeepRefreshStatusRepository directly, plus
        // the same shared overlap-lock factory Check Online uses (Part AQ — never a second guard).
        services.AddSingleton<IOperationsDashboardService, OperationsDashboardService>();
        services.AddTransient<OperationsDashboardViewModel>();

        // Phase 12A: the Operations Calendar foundation — a local-only planning/routing surface.
        // IOperationsCalendarService depends only on already-registered local abstractions
        // (IAssociatePassdownService/IAssociateDraftRepository/IFinalizedPassdownRepository/
        // IOperationalNotesService/IClock); no HTTP/Playwright/Task Scheduler dependency exists.
        services.AddSingleton<IOperationsCalendarService, OperationsCalendarService>();
        // RC.19 Stage 5: recorded changes of the official hours and the offline lookup; both only read this computer's saved data.
        services.AddSingleton<IParkHoursHistoryService, ParkHoursHistoryService>();
        services.AddSingleton<IOfficialHistoryLookup, OfficialHistoryLookup>();

        // Phase 21C: reads one date's recorded official show schedule (local only; retrieval is the
        // refresh coordinator's job). Used by the Dashboard and Operations Calendar.
        services.AddSingleton<IShowScheduleService, ShowScheduleService>();
        // Phase 31: official operating seasons and deals — read from the local reference-document
        // cache only (never online on date navigation).
        services.AddSingleton<IOperatingSeasonService, OperatingSeasonService>();
        services.AddSingleton<IOfficialDealsService, OfficialDealsService>();
        services.AddSingleton<IPassPerksService, PassPerksService>();
        // Phase 31B: Important Details & Deadlines read from the cached official product-details documents.
        services.AddSingleton<IProductImportantDetailsService, ProductImportantDetailsService>();
        services.AddTransient<OperationsCalendarViewModel>();

        // Phase 11A: the persistent Operational Notes domain/persistence/service foundation.
        // IOperationalNotesService depends on IOperationalNoteRepository/IClock only — nothing here
        // writes into an Associate draft. A relevant persistent note is never automatically copied
        // into a daily passdown (Phase 11D is the explicit, user-selected opt-in that will eventually
        // do that).
        services.AddSingleton<IOperationalNoteRepository, SqliteOperationalNoteRepository>();
        services.AddSingleton<IOperationalNotesService, OperationalNotesService>();

        // Phase 11B: the Operational Notes Manager screen. OperationalNotesViewModel depends only on
        // IOperationalNotesService/IClock (both already registered above) — the Notes Manager UI, not
        // Dashboard integration (11C) or Associate-passdown inclusion (11D).
        services.AddTransient<OperationalNotesViewModel>();

        // Phase 7F Part F/G: the sanitized diagnostic export pipeline. Reuses the already-registered
        // SqliteConnectionFactory/ISourceStateRepository/IReadOnlyList<SourceRegistration>/IClock —
        // no second storage or retrieval path. FileLoggerOptions is registered with its own
        // defaults (never overridden here) so the log excerpt reader looks at the same
        // %LOCALAPPDATA%\Carowinds Passdown\logs directory the scheduled-refresh host writes to
        // (see Program.BuildScheduledRefreshServiceProvider).
        services.AddSingleton<FileLoggerOptions>();
        services.AddSingleton<IDatabaseDiagnosticsProvider, SqliteDatabaseDiagnosticsProvider>();
        services.AddSingleton<IScheduledRefreshLogProvider>(provider => new FileScheduledRefreshLogProvider(provider.GetRequiredService<FileLoggerOptions>()));
        services.AddSingleton<IInteractiveAppLogProvider>(provider => new FileInteractiveAppLogProvider(provider.GetRequiredService<FileLoggerOptions>()));
        services.AddSingleton<IScheduledTaskStatusProvider, ScheduledTaskStatusProvider>();
        services.AddSingleton<IDiagnosticReportBuilder, DiagnosticReportBuilder>();
        services.AddSingleton<IDiagnosticExportService, DiagnosticExportService>();
        services.AddSingleton<IDiagnosticExportFilePicker, AvaloniaDiagnosticExportFilePicker>();

        services.AddTransient<AssociateViewModel>();

        // Phase 16B: the local Personal Sync foundation — device ID, local sync configuration,
        // OneDrive suggestion, folder validation, and the manifest bootstrap. No entity (draft/note/
        // finalized passdown) is exported or imported by anything registered here; that begins in
        // 16C. Every piece is a flat local file under AppPaths.LocalApplicationDataDirectory, not a
        // SQLite table (CLAUDE.md "prefer no SQLite schema change").
        services.AddSingleton<IDeviceIdProvider>(_ => new FileDeviceIdProvider(FileDeviceIdProvider.DefaultPath));
        services.AddSingleton<ISyncConfigurationStore>(_ => new FileSyncConfigurationStore(FileSyncConfigurationStore.DefaultPath));
        services.AddSingleton<IOneDriveLocationSuggestionProvider, EnvironmentOneDriveLocationSuggestionProvider>();
        services.AddSingleton<ISyncFolderValidator, SyncFolderValidator>();
        services.AddSingleton<SyncTransferGate>(); // one for the whole app: a change of the settings waits for the transfer that is running
        services.AddSingleton<IPersonalSyncSettingsService, PersonalSyncSettingsService>();
        services.AddSingleton<ISyncFolderPicker, AvaloniaSyncFolderPicker>();

        // Phase 16C: the first real record-level sync — Associate drafts and Operational Notes.
        // ISyncEntityStateRepository/ISyncChangeTracker are resolved automatically into
        // AssociatePassdownService/OperationalNotesService's optional constructor parameters above;
        // nothing else needs to change at those registrations.
        services.AddSingleton<ISyncEntityStateRepository, SqliteSyncEntityStateRepository>();

        // Phase 16F §4/§8: every local draft/note save already calls ISyncChangeTracker once it saves
        // (Phase 16C §7) — AutomaticSyncChangeTracker wraps the plain SyncChangeTracker so that same
        // call also requests a debounced automatic sync pass, with no change to AssociatePassdownService/
        // OperationalNotesService or any ViewModel. SyncChangeTracker itself is kept resolvable under its
        // own concrete type for the wrapper to depend on, matching the decorator pattern used nowhere
        // else in this composition root only because nothing else here has needed one yet.
        // Phase 18B REL-004: open-editor protection. The notifier lets clean editors reload after Personal
        // Sync changes local data; the recorder turns an editor save over a changed version into an
        // explicit sync conflict (resolved via IPersonalSyncConflictResolutionService) instead of a
        // silent overwrite. Both are resolved automatically into the optional constructor parameters of
        // AssociatePassdownService/ErtConfigurationService/OperationalNotesService/PersonalSyncService/
        // PersonalSyncConflictResolutionService and the Associate/Operational Notes view models.
        services.AddSingleton<ISyncLocalChangeNotifier, SyncLocalChangeNotifier>();
        services.AddSingleton<OpenEditorConflictRecorder>();
        services.AddSingleton<SyncChangeTracker>();
        services.AddSingleton<ISyncChangeTracker>(provider => new AutomaticSyncChangeTracker(
            provider.GetRequiredService<SyncChangeTracker>(),
            provider.GetRequiredService<IPersonalSyncCoordinator>()));
        // Phase 16E: finalized History/PDF sync. PersonalSyncService's constructor now also takes
        // IFinalizedPassdownRepository — already registered above (Phase 9A) — resolved automatically;
        // no separate finalization-to-sync hook was added (spec §22: export dirtiness is decided by
        // content-hash comparison during enumeration, so a never-synced finalized passdown is picked up
        // on the very next "Sync Now" without any change to FinalizedPassdownFinalizationService).
        // Phase 26: merge-only official price-history sync. Resolved into PersonalSyncService's optional
        // IOfficialPriceHistorySync parameter (and SeasonPriceHistoryService's optional synced repository),
        // so Sync Now and automatic sync carry it with no separate setup.
        services.AddSingleton<ISyncedPriceObservationRepository, SqliteSyncedPriceObservationRepository>();
        services.AddSingleton<IOfficialPriceHistorySync, OfficialPriceHistorySync>();
        // Finalized versions of other computers with their PDFs; resolved into PersonalSyncService's optional parameter.
        services.AddSingleton<IFinalizedPassdownVersionRepository, SqliteFinalizedPassdownVersionRepository>();
        // Their count, texts and "Reviewed" mark for History and Settings. The same storage; nothing of it takes part in a sync.
        services.AddSingleton<IFinalizedVersionReviewRepository, SqliteFinalizedPassdownVersionRepository>();
        services.AddSingleton<IFinalizedVersionReviewService, FinalizedVersionReviewService>();
        services.AddSingleton<IPersonalSyncService, PersonalSyncService>();

        // Phase 16D: explicit conflict resolution and deletion/tombstone propagation. ISyncConflictRepository
        // persists the full conflicting remote envelope (DB 13's sync_conflicts table) so resolution
        // survives a restart; IPersonalSyncConflictResolutionService owns Keep This Device/Use Other
        // Device/Accept Deletion — no ViewModel implements any of that logic directly.
        services.AddSingleton<ISyncConflictRepository, SqliteSyncConflictRepository>();
        services.AddSingleton<IPersonalSyncConflictResolutionService, PersonalSyncConflictResolutionService>();

        // Phase 16F: the automatic-sync coordinator (debounce/coalescing/periodic-safety-sync/retry
        // backoff/status) — one singleton for the process's lifetime, started in
        // OnFrameworkInitializationCompleted and stopped during shutdown (AttachShutdownFlush). Never
        // resolved (and therefore never started) by the headless --scheduled-refresh entry point, which
        // reuses this same BuildServiceProvider but has no interactive session to run automatic sync for
        // (spec §31 — Personal Sync operates only while the interactive app is running).
        // Looks at the finalized files in the sync folder after a sync and only reads them (docs/finalized-history-preservation.md, Stage 3A).
        services.AddSingleton(_ => new HistoryFolderCheckStore(HistoryFolderCheckStore.DefaultPath));
        services.AddSingleton<IHistoryFolderCheckService, HistoryFolderCheckService>();
        // Stage 3B: sends finalized records again when the user confirms it, after making safe what it replaces.
        services.AddSingleton(_ => new KeptHistoryFiles(KeptHistoryFiles.DefaultPath));
        services.AddSingleton<IHistoryFolderRepairService, HistoryFolderRepairService>();
        services.AddSingleton<ILocalFolderLauncher, AvaloniaLocalFolderLauncher>();
        services.AddSingleton<IPersonalSyncCoordinator, PersonalSyncCoordinator>();

        // Phase 19A: automatic official-data refresh — one coordinator for the interactive app's lifetime
        // (never per screen), started in OnFrameworkInitializationCompleted and stopped in
        // AttachShutdownFlush; the headless --scheduled-refresh host never resolves or starts it. The
        // shared status view model is likewise a single instance, so Dashboard and Associate always show
        // the same freshness line.
        services.AddSingleton<IOfficialDataRefreshCoordinator, OfficialDataRefreshCoordinator>();

        // Phase 20C: the current-year historical park-hours backfill — one instance for the interactive
        // app's lifetime, started after the coordinator and stopped with it. Reuses the official
        // park-hours adapter and dated_results storage; no schema of its own.
        services.AddSingleton<IParkHoursHistorySource>(provider => provider.GetRequiredService<ParkHoursSource>());
        services.AddSingleton<IHistoricalBackfillService>(provider => new HistoricalBackfillService(
            provider.GetRequiredService<IParkHoursHistorySource>(),
            provider.GetRequiredService<IDatedResultRepository>(),
            provider.GetRequiredService<IOfficialRefreshGate>(),
            provider.GetRequiredService<IClock>(),
            () => provider.GetRequiredService<IOfficialDataRefreshCoordinator>().StartupCompletion,
            provider.GetRequiredService<IDataChangeNotifier>(),
            provider.GetRequiredService<ILogger<HistoricalBackfillService>>()));
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<OfficialDataStatusViewModel>();

        // Phase 37C: weather from the National Weather Service (spec §6.6), activating the Phase 37B code. One provider
        // with its own HttpClient (never the official-data transport), one cache file, one coordinator and one monitor
        // for the interactive app's lifetime; the Dashboard card only observes the monitor. Resolving these makes no
        // request: only IWeatherMonitor.Start (OnFrameworkInitializationCompleted) begins retrieval, and the headless
        // --scheduled-refresh host never calls it. The fixed, verified reference points (decision D8) — never the
        // computer's location.
        services.AddSingleton(CarowindsWeatherLocation.Park);
        services.AddSingleton<IWeatherCacheStore>(provider => new FileWeatherCacheStore(
            FileWeatherCacheStore.DefaultPath, provider.GetRequiredService<ILogger<FileWeatherCacheStore>>()));
        services.AddSingleton<IWeatherProvider>(provider => new NwsWeatherProvider(
            new NwsHttpTransport(
                NwsHttpTransport.CreateHttpClient(),
                NwsHttpTransport.BuildUserAgent(BuildIdentity.FromAssembly(typeof(App).Assembly, Environment.ProcessPath).Version)),
            logger: provider.GetRequiredService<ILogger<NwsWeatherProvider>>()));
        services.AddSingleton(provider => new WeatherRefreshCoordinator(
            provider.GetRequiredService<IWeatherProvider>(),
            provider.GetRequiredService<IWeatherCacheStore>(),
            provider.GetRequiredService<IClock>(),
            provider.GetRequiredService<WeatherLocation>(),
            logger: provider.GetRequiredService<ILogger<WeatherRefreshCoordinator>>()));
        services.AddSingleton<IWeatherMonitor>(provider => new WeatherMonitor(
            provider.GetRequiredService<WeatherRefreshCoordinator>(),
            provider.GetRequiredService<IClock>(),
            provider.GetRequiredService<ILogger<WeatherMonitor>>()));
        services.AddSingleton<IWeatherLinkLauncher, AvaloniaWeatherLinkLauncher>();
        services.AddSingleton<DashboardWeatherViewModel>();

        services.AddTransient<DiagnosticsExportViewModel>();

        // Phase 23C: the local appearance preference (System/Light/Dark) — one flat JSON file beside the
        // template preference, never synced, no database table. The controller is one instance for the
        // interactive session; only OnFrameworkInitializationCompleted initializes it, so the headless
        // --scheduled-refresh host never reads the file or touches a theme.
        services.AddSingleton<IAppearancePreferenceStore>(provider => new FileAppearancePreferenceStore(
            FileAppearancePreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FileAppearancePreferenceStore>>()));
        services.AddSingleton<ISystemAppearanceSource>(_ => new AvaloniaSystemAppearanceSource());
        services.AddSingleton<IThemeVariantTarget, ApplicationThemeVariantTarget>();
        services.AddSingleton<AppearanceThemeController>();
        // Phase 35A: Settings → Appearance → Interface animations — one local file, never synced; the Windows
        // "Animation effects" setting is read through SystemParametersInfo (Infrastructure, Windows only).
        services.AddSingleton<IInterfaceAnimationPreferenceStore>(provider => new FileInterfaceAnimationPreferenceStore(
            FileInterfaceAnimationPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FileInterfaceAnimationPreferenceStore>>()));
        services.AddSingleton<ISystemReducedMotionReader, WindowsAnimationEffectsReader>();
        services.AddSingleton<Carowinds.Passdown.Application.Windowing.IWindowCaptionStyler, Carowinds.Passdown.Infrastructure.Windowing.WindowsCaptionStyler>();
        services.AddSingleton<InterfaceMotionController>();
        // Phase 35A: the sidebar's expanded/collapsed state — one local file, never synced.
        services.AddSingleton<INavigationSidebarPreferenceStore>(provider => new FileNavigationSidebarPreferenceStore(
            FileNavigationSidebarPreferenceStore.DefaultPath, provider.GetRequiredService<ILogger<FileNavigationSidebarPreferenceStore>>()));
        services.AddTransient<AppearanceSettingsViewModel>();
        services.AddTransient<PersonalSyncSettingsViewModel>();
        // Phase 26: the one system-browser launcher for allowlisted official source pages.
        services.AddSingleton<IExternalLinkLauncher, AvaloniaExternalLinkLauncher>();
        services.AddTransient<PriceHistoryViewModel>();

        AddApplicationUpdates(services, configuration);

        // Phase 20A: local/offline spell checking (Windows' own spell checker on Windows; none
        // elsewhere). The backend creates its COM objects lazily, on first use, never at startup.
        services.AddSingleton<ISpellingBackend>(_ => SpellingBackendFactory.Create());
        services.AddSingleton<ISpellCheckService>(provider => new SpellCheckService(
            provider.GetRequiredService<ISpellingBackend>(),
            additionalTerms: null,
            provider.GetRequiredService<ILogger<SpellCheckService>>()));

        services.AddTransient<MainWindow>();
        services.AddTransient<MainViewModel>();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Phase 23D: application updates from GitHub Releases (docs/phase23d-github-updater.md). The release source
    /// (repository), channel and trusted public keys come from appsettings.json "Updates"; with no trusted key the
    /// coordinator never contacts GitHub and Settings says "Manual update required". The updater has its own
    /// HttpClient (no automatic redirects) — nothing is shared with official-data retrieval. Every singleton here
    /// is lazy: the headless --scheduled-refresh host resolves none of them.
    /// </summary>
    private static void AddApplicationUpdates(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Updates");
        var updateConfiguration = UpdateConfigurationParser.Parse(
            section["Repository"],
            section["Channel"],
            section.GetSection("TrustedSigningKeys").GetChildren().Select(key => (key["KeyId"], key["PublicKey"])));
        var build = BuildIdentity.FromAssembly(typeof(App).Assembly, Environment.ProcessPath);
        var installedVersion = SemanticVersion.TryParse(build.Version, out var parsedVersion) ? parsedVersion : null;
        var configured = updateConfiguration.IsConfigured && installedVersion is not null;

        services.AddSingleton(updateConfiguration);
        services.AddSingleton(UpdatePaths.Default);
        services.AddSingleton<IUpdateManifestVerifier>(_ => new EcdsaUpdateManifestVerifier(updateConfiguration.TrustedKeys));
        services.AddSingleton<IUpdateReleaseSource>(provider => updateConfiguration.Repository is { } repository
            ? new GitHubReleaseSource(GitHubReleaseSource.CreateHttpClient(), repository, build.Version, logger: provider.GetRequiredService<ILogger<GitHubReleaseSource>>())
            : new UnconfiguredReleaseSource());
        services.AddSingleton(provider => new UpdateDiscoveryService(
            provider.GetRequiredService<IUpdateReleaseSource>(),
            provider.GetRequiredService<IUpdateManifestVerifier>(),
            updateConfiguration,
            provider.GetRequiredService<ILogger<UpdateDiscoveryService>>()));
        services.AddSingleton<IUpdateStateStore>(provider => new FileUpdateStateStore(
            FileUpdateStateStore.DefaultPath, provider.GetRequiredService<ILogger<FileUpdateStateStore>>()));
        services.AddSingleton<IApplicationUpdateCoordinator>(provider => new ApplicationUpdateCoordinator(
            provider.GetRequiredService<UpdateDiscoveryService>(),
            provider.GetRequiredService<IUpdateStateStore>(),
            provider.GetRequiredService<IClock>(),
            installedVersion ?? SemanticVersion.Parse("0.0.0"),
            configured,
            logger: provider.GetRequiredService<ILogger<ApplicationUpdateCoordinator>>()));
        services.AddSingleton<IUpdatePackageStager>(provider => new UpdatePackageStager(
            provider.GetRequiredService<IUpdateReleaseSource>(),
            provider.GetRequiredService<UpdatePaths>(),
            logger: provider.GetRequiredService<ILogger<UpdatePackageStager>>()));
        services.AddSingleton<IInstallationInspector>(_ => new InstallationInspector());
        services.AddSingleton<IUpdateInstallLauncher>(provider => new UpdaterProcessLauncher(
            provider.GetRequiredService<UpdatePaths>(),
            logger: provider.GetRequiredService<ILogger<UpdaterProcessLauncher>>()));
        services.AddSingleton<UpdateInstallRecordStore>(provider => new UpdateInstallRecordStore(provider.GetRequiredService<UpdatePaths>()));
        services.AddSingleton<IUpdateOutcomeStore>(provider => provider.GetRequiredService<UpdateInstallRecordStore>());
        services.AddSingleton<IBundledReleaseNotesSource, EmbeddedReleaseNotesSource>();
        services.AddSingleton<DesktopUpdateRestartHost>();
        services.AddSingleton<IUpdateRestartHost>(provider => provider.GetRequiredService<DesktopUpdateRestartHost>());
        services.AddSingleton(provider => new WhatsNewViewModel(
            provider.GetRequiredService<IBundledReleaseNotesSource>(),
            provider.GetRequiredService<IApplicationUpdateCoordinator>()));
        services.AddSingleton(provider => new ApplicationUpdatesViewModel(
            provider.GetRequiredService<IApplicationUpdateCoordinator>(),
            provider.GetRequiredService<IUpdatePackageStager>(),
            provider.GetRequiredService<IInstallationInspector>(),
            provider.GetRequiredService<IUpdateInstallLauncher>(),
            provider.GetRequiredService<IUpdateRestartHost>(),
            provider.GetRequiredService<IUpdateOutcomeStore>(),
            provider.GetRequiredService<WhatsNewViewModel>(),
            provider.GetRequiredService<IUiDispatcher>(),
            build.Version,
            provider.GetRequiredService<ILogger<ApplicationUpdatesViewModel>>()));
        services.AddSingleton(provider => new PostUpdateLaunch(
            provider.GetRequiredService<IUpdateOutcomeStore>(),
            installedVersion ?? SemanticVersion.Parse("0.0.0"),
            logger: provider.GetRequiredService<ILogger<PostUpdateLaunch>>()));
    }

    /// <summary>Phase 23D: stands in when no repository is configured; never contacts anything.</summary>
    private sealed class UnconfiguredReleaseSource : IUpdateReleaseSource
    {
        public Task<IReadOnlyList<ReleaseCandidate>> ListReleasesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReleaseCandidate>>([]);

        public Task<byte[]> DownloadSmallAssetAsync(ReleaseCandidate release, string assetName, int maximumBytes, CancellationToken cancellationToken = default) =>
            throw new UpdateSourceException(UpdateSourceFailureKind.InvalidResponse, "No release source is configured.");

        public Task DownloadPackageAsync(ReleaseCandidate release, string assetName, Stream destination, long expectedBytes, IProgress<long>? progress, CancellationToken cancellationToken = default) =>
            throw new UpdateSourceException(UpdateSourceFailureKind.InvalidResponse, "No release source is configured.");
    }

    /// <summary>
    /// Wires Phase 2's persistence/freshness services and Phase 3's retrieval adapters into the
    /// composition root so <see cref="IRefreshOrchestrator"/> can be resolved (Phase 3G Part K).
    /// Nothing here is touched by any ViewModel/screen yet — that remains a later phase.
    /// </summary>
    private static void AddRefreshOrchestration(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IClock, SystemClock>();

        // Persistence (Phase 2 repository ports over the same SqliteConnectionFactory already registered above).
        services.AddSingleton<ISourceStateRepository, SqliteSourceStateRepository>();
        // Phase 13D Part U: the single-row Deep Refresh status table — consumed by RefreshOrchestrator
        // (writes truthfully after every RunDeepRefreshAsync) and by AssociatePassdownService/
        // OperationsDashboardService (read the coverage-based NeedsDeepRefresh decision).
        services.AddSingleton<IDeepRefreshStatusRepository, SqliteDeepRefreshStatusRepository>();
        services.AddSingleton<IDatedResultRepository, SqliteDatedResultRepository>();
        services.AddSingleton<ICatalogProductRepository, SqliteCatalogProductRepository>();
        services.AddSingleton<IProductHistoryRepository, SqliteProductHistoryRepository>();
        services.AddSingleton<IUnitOfWorkFactory, SqliteUnitOfWorkFactory>();
        // Phase 20A: season price history, written by reconciliation in the catalog upsert's own unit
        // of work (no separate polling loop, no extra requests) and read by the Price History screen.
        services.AddSingleton<ISeasonPriceHistoryRepository, SqliteSeasonPriceHistoryRepository>();
        services.AddSingleton<IOfficialReferenceDocumentRepository, SqliteOfficialReferenceDocumentRepository>();
        services.AddSingleton<IParkHoursHistoryRepository, SqliteParkHoursHistoryRepository>();
        services.AddSingleton<SeasonPriceHistoryRecorder>();
        services.AddSingleton<ISeasonPriceHistoryService, SeasonPriceHistoryService>();
        services.AddSingleton<IProductReconciliationService, ProductReconciliationService>();

        // Freshness/scheduling (Phase 2).
        services.Configure<FreshnessOptions>(configuration.GetSection("Freshness"));
        services.Configure<RollingWindowOptions>(configuration.GetSection("RollingWindow"));
        services.AddSingleton<IReadOnlyDictionary<SourceCategory, FreshnessPolicy>>(provider =>
            FreshnessPolicyCatalog.Build(provider.GetRequiredService<IOptions<FreshnessOptions>>().Value));
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<RollingWindowOptions>>().Value);
        services.AddSingleton<IFreshnessPlanner, FreshnessPlanner>();
        services.AddSingleton<IRollingDatePlanner, RollingDatePlanner>();

        // Shared retrieval transport (Phase 3A).
        services.Configure<RetrievalHttpOptions>(configuration.GetSection("RetrievalHttp"));
        services.AddSingleton(new HttpClient());
        services.AddSingleton<IRetrievalHttpClient>(provider => new RetrievalHttpClient(
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<IOptions<RetrievalHttpOptions>>().Value));

        // Phase 7B: Microsoft.Playwright was removed from the production dependency graph (no
        // source adapter used it — see docs/release-strategy.md "Playwright dependency decision").
        // UnavailableJobBrowserSessionFactory keeps the IJobBrowserSessionFactory contract intact
        // for RefreshOrchestrator without pulling in the Playwright package.
        services.AddSingleton<IJobBrowserSessionFactory, UnavailableJobBrowserSessionFactory>();

        // Completed Phase 3 source adapters (Part A "completed sources currently include").
        // Phase 21C: park hours and the show schedule read the same official FIMS operating-hours GET;
        // giving both one coalescing client means a date's hours and shows cost one request.
        // Phase 34B-2: the six accesso dated sources share it too, so an identical calendar POST (same
        // endpoint, headers and body apart from accesso's per-request nonce) is sent once per refresh job.
        services.AddSingleton<CoalescingRetrievalHttpClient>(provider => new CoalescingRetrievalHttpClient(
            provider.GetRequiredService<IRetrievalHttpClient>(), provider.GetRequiredService<IClock>(),
            AccessoKeywordCalendarCoalescing.KeyBody));
        services.AddSingleton<ParkHoursSource>(provider => new ParkHoursSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<ShowScheduleSource>(provider => new ShowScheduleSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<DatedAdmissionSource>(provider => new DatedAdmissionSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<DatedFastLaneSource>(provider => new DatedFastLaneSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<DatedHauntedSource>(provider => new DatedHauntedSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<PromotionsCatalogSource>();
        services.AddSingleton<OperatingEventsSource>();
        services.AddSingleton<PassPerksSource>();
        services.AddSingleton<SeasonPassCatalogSource>();
        services.AddSingleton<SeasonPassAddOnsCatalogSource>();
        services.AddSingleton<GeneralAddOnsCatalogSource>();
        // Phase 13C: Bring-A-Friend Duo (dated, exact per-person price) and Military/First Responder
        // (catalog, "Starting From").
        services.AddSingleton<DatedBringAFriendDuoSource>(provider => new DatedBringAFriendDuoSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        services.AddSingleton<MilitaryFirstResponderCatalogSource>();
        // Phase 15A: ordinary Bring-A-Friend's exact per-date price (anonymous, keyword
        // BAFWizardDailyTickets) — supersedes Phase 13C's passholder-login-only finding.
        services.AddSingleton<DatedBringAFriendSource>(provider => new DatedBringAFriendSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));
        // Phase 21A: Military/First Responder exact per-date prices (anonymous, keyword
        // MilitaryWizardDailyTickets) — the store calendar shown before ID.me.
        services.AddSingleton<DatedMilitaryFirstResponderSource>(provider => new DatedMilitaryFirstResponderSource(
            provider.GetRequiredService<CoalescingRetrievalHttpClient>(), provider.GetRequiredService<IClock>()));

        // Refresh-orchestrator source registrations (Part A) — every adapter above, paired with
        // how its successful payload is persisted (dated) or reconciled (catalog). None of the
        // currently-implemented adapters requires the shared browser session (all are DirectApi
        // or Html; spec §6.4).
        services.AddSingleton<IReadOnlyList<SourceRegistration>>(provider =>
        {
            var datedResultRepository = provider.GetRequiredService<IDatedResultRepository>();
            var reconciliationService = provider.GetRequiredService<IProductReconciliationService>();

            return new List<SourceRegistration>
            {
                new DatedSourceRegistration<ParkHoursPayload>(provider.GetRequiredService<ParkHoursSource>(), datedResultRepository),
                new DatedSourceRegistration<DatedAdmissionPayload>(provider.GetRequiredService<DatedAdmissionSource>(), datedResultRepository),
                new DatedSourceRegistration<DatedFastLanePayload>(provider.GetRequiredService<DatedFastLaneSource>(), datedResultRepository),
                new DatedSourceRegistration<DatedHauntedPayload>(provider.GetRequiredService<DatedHauntedSource>(), datedResultRepository),
                // Phase 31: the same Promotions check also stores the official deals document.
                new CatalogSourceRegistration(provider.GetRequiredService<PromotionsCatalogSource>(), reconciliationService,
                    dealsDocuments: provider.GetRequiredService<IOfficialReferenceDocumentRepository>(),
                    productDetailsDocuments: provider.GetRequiredService<IOfficialReferenceDocumentRepository>(),
                    productDetailsChannel: OfficialProductChannel.Promotions),
                new CatalogSourceRegistration(provider.GetRequiredService<SeasonPassCatalogSource>(), reconciliationService,
                    productDetailsDocuments: provider.GetRequiredService<IOfficialReferenceDocumentRepository>(),
                    productDetailsChannel: OfficialProductChannel.SeasonPasses),
                new CatalogSourceRegistration(provider.GetRequiredService<SeasonPassAddOnsCatalogSource>(), reconciliationService),
                new CatalogSourceRegistration(provider.GetRequiredService<GeneralAddOnsCatalogSource>(), reconciliationService),
                new DatedSourceRegistration<DatedBringAFriendDuoPayload>(provider.GetRequiredService<DatedBringAFriendDuoSource>(), datedResultRepository),
                new CatalogSourceRegistration(provider.GetRequiredService<MilitaryFirstResponderCatalogSource>(), reconciliationService,
                    productDetailsDocuments: provider.GetRequiredService<IOfficialReferenceDocumentRepository>(),
                    productDetailsChannel: OfficialProductChannel.MilitaryFirstResponder),
                new DatedSourceRegistration<DatedBringAFriendPayload>(provider.GetRequiredService<DatedBringAFriendSource>(), datedResultRepository),
                new DatedSourceRegistration<DatedMilitaryFirstResponderPayload>(provider.GetRequiredService<DatedMilitaryFirstResponderSource>(), datedResultRepository),
                // Phase 21C: official show schedule — today and future dates only, so a past date's
                // recorded schedule is never replaced.
                new CurrentAndFutureDatedSourceRegistration<ShowSchedulePayload>(provider.GetRequiredService<ShowScheduleSource>(), datedResultRepository, provider.GetRequiredService<IClock>()),
                // Phase 31: official event schedule (date-independent, daily cadence).
                new OperatingEventsSourceRegistration(provider.GetRequiredService<OperatingEventsSource>(), provider.GetRequiredService<IOfficialReferenceDocumentRepository>()),
                // Phase 32: official Pass Perks (date-independent, daily cadence; same orchestrator, no new poller).
                new PassPerksSourceRegistration(provider.GetRequiredService<PassPerksSource>(), provider.GetRequiredService<IOfficialReferenceDocumentRepository>()),
            };
        });

        services.Configure<RefreshOrchestratorOptions>(configuration.GetSection("Refresh"));
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<RefreshOrchestratorOptions>>().Value);
        // Phase 22E.1: Deep Refresh's forward published-schedule discovery (one official month request
        // per month through the configured horizon) — the same ParkHoursSource, so the same parsing rules.
        services.AddSingleton(provider => new ParkHoursScheduleDiscovery(
            provider.GetRequiredService<ParkHoursSource>(),
            provider.GetRequiredService<IDatedResultRepository>(),
            provider.GetRequiredService<RefreshOrchestratorOptions>().ParkHoursDiscoveryMonths));
        services.AddSingleton<IRefreshOrchestrator, RefreshOrchestrator>();

        // Phase 6A: the headless --scheduled-refresh entry point's only Application-layer
        // dependency. Registered here (not conditionally) since registering a type does no I/O and
        // the normal desktop launch simply never resolves it (Part B "one authoritative
        // service-registration path").
        services.AddSingleton<IScheduledRefreshRunner, ScheduledRefreshRunner>();
    }
}
