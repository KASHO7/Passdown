using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Diagnostics;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Preferences;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Infrastructure.PdfOutput;
using Carowinds.Passdown.Ui.Tests.TestSupport;

// Phase 22F synthetic-fixture screenshot harness. Usage: README.md.
// args: <outDir> [label] [scenario substring filter] [sizes: all|main] [appearance: forced|system|all]
AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

// Phase 23C: every theme goes through the real AppearanceThemeController and ApplicationThemeVariantTarget,
// with an in-memory preference store and a simulated operating-system appearance — never the real
// profile's appearance.json and never the test machine's own light/dark setting.
var appearanceStore = new FakeAppearancePreferenceStore();
var simulatedOs = new FakeSystemAppearanceSource();
var appearance = new AppearanceThemeController(appearanceStore, simulatedOs, new ApplicationThemeVariantTarget());
appearance.Initialize();
Fixture.Appearance = appearance;

var outDir = args.Length > 0 ? args[0] : "visual-fixtures-out";
var label = args.Length > 1 ? args[1] : "shot";
var filter = args.Length > 2 && args[2] != "*" ? args[2] : null;
// Phase 35A: "shell" renders the four desktop sizes named in the shell review checklist.
var sizes = (args.Length > 3 ? args[3] : "all") switch
{
    "main" => new (int W, int H)[] { (1280, 860) },
    "shell" => new (int W, int H)[] { (1920, 1080), (1536, 960), (1280, 720), (960, 640) },
    // Phase 35G: an explicit list such as "1280x720,960x640".
    var list when list.Contains('x') => list.Split(',').Select(s => s.Split('x')).Select(p => (int.Parse(p[0]), int.Parse(p[1]))).ToArray(),
    _ => new (int W, int H)[] { (960, 640), (1280, 690), (1280, 860), (1920, 1000) },
};
// Forced modes run against the opposite simulated OS, proving the preference (not the OS) decides.
var appearanceModes = (args.Length > 4 ? args[4] : "forced") switch
{
    "system" => new[] { ("SystemOsLight", AppearancePreference.System, EffectiveAppearance.Light), ("SystemOsDark", AppearancePreference.System, EffectiveAppearance.Dark) },
    "all" => new[]
    {
        ("Light", AppearancePreference.Light, EffectiveAppearance.Dark), ("Dark", AppearancePreference.Dark, EffectiveAppearance.Light),
        ("SystemOsLight", AppearancePreference.System, EffectiveAppearance.Light), ("SystemOsDark", AppearancePreference.System, EffectiveAppearance.Dark),
    },
    _ => new[] { ("Light", AppearancePreference.Light, EffectiveAppearance.Dark), ("Dark", AppearancePreference.Dark, EffectiveAppearance.Light) },
};
Directory.CreateDirectory(outDir);
var report = new List<string>();

var scenarios = new List<(string Name, Func<Fixture> Create, Action<Fixture> Arrange)>
{
    // Phase 35A: the shared shell — sidebar expanded / collapsed on representative pages, and keyboard focus on a
    // destination. The sidebar state is in memory only (no navigation-sidebar.json is read or written).
    ("Shell-Expanded-Dashboard", () => new Fixture(), f => Go(f, AppSection.Dashboard)),
    ("Shell-Collapsed-Dashboard", () => new Fixture(), f => { Go(f, AppSection.Dashboard); Collapse(f); }),
    ("Shell-Expanded-Passdown", () => new Fixture(), f => Go(f, AppSection.AssociatePassdown)),
    ("Shell-Collapsed-Passdown", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Collapse(f); }),
    ("Shell-Expanded-Calendar", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy); }),
    ("Shell-Expanded-Settings", () => new Fixture(), f => Go(f, AppSection.Settings)),
    ("Shell-FocusNavigation", () => new Fixture(), f => { Go(f, AppSection.Dashboard); FocusNavigation(f.Window, "Operations Calendar section"); }),
    ("Shell-FocusNavigationCollapsed", () => new Fixture(), f => { Go(f, AppSection.Dashboard); Collapse(f); FocusNavigation(f.Window, "Operations Calendar section"); }),
    // Phase 35B: the Passdown workspace (toolbar, section tabs, Overview sheet, divider, preview companion).
    ("Workspace-Overview", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); }),
    ("Workspace-Overview-Collapsed", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Collapse(f); }),
    ("Workspace-PreviewHidden", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { IsPreviewVisible = false }), f => { Go(f, AppSection.AssociatePassdown); }),
    ("Workspace-FocusedInput", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); FocusNamed(f.Window, "Projected attendance"); }),
    ("Workspace-FocusedTab", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); FocusNamed(f.Window, "Products section"); }),
    ("Workspace-ProductsTab", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); }),
    ("Workspace-Overrides", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown);
        var a = f.Vm.Associate;
        a.ManualHoursOverrideEnabled = true; a.ManualOpeningTimeText = "9:00 AM"; a.ManualClosingTimeText = "10:00 PM";
        a.PrivateBuyoutEnabled = true; a.PrivateBuyoutOpeningTimeText = "6:00 PM"; a.PrivateBuyoutClosingTimeText = "11:00 PM";
        a.PrivateBuyoutDetails = "Synthetic group buyout"; a.NorthGateOverrideText = "9:00 AM";
        Pump(10);
    }),
    ("Workspace-ErtEditor", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.EarlyRideTimeEditor.OpenErtEditorCommand.Execute(null); Pump(8); ScrollToName(f.Window, "Early Ride Time editor"); }),
    ("Workspace-LongContentScrolled", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown);
        f.Vm.Associate.DailyFeatureText = string.Join(" ", Enumerable.Repeat("Synthetic long Daily Feature text that wraps across several lines in the editor.", 8));
        f.Vm.Associate.ManualHoursOverrideEnabled = true; f.Vm.Associate.PrivateBuyoutEnabled = true;
        Pump(10); ScrollToEnd(f.Window);
    }),
    // Phase 35A: Settings → Appearance → Interface animations in its three effective states (in-memory choice,
    // simulated Windows "Animation effects"; never interface-animations.json).
    ("Settings-AnimationsOn", () => new Fixture(motion: ShellMotion.Create(InterfaceAnimationPreference.On, SystemReducedMotion.NotRequested)), f => { Go(f, AppSection.Settings); ScrollToName(f.Window, "Interface animations"); }),
    ("Settings-AnimationsOff", () => new Fixture(motion: ShellMotion.Create(InterfaceAnimationPreference.Off, SystemReducedMotion.NotRequested)), f => { Go(f, AppSection.Settings); ScrollToName(f.Window, "Interface animations"); }),
    ("Settings-AnimationsWindowsReduced", () => new Fixture(motion: ShellMotion.Create(InterfaceAnimationPreference.On, SystemReducedMotion.Requested)), f => { Go(f, AppSection.Settings); ScrollToName(f.Window, "Interface animations"); }),
    ("Dashboard", () => new Fixture(), f => Go(f, AppSection.Dashboard)),
    // Phase 35E Dashboard follow-up: the approved Admissions Overview in its real states (synthetic data).
    ("Dashboard35E-Typical", () => new Fixture(), f => Go(f, AppSection.Dashboard)),
    // RC.19 Stage 5: the day before was cut short (a synthetic change).
    ("Dashboard-YesterdayShortened", () => new Fixture(previousDayClosure: FakeOfficialHistoryLookup.Observed(new DateOnly(2026, 10, 16), 14)), f => Go(f, AppSection.Dashboard)),
    ("Dashboard35E-TypicalEnd", () => new Fixture(), f => { Go(f, AppSection.Dashboard); ScrollToEnd(f.Window); }),
    ("Dashboard35E-Collapsed", () => new Fixture(), f => { Go(f, AppSection.Dashboard); Collapse(f); }),
    ("Dashboard35E-NothingYet", () => new Fixture(dashboardVariant: DashboardVariant.NothingYet), f => Go(f, AppSection.Dashboard)),
    ("Dashboard35E-Stale", () => new Fixture(dashboardVariant: DashboardVariant.Stale), f => Go(f, AppSection.Dashboard)),
    ("Dashboard35E-LongText", () => new Fixture(dashboardVariant: DashboardVariant.LongText), f => Go(f, AppSection.Dashboard)),
    ("Dashboard35E-Focus", () => new Fixture(), f => { Go(f, AppSection.Dashboard); FocusNamed(f.Window, "Open Passdown"); }),
    // Phase 37C: the Weather card (approved D4 mock-up) in each state, synthetic weather (no NWS request).
    ("Dashboard37C-Normal", () => new Fixture(weatherState: "Normal"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Expanded-Normal", () => new Fixture(weatherState: "Normal", weatherExpanded: true), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Alerts", () => new Fixture(weatherState: "Alerts"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Expanded-Alerts", () => new Fixture(weatherState: "Alerts", weatherExpanded: true), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Stale", () => new Fixture(weatherState: "Stale"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Expanded-Stale", () => new Fixture(weatherState: "Stale", weatherExpanded: true), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Unavailable", () => new Fixture(weatherState: "Unavailable"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Loading", () => new Fixture(weatherState: "Loading"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard37C-Evening", () => new Fixture(weatherState: "Evening"), f => Go(f, AppSection.Dashboard)),
    ("Dashboard35E-SourceDetails", () => new Fixture(), f => { Go(f, AppSection.Dashboard); f.Vm.Dashboard.IsSourceDetailsExpanded = true; Pump(8); ScrollToEnd(f.Window); }),
    // Phase 23B: Today's Shows density/overlap. "-Top" keeps the page at the top (above-the-fold view);
    // the others scroll the Shows panel into view.
    ("DashboardShows-TypicalTop", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Typical)), f => Go(f, AppSection.Dashboard)),
    ("DashboardShows-BusyTop", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy)), f => Go(f, AppSection.Dashboard)),
    ("DashboardShows-Typical", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Typical)), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-Busy", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy)), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-BusyExpanded", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy)), f =>
    {
        Go(f, AppSection.Dashboard);
        ExpandFirstShowTimes(f.Window);
        ScrollToName(f.Window, "Today's shows");
    }),
    ("DashboardShows-One", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy[0])), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-NoShows", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Empty(Carowinds.Passdown.Application.Shows.ShowScheduleState.NoShows)), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-NotPublished", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Empty(Carowinds.Passdown.Application.Shows.ShowScheduleState.NotPublished)), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-Stale", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Stale()), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("DashboardShows-FailedLkg", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.FailedWithLastKnownGood()), f => { Go(f, AppSection.Dashboard); ScrollToName(f.Window, "Today's shows"); }),
    ("Calendar-Busy", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy); }),
    ("Calendar-BusyExpanded", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy); f.Vm.Calendar.IsShowScheduleExpanded = true; Pump(6); }),
    // RC.19 Stage 5: recorded changes (synthetic), the known dates, the search and its answers.
    ("Calendar-Changed", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, new DateOnly(2026, 10, 10)); }),
    ("Calendar-KnownClosures", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, new DateOnly(2026, 12, 27)); }),
    ("Calendar-SearchClosedEarly", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); f.Vm.Calendar.Lookup!.QueryText = "closed early"; Pump(10); }),
    ("Calendar-SearchDeals", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); f.Vm.Calendar.Lookup!.QueryText = "all deals"; Pump(10); }),
    ("Calendar-WinterFest", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.WinterFest); }),
    ("Calendar-NewYearsEve", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.NewYearsEve); }),
    ("Calendar-Historical", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Historical); }),
    ("Calendar-NotPublished", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.FutureNotPublished); }),
    ("Calendar-Stale", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Stale); }),
    ("Calendar-ShowCheckFailed", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Error); }),
    // Phase 22F: a date change held mid-load — the new heading with no previous-date details under it.
    ("Calendar-SwitchingDates", () => new Fixture(), f =>
    {
        Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy);
        f.CalendarService.Gate = new TaskCompletionSource<bool>();
        f.Vm.Calendar.SelectDateCommand.Execute(Fixtures.Other); Pump(8);
    }),
    ("Calendar-LoadFailed", () => new Fixture(), f =>
    {
        Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy);
        f.CalendarService.Exception = new InvalidOperationException("synthetic local read failure");
        Select(f, Fixtures.Other);
    }),
    ("Associate-Overview", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8); }),
    // Phase 31D/31E: Include in Passdown on Overview; show selection on its own Shows rail page (on and off).
    ("Associate-PassdownChoices", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8); ScrollToName(f.Window, "Include in Passdown"); }),
    ("Associate-ShowsPage", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowShowsSectionCommand.Execute(null); Pump(8); }),
    ("Associate-ShowsPage-Off", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.IncludeShows = false; f.Vm.Associate.ShowShowsSectionCommand.Execute(null); Pump(8); }),
    // Phase 35C: Products & Pricing redesign and the anchored price popover (in-memory fixtures only).
    ("P35C-Products", () => new Fixture(), f => Products(f)),
    ("P35C-Products-Collapsed", () => new Fixture(), f => { Products(f); Collapse(f); }),
    ("P35C-Products-PreviewHidden", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { IsPreviewVisible = false }), f => Products(f)),
    ("P35C-Override", () => new Fixture(), f => { Products(f); FirstRow(f).DisplayPriceOverrideText = "$44.00"; Pump(8); }),
    ("P35C-Popover", () => new Fixture(), f => { Products(f); OpenPriceEditor(f.Window, FirstRow(f).DisplayName); }),
    ("P35C-PopoverOverride", () => new Fixture(), f => { Products(f); FirstRow(f).DisplayPriceOverrideText = "$44.00"; Pump(6); OpenPriceEditor(f.Window, FirstRow(f).DisplayName); }),
    ("P35C-PopoverInvalid", () => new Fixture(), f =>
    {
        Products(f); OpenPriceEditor(f.Window, FirstRow(f).DisplayName);
        f.Vm.Associate.PriceEditor.EditText = "Special"; f.Vm.Associate.PriceEditor.SaveCommand.Execute(null); Pump(8);
    }),
    ("P35C-PopoverNearBottom", () => new Fixture(), f =>
    {
        Products(f);
        var name = LowestVisibleEdit(f.Window);
        if (name is not null) { OpenPriceEditorByName(f.Window, name); }
    }),
    ("P35C-FocusEdit", () => new Fixture(), f => { Products(f); FocusStartsWith(f.Window, "Edit display price for " + FirstRow(f).DisplayName); }),
    ("P35C-Search", () => new Fixture(), f => { Products(f); f.Vm.Associate.ProductSearchText = "pass"; Pump(8); }),
    ("P35C-Scrolled", () => new Fixture(), f => { Products(f); ScrollBy(f.Window, 900); }),
    ("Associate-Products", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); }),
    // Phase 25: the Season Passes and Memberships groups (scrolled into view).
    ("Associate-Memberships", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); ScrollToEnd(f.Window); }),
    // Phase 31C: the compact Current Deals list and product rows further down the Products page.
    ("Associate-Products-Scroll700", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); ScrollBy(f.Window, 700); }),
    ("Associate-Products-Scroll1400", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); ScrollBy(f.Window, 1400); }),
    ("Associate-Details-Deal", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.PendingDealsLoad.Wait(2000); Pump(4); f.Vm.Associate.CurrentDeals.First(d => d.Title.Contains("Bundle")).ViewDetailsCommand.Execute(null); Pump(10); }),
    ("Associate-Details-Resort", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.PendingDealsLoad.Wait(2000); Pump(4); f.Vm.Associate.CurrentDeals.First(d => d.Title.Contains("Resort")).ViewDetailsCommand.Execute(null); Pump(10); }),
    ("Associate-Details-GoldPass", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.ProductSections.SelectMany(s => s.Products).First(r => r.DisplayName.StartsWith("Gold Season", StringComparison.Ordinal)).ViewDetailsCommand.Execute(null); Pump(10); }),
    ("Associate-Details-NoTerms", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.ProductSections.SelectMany(s => s.Products).First(r => r.DisplayName.StartsWith("All Season Dining", StringComparison.Ordinal)).ViewDetailsCommand.Execute(null); Pump(10); }),
    // Phase 32: the Pass Perks panel on Products, a perk's View details, the Calendar markers and the setting.
    ("Associate-PassPerks", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.PassPerks!.PendingLoad.Wait(2000); Pump(6); ScrollToName(f.Window, "Pass Perks month"); }),
    ("Associate-Details-VisitPerk", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.PassPerks!.PendingLoad.Wait(2000); Pump(4); f.Vm.Associate.PassPerks.Items.First(i => i.Title.StartsWith("Earn", StringComparison.Ordinal)).ViewDetailsCommand.Execute(null); Pump(10); }),
    ("Associate-Details-PerkTerms", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.Associate.PassPerks!.PendingLoad.Wait(2000); Pump(4); f.Vm.Associate.PassPerks.ViewProgramTermsCommand.Execute(null); Pump(10); }),
    // Phase 37D: the Calendar's selected-date Weather group (synthetic weather, no NWS request) and the Settings control.
    ("Calendar37D-Today", () => new Fixture(calendarWeatherState: "Normal"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today); }),
    ("Calendar37D-TodayHourly", () => new Fixture(calendarWeatherState: "Normal"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today); f.Vm.Calendar.IsWeatherHourlyExpanded = true; Pump(6); ScrollToName(f.Window, "Hourly forecast"); }),
    ("Calendar37D-Tomorrow", () => new Fixture(calendarWeatherState: "Normal"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today.AddDays(1)); }),
    ("Calendar37D-Beyond", () => new Fixture(calendarWeatherState: "Normal"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy); }),
    ("Calendar37D-Past", () => new Fixture(calendarWeatherState: "Normal"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Past); }),
    ("Calendar37D-Alerts", () => new Fixture(calendarWeatherState: "Alerts"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today); }),
    ("Calendar37D-Stale", () => new Fixture(calendarWeatherState: "Stale"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today); }),
    ("Calendar37D-Unavailable", () => new Fixture(calendarWeatherState: "Unavailable"), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today); }),
    ("Settings37D-WeatherOutlook", () => new Fixture(), f => { Go(f, AppSection.Settings); Pump(6); ScrollToName(f.Window, "Passdown Defaults"); }),
    ("Calendar-PassPerks", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Other); }),
    ("Calendar-PassPerksMonthLong", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Today);
        foreach (var e in f.Window.GetVisualDescendants().OfType<Expander>().Where(e => (e.Header as string)?.StartsWith("Valid all", StringComparison.Ordinal) == true)) e.IsExpanded = true; Pump(6); }),
    ("Calendar-PassPerksOff", () => new Fixture(showPassPerks: false), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Other); }),
    // Phase 32A: the grid's last rows (Oct 24: two redemption perks; Oct 25: all three marker types) and the legend.
    ("Calendar-PassPerksGrid", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Other); ScrollBy(f.Window, 420); }),
    ("Settings-CalendarDisplay", () => new Fixture(), f => { Go(f, AppSection.Settings); Pump(6); ScrollToName(f.Window, "Calendar"); }),
    // Phase 35D: Shows & Entertainment and Passdown Notes redesign, the Actions dropdown and its chevron.
    ("P35D-Shows", () => new Fixture(), f => ShowsTab(f)),
    ("P35D-Shows-Expanded", () => new Fixture(), f => { ShowsTab(f); f.Vm.Associate.ShowRows.First(r => r.CanExpand).IsExpanded = true; Pump(8); }),
    ("P35D-Shows-Collapsed", () => new Fixture(), f => { ShowsTab(f); Collapse(f); }),
    ("P35D-Shows-PreviewHidden", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { IsPreviewVisible = false }), f => { ShowsTab(f); f.Vm.Associate.ShowRows.First(r => r.CanExpand).IsExpanded = true; Pump(8); }),
    ("P35D-Notes", () => new Fixture(), f => NotesTab(f)),
    ("P35D-Notes-Included", () => new Fixture(includedNote: true), f => { NotesTab(f); ScrollToName(f.Window, "Persistent operational notes"); }),
    ("P35D-Notes-Collapsed", () => new Fixture(), f => { NotesTab(f); Collapse(f); }),
    ("P35D-Notes-PreviewHidden", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { IsPreviewVisible = false }), f => NotesTab(f)),
    ("P35D-Notes-Long", () => new Fixture(), f =>
    {
        NotesTab(f);
        // Blank lines included: they are typed in practice and never print (each non-empty line is one note).
        f.Vm.Associate.OperationalNotesText = string.Join(Environment.NewLine, Enumerable.Range(1, 24).Select(i => i % 4 == 0 ? string.Empty : $"Synthetic daily note {i}: a long line that wraps inside the editor so scrolling stays predictable."));
        Pump(12);
    }),
    ("P35D-Actions", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); OpenFlyout(f.Window, "Passdown actions"); }),
    // Phase 35D follow-up: the compact date selector on today (no Today button) and on another date (Today shown).
    ("P35D-Date-Today", () => new Fixture(), f => Go(f, AppSection.AssociatePassdown)),
    // Phase 40: Admissions Placement (synthetic names, in-memory store), the Actions entry and the Morning Message table.
    // Phase 40C: Day is the default view, so the Week scenarios switch to Week first.
    ("P40-Week", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(20); }),
    ("P40-Week-Empty", () => new Fixture(placement: Phase40Fixtures.Store(empty: true)), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(20); }),
    ("P40-Week-Duplicate", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(20);
        f.Vm.Placement!.WeekRows.First(r => r.Location.StartsWith("Toll", StringComparison.Ordinal)).Cells[2].Open = "Synthetic Rivera"; Pump(10); }),
    ("P40-Day", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowDayCommand.Execute(null); Thread.Sleep(2500); Pump(30); }),
    // Phase 40C Milestone E: an empty week with its closed dates shown again.
    ("P40C-WeekShowClosed", () => new Fixture(placement: Phase40Fixtures.Store(empty: true)), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(10); f.Vm.Placement.ToggleClosedDaysCommand.Execute(null); Pump(20); }),
    // Phase 40C Milestone D: the default Day view (preview hidden), with the preview shown, filtered to Closed, and the
    // date-range panel for Waterpark Gate.
    ("P40C-Day", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); }),
    ("P40C-DayPreview", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.TogglePreviewCommand.Execute(null); Thread.Sleep(2500); Pump(30); }),
    ("P40C-DayClosedFilter", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.SetFilterCommand.Execute(PlacementDayFilter.Closed); Pump(12); }),
    // RC.19 Stage 9: the import preview, with a location the sheet doesn't have and columns that aren't imported.
    ("RC19-Import", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ImportCommand.Execute(null); Thread.Sleep(300); Pump(12); }),
    ("P40C-DayRange", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.StartRangeCommand.Execute(f.Vm.Placement.DayEditor!.Rows.First(r => r.LocationId == "guest-services")); Pump(12); }),
    // Phase 40D Milestone C: a Team Lead typed into Admissions One (field left: not saved, reason shown), an inactive member
    // elsewhere (quiet note), an Admissions One entry saved before the roster said otherwise, and the suggestion list.
    // Phase 40D Milestone E: the roster panel beside Day view (and over it when narrow), its filter, and an empty roster.
    ("P40D-RosterPanel", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ToggleRosterPanelCommand.Execute(null); Thread.Sleep(200); Pump(12); }),
    ("RC19-DayRoster", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ToggleRosterPanelCommand.Execute(null); Thread.Sleep(200); Pump(12); }),
    ("P40D-RosterPanelUnassigned", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ToggleRosterPanelCommand.Execute(null); Thread.Sleep(200); Pump(6);
        f.Vm.Placement.RosterPanel.SetFilterCommand.Execute(PlacementRosterPanelFilter.Unassigned); Pump(12); }),
    ("P40D-RosterPanelEmpty", () => new Fixture(placement: Phase40Fixtures.Store(), roster: Carowinds.Passdown.Application.Placement.AdmissionsRoster.Empty), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ToggleRosterPanelCommand.Execute(null); Thread.Sleep(200); Pump(12); }),
    ("P40D-RosterPanelEditRoster", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ToggleRosterPanelCommand.Execute(null); Thread.Sleep(200); Pump(6);
        f.Vm.Placement.RosterPanel.EditRosterCommand.Execute(null); Thread.Sleep(400); Pump(16); }),
    ("P40D-DayNotAllowed", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        TypeAndLeave(f.Window, "admissions-one", "Open", "Synthetic Kim"); TypeAndLeave(f.Window, "guest-services", "Close", "Synthetic Dale"); Pump(10); }),
    ("P40D-DayHeld", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        TypeAndLeave(f.Window, "admissions-one", "Close", "Synthetic Rivera/Synthetic Kim"); f.Vm.Placement!.NextCommand.Execute(null); Thread.Sleep(300); Pump(12); }),
    ("P40D-DaySavedConflict", () => new Fixture(placement: Phase40Fixtures.Store(), roster: Phase40Fixtures.Roster(lopezIsTeamLead: true)),
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); }),
    ("P40D-DaySuggestions", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        TypeOnly(f.Window, "access-control", "Close", "Synthetic Nguyen/Syn"); Thread.Sleep(300); Pump(12); }),
    ("P40D-DaySuggestionsA1", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        TypeOnly(f.Window, "admissions-one", "Open", "Syn"); Thread.Sleep(300); Pump(12); }),
    ("P40D-WeekNotAllowed", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(20); WeekTypeAndLeave(f.Window, "admissions-one", "Open", "Synthetic Kim"); Pump(10); }),
    // Phase 40C Milestone F: Overview (replaces Month) — Upcoming, History, and a name search.
    ("P40C-Overview", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowOverviewCommand.Execute(null); Thread.Sleep(800); Pump(20); }),
    ("P40C-OverviewHistory", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowOverviewCommand.Execute(null); Thread.Sleep(800); Pump(10); f.Vm.Placement.Overview.ShowHistoryCommand.Execute(null); Thread.Sleep(400); Pump(20); }),
    ("P40C-OverviewSearch", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.ShowOverviewCommand.Execute(null); Thread.Sleep(800); Pump(10); f.Vm.Placement.Overview.ShowHistoryCommand.Execute(null); Thread.Sleep(300); Pump(5);
        f.Vm.Placement.Overview.SearchText = Phase40Fixtures.SearchName; Thread.Sleep(400); Pump(20); }),
    // Phase 44B2: Placement Insights over a made-up season.
    ("P44B2-People", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.People);  }),
    ("P44B2-Locations", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.Locations);  }),
    ("P44B2-LocationsBreaker", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.Locations); f.Vm.Placement!.Insights.SelectedLocation = f.Vm.Placement.Insights.Locations[^1]; Pump(10); }),
    ("P44B2-Names", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.Names);  }),
    ("P44B2-PeopleAll", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.People); f.Vm.Placement!.Insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[3]; Pump(10); }),
    ("RC19-LocationsYear", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.Locations); f.Vm.Placement!.Insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[2]; f.Vm.Placement.Insights.SelectedLocation = f.Vm.Placement.Insights.Locations.Single(l => l.Name.StartsWith("Toll", StringComparison.Ordinal)); Pump(10); }),
    ("RC19-PeopleYear", () => new Fixture(placement: Phase44Fixtures.Store(), roster: Phase44Fixtures.Roster()), f => { Insights(f, PlacementInsightsPage.People); f.Vm.Placement!.Insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[2]; Pump(10); }),
    ("P40-Locations", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.EditLocationsCommand.Execute(null); Pump(10); }),
    // Phase 40C: Edit locations and operating rules with Waterpark Gate's seasonal ranges expanded.
    ("P40C-LocationRules", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.EditLocationsCommand.Execute(null); Pump(10);
        f.Vm.Placement.LocationEditors.First(e => e.Id == "waterpark-gate").IsExpanded = true;
        f.Vm.Placement.LocationEditors.First(e => e.Id == "sales").SelectedRule = PlacementRuleOption.For(PlacementRuleKind.Weekdays); Pump(12); }),
    ("P40-SidebarCollapsed", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Collapse(f); Thread.Sleep(800); Pump(20); }),
    // Phase 41A: Passdown → Shows → Print Shows (the generated guest PDF rendered by PDFium in the overlay).
    ("P41A-ShowsPage", () => new Fixture(), f => { ShowsTab(f); }),
    ("P41A-PrintShows", () => new Fixture(), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(2500); Pump(30); }),
    ("P41A-PrintShows-Busy", () => new Fixture(associateShows: d => Phase41AFixtures.Busy(d)), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(3000); Pump(30); }),
    ("RC19-PrintShows-TwoPages", () => new Fixture(associateShows: d => Phase41AFixtures.Busy(d, 30)), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(3000); Pump(30); }),
    ("RC19-PrintShows-Busy", () => new Fixture(associateShows: d => Phase41AFixtures.Busy(d)), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(3000); Pump(30); }),
    ("P41A-PrintShows-Closed", () => new Fixture(associateShows: d => new(d, Carowinds.Passdown.Application.Shows.ShowScheduleState.ParkClosed, [], false, Fixtures.Now.AddHours(-2), Fixtures.Now.AddHours(-2))), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(800); Pump(20); }),
    ("P41A-PrintShows-Stale", () => new Fixture(associateShows: d => Phase41AFixtures.Busy(d) with { LastCheckFailed = true }), f => { ShowsTab(f); f.Vm.Associate.OpenGuestShowsCommand.Execute(null); Thread.Sleep(3000); Pump(30); }),
    ("P40-MorningMessage", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(30); }),
    // RC.19 Stage 4: today's work on the Dashboard, and the way from the Morning Message to Placement and back.
    ("RC19-Dashboard-NothingPlaced", () => new Fixture(weatherState: "Normal", placement: Phase40Fixtures.Store(empty: true)), f => { Go(f, AppSection.Dashboard); Thread.Sleep(300); Pump(20); }),
    ("RC19-Dashboard-Work", () => new Fixture(weatherState: "Normal", placement: Phase40Fixtures.DashboardStore()), f => { Go(f, AppSection.Dashboard); Thread.Sleep(300); Pump(20); }),
    ("RC19-Dashboard-WorkEnd", () => new Fixture(weatherState: "Normal", placement: Phase40Fixtures.DashboardStore()), f => { Go(f, AppSection.Dashboard); Thread.Sleep(300); Pump(20); ScrollToEnd(f.Window); }),
    ("RC19-EditPlacement", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(30);
        f.Vm.Associate.MorningMessage.EditPlacementCommand.Execute(null); Thread.Sleep(800); Pump(30); }),
    // RC.19: sync conflicts that wait, in the sidebar of an ordinary page, expanded and icons only; and where the click leads.
    ("RC19-ToDecide", () => new Fixture(sync: SyncFixture.Conflict), f => Go(f, AppSection.Dashboard)),
    ("RC19-ToDecide-Collapsed", () => new Fixture(sync: SyncFixture.Conflict), f => { Go(f, AppSection.Dashboard); Collapse(f); }),
    ("RC19-ToDecide-Opened", () => new Fixture(sync: SyncFixture.Conflict), f => { Go(f, AppSection.Dashboard); f.Vm.ReviewConflictsCommand.Execute(null); Pump(20); }),
    // RC.19 Stage 2: the question before typed text is lost: one that can be saved, and one that can't as it is.
    // RC.19 Stage 3: the Passdown page as it opens, and with a changed gate time and manual hours.
    ("RC19-Passdown", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Pump(8); }),
    ("RC19-Passdown-Changed", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Pump(8); f.Vm.Associate.UseHoursCommand.Execute(PassdownHoursSource.Manual); f.Vm.Associate.ManualOpeningTimeText = "10:00 AM"; f.Vm.Associate.ManualClosingTimeText = "8:00 PM"; f.Vm.Associate.NorthGateOverrideText = "9:15 AM"; Pump(10); }),
    ("RC19-Passdown-Enlarged", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Pump(8); f.Vm.Associate.Preview.ShowPreviewCommand.Execute(null); f.Vm.Associate.Preview.EnlargePreviewCommand.Execute(null); Pump(10); }),
    ("RC19-Unsaved-Price", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(10);
        f.Vm.Associate.ProductSections.SelectMany(s => s.Products).First().EditPriceCommand.Execute(null); f.Vm.Associate.PriceEditor.EditText = "59.99"; Pump(6);
        f.Vm.ShowDashboardSectionCommand.Execute(null); Pump(12); }),
    ("RC19-Unsaved-Time", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Pump(8); f.Vm.Associate.NorthGateOverrideText = "9:4"; Pump(6);
        f.Vm.Associate.NextDayCommand.Execute(null); Pump(12); }),
    ("RC19-Unsaved-Note", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.NewNoteCommand.Execute(null); f.Vm.Notes.EditorTitle = "Synthetic: gate 2 scanner"; Pump(8);
        f.Vm.ShowDashboardSectionCommand.Execute(null); Pump(12); }),
    // Phase 43B (docs/phase43b-morning-message-typography.md): the Morning Message preview, plus the copied HTML/plain text as files.
    ("P43B-Typical", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Typical)),
    ("P43B-Busy", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Busy)),
    ("P43B-Minimal", () => new Fixture(messageFolder: outDir), f => Message(f, Carowinds.Passdown.Application.MorningMessage.MorningMessageContent.Empty, minimal: true)),
    ("P43B-NoPrices", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Busy, withPrices: false)),
    ("P43B-NoBreaks", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Typical with { BreakPlan = string.Empty })),
    ("P43B-PartialBreaks", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.PartialBreaks)),
    ("P43B-LongNotes", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Long)),
    ("P43B-Warnings", () => new Fixture(messageFolder: outDir), f => Message(f, Phase43BFixtures.Warnings)),
    ("P43B-Placement", () => new Fixture(placement: Phase40Fixtures.Store(), messageFolder: outDir), f => Message(f, Phase43BFixtures.Typical)),
    // Phase 42A (docs/phase42a-focused-ux-corrections.md): what Include in Passdown will print (both on, Shows on with
    // nothing selected, Season Passes off), the Shows page with nothing selected, the Dashboard Daily Feature formula,
    // failure lines on Placement and the Morning Message (Copy Picture's real "works on Windows" message off Windows),
    // and a Week cell with names on a closed location.
    ("P42A-Choices", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.IncludeSeasonPasses = true; f.Vm.Associate.IncludeShows = true;
        f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8); ScrollToName(f.Window, "Include in Passdown"); }),
    ("P42A-ChoicesNoShows", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.IncludeSeasonPasses = true; f.Vm.Associate.IncludeShows = true;
        f.Vm.Associate.ClearShowsCommand.Execute(null); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8); ScrollToName(f.Window, "Include in Passdown"); }),
    ("P42A-ChoicesPassesOff", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.IncludeSeasonPasses = false; f.Vm.Associate.IncludeShows = true;
        f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8); ScrollToName(f.Window, "Include in Passdown"); }),
    // Phase 43D4: Settings → Placement Sync, its notice, the screens it opens, and Placement / Morning Message after received changes.
    ("P43D4-SetOff", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off)), f => SyncSection(f)),
    ("P43D4-SetOnAlone", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.LocalComplete))), f => SyncSection(f)),
    ("P43D4-SetBothOn", () => new Fixture(sync: SyncFixture.UpToDate, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.LocalComplete))), f => SyncSection(f)),
    ("P43D4-SetFolderChosen", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, pick: Phase43D4Fixtures.ShownFolder)), f => { f.Vm.Settings.PlacementSync!.ChooseFolderCommand.Execute(null); SyncSection(f); }),
    ("P43D4-SetRunning", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.Synchronizing))), f => SyncSection(f)),
    ("P43D4-SetWaiting", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ChangesWaiting))), f => SyncSection(f)),
    ("P43D4-SetUnavailable", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.DestinationUnavailable, last: PlacementSyncStatus.FolderUnavailable))), f => SyncSection(f)),
    ("P43D4-SetConfirm", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConfirmationRequired, last: PlacementSyncStatus.OtherFolder))), f => SyncSection(f)),
    ("P43D4-SetConflicts", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, conflicts: 2))), f => SyncSection(f)),
    ("P43D4-SetRecovery", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(new PlacementSyncOverview(PlacementSyncActivity.RecoveryRequired, false, Phase43D4Fixtures.ShownFolder))), f => SyncSection(f)),
    ("P43D4-SetInterrupted", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.Interrupted, last: PlacementSyncStatus.Interrupted))), f => SyncSection(f)),
    ("P43D4-SetUnreadable", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off with { IsSettingUnreadable = true })), f => SyncSection(f)),
    ("P43D4-ScreenCompare", () => { var lab = Phase43D4Fixtures.NewLab("Conflicts"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab, lab.Folder)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.IsEnabled = true; Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenPrivacy", () => { var lab = Phase43D4Fixtures.NewLab("NoConflicts"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab, lab.Folder)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.IsEnabled = true; Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenReview", () => { var lab = Phase43D4Fixtures.NewLab("Joined"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, 2), lab)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.ReviewConflictsCommand.Execute(null); Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenBackups", () => { var lab = Phase43D4Fixtures.NewLab("Backups"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.OpenBackupsCommand.Execute(null); Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenRestoreAsk", () => { var lab = Phase43D4Fixtures.NewLab("Backups"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab)); },
        f => { Go(f, AppSection.Settings); var s = f.Vm.Settings.PlacementSync!; s.OpenBackupsCommand.Execute(null); Phase43D4Fixtures.Opened(s); s.Screen!.ChooseBackupCommand.Execute(s.Screen.Backups[0]); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenUnfinished", () => { var lab = Phase43D4Fixtures.NewLab("InterruptedRestore"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(new PlacementSyncOverview(PlacementSyncActivity.RecoveryRequired, false, lab.Folder), lab)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.OpenBackupsCommand.Execute(null); Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-ScreenDamagedNote", () =>
        {
            var lab = Phase43D4Fixtures.NewLab("InterruptedRestore");
            File.WriteAllText(Path.Combine(lab.Here.Local, "placement-sync-state", "restore.json"), "{ damaged");
            return new Fixture(placementSync: Phase43D4Fixtures.Settings(new PlacementSyncOverview(PlacementSyncActivity.RecoveryRequired, false, lab.Folder), lab));
        },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.OpenBackupsCommand.Execute(null); Phase43D4Fixtures.Opened(f.Vm.Settings.PlacementSync); Phase43D4Fixtures.Pump(); }),
    ("P43D4-PlaceNotice", () => { var lab = Phase43D4Fixtures.NewLab("Joined"); return new Fixture(placement: lab.Here.Placement, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, 2), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); Phase43D4Fixtures.Pump(); }),
    ("P43D4-PlaceDayIncoming", () => { var lab = Phase43D4Fixtures.NewLab("Joined"); return new Fixture(placement: lab.Here.Placement, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.LocalComplete), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); Phase43D4Fixtures.Pump(); Phase43D4Fixtures.Arrive(f, Fixtures.Today, PlacementField.Close("sales"), "Synthetic Received Name"); }),
    ("P43D4-PlaceWeekIncoming", () => { var lab = Phase43D4Fixtures.NewLab("Joined"); return new Fixture(placement: lab.Here.Placement, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.LocalComplete), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Phase43D4Fixtures.Pump(); Phase43D4Fixtures.Arrive(f, Fixtures.Today.AddDays(1), PlacementField.Open("sales"), "Synthetic Received Name"); }),
    ("P43D4-PlaceCombined", () => { var lab = Phase43D4Fixtures.NewLab("PlacesJoined"); Phase43D4Fixtures.Combine(lab); return new Fixture(placement: lab.Here.Placement, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.LocalComplete), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); Phase43D4Fixtures.Pump(); ScrollToEnd(f.Window); }),
    ("P43D4-MessageIncoming", () => { var lab = Phase43D4Fixtures.NewLab("Joined"); return new Fixture(placement: lab.Here.Placement, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, 2), lab)); },
        f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(20);
            Phase43D4Fixtures.Arrive(f, Fixtures.Today, PlacementField.Close("sales"), "Synthetic Received Name"); Thread.Sleep(1500); Pump(20); }),
    // Phase 43D4A: turning off, failures, the Admissions One refusal, the Morning Message notice, a restore no backup can finish.
    ("P43D4A-SetTurningOff", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4AFixtures.TurningOff)), f => SyncSection(f)),
    ("P43D4A-SetDisabled", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4AFixtures.OffAgain)), f => SyncSection(f)),
    ("P43D4A-SetNotSaved", () => new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4AFixtures.OffUnsaved)), f => SyncSection(f)),
    ("P43D4A-WaitNotOpened", () => { var lab = Phase43D4Fixtures.NewLab("NoConflicts"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab, lab.Folder, failsAt: 1)); },
        f => { Go(f, AppSection.Settings); f.Vm.Settings.PlacementSync!.IsEnabled = true; for (var i = 0; i < 400 && f.Vm.Settings.PlacementSync.Message is null; i++) { Pump(1); Thread.Sleep(5); } SyncSection(f); }),
    ("P43D4A-WaitFailed", () => { var lab = Phase43D4Fixtures.NewLab("NoConflicts"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab, lab.Folder, failsAt: 2)); },
        f => { Go(f, AppSection.Settings); var s = f.Vm.Settings.PlacementSync!; s.IsEnabled = true; Phase43D4Fixtures.Opened(s); Phase43D4AFixtures.Run(s.Screen!.LoadCommand); }),
    ("P43D4A-WaitRecovered", () => { var lab = Phase43D4Fixtures.NewLab("NoConflicts"); return new Fixture(placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.Off, lab, lab.Folder, failsAt: 2)); },
        f => { Go(f, AppSection.Settings); var s = f.Vm.Settings.PlacementSync!; s.IsEnabled = true; Phase43D4Fixtures.Opened(s); Phase43D4AFixtures.Run(s.Screen!.LoadCommand); Phase43D4AFixtures.Run(s.Screen!.LoadCommand); }),
    ("P43D4A-OneRefusedDay", () => { var lab = Phase43D4AFixtures.Contradicted(); return new Fixture(placement: lab.Here.Placement, rosterStore: lab.Here.Roster, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, 1), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); Phase43D4Fixtures.Pump(); Phase43D4AFixtures.Contradict(); f.Vm.Placement!.DayEditor!.Rows.Single(r => r.LocationId == PlacementEligibility.AdmissionsOneId).Open = "Synthetic Patel"; Phase43D4Fixtures.Wait(f.Vm.Placement.FlushAsync()); Phase43D4Fixtures.Pump(); }),
    ("P43D4A-OneRefusedWeek", () => { var lab = Phase43D4AFixtures.Contradicted(); return new Fixture(placement: lab.Here.Placement, rosterStore: lab.Here.Roster, placementSync: Phase43D4Fixtures.Settings(Phase43D4Fixtures.On(PlacementSyncActivity.ConflictsNeedReview, 1), lab)); },
        f => { Go(f, AppSection.Placement); Thread.Sleep(800); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Phase43D4Fixtures.Pump(); Phase43D4AFixtures.Contradict(); f.Vm.Placement.WeekDays.Single(d => d.Date == Fixtures.Today).Rows.Single(r => r.LocationId == PlacementEligibility.AdmissionsOneId).Open = "Synthetic Patel"; Phase43D4Fixtures.Wait(f.Vm.Placement.FlushAsync()); Phase43D4Fixtures.Pump(); }),
    ("P43D4A-MessageRelevant", () => Phase43D4AFixtures.Message(Phase43D4AFixtures.OnToday), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(20); }),
    ("P43D4A-MessageUnrelated", () => Phase43D4AFixtures.Message(Phase43D4AFixtures.LongAgo), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(20); }),
    ("P43D4A-MessageRosterOnly", () => Phase43D4AFixtures.Message(Phase43D4AFixtures.RosterOnly), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(20); }),
    ("P43D4A-RecoverNoBackup", () => Phase43D4AFixtures.Unfinishable("NoBackupReady"), f => Phase43D4AFixtures.OpenBackups(f)),
    ("P43D4A-RecoverDamaged", () => Phase43D4AFixtures.Unfinishable("NoBackupDamaged"), f => Phase43D4AFixtures.Run(Phase43D4AFixtures.OpenBackups(f).CheckCurrentCommand)),
    ("P43D4A-RecoverMixed", () => Phase43D4AFixtures.Unfinishable("NoBackupMixed"), f => Phase43D4AFixtures.Run(Phase43D4AFixtures.OpenBackups(f).CheckCurrentCommand)),
    ("P43D4A-RecoverReady", () => Phase43D4AFixtures.Unfinishable("NoBackupReady"), f => Phase43D4AFixtures.Run(Phase43D4AFixtures.OpenBackups(f).CheckCurrentCommand)),
    ("P43D4A-RecoverDone", () => Phase43D4AFixtures.Unfinishable("NoBackupReady"), f => { var s = Phase43D4AFixtures.OpenBackups(f); Phase43D4AFixtures.Run(s.CheckCurrentCommand); Phase43D4AFixtures.Run(s.KeepCurrentCommand); }),
    ("P42A-ShowsPageNone", () => new Fixture(), f => { ShowsTab(f); f.Vm.Associate.IncludeShows = true; f.Vm.Associate.ClearShowsCommand.Execute(null); Pump(10); }),
    ("P42A-ShowsPageSome", () => new Fixture(), f => { ShowsTab(f); f.Vm.Associate.IncludeShows = true; Pump(10); }),
    ("P42A-DashboardMath", () => new Fixture(), f => { Go(f, AppSection.Dashboard); Thread.Sleep(1500); Pump(20); }),
    // Phase 43D1: the saved value changed after the Day view read it; the message and its two choices.
    ("P43D1-SaveConflict", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        var placement = f.Vm.Placement!; var row = placement.DayEditor!.Rows.First(r => r.LocationId == "guest-services");
        Phase40Fixtures.LastStore!.ChangeElsewhere(placement.Date, "guest-services", "Synthetic Elsewhere"); row.Open = "Synthetic Evans";
        placement.FlushAsync(); Thread.Sleep(300); Pump(20); }),
    ("P42A-PlacementError", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(10);
        f.Vm.Placement!.CopyImageCommand.Execute(null); Thread.Sleep(600); Pump(20); }),
    ("P42A-MorningMessageError", () => new Fixture(placement: Phase40Fixtures.Store()), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(2500); Pump(20);
        f.Vm.Associate.MorningMessage.CopyPictureCommand.Execute(null); Thread.Sleep(600); Pump(20); }),
    ("P42A-WeekConflict", () => new Fixture(placement: Phase40Fixtures.Store(conflict: true)), f => { Go(f, AppSection.Placement); Thread.Sleep(800); Pump(20); f.Vm.Placement!.ShowWeekCommand.Execute(null); Thread.Sleep(600); Pump(20); }),
    ("P35D-Date-OtherDay", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.PreviousDayCommand.Execute(null); Pump(12); }),
    ("P35D-Date-OtherDayCollapsed", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); Collapse(f); f.Vm.Associate.NextDayCommand.Execute(null); Pump(12); }),
    ("Associate-Notes", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowNotesSectionCommand.Execute(null); Pump(8); }),
    // Phase 33: the live PDF preview (real QuestPDF bytes rendered by PDFium) beside the editor.
    ("Preview-Hidden", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { IsPreviewVisible = false }), f => { Go(f, AppSection.AssociatePassdown); Pump(8); }),
    ("Preview-Modern", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.SelectTemplateCommand.Execute(AssociatePassdownTemplate.Modern); Pump(12); }),
    ("Preview-Compact", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.SelectTemplateCommand.Execute(AssociatePassdownTemplate.Compact); Pump(12); }),
    ("Preview-FitPage", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.Preview.FitPageCommand.Execute(null); Pump(12); }),
    ("Preview-Zoomed", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.Preview.ZoomInCommand.Execute(null); f.Vm.Associate.Preview.ZoomInCommand.Execute(null); Pump(12); }),
    ("Preview-LongNotesMultiPage", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowNotesSectionCommand.Execute(null); Pump(6);
        f.Vm.Associate.OperationalNotesText = string.Join(Environment.NewLine, Enumerable.Range(1, 60).Select(i => $"Synthetic operational note {i}: a deliberately long line so the passdown continues onto another page rather than truncating anything."));
        Pump(12); f.Vm.Associate.Preview.NextPageCommand.Execute(null); Pump(12);
    }),
    ("Preview-WideLayout", () => new Fixture(preview: PdfPreviewLayoutPreferences.BuiltIn with { PreviewPaneWidth = 760 }), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(12); }),
    ("Preview-NarrowPreviewFirst", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.Preview.ShowPreviewCommand.Execute(null); Pump(12); }),
    // A date change held mid-load: the previous date's page is gone at once; the pane says it is loading.
    ("Preview-SwitchingDates", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); Pump(6);
        f.AssociateService.LoadGate = new TaskCompletionSource<bool>();
        f.Vm.Associate.NextDayCommand.Execute(null); Pump(8);
    }),
    ("Associate-SaveFailed", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(8);
        f.AssociateService.SaveException = new IOException("synthetic disk write failure");
        f.Vm.Associate.ProjectedAttendanceText = "39,000"; Pump(4);
        Pump(6); f.Vm.Associate.PendingAutosave.Wait(2000); Pump(8);
    }),
    ("Associate-PriceHistory", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.PriceHistory!.OpenAsync(Fixtures.GoldPassKey).Wait(2000); Pump(10);
    }),
    ("Popup-DatePicker", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); OpenFlyout(f.Window, "Operating date"); }),
    // Phase 35B: Copy for Teams, Print, Save PDF, PDF style, preview, Check Online and Price History share one Actions menu.
    ("Popup-Actions", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); OpenFlyout(f.Window, "Passdown actions"); }),
    ("Popup-Math", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(6); OpenFlyout(f.Window, "Insert math symbol or equation"); }),
    ("Notes", () => new Fixture(), f =>
    {
        Go(f, AppSection.OperationalNotes);
        f.Vm.Notes.SetFilterCommand.Execute(OperationalNoteLifecycleFilter.All); Pump(6);
        if (f.Vm.Notes.Notes.Count > 0) { f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); }
    }),
    ("Notes-Empty", () => new Fixture(emptyNotes: true), f => Go(f, AppSection.OperationalNotes)),
    ("History", () => new Fixture(), f =>
    {
        Go(f, AppSection.History);
        if (f.Vm.History.HistoryItems.Count > 0) { f.Vm.History.SelectedItem = f.Vm.History.HistoryItems[0]; Pump(10); }
    }),
    // RC.19 Stage 6: History's other lists, over the synthetic records of HoursHistoryFixtures.
    ("S6-Hours", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.ChangedHours); Pump(8); }),
    ("S6-Perks", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.PassPerks); Pump(8); }),
    ("S6-PerkMonths", () => new Fixture(officialHistory: WithPerkMonths()), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.PassPerks); Pump(8); }),
    ("S6-KnownHours", () => new Fixture(officialHistory: WithKnown()), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.ChangedHours); Pump(8); f.Vm.History.Official.SearchText = "Dec 24"; Pump(8); f.Vm.History.Official.SearchText = ""; Pump(8); }),
    ("S6-KnownPerks", () => new Fixture(officialHistory: WithKnown()), f => { Go(f, AppSection.History); var o = f.Vm.History.Official!; o.ShowCommand.Execute(HistorySection.PassPerks); Pump(8); o.SelectedRow = o.Rows[^1]; Pump(4); o.ToggleMonthCommand.Execute(o.ListItems.First(r => r.IsHeading && r.TitleText.StartsWith("November"))); Pump(8); }),
    ("S6-KnownDeal", () => new Fixture(officialHistory: WithKnown()), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.Deals); Pump(8); f.Vm.History.Official.SearchText = "renew"; Pump(8); }),
    ("S6-Deals", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.Deals); Pump(8); }),
    ("S6-NoMatch", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.Official!.ShowCommand.Execute(HistorySection.Deals); Pump(8); f.Vm.History.Official.SearchText = "Jul 2026"; Pump(8); }),
    ("S6-Day", () => new Fixture(), f =>
    {
        Go(f, AppSection.History); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems[0]; Pump(10);
        f.Window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HistoryDetailScroll").ScrollToEnd(); Pump(6);
    }),
    ("History-Empty", () => new Fixture(emptyHistory: true), f => Go(f, AppSection.History)),
    // Phase 35F: Operational Notes list-detail, editor dialog, resolved, search and empty search.
    ("P35F-Notes", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); if (f.Vm.Notes.Notes.Count > 0) { f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); } }),
    ("P35F-Notes-Collapsed", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); Collapse(f); if (f.Vm.Notes.Notes.Count > 0) { f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); } }),
    ("P35F-Notes-Editor", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.NewNoteCommand.Execute(null); Pump(8); }),
    ("P35F-Notes-Edit", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); f.Vm.Notes.EditCommand.Execute(null); Pump(8); }),
    ("P35F-Notes-Resolve", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); f.Vm.Notes.RequestResolveCommand.Execute(null); Pump(6); }),
    ("P35F-Notes-Resolved", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SetFilterCommand.Execute(OperationalNoteLifecycleFilter.Resolved); Pump(6); if (f.Vm.Notes.Notes.Count > 0) { f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes[0]; Pump(6); } }),
    ("P35F-Notes-Upcoming", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SetFilterCommand.Execute(OperationalNoteLifecycleFilter.Upcoming); Pump(6); f.Vm.Notes.SelectedNote = f.Vm.Notes.Notes.LastOrDefault(); Pump(6); }),
    ("P35F-Notes-Search", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SearchText = "scanner"; Pump(6); }),
    // Phase 35F: Passdown History list-detail, a record without its PDF, search, record type and empty search.
    ("P35F-History", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems[0]; Pump(10); }),
    ("P35F-History-Collapsed", () => new Fixture(), f => { Go(f, AppSection.History); Collapse(f); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems[0]; Pump(10); }),
    ("P35F-History-Scrolled", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems[0]; Pump(10); ScrollBy(f.Window, 600); }),
    ("P35F-History-NoPdf", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems.First(i => !i.HasFrozenPdf); Pump(10); }),
    ("P35F-History-Manual", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SetOriginFilterCommand.Execute(Carowinds.Passdown.Application.Finalization.FinalizationOrigin.Manual); Pump(6); f.Vm.History.SelectedItem = f.Vm.History.HistoryItems.FirstOrDefault(); Pump(10); }),
    ("P35F-History-Search", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SearchText = "pdf unavailable"; Pump(6); }),
    ("P35F-History-SearchEmpty", () => new Fixture(), f => { Go(f, AppSection.History); f.Vm.History.SearchText = "no such date"; Pump(6); }),
    // Finalized versions of other computers: History with each case, and the count in Settings.
    ("FH-List", () => new Fixture(versions: Fixtures.Versions()), f => Go(f, AppSection.History)),
    ("FH-Record", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 1, 0)),
    ("FH-ToReview", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 1, 1)),
    ("FH-ToReview-Text", () => new Fixture(versions: Fixtures.Versions()), f => { Version(f, 1, 1); ScrollBy(f.Window, 600); }),
    ("FH-MissingPdf", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 1, 2)),
    ("FH-SameContent", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 2, 1)),
    ("FH-UnverifiedPdf", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 3, 1)),
    ("FH-Reviewed-PdfLater", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 5, 1)),
    ("FH-Marked", () => new Fixture(versions: Fixtures.Versions()), f => { Version(f, 3, 1); f.Vm.History.ToggleReviewedCommand.Execute(null); Pump(10); }),
    ("FH-Waiting", () => new Fixture(versions: Fixtures.Versions()), f => Version(f, 10, 0)),
    ("FH-NumberTaken", () => new Fixture(versions: Fixtures.VersionsWithTakenNumber()), f => Version(f, 10, 0)),
    ("FH-NumberTaken-Record", () => new Fixture(versions: Fixtures.VersionsWithTakenNumber()), f => Version(f, 4, 1)),
    ("FH-OnlyToReview", () => new Fixture(versions: Fixtures.Versions()), f => { Go(f, AppSection.History); f.Vm.History.ToggleOnlyToReviewCommand.Execute(null); Pump(10); }),
    ("FH-NothingToReview", () => new Fixture(versions: Fixtures.Versions(reviewed: true)), f => { Go(f, AppSection.History); f.Vm.History.ShowOtherVersionsCommand.Execute(null); Pump(10); }),
    ("FH-CountUnknown", () => new Fixture(versions: Failing()), f => Go(f, AppSection.History)),
    ("FH-Settings", () => new Fixture(sync: SyncFixture.UpToDate, versions: Fixtures.Versions()), f => { Go(f, AppSection.Settings); ShowNamed(f.Window, "FinalizedReviewRow"); }),
    ("FH-Settings-Zero", () => new Fixture(sync: SyncFixture.UpToDate, versions: Fixtures.Versions(reviewed: true)), f => { Go(f, AppSection.Settings); ShowNamed(f.Window, "FinalizedReviewRow"); }),
    ("FH-Settings-Unknown", () => new Fixture(sync: SyncFixture.UpToDate, versions: Failing()), f => { Go(f, AppSection.Settings); ShowNamed(f.Window, "FinalizedReviewRow"); }),
    // The finalized files in the sync folder (Stage 3A): the row in Settings and the quiet line in History.
    ("FC-Settings-Fine", () => Folder(Fixtures.FolderFine()), FolderRow),
    ("FC-Settings-Missing", () => Folder(Fixtures.FolderMissing()), FolderRow),
    ("FC-Settings-Mismatch", () => Folder(Fixtures.FolderMismatch()), FolderRow),
    ("FC-Settings-Unavailable", () => Folder(Fixtures.FolderUnavailable()), FolderRow),
    ("SI-Settings-Missing", () => new(sync: SyncFixture.PausedMissing), PausedRow),
    ("SI-Settings-Unknown", () => new(sync: SyncFixture.PausedUnknown), PausedRow),
    ("SI-Settings-Other", () => new(sync: SyncFixture.PausedOther), PausedRow),
    ("FC-Settings-FolderGone", () => Folder(Fixtures.FolderMissing() with { State = HistoryFolderCheckState.FolderUnavailable }), FolderRow),
    ("FC-Settings-Waiting", () => Folder(Fixtures.FolderWaiting()), FolderRow),
    ("FC-Settings-Partial", () => Folder(Fixtures.FolderPartial()), FolderRow),
    ("FC-Settings-NotHere", () => Folder(Fixtures.FolderFine() with { DatesNotHereCount = 4 }), FolderRow),
    ("FC-Settings-MostMissing", () => Folder(Fixtures.FolderMostMissing()), FolderRow),
    ("FC-Settings-Anew", () => Folder(Fixtures.FolderFine() with { SetUpAnewAtUtc = Fixtures.Now.AddDays(-3) }), FolderRow),
    ("FC-Settings-Cleared", () => Folder(Fixtures.FolderMismatch(), next: Fixtures.FolderFine()), f => { FolderRow(f); f.Vm.Settings.CheckFolderAgainCommand.Execute(null); Pump(10); }),
    ("FC-Settings-ShowAll", () => Folder(Fixtures.FolderMostMissing()), f => { f.Vm.Settings.ToggleAllFolderDatesCommand.Execute(null); FolderRow(f); }),
    // Stage 3B: "Send Again" as a page to confirm, as a result, and with kept files.
    ("FR-Settings-Offer", () => Folder(Fixtures.FolderMismatch(), repair: Fixtures.Repair()), FolderRow),
    ("FR-Settings-Preview", () => Folder(Fixtures.FolderMismatch(), repair: Fixtures.Repair()), f => { FolderRow(f); f.Vm.Settings.SendAllAgainCommand.Execute(null); Pump(12); }),
    ("FR-Settings-Result", () => Folder(Fixtures.FolderMismatch(), next: Fixtures.FolderPartlyRepaired(), repair: Fixtures.Repair()), f => { FolderRow(f); f.Vm.Settings.SendAllAgainCommand.Execute(null); Pump(6); f.Vm.Settings.ConfirmSendAgainCommand.Execute(null); Pump(12); }),
    ("FR-Settings-Kept", () => Folder(Fixtures.FolderFine(), repair: Fixtures.Repair()), f => { Go(f, AppSection.Settings); ShowNamed(f.Window, "KeptFilesRow"); }),
    ("FC-Settings-NeverSeen", () => Folder(Fixtures.FolderNeverSeen()), FolderRow),
    ("FC-Settings-Many", () => Folder(Fixtures.FolderManyDates()), FolderRow),
    ("FC-Settings-Many-Page1", () => Folder(Fixtures.FolderManyDates()), f => FolderPage(f, 0)),
    ("FC-Settings-Many-Page2", () => Folder(Fixtures.FolderManyDates()), f => FolderPage(f, 1)),
    ("FC-Settings-Many-Page3", () => Folder(Fixtures.FolderManyDates()), f => FolderPage(f, 2)),
    ("FC-Settings-Many-FolderGone", () => Folder(Fixtures.FolderManyDates() with { State = HistoryFolderCheckState.FolderUnavailable }), f => FolderPage(f, 1)),
    ("FC-Settings-OtherWindow", () => Folder(Fixtures.FolderMissing() with { IsRunning = true, IsCheckedElsewhere = true }), FolderRow),
    ("FC-History", () => Folder(Fixtures.FolderMismatch()), f => Version(f, 1, 0)),
    ("FC-History-Fine", () => Folder(Fixtures.FolderFine()), f => Version(f, 1, 0)),
    ("P35F-History-Empty", () => new Fixture(emptyHistory: true), f => Go(f, AppSection.History)),
    // Phase 35F: Settings section list — each entry scrolls the page to its group.
    // Phase 40D: Settings → Admissions Roster (synthetic names).
    ("P40D-Roster", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); Pump(6); ClickNamed(f.Window, "Go to Admissions Roster settings"); }),
    ("P40D-RosterEmpty", () => new Fixture(sync: SyncFixture.UpToDate, roster: Carowinds.Passdown.Application.Placement.AdmissionsRoster.Empty), f => { Go(f, AppSection.Settings); Pump(6); ClickNamed(f.Window, "Go to Admissions Roster settings"); }),
    ("P40D-RosterInactive", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); Pump(6);
        f.Vm.Settings.AdmissionsRoster.ShowInactive = true; Pump(6); ClickNamed(f.Window, "Go to Admissions Roster settings"); }),
    ("P40D-RosterBulk", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); Pump(6);
        var r = f.Vm.Settings.AdmissionsRoster; r.OpenBulkCommand.Execute(null);
        r.BulkText = "Synthetic Morgan\nSynthetic Rivera\nSynthetic Ellis\nSynthetic Morgan\nSynthetic Kim.\nSynthetic A/Synthetic B\nSynthetic Quinn";
        r.PreviewBulkCommand.Execute(null); Pump(6); ClickNamed(f.Window, "Go to Admissions Roster settings"); }),
    ("P40D-RosterDuplicate", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); Pump(6);
        var r = f.Vm.Settings.AdmissionsRoster; r.NewName = "synthetic rivera"; r.AddCommand.Execute(null); Pump(6); ClickNamed(f.Window, "Go to Admissions Roster settings"); }),
    ("P35F-Settings", () => new Fixture(sync: SyncFixture.UpToDate), f => Go(f, AppSection.Settings)),
    ("P35F-Settings-Collapsed", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); Collapse(f); }),
    ("P35F-Settings-Defaults", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Passdown Defaults settings"); }),
    ("P35F-Settings-Refresh", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Data Refresh information"); }),
    ("P35F-Settings-Sync", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Personal Sync settings"); }),
    ("P35F-Settings-SyncError", () => new Fixture(sync: SyncFixture.Error), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Personal Sync settings"); }),
    ("P35F-Settings-Diagnostics", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Diagnostics"); }),
    // Phase 35G: Settings → Personal Sync with a very long folder path.
    ("G35-Settings-LongPath", () => new Fixture(sync: SyncFixture.LongPath), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to Personal Sync settings"); }),
    ("P35F-Settings-About", () => new Fixture(sync: SyncFixture.UpToDate), f => { Go(f, AppSection.Settings); ClickNamed(f.Window, "Go to About this build"); }),
    ("P35F-Notes-SearchEmpty", () => new Fixture(), f => { Go(f, AppSection.OperationalNotes); f.Vm.Notes.SearchText = "no such note"; Pump(6); }),
    ("Settings-Off", () => new Fixture(), f => Go(f, AppSection.Settings)),
    ("Settings-Syncing", () => new Fixture(sync: SyncFixture.UpToDate), f => Go(f, AppSection.Settings)),
    ("SyncConflict-Detail", () => new Fixture(sync: SyncFixture.Conflict), f =>
    {
        Go(f, AppSection.Settings); f.Vm.Settings.ReviewConflictsCommand.Execute(null); Pump(8);
        f.Vm.Settings.OpenConflictCommand.Execute(f.Vm.Settings.Conflicts[0]); Pump(8); f.Window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "ConflictChoiceText")?.BringIntoView(); Pump(8);
    }),
    ("SyncConflict-NoteRefused", () => new Fixture(), f =>
    {
        Go(f, AppSection.OperationalNotes); f.NotesService.UpdateException = f.NotesService.CreateException = new Carowinds.Passdown.Application.PersonalSync.UndecidedConflictException();
        f.Vm.Notes.NewNoteCommand.Execute(null); f.Vm.Notes.EditorTitle = "Synthetic: gate 2 scanner"; Pump(6); f.Vm.Notes.SaveCommand.Execute(null); Pump(8);
    }),
    ("SyncConflict-NoteCloseHeld", () => new Fixture(), f =>
    {
        Go(f, AppSection.OperationalNotes); f.NotesService.UpdateException = f.NotesService.CreateException = new Carowinds.Passdown.Application.PersonalSync.UndecidedConflictException();
        f.Vm.Notes.NewNoteCommand.Execute(null); f.Vm.Notes.EditorTitle = "Synthetic: gate 2 scanner"; Pump(6); f.Vm.Notes.SaveCommand.Execute(null); Pump(4); Call(f.Vm, "HoldCloseForUnsavedText"); Pump(8);
    }),
    ("SyncConflict-PassdownRefused", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.AssociateService.SaveException = new Carowinds.Passdown.Application.PersonalSync.UndecidedConflictException();
        f.Vm.Associate.ProjectedAttendanceText = "41,000"; ((Task)Call(f.Vm.Associate, "FlushPendingAutosaveAsync")!).Wait(3000); Pump(8);
    }),
    ("SyncConflict-PassdownCloseHeld", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.AssociateService.SaveException = new Carowinds.Passdown.Application.PersonalSync.UndecidedConflictException();
        f.Vm.Associate.ProjectedAttendanceText = "41,000"; ((Task)Call(f.Vm.Associate, "FlushPendingAutosaveAsync")!).Wait(3000); Pump(4); Call(f.Vm, "HoldCloseForUnsavedText"); Pump(8);
    }),
    ("Settings-Conflict", () => new Fixture(sync: SyncFixture.Conflict), f => { Go(f, AppSection.Settings); f.Vm.Settings.ReviewConflictsCommand.Execute(null); Pump(8); }),
    ("Settings-Error", () => new Fixture(sync: SyncFixture.Error), f =>
    {
        Go(f, AppSection.Settings);
        f.Vm.Settings.Diagnostics.ExportDiagnosticsCommand.ExecuteAsync(null).Wait(2000); Pump(6);
        ScrollToEnd(f.Window);
    }),
    // Phase 23C: the Appearance selector itself, and live theme switches with screens and popups already open.
    // Each LiveSwitch-* capture is taken AFTER flipping to the opposite theme of its file-name mode.
    ("Appearance-Settings", () => new Fixture(), f => Go(f, AppSection.Settings)),
    ("LiveSwitch-Settings", () => new Fixture(), f => { Go(f, AppSection.Settings); CheckAppearance(f.Window, Opposite()); }),
    ("Appearance-SaveFailed", () => new Fixture(), f =>
    {
        Go(f, AppSection.Settings);
        appearanceStore.SaveException = new IOException("synthetic read-only profile");
        CheckAppearance(f.Window, Opposite()); Pump(6);
    }),
    ("LiveSwitch-Dashboard", () => new Fixture(dashboardShows: Phase23BDashboardShowsFixtures.Scheduled(Phase23BDashboardShowsFixtures.Busy)), f =>
    {
        Go(f, AppSection.Dashboard); ExpandFirstShowTimes(f.Window); ScrollToName(f.Window, "Today's shows"); Flip();
    }),
    ("LiveSwitch-Calendar", () => new Fixture(), f => { Go(f, AppSection.OperationsCalendar); Select(f, Fixtures.Busy); f.Vm.Calendar.IsShowScheduleExpanded = true; Pump(6); Flip(); }),
    ("LiveSwitch-Products", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8); Flip(); }),
    ("LiveSwitch-PriceHistory", () => new Fixture(), f =>
    {
        Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowProductsSectionCommand.Execute(null); Pump(8);
        f.Vm.PriceHistory!.OpenAsync(Fixtures.GoldPassKey).Wait(2000); Pump(10); Flip();
    }),
    ("LiveSwitch-DatePicker", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); OpenFlyout(f.Window, "Operating date"); Flip(); }),
    ("LiveSwitch-Actions", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); OpenFlyout(f.Window, "Passdown actions"); Flip(); }),
    ("LiveSwitch-Math", () => new Fixture(), f => { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowOverviewSectionCommand.Execute(null); Pump(6); OpenFlyout(f.Window, "Insert math symbol or equation"); Flip(); }),
    ("LiveSwitch-SystemOs", () => new Fixture(), f =>
    {
        // System mode following a simulated OS switch while Settings is open (forced modes: no change expected).
        Go(f, AppSection.Settings);
        simulatedOs.Switch(simulatedOs.Current == EffectiveAppearance.Dark ? EffectiveAppearance.Light : EffectiveAppearance.Dark); Pump(8);
    }),
};

// Phase 23C helpers: the forced option opposite to what is shown now, applied through the controller
// (Flip) or by checking that radio button in Settings, exactly as a user would (CheckAppearance).
string Opposite() => appearance.EffectiveAppearance == EffectiveAppearance.Dark ? "Light" : "Dark";

void Flip()
{
    _ = appearance.SetPreferenceAsync(appearance.EffectiveAppearance == EffectiveAppearance.Dark ? AppearancePreference.Light : AppearancePreference.Dark);
    Pump(10);
}

static void CheckAppearance(Window window, string option)
{
    var radio = window.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(r => AutomationProperties.GetName(r) == option);
    if (radio is not null)
    {
        radio.IsChecked = true;
        Pump(10);
    }
}

// Phase 36B: refuse a run that would keep too many windows' worth of memory in one process (CaptureBudget.cs).
if (!CaptureBudget.TryLoad(out var budget, out var budgetError))
{
    Console.Error.WriteLine(budgetError);
    return 2;
}

// Phase 43D3: screens the app doesn't show yet, so not a Fixture over the main window.
if (filter is not null && filter.StartsWith("P43D3", StringComparison.OrdinalIgnoreCase))
{
    return Phase43D3Fixtures.Run(filter, sizes, budget, Shot);
}

var plannedCaptures = sizes.Length * appearanceModes.Length
    * scenarios.Count(s => filter is null || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
if (plannedCaptures > budget.MaxCaptures)
{
    Console.Error.WriteLine(budget.TooManyCapturesMessage(plannedCaptures));
    return 2;
}

foreach (var (w, h) in sizes)
{
    foreach (var (theme, preference, os) in appearanceModes)
    {
        foreach (var (name, create, arrange) in scenarios)
        {
            if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Phase 36B: stop before the next window if the process is already past the working-set ceiling.
            if (budget.IsWorkingSetExceeded(out var workingSetMegabytes))
            {
                WriteReport();
                Console.Error.WriteLine(budget.WorkingSetExceededMessage(workingSetMegabytes, report.Count, plannedCaptures));
                return 3;
            }

            // Reset before every scenario: LiveSwitch-* scenarios change the appearance mid-arrange.
            appearanceStore.SaveException = null;
            // A new source per capture: each controller subscribes to it, so a shared one keeps every closed window alive.
            simulatedOs = new FakeSystemAppearanceSource();
            simulatedOs.Switch(os);
            // Phase 35G: a fresh controller per scenario. Each Settings view model subscribes to the controller for
            // the app's lifetime (one window in the real app), so one shared controller kept every closed scenario
            // window reachable — ~12 MB each, ~18 GB over a full four-size run.
            appearance = new AppearanceThemeController(appearanceStore, simulatedOs, new ApplicationThemeVariantTarget());
            appearance.Initialize();
            Fixture.Appearance = appearance;
            _ = appearance.SetPreferenceAsync(preference);
            Pump(2);

            var fixture = create();
            fixture.Window.Width = w;
            fixture.Window.Height = h;
            fixture.Window.Show();
            Pump(10);
            arrange(fixture);
            Pump(6);
            var shot = $"{name}-{theme}-{w}x{h}";
            Shot(fixture.Window, shot);
            report.Add($"{shot}: {Geometry(fixture.Window)}");
            fixture.CalendarService.Gate?.TrySetResult(true);
            fixture.AssociateService.LoadGate?.TrySetResult(true);
            fixture.Window.Close();
            Pump(2);
        }
    }
}

WriteReport();
Console.WriteLine(string.Join(Environment.NewLine, report));
return 0;

void WriteReport() => File.WriteAllLines(Path.Combine(outDir, $"{label}-geometry.txt"), report);

void Shot(Window window, string name)
{
    using var frame = window.CaptureRenderedFrame();
    // Phase 36B: the non-obsolete overload (CS0618); PNG with the default options, the same encoder as before.
    frame?.Save(Path.Combine(outDir, $"{label}-{name}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
}

static FakeOfficialHistoryLookup WithKnown() => new()
{
    Changes = new(Carowinds.Passdown.Application.HoursHistory.KnownParkHoursChanges.All.Reverse().ToList(), FakeOfficialHistoryLookup.Since, false),
    Deals = new(Carowinds.Passdown.Application.HoursHistory.KnownOffers.Deals, null),
    Perks = new(Carowinds.Passdown.Application.HoursHistory.KnownOffers.Perks, null),
};

static FakeOfficialHistoryLookup WithPerkMonths()
{
    var lookup = FakeOfficialHistoryLookup.WithRecords();
    lookup.Perks = FakeOfficialHistoryLookup.PerksOfTwoMonths;
    return lookup;
}

static void Collapse(Fixture f)
{
    if (f.Vm.ToggleNavigationCommand.CanExecute(null) && !f.Vm.IsNavigationCollapsed)
    {
        f.Vm.ToggleNavigationCommand.Execute(null);
    }

    Pump(8);
}

static void FocusNavigation(Window window, string automationName)
{
    var item = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == automationName);
    item?.Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(8);
}

// Phase 40D: types into the first visible name field for a location (Tag Open/Close) through the real control, then
// moves focus away — the commit boundary.
static AutoCompleteBox? NameField(Window window, string locationId, string shift) =>
    window.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault(b => b.IsEffectivelyVisible && Equals(b.Tag, shift)
        && b.DataContext is PlacementRowViewModel { LocationId: var id } && id == locationId);

static void TypeOnly(Window window, string locationId, string shift, string text)
{
    var box = NameField(window, locationId, shift);
    if (box is null)
    {
        return;
    }

    box.Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(4);
    (box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() as Control as TextBox ?? null)?.SetCurrentValue(TextBox.TextProperty, text);
    Pump(8);
}

static void TypeAndLeave(Window window, string locationId, string shift, string text)
{
    TypeOnly(window, locationId, shift, text);
    var other = window.GetVisualDescendants().OfType<AutoCompleteBox>().FirstOrDefault(b => b.IsEffectivelyVisible && b.DataContext is PlacementRowViewModel { LocationId: "training" });
    (other as Control ?? window).Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(8);
}

// Phase 40D: Week cells are text until focused — focus the first date's cell, type into its box, then Tab to another cell.
static void WeekTypeAndLeave(Window window, string locationId, string shift, string text)
{
    var slot = window.GetVisualDescendants().OfType<Carowinds.Passdown.Desktop.Controls.PlacementNameSlot>()
        .First(s => s.IsEffectivelyVisible && Equals(s.Tag, shift) && s.DataContext is PlacementRowViewModel row && row.LocationId == locationId);
    slot.Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(6);
    slot.GetVisualDescendants().OfType<TextBox>().First().SetCurrentValue(TextBox.TextProperty, text);
    Pump(6);
    window.GetVisualDescendants().OfType<Carowinds.Passdown.Desktop.Controls.PlacementNameSlot>()
        .First(s => s.IsEffectivelyVisible && s.DataContext is PlacementRowViewModel { LocationId: "south-gate" })
        .Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(6);
    window.Focus();
    Pump(8);
}

static void ClickNamed(Window window, string automationName)
{
    var button = window.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == automationName);
    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(8);
}

static void FocusNamed(Window window, string automationName)
{
    var control = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible && c.Focusable && AutomationProperties.GetName(c) == automationName);
    control?.Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(8);
}

// The steps of closing the app are internal to the application.
static object? Call(object target, string method) =>
    target.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.Invoke(target, null);

static FakeFinalizedVersionReviewService Failing() => new() { OverviewException = new InvalidOperationException("Synthetic") };

static void ShowNamed(Window window, string name)
{
    window.GetVisualDescendants().OfType<Control>().First(control => control.Name == name).BringIntoView(new Rect(0, -260, 10, 520)); Pump(12);
}

static Fixture Folder(HistoryFolderReport report, HistoryFolderReport? next = null, FakeHistoryFolderRepairService? repair = null) =>
    new(sync: SyncFixture.UpToDate, versions: Fixtures.Versions(), folderCheck: new FakeHistoryFolderCheckService(report) { Next = next }, folderRepair: repair);

static void FolderRow(Fixture f)
{
    Go(f, AppSection.Settings); ShowNamed(f.Window, "HistoryFolderRow");
}

static void PausedRow(Fixture f)
{
    Go(f, AppSection.Settings); ScrollToName(f.Window, "Sync Now");
}

static void FolderPage(Fixture f, int page)
{
    f.Vm.Settings.ToggleAllFolderDatesCommand.Execute(null);
    for (var i = 0; i < page; i++)
    {
        f.Vm.Settings.NextFolderDatesCommand.Execute(null);
    }

    FolderRow(f); ShowNamed(f.Window, "HistoryFolderPages");
}

static void Version(Fixture f, int daysBefore, int index)
{
    Go(f, AppSection.History);
    f.Vm.History.SelectedItem = f.Vm.History.HistoryItems.Single(item => item.PassdownDate == Fixtures.Today.AddDays(-daysBefore)); Pump(10);
    f.Vm.History.SelectedVersion = f.Vm.History.Versions[index]; Pump(10);
}

static void SyncSection(Fixture f)
{
    Go(f, AppSection.Settings);
    Pump(6);
    ScrollToName(f.Window, "Placement Sync");
}

static void Go(Fixture f, AppSection section)
{
    f.Vm.SelectedSection = section;
    Pump(10);
}

static void Insights(Fixture f, PlacementInsightsPage view)
{
    Go(f, AppSection.Placement); Thread.Sleep(600); Pump(10);
    f.Vm.Placement!.ShowInsightsCommand.Execute(null); Thread.Sleep(500); Pump(10);
    f.Vm.Placement.Insights.ShowCommand.Execute(view); Pump(20);
}

static void Select(Fixture f, DateOnly date)
{
    f.Vm.Calendar.SelectDateCommand.Execute(date);
    Pump(4);
    f.Vm.Calendar.PendingLoad.Wait(2000);
    Pump(10);
}

static void OpenFlyout(Window window, string automationName)
{
    var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == automationName);
    button?.Flyout?.ShowAt(button);
    Pump(12);
}

static void ScrollToName(Window window, string automationName)
{
    var target = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == automationName);
    target?.BringIntoView();
    Pump(8);
}

// Phase 23B: activates the first "+N more" performance-times toggle in Today's Shows (a no-op on layouts without one).
static void ExpandFirstShowTimes(Window window)
{
    var toggle = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
        .FirstOrDefault(t => t.IsEffectivelyVisible && (AutomationProperties.GetName(t) ?? string.Empty).StartsWith("Show all ", StringComparison.Ordinal));
    if (toggle is not null)
    {
        toggle.IsChecked = true;
        Pump(8);
    }
}

static void ScrollBy(Window window, double y)
{
    var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible).OrderByDescending(s => s.Extent.Height).FirstOrDefault();
    if (scroll is not null)
    {
        scroll.Offset = new Vector(0, Math.Min(y, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
        Pump(8);
    }
}

static void ScrollToEnd(Window window)
{
    var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible).OrderByDescending(s => s.Extent.Height).FirstOrDefault();
    if (scroll is not null)
    {
        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        Pump(8);
    }
}

// Clipping / overflow evidence that pixels alone can hide: horizontal overflow of the visible page and any
// visible button whose text is cut by its own bounds or by the window's right edge.
static string Geometry(Window window)
{
    var scrolls = window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible).ToList();
    var horizontal = scrolls.Where(s => s.Extent.Width > s.Viewport.Width + 1).Select(s => string.IsNullOrEmpty(s.Name) ? $"{s.Extent.Width - s.Viewport.Width:F0}" : $"{s.Name}:{s.Extent.Width - s.Viewport.Width:F0}").ToList();
    var vertical = scrolls.OrderByDescending(s => s.Extent.Height).FirstOrDefault() is { } main ? Math.Max(0, main.Extent.Height - main.Viewport.Height) : 0;
    var clipped = window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0)
        .Where(b => b.TranslatePoint(new Point(b.Bounds.Width, 0), window) is { } right && right.X > window.Bounds.Width + 0.5)
        .Select(b => AutomationProperties.GetName(b) ?? b.Content?.ToString() ?? "?").ToList();
    return $"pageScroll={vertical:F0} horizontalOverflow=[{string.Join(",", horizontal)}] buttonsPastRightEdge=[{string.Join(",", clipped)}]{ShowsGeometry(window)}";
}

// Phase 23B: measured Today's Shows layout — panel top/height (page coordinates, independent of scroll), where
// "Today at a Glance" starts, the space each row gives names/times/venues, and how many text/button rectangles
// inside the panel intersect (the reported defect: times running under the venue).
static string ShowsGeometry(Window window)
{
    var panel = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Today's shows");
    if (panel is null)
    {
        return string.Empty;
    }

    var glance = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Today at a Glance");
    var scroll = panel.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
    var offset = scroll?.Offset.Y ?? 0;
    double PageY(Visual v) => (v.TranslatePoint(new Point(0, 0), window)?.Y ?? 0) + offset;

    var rects = panel.GetVisualDescendants().OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && (c is TextBlock || c is Button || c is Avalonia.Controls.Primitives.ToggleButton))
        .Where(c => c is not TextBlock || c.GetVisualAncestors().OfType<Button>().FirstOrDefault() is null)
        .Select(c => (Control: c, Rect: new Rect(c.TranslatePoint(new Point(0, 0), window) ?? default, c.Bounds.Size)))
        .ToList();
    var overlaps = new List<string>();
    for (var i = 0; i < rects.Count; i++)
    {
        for (var j = i + 1; j < rects.Count; j++)
        {
            if (rects[i].Control.GetVisualAncestors().Contains(rects[j].Control) || rects[j].Control.GetVisualAncestors().Contains(rects[i].Control))
            {
                continue;
            }

            var hit = rects[i].Rect.Intersect(rects[j].Rect);
            if (hit.Width > 1 && hit.Height > 1)
            {
                overlaps.Add($"{Label(rects[i].Control)}|{Label(rects[j].Control)}");
            }
        }
    }

    var rowGrid = panel.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.ColumnDefinitions.Count == 3);
    var columns = rowGrid is null ? string.Empty : $" rowColumns=[{string.Join(",", rowGrid.ColumnDefinitions.Select(c => c.ActualWidth.ToString("F0")))}]";
    var widest = rects.Where(r => r.Control is TextBlock).Select(r => r.Rect.Right).DefaultIfEmpty(0).Max();
    var panelRight = panel.TranslatePoint(new Point(panel.Bounds.Width, 0), window)?.X ?? 0;
    var cells = panel.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("dashboardShowRow") && b.IsEffectivelyVisible).ToList();
    var cellInfo = cells.Count == 0 ? string.Empty : $" showCells={cells.Count} cellWidth={cells[0].Bounds.Width:F0} columns={cells.Select(c => Math.Round(c.TranslatePoint(new Point(0, 0), window)?.X ?? 0)).Distinct().Count()}";
    return $" | showsTop={PageY(panel):F0} showsHeight={panel.Bounds.Height:F0} glanceTop={(glance is null ? "-" : PageY(glance).ToString("F0"))} viewport={scroll?.Viewport.Height ?? 0:F0}"
        + $" panelContentWidth={panel.Bounds.Width - panel.Padding.Left - panel.Padding.Right:F0}{columns}{cellInfo} textPastPanel={(widest > panelRight + 0.5 ? "yes" : "no")}"
        + $" overlaps={overlaps.Count}{(overlaps.Count > 0 ? " [" + string.Join("; ", overlaps.Take(4)) + "]" : string.Empty)}";

    static string Label(Control c) => c switch
    {
        TextBlock t => $"\"{Shorten(t.Text)}\"",
        _ => AutomationProperties.GetName(c) ?? c.GetType().Name,
    };

    static string Shorten(string? text) => text is null ? "" : text.Length <= 24 ? text : text[..24] + "…";
}

static void Products(Fixture f)
{
    Go(f, AppSection.AssociatePassdown);
    f.Vm.Associate.ShowProductsSectionCommand.Execute(null);
    Pump(10);
}

static ProductRowViewModel FirstRow(Fixture f) =>
    f.Vm.Associate.ProductSections.SelectMany(s => s.Products).First(r => r.CanEditPrice);

// Phase 35C: activates an Edit control the way a click/Enter does (Click first — it anchors the popover — then the command).
static void OpenPriceEditor(Window window, string productName) => OpenPriceEditorByName(window, FindEdit(window, "Edit display price for " + productName)?.Name2());

static void OpenPriceEditorByName(Window window, string? automationName)
{
    var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == automationName);
    if (button is null)
    {
        return;
    }

    button.Focus(Avalonia.Input.NavigationMethod.Tab);
    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    button.Command?.Execute(button.CommandParameter);
    Pump(12);
}

static Button? FindEdit(Window window, string prefix) =>
    window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && (AutomationProperties.GetName(b) ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal));

static string? LowestVisibleEdit(Window window) =>
    window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && (AutomationProperties.GetName(b) ?? string.Empty).StartsWith("Edit display price for ", StringComparison.Ordinal))
        .Select(b => (Button: b, Y: b.TranslatePoint(new Point(0, b.Bounds.Height), window)?.Y ?? double.MaxValue))
        .Where(x => x.Y < window.Bounds.Height - 30)
        .OrderByDescending(x => x.Y).Select(x => AutomationProperties.GetName(x.Button)).FirstOrDefault();

static void FocusStartsWith(Window window, string prefix)
{
    FindEdit(window, prefix)?.Focus(Avalonia.Input.NavigationMethod.Tab);
    Pump(8);
}

// Phase 43B: opens the Morning Message with synthetic text and runs Copy Formatted into files (never a real clipboard).
void Message(Fixture f, Carowinds.Passdown.Application.MorningMessage.MorningMessageContent content, bool minimal = false, bool withPrices = true)
{
    Go(f, AppSection.AssociatePassdown);
    if (minimal || !withPrices)
    {
        foreach (var row in f.Vm.Associate.ProductSections.SelectMany(s => s.Products)) row.IncludeOnPdf = false;
        Pump(6);
    }

    f.Vm.Associate.OpenMorningMessageCommand.Execute(null); Thread.Sleep(1500); Pump(30);
    var message = f.Vm.Associate.MorningMessage;
    message.IncludeDapPlacementHeading = !minimal;
    message.DapNote = content.DapNote;
    message.BreakPlan = content.BreakPlan;
    message.Reminders = content.Reminders;
    message.OdNotes = content.OdNotes;
    Phase43BFixtures.FileWriter.Name = $"{label}-{filter}";
    message.CopyFormattedCommand.Execute(null); Thread.Sleep(1200); Pump(20);
}

static void ShowsTab(Fixture f) { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowShowsSectionCommand.Execute(null); Pump(10); }

static void NotesTab(Fixture f) { Go(f, AppSection.AssociatePassdown); f.Vm.Associate.ShowNotesSectionCommand.Execute(null); Pump(10); }

static void Pump(int n)
{
    for (var i = 0; i < n; i++)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
}

internal enum SyncFixture { Off, UpToDate, Conflict, Error, LongPath, PausedMissing, PausedUnknown, PausedOther }

/// <summary>One isolated app shell over fakes — no database, no network, no real profile.</summary>
/// <summary>Phase 35A: an Interface animations controller with an in-memory choice and a simulated OS setting.</summary>
internal static class ShellMotion
{
    public static InterfaceMotionController Create(InterfaceAnimationPreference choice, SystemReducedMotion os)
    {
        var controller = new InterfaceMotionController(new MemoryStore(choice), new FixedReader(os));
        controller.Initialize();
        return controller;
    }

    private sealed class MemoryStore(InterfaceAnimationPreference value) : IInterfaceAnimationPreferenceStore
    {
        private InterfaceAnimationPreference _value = value;

        public InterfaceAnimationPreference Load() => _value;

        public Task SaveAsync(InterfaceAnimationPreference preference, CancellationToken cancellationToken = default)
        {
            _value = preference;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedReader(SystemReducedMotion value) : ISystemReducedMotionReader
    {
        public SystemReducedMotion Read() => value;
    }
}

internal sealed class Fixture
{
    /// <summary>Phase 23C: the harness-wide appearance controller (in-memory store, simulated OS).</summary>
    public static AppearanceThemeController? Appearance { get; set; }

    public FakeOperationsCalendarService CalendarService { get; } = new();
    public FakeAssociatePassdownService AssociateService { get; } = new();

    public FakeOperationalNotesService NotesService { get; }
    public MainViewModel Vm { get; }
    public MainWindow Window { get; }

    public Fixture(FakeOfficialHistoryLookup? officialHistory = null, bool includedNote = false, bool emptyNotes = false, bool emptyHistory = false, SyncFixture sync = SyncFixture.Off, Carowinds.Passdown.Application.Shows.ShowScheduleView? dashboardShows = null, bool showPassPerks = true,
        PdfPreviewLayoutPreferences? preview = null, InterfaceMotionController? motion = null, DashboardVariant dashboardVariant = DashboardVariant.Typical,
        string? weatherState = null, bool weatherExpanded = false, string? calendarWeatherState = null,
        Carowinds.Passdown.Application.Placement.IPlacementStore? placement = null,
        Carowinds.Passdown.Application.Placement.AdmissionsRoster? roster = null,
        Func<DateOnly, Carowinds.Passdown.Application.Shows.ShowScheduleView>? associateShows = null,
        FakeFinalizedVersionReviewService? versions = null,
        Carowinds.Passdown.Application.HoursHistory.ParkHoursChange? previousDayClosure = null,
        FakeHistoryFolderCheckService? folderCheck = null,
        FakeHistoryFolderRepairService? folderRepair = null,
        string? messageFolder = null,
        PlacementSyncSettingsViewModel? placementSync = null,
        IAdmissionsRosterStore? rosterStore = null)
    {
        var clock = new FakeClock(Fixtures.Now);
        var rosterState = new Carowinds.Passdown.Desktop.Services.AdmissionsRosterState(rosterStore ?? new Phase40Fixtures.MemoryRosterStore(roster ?? Phase40Fixtures.Roster()));
        var passPerks = Phase32Fixtures.Service();
        var calendarDisplay = new CalendarDisplaySettingsViewModel(new Phase32Fixtures.MemoryCalendarStore(showPassPerks));
        calendarDisplay.PendingLoad.Wait(2000);
        var dashboard = new FakeOperationsDashboardService();
        BusyDayFixtures.ApplyBusyDay(dashboard);
        if (dashboardShows is not null) Phase23BDashboardShowsFixtures.Apply(dashboard, dashboardShows);
        Phase35EDashboardFixtures.Apply(dashboard, dashboardVariant);
        if (previousDayClosure is not null && dashboard.SnapshotFactory is { } typical)
        {
            dashboard.SnapshotFactory = date => typical(date) with { PreviousDayClosure = previousDayClosure };
        }

        BusyDayFixtures.ApplyBusyAssociate(AssociateService, partialFailure: true);
        if (associateShows is not null)
        {
            // Phase 41A: replace the open date's official show schedule (synthetic) for Print Shows scenarios.
            var busy = AssociateService.WorkspaceFactory!;
            AssociateService.WorkspaceFactory = date => busy(date) with { ShowSchedule = associateShows(date) };
        }
        Phase35DFixtures.SeedPersistentNotes(AssociateService);
        if (includedNote) Phase35DFixtures.IncludeFirstPersistentNote(AssociateService);
        Fixtures.ApplyCalendar(CalendarService);
        var notes = NotesService = new FakeOperationalNotesService { UtcNowFactory = () => Fixtures.Now };
        if (!emptyNotes) Fixtures.SeedNotes(notes);
        var history = new FakePassdownHistoryService();
        if (!emptyHistory) Fixtures.SeedHistory(history);
        var priceHistory = new FakeSeasonPriceHistoryService();
        Fixtures.SeedPriceHistory(priceHistory);

        var (settingsService, coordinator, conflicts) = Fixtures.Sync(sync);
        var diagnostics = new DiagnosticsExportViewModel(new FakeDiagnosticExportService(),
            new FakeDiagnosticExportFilePicker { ResultFactory = () => DiagnosticExportSaveResult.Failed("The folder could not be written to. Choose another location.") });
        var build = BuildIdentity.FromAssembly(typeof(App).Assembly, @"C:\Users\associate\Downloads\Carowinds-Operations-0.1.0-rc.6-win-x64\Carowinds.Passdown.Desktop.exe");

        // Phase 37C: the Weather card over a scripted monitor (synthetic snapshots, no NWS request). Null keeps the
        // RC.14 Dashboard without the card, so the Dashboard35E scenarios stay comparable with earlier captures.
        DashboardWeatherViewModel? weather = null;
        if (weatherState is not null)
        {
            var snapshot = weatherState switch
            {
                "Normal" => WeatherUiFixtures.Normal(),
                "Alerts" => WeatherUiFixtures.TwoAlerts(),
                "Stale" => WeatherUiFixtures.Stale(),
                "Unavailable" => WeatherUiFixtures.Unavailable(),
                "Evening" => WeatherUiFixtures.EveningForecast(),
                _ => null, // Loading
            };
            var weatherClock = new FakeClock(weatherState == "Evening" ? WeatherUiFixtures.Evening : WeatherUiFixtures.Morning);
            weather = new DashboardWeatherViewModel(new FakeWeatherMonitor { Current = snapshot }, weatherClock, new ImmediateUiDispatcher()) { IsExpanded = weatherExpanded };
        }

        Vm = new MainViewModel(
            new OperationsDashboardViewModel(dashboard, uiDispatcher: weather is null ? null : new ImmediateUiDispatcher(), weather: weather,
                placementStatus: placement is null ? null : new Carowinds.Passdown.Desktop.Services.PlacementDayStatusReader(placement, Phase40Fixtures.Rules(), new Carowinds.Passdown.Desktop.Services.PlacementHoursSource(CalendarService))),
            new OperationsCalendarViewModel(CalendarService, clock, passPerksService: passPerks, calendarDisplay: calendarDisplay,
                historyLookup: new FakeOfficialHistoryLookup
                {
                    DealsOnDate = FakeOfficialHistoryLookup.SampleDeals,
                    Respond = query => query.Contains("deal") ? FakeOfficialHistoryLookup.AllDeals(query) : query.Contains("early") ? FakeOfficialHistoryLookup.ClosedEarly(query) : FakeOfficialHistoryLookup.Empty(query),
                },
                // Phase 37D: the selected-date Weather group over a scripted monitor (synthetic, no NWS request). Null keeps
                // the RC.14 Calendar without the group, so the earlier Calendar scenarios stay comparable.
                uiDispatcher: calendarWeatherState is null ? null : new ImmediateUiDispatcher(),
                weatherMonitor: calendarWeatherState is null ? null : new FakeWeatherMonitor
                {
                    Current = calendarWeatherState switch
                    {
                        "Normal" => WeatherUiFixtures.Normal(),
                        "Alerts" => WeatherUiFixtures.TwoAlerts(),
                        "Stale" => WeatherUiFixtures.Stale(),
                        "Unavailable" => WeatherUiFixtures.Unavailable(),
                        _ => null, // Loading
                    },
                }),
            new AssociateViewModel(AssociateService, clock, autosaveDelay: (_, _) => Task.CompletedTask,
                externalLinkLauncher: new Phase31CFixtures.NoOpLinkLauncher(), dealsService: Phase31CFixtures.Deals(), importantDetailsService: Phase31CFixtures.Details(), passPerksService: passPerks,
                // Phase 33: the real QuestPDF export (the default) rendered by the real PDFium rasterizer, inline and
                // undebounced so a capture shows the finished preview. In-memory layout preferences only.
                // Never the real profile's associate-passdown-template.json: the Preview-Modern/Compact
                // scenarios change the PDF style.
                templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore(),
                pdfRasterizer: new PdfiumPdfRasterizer(),
                pdfPrintService: new FakePdfPrintService(),
                pdfPreviewLayoutStore: new InMemoryPdfPreviewLayoutPreferenceStore(preview),
                previewWorkScheduler: new InlinePreviewWorkScheduler(),
                previewDelay: (_, _) => Task.CompletedTask,
                placementStore: placement,
                formattedClipboardWriter: messageFolder is null ? null : new Phase43BFixtures.FileWriter(messageFolder),
                calendarService: placement is null ? null : CalendarService),
            new OperationalNotesViewModel(notes, clock),
            new PassdownHistoryViewModel(history, new FakeFinalizedPassdownPdfRetrievalService(), versionReviews: versions, folderCheck: folderCheck,
                official: new OfficialHistoryViewModel(officialHistory ?? FakeOfficialHistoryLookup.WithRecords(), clock)),
            new PersonalSyncSettingsViewModel(settingsService, new FakeSyncFolderPicker(), conflicts, coordinator, buildIdentity: build, diagnostics: diagnostics,
                appearance: new AppearanceSettingsViewModel(Appearance, motion), calendarDisplay: calendarDisplay,
                // Phase 40D: an in-memory synthetic roster (never the real profile's file).
                admissionsRoster: new AdmissionsRosterSettingsViewModel(rosterState), versionReviews: versions, folderCheck: folderCheck, clock: clock, folderRepair: folderRepair, folderLauncher: folderRepair,
                // Phase 43D4: a stand-in status and the simulated computers' files (Phase43D4Fixtures); never the real profile.
                placementSync: placementSync),
            new PriceHistoryViewModel(priceHistory),
            whatsNew: null,
            // Phase 40: the Placement section over an in-memory synthetic store (never the real profile's file).
            placement: placement is null ? null : new PlacementViewModel(
                placement, null, new Phase40Fixtures.Workbook(), new Phase40Fixtures.WorkbookPicker(), new PlacementHoursSource(CalendarService).LoadMonthAsync, () => Fixtures.Today,
                rulesStore: Phase40Fixtures.Rules(),
                // Phase 40D: the same in-memory synthetic roster as Settings, so suggestions and the Admissions One rule apply.
                roster: rosterState));
        Window = new MainWindow { DataContext = Vm };
    }
}

internal static class VisualFixtureButtonExtensions
{
    public static string? Name2(this Button button) => AutomationProperties.GetName(button);
}
