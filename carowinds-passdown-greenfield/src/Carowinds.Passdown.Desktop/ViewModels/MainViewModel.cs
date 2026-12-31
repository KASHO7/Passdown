using Carowinds.Passdown.Application.Preferences;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Which top-level app-shell section is currently shown (spec Phase 9D Part A; extended Phase 10A Part A, Phase 11B Part A, Phase 16B). Manager stays deferred per CLAUDE.md — there is no such value.</summary>
public enum AppSection
{
    Dashboard,
    OperationsCalendar,
    AssociatePassdown,
    OperationalNotes,
    History,
    Settings,

    /// <summary>Phase 40 (spec §24A.2): Admissions Placement, shown after Passdown in the sidebar.</summary>
    Placement,

    /// <summary>RC.19 (spec §24.3): the Morning Message for the date open in Passdown, shown after Placement in the sidebar.</summary>
    MorningMessage,
}

/// <summary>
/// The application shell's state (Phase 4B Part A; extended by Phase 9D Part A, Phase 10A Part A/P).
/// Associate Passdown remains the only editable workflow (CLAUDE.md "current scope decision" —
/// Manager is deferred); Phase 9D added History as a second, read-only top-level section; Phase 10A
/// adds Dashboard as a third — a summary/control surface, not another editing form — and makes it
/// the default startup section (spec Phase 10A Part Q). All three child view models are constructed
/// once and kept alive for the whole app lifetime, so switching <see cref="SelectedSection"/> only
/// toggles which one is visible (spec Part T): it never recreates <see cref="Associate"/>'s
/// in-progress edits/autosave state, and it never touches <see cref="AssociateViewModel.SelectedDate"/>.
/// <see cref="Dashboard"/>'s own navigation actions are plain events (see
/// <see cref="OperationsDashboardViewModel.OpenAssociateOverviewRequested"/>/
/// <see cref="OperationsDashboardViewModel.OpenAssociateNotesRequested"/>/
/// <see cref="OperationsDashboardViewModel.OpenHistoryRequested"/>) that this type — the one owner of
/// top-level navigation (spec Part P) — subscribes to and turns into a section switch, so the
/// Dashboard view model itself never needs to know about <see cref="AppSection"/> or
/// <see cref="MainViewModel"/>. Phase 10C extends this to a true Notes deep link: this type also sets
/// <see cref="AssociateViewModel.SelectedSection"/> — Associate's own internal Overview/Products/Notes
/// rail — so "Open Passdown"/"Open Notes" land on the right internal section without either view model
/// reaching into the other's control/visual tree.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    public MainViewModel(OperationsDashboardViewModel dashboard, OperationsCalendarViewModel calendar, AssociateViewModel associate, OperationalNotesViewModel notes, PassdownHistoryViewModel history, PersonalSyncSettingsViewModel settings, PriceHistoryViewModel? priceHistory = null)
        : this(dashboard, calendar, associate, notes, history, settings, priceHistory, whatsNew: null)
    {
    }

    /// <summary>Phase 23D: <paramref name="whatsNew"/> is the What's New overlay (defaults to the Settings updates panel's own).</summary>
    /// <param name="sidebarStore">Phase 35A: where the sidebar's expanded/collapsed state is kept on this computer; null keeps it in memory only (tests, fixtures).</param>
    /// <param name="placement">Phase 40: the Admissions Placement section; null hides it (tests, fixtures without a placement store).</param>
    public MainViewModel(OperationsDashboardViewModel dashboard, OperationsCalendarViewModel calendar, AssociateViewModel associate, OperationalNotesViewModel notes, PassdownHistoryViewModel history, PersonalSyncSettingsViewModel settings, PriceHistoryViewModel? priceHistory, WhatsNewViewModel? whatsNew, INavigationSidebarPreferenceStore? sidebarStore = null, PlacementViewModel? placement = null)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(associate);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(settings);

        Dashboard = dashboard;
        Calendar = calendar;
        Associate = associate;
        Notes = notes;
        History = history;
        Settings = settings;
        PriceHistory = priceHistory;
        Placement = placement;
        WhatsNew = whatsNew ?? settings.Updates.WhatsNew;

        // RC.19 Stage 2: one question for every editor that keeps its text to itself until it is saved.
        Associate.Question = Notes.Question = Settings.AdmissionsRoster.Question = Question;
        if (Placement is not null)
        {
            Placement.Question = Question;
        }

        // Phase 35A: the sidebar starts in the state saved on this computer (Expanded when nothing is saved).
        _sidebarStore = sidebarStore;
        IsNavigationCollapsed = sidebarStore?.Load() == NavigationSidebarState.Collapsed;

        // Phase 35A: the window shows cosmetic transitions only while motion is effective (Settings → Appearance →
        // Interface animations, overridden off by the operating system's reduced-motion setting).
        Settings.Appearance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppearanceSettingsViewModel.IsMotionEffective))
            {
                OnPropertyChanged(nameof(IsInterfaceMotionEnabled));
                OnPropertyChanged(nameof(IsInterfaceMotionDisabled));
            }
        };

        // Phase 43D4: what synchronization (or a restore) changed is shown in Placement and in an open Morning Message.
        if (Settings.PlacementSync is { } placementSync)
        {
            placementSync.Received += (_, change) =>
            {
                Placement?.Receive(change);
                Associate.MorningMessage.RefreshPlacement(change.ChangesSetup ? null : change.Dates);
                Dashboard.RefreshDayWork();
            };
            placementSync.ConflictsChanged += (_, _) => Associate.MorningMessage.RefreshPlacementNote();
            Associate.MorningMessage.PlacementNote = placementSync.DescribeDateAsync;
            if (Placement is not null)
            {
                Placement.SyncNotice = placementSync.Notice;
            }
        }

        // RC.19: the Morning Message is a page. It opens once the Passdown it reads from is loaded, and follows it while shown.
        Associate.ShowMorningMessagePage = () =>
        {
            ShowMorningMessageSection();
            return PendingMorningMessage;
        };
        Associate.PropertyChanged += (_, e) =>
        {
            if (SelectedSection == AppSection.MorningMessage && e.PropertyName is nameof(AssociateViewModel.Workspace) or nameof(AssociateViewModel.IsBusy))
            {
                OpenMorningMessage();
                Associate.MorningMessage.RefreshSource();
            }
        };

        // RC.19 Stage 4 (spec §8, §24.3): the ways between the Dashboard, Placement and the Morning Message. Each names its date.
        Dashboard.DescribeMessageCopy = Associate.MorningMessage.DescribeCopyAsync;
        Dashboard.OpenMorningMessageRequested += (_, _) =>
        {
            _ = ShowMessageOrReasonAsync(Associate.SelectEasternToday());
        };
        if (Placement is not null)
        {
            Dashboard.OpenPlacementRequested += (_, date) => _ = OpenPlacementAsync(date, fromMessage: false);
            Associate.MorningMessage.EditPlacementRequested += (_, date) => _ = OpenPlacementAsync(date, fromMessage: true);
            Placement.ReturnToMessageRequested += (_, date) => _ = ReturnToMessageAsync(date);
        }

        // RC.19: "To decide" in the sidebar counts what waits in both syncs.
        Settings.PropertyChanged += (_, e) => OnConflictCountChanged(e.PropertyName);
        if (Settings.PlacementSync is { } decisions)
        {
            decisions.PropertyChanged += (_, e) => OnConflictCountChanged(e.PropertyName);
        }

        // Phase 31D: changed Passdown defaults show at once on an open date that has never been saved;
        // a saved date always keeps its own saved selections.
        Settings.PassdownPreferences.DefaultsSaved += (_, _) => Associate.RequestNewPassdownDefaultsRefresh();

        // Phase 23D: the What's New overlay and the subtle Settings-gear update indicator.
        WhatsNew.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WhatsNewViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsWhatsNewOpen));
            }
        };
        Settings.Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApplicationUpdatesViewModel.IsRestarting))
            {
                OnPropertyChanged(nameof(IsInteractionEnabled));
            }

            if (e.PropertyName == nameof(ApplicationUpdatesViewModel.HasUpdateNotification))
            {
                OnPropertyChanged(nameof(HasUpdateNotification));
                OnPropertyChanged(nameof(SettingsNavigationHelpText));
            }
        };

        // Phase 20A: Associate → Products asks for the Season Price History screen; it opens as an
        // overlay on top of whatever section is showing, so no Associate state is touched.
        if (PriceHistory is not null)
        {
            Associate.PriceHistoryRequested += (_, productKey) => _ = PriceHistory.OpenAsync(productKey);
            PriceHistory.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PriceHistoryViewModel.IsOpen))
                {
                    OnPropertyChanged(nameof(IsPriceHistoryOpen));
                }
            };
        }

        // "Open Passdown"/"Open Notes" (spec Phase 10C Parts F/G/H): switch the top-level section and
        // set Associate's own internal section explicitly. Phase 21A: Dashboard is today's screen, so
        // "Open Passdown" always opens today's Eastern date (AssociateViewModel.SelectEasternToday,
        // which flushes any unsaved edit on the previous date first). Phase 22E: "Open Notes" sits on the
        // same today's-passdown tile (it reports today's draft note lines), so it opens today's Eastern
        // date too instead of whichever date Associate last showed. Calendar/History routes keep their
        // explicit dates; "View Notes →" (the Operational Notes manager) is not date-scoped and is unchanged.
        Dashboard.OpenAssociateOverviewRequested += (_, _) =>
        {
            Associate.SelectEasternToday();
            Associate.SelectedSection = AssociateSection.Overview;
            ShowAssociateSection();
        };
        Dashboard.OpenAssociateNotesRequested += (_, _) =>
        {
            Associate.SelectEasternToday();
            Associate.SelectedSection = AssociateSection.Notes;
            ShowAssociateSection();
        };
        Dashboard.OpenHistoryRequested += (_, _) => ShowHistorySection();
        Settings.OpenHistoryRequested += (_, _) => ShowHistorySection();
        History.FolderDetailsRequested += (_, _) =>
        {
            ShowSettingsSection();
            Settings.RequestSection("HistoryFolderRow");
        };

        // Phase 22C: "View Pricing" on the Dashboard's Daily Admission tile opens the existing detailed
        // pricing reference — Associate → Products — for today's Eastern date (the Dashboard is today's
        // screen), through the same flush-then-load path as Open Passdown.
        Dashboard.OpenPricingRequested += (_, _) =>
        {
            Associate.SelectEasternToday();
            Associate.SelectedSection = AssociateSection.Products;
            ShowAssociateSection();
        };

        // Phase 35E Dashboard: "View Shows" and the Pass Perks card's "Details" open today's
        // passdown (same flush-then-load path) on Shows and on Products (which holds the Pass Perks panel).
        Dashboard.OpenShowsRequested += (_, _) =>
        {
            Associate.SelectEasternToday();
            Associate.SelectedSection = AssociateSection.Shows;
            ShowAssociateSection();
        };
        Dashboard.OpenPassPerksRequested += (_, _) =>
        {
            Associate.SelectEasternToday();
            Associate.SelectedSection = AssociateSection.Products;
            ShowAssociateSection();
        };

        // Phase 35E Dashboard: "View in Calendar" selects the Dashboard's operating date through the
        // Calendar's own SelectDate command (one local read) — the Passdown date is not touched.
        Dashboard.OpenCalendarRequested += (_, date) =>
        {
            Calendar.SelectDateCommand.Execute(date);
            ShowOperationsCalendarSection();
        };

        // RC.19 Stage 6: a changed date from History, in the Calendar's month; the Passdown date is not touched.
        if (History.Official is { } officialHistory)
        {
            officialHistory.OpenCalendarRequested += (_, date) =>
            {
                Calendar.SelectDateCommand.Execute(date);
                ShowOperationsCalendarSection();
            };
        }

        // Phase 11C Part O/P: generic navigation to the existing Operational Notes section — never
        // resets Notes.LifecycleFilter/SelectedNote, so a supervisor's existing filter/selection state
        // there is preserved exactly as it was before Dashboard routed here.
        Dashboard.OpenOperationalNotesRequested += (_, _) => ShowOperationalNotesSection();
        // Phase 35D: Passdown → Notes "Manage notes" — a section switch only; the Associate date and draft stay as they are.
        Associate.OpenOperationalNotesRequested += (_, _) => ShowOperationalNotesSection();
        Associate.ReviewConflictsRequested += (_, _) => ReviewConflictsCommand.Execute(null);

        // Phase 12A Part F: "Open Passdown" from Calendar explicitly sets Associate's selected date
        // (unlike Dashboard's own deep links, which deliberately never touch it) — the Calendar's
        // whole purpose is routing to a specific date. Setting AssociateViewModel.SelectedDate runs
        // through its own existing SwitchDateAsync path (flush-pending-autosave-then-load), so a
        // supervisor mid-edit on another date never loses unsaved work just because Calendar routed
        // here (Phase 12D Part G/H) — no second dirty-state framework is introduced.
        // Phase 40C (D5): Placement's "Edit hours in Passdown…" opens Passdown's Overview on that date — the same explicit,
        // flush-then-load date route as the Calendar's "Open Passdown" (Placement saved its own entries first).
        if (Placement is not null)
        {
            Placement.OpenPassdownRequested += (_, date) =>
            {
                OpenPassdown(date, AssociateSection.Overview);
            };

            // Phase 40D: the roster panel's "Edit roster in Settings…" (Placement saved its entries first).
            Placement.EditRosterRequested += (_, _) =>
            {
                ShowSettingsSection();
                Settings.RequestSection("AdmissionsRosterSection");
            };
        }

        Calendar.OpenAssociateRequested += (_, date) =>
        {
            OpenPassdown(date, AssociateSection.Overview);
        };

        // Phase 12D Part I/J/K: Calendar's explicit "Open History" now asks PassdownHistoryViewModel to
        // preselect the matching finalized record via its own date-based seam — never by constructing a
        // PassdownHistorySummaryPresentation here or reaching into History's internals. This is
        // deliberately different from Dashboard's own generic "Open History" (unchanged above), which
        // must keep preserving whatever History already had selected; Calendar's action is
        // date-specific, so intentionally replacing the selection here is correct. If no finalized row
        // matches, SelectByDateAsync leaves History's current selection alone — no crash, no fake
        // selection. Fire-and-forget is safe: PassdownHistoryViewModel.PendingSelectByDate lets a test
        // await it deterministically.
        Calendar.OpenHistoryRequested += (_, date) =>
        {
            ShowHistorySection(); // reads History again; the date is looked for after that
            _ = History.SelectByDateAsync(date);
        };
        Calendar.OpenOperationalNotesRequested += (_, _) => ShowOperationalNotesSection();

        // Phase 32: a Pass Perk's View details on the Calendar opens the same in-app dialog Products uses
        // (hosted once over the whole shell); nothing navigates and no date or draft changes.
        Calendar.PassPerkDetailsRequested += (_, details) => Associate.OfficialDetails.Open(details);

        // Phase 13D Part AI/AJ: "View Date Pricing" routes to Associate's Products section for the
        // selected date — same date-preservation/flush-then-load path as "Open Passdown" above, just
        // targeting a different internal section, so an in-progress edit elsewhere is never lost and
        // Calendar's own SelectedDate is left untouched by the navigation itself.
        Calendar.ViewDatePricingRequested += (_, date) =>
        {
            OpenPassdown(date, AssociateSection.Products);
        };
    }

    /// <summary>Phase 40 (spec §24A): the Admissions Placement section; null where no placement store is registered.</summary>
    public PlacementViewModel? Placement { get; }

    public bool HasPlacement => Placement is not null;

    /// <summary>
    /// Phase 40 (spec §24A.2): Placement saves what was typed when the section is left, and re-reads saved hours and
    /// placement each time it is shown. It never changes the Passdown date or draft.
    /// </summary>
    partial void OnSelectedSectionChanged(AppSection oldValue, AppSection newValue)
    {
        if (newValue == AppSection.Settings)
        {
            Settings.ShowCurrentConflicts();
        }

        if (newValue == AppSection.History)
        {
            History.Refresh();
        }

        MovePlacement(oldValue, newValue); // first: leaving Placement saves what the message then shows

        if (oldValue == AppSection.Dashboard)
        {
            Dashboard.Hide();
        }

        if (newValue == AppSection.MorningMessage)
        {
            OpenMorningMessage();
        }
        else if (oldValue == AppSection.MorningMessage)
        {
            Associate.MorningMessage.IsWaitingForPassdown = false;
            if (Associate.MorningMessage.IsOpen)
            {
                PendingMorningMessage = Associate.MorningMessage.CloseCommand.ExecuteAsync(null);
            }
        }

        if (newValue == AppSection.Dashboard)
        {
            Dashboard.Show(Task.WhenAll(PendingPlacementTransition, PendingMorningMessage)); // last: both are being saved by now
        }
    }

    private DateOnly? _placementDate;

    private async Task OpenPlacementAsync(DateOnly date, bool fromMessage)
    {
        _placementDate = date;
        await LeaveToAsync(AppSection.Placement).ConfigureAwait(true);
        _placementDate = null;
        if (SelectedSection == AppSection.Placement)
        {
            Placement!.MessageDate = fromMessage ? date : null;
        }
    }

    /// <summary>The message shows the date open in Passdown; that is put back first if it is another one by now.</summary>
    private async Task ReturnToMessageAsync(DateOnly date)
    {
        if (Associate.SelectedDate != date)
        {
            await Associate.GoToDateAsync(date).ConfigureAwait(true);
        }

        await ShowMessageOrReasonAsync(Associate.SelectedDate == date).ConfigureAwait(true);
    }

    /// <summary>Never another date's message: when its date can't be opened, the Passdown shows why.</summary>
    private Task ShowMessageOrReasonAsync(bool isDateOpen) => LeaveToAsync(isDateOpen ? AppSection.MorningMessage : AppSection.AssociatePassdown);

    /// <summary>Completes when the Morning Message page has opened, or has saved what was typed after it was left (tests).</summary>
    internal Task PendingMorningMessage { get; private set; } = Task.CompletedTask;

    private void OpenMorningMessage()
    {
        var message = Associate.MorningMessage;
        if (message.IsOpen)
        {
            return;
        }

        message.IsWaitingForPassdown = !Associate.OpenMorningMessageCommand.CanExecute(null);
        if (!message.IsWaitingForPassdown)
        {
            PendingMorningMessage = OpenAsync(PendingMorningMessage, PendingPlacementTransition);
        }

        async Task OpenAsync(Task previous, Task placement)
        {
            await Task.WhenAny(previous).ConfigureAwait(true); // however it ended
            await Task.WhenAny(placement).ConfigureAwait(true);
            if (SelectedSection != AppSection.MorningMessage || message.IsOpen)
            {
                return;
            }

            await message.OpenAsync().ConfigureAwait(true);
            if (SelectedSection != AppSection.MorningMessage && message.IsOpen)
            {
                await message.CloseCommand.ExecuteAsync(null).ConfigureAwait(true); // left while it was loading
            }
        }
    }

    private void MovePlacement(AppSection oldValue, AppSection newValue)
    {
        if (Placement is null)
        {
            return;
        }

        if (oldValue == AppSection.Placement && newValue != AppSection.Placement)
        {
            Placement.MessageDate = null;
            PendingPlacementTransition = Placement.DeactivateAsync();
        }
        else if (newValue == AppSection.Placement && oldValue != AppSection.Placement)
        {
            PendingPlacementTransition = Placement.ActivateAsync(_placementDate);
            Settings.PlacementSync?.OnPlacementOpened();
        }
    }

    /// <summary>Completes when the latest Placement activation or save-on-leave has finished (tests).</summary>
    internal Task PendingPlacementTransition { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Saves everything typed before the app ends, for closing and for installing an update (docs/updater-unsaved-text-protection.md).
    /// True only when nothing is left unsaved; <see cref="UnsavedPlaces"/> then names what is. Closing (not an update) may also go on with
    /// placement entries that can't be saved but are kept on this computer for the next start (Phase 43D2A).
    /// </summary>
    internal async Task<bool> FlushPendingEditsAsync(bool isForUpdate = false)
    {
        var saved = await Associate.FlushPendingAutosaveAsync().ConfigureAwait(true);
        saved &= await Associate.MorningMessage.FlushAsync().ConfigureAwait(true);
        if (Placement is not null)
        {
            if (isForUpdate)
            {
                await Placement.LookForEarlierEntriesAsync().ConfigureAwait(true);
            }

            saved &= await Placement.FlushAsync().ConfigureAwait(true) || (!isForUpdate && !Placement.HasEntriesToLose);
        }

        await Settings.AdmissionsRoster.PendingSave.ConfigureAwait(true);
        return saved && (isForUpdate ? UnsavedPlaces : PlacesToLose).Count == 0;
    }

    /// <summary>The Passdown first, then its date: a question about text there is asked where the text is.</summary>
    private void OpenPassdown(DateOnly date, AssociateSection section)
    {
        ShowAssociateSection();
        Associate.SelectedSection = section;
        _ = Associate.GoToDateAsync(date);
    }

    private const string PassdownPlace = "Passdown";
    private const string PricePlace = "Price (in Passdown)";
    private const string EarlyRideTimePlace = "Early Ride Time (in Passdown)";
    private const string MorningMessagePlace = "Morning Message";
    private const string PlacementPlace = "Placement";
    private const string NotePlace = "Operational Notes";
    private const string RosterPlace = "Admissions Roster (in Settings)";

    /// <summary>Where text is that the last save could not store, in the words of the screens.</summary>
    internal IReadOnlyList<string> UnsavedPlaces => Places(Placement is { HasUnsavedEntries: true } or { HasEarlierEntries: true });

    /// <summary>The same for closing: without placement entries that are kept for the next start.</summary>
    private IReadOnlyList<string> PlacesToLose => Places(Placement?.HasEntriesToLose == true);

    private string[] Places(bool isPlacementUnsaved) => new[]
    {
        Notes.IsDirty ? NotePlace : null,
        Associate.HasUnsavedEdits || Associate.RejectedText is not null ? PassdownPlace : null,
        Associate.PriceEditor.IsDirty ? PricePlace : null,
        Associate.EarlyRideTimeEditor.IsDirty ? EarlyRideTimePlace : null,
        Associate.MorningMessage.HasUnsavedText ? MorningMessagePlace : null,
        isPlacementUnsaved ? PlacementPlace : null,
        Settings.AdmissionsRoster.HasUnsavedNames ? RosterPlace : null,
    }.OfType<string>().ToArray();

    internal bool HasTextToLose => PlacesToLose.Count > 0;

    private bool _isEnding;

    /// <summary>False while Restart and Install saves and closes, and once closing is decided: nothing can be typed that would miss the save.</summary>
    public bool IsInteractionEnabled => !_isEnding && !Settings.Updates.IsRestarting;

    /// <summary>
    /// RC.19 Stage 3: the app is ending. The second close gives up only the text it warned about, so nothing new may be typed while the
    /// background work stops. The price popover lies outside the page and is closed on its own.
    /// </summary>
    internal void StopInput()
    {
        _isEnding = true;
        Associate.PriceEditor.CancelIfOpen();
        OnPropertyChanged(nameof(IsInteractionEnabled));
    }

    /// <summary>RC.19 Stage 2: "Save what you typed?", asked before a page, a date or an editor is left.</summary>
    public UnsavedQuestionViewModel Question { get; } = new();

    /// <summary>
    /// Opens <paramref name="section"/>, after asking about what is typed and not saved on the page that is left. Text refused because of a sync
    /// conflict stays where it is while the conflict is decided in Settings; closing the app still warns about it.
    /// </summary>
    private Task LeaveToAsync(AppSection section)
    {
        if (section == SelectedSection)
        {
            return Task.CompletedTask;
        }

        var forDecision = section == AppSection.Settings;
        return Question.LeaveAsync(
            () =>
            {
                if (SelectedSection == AppSection.OperationalNotes)
                {
                    Notes.CloseUnchangedEditor();
                }
                else if (SelectedSection == AppSection.AssociatePassdown)
                {
                    Associate.PriceEditor.CancelIfOpen();
                }

                SelectedSection = section;
            },
            SelectedSection switch
            {
                AppSection.AssociatePassdown => Associate.EditorsToLeave(forDecision),
                AppSection.OperationalNotes when !(forDecision && Notes.HoldsRefusedText) => [Notes.Unsaved],
                _ => [],
            });
    }

    /// <summary>How long a warning counts: closing later than this asks again, even about the same text.</summary>
    internal static readonly TimeSpan CloseWarningLimit = TimeSpan.FromMinutes(2);

    internal TimeProvider Time { get; set; } = TimeProvider.System;

    private long _warnedAt;
    private object? _textWarnedAbout;

    /// <summary>
    /// Closing found text that could not be saved. The first time the window stays open and says so where the text is; false when exactly
    /// this text has just been warned about (<see cref="CloseWarningLimit"/>), so two closes in a row always end the app, and text refused later is never lost without a word.
    /// </summary>
    internal bool HoldCloseForUnsavedText()
    {
        var text = (Associate.EditorVersion, Associate.RejectedText, Associate.EarlyRideTimeEditor.UnsavedText, Notes.UnsavedText,
            Associate.PriceEditor.IsDirty ? (Associate.PriceEditor.TargetName, Associate.PriceEditor.EditText) : ((string, string?)?)null,
            Associate.MorningMessage.EditVersion, Placement?.UnsavedKey, Settings.AdmissionsRoster.UnsavedKey);
        if (text.Equals(_textWarnedAbout) && Time.GetElapsedTime(_warnedAt) < CloseWarningLimit)
        {
            return false;
        }

        _textWarnedAbout = text;
        _warnedAt = Time.GetTimestamp();
        ShowCloseBlockedBySaveFailure();
        return true;
    }

    public OperationsDashboardViewModel Dashboard { get; }

    public OperationsCalendarViewModel Calendar { get; }

    public AssociateViewModel Associate { get; }

    public OperationalNotesViewModel Notes { get; }

    public PassdownHistoryViewModel History { get; }

    /// <summary>Phase 16B: the local Personal Sync configuration/status screen — never touches any Associate draft, note, or finalized passdown data itself.</summary>
    public PersonalSyncSettingsViewModel Settings { get; }

    /// <summary>Phase 20A: the read-only Season Price History overlay; null only in composition-free tests.</summary>
    public PriceHistoryViewModel? PriceHistory { get; }

    public bool IsPriceHistoryOpen => PriceHistory?.IsOpen == true;

    /// <summary>Phase 23D: "What's New in Carowinds Operations" — after a confirmed update, or from Settings → About this build.</summary>
    public WhatsNewViewModel WhatsNew { get; }

    public bool IsWhatsNewOpen => WhatsNew.IsOpen;

    /// <summary>Phase 23D: an approved update is available and was not snoozed — a small dot on the Settings gear, never a popup.</summary>
    public bool HasUpdateNotification => Settings.Updates.HasUpdateNotification;

    /// <summary>The gear's help text, so Narrator announces the indicator too (its name stays "Settings").</summary>
    public string? SettingsNavigationHelpText => HasUpdateNotification ? "Update available" : null;

    private readonly INavigationSidebarPreferenceStore? _sidebarStore;

    /// <summary>
    /// Phase 35A: icons-only sidebar. Pure presentation — it changes no section, page, date, draft or refresh, and
    /// is available even while an Operational Note is being edited (it navigates nowhere).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNavigationExpanded))]
    [NotifyPropertyChangedFor(nameof(IsNavigationShownCollapsed))]
    [NotifyPropertyChangedFor(nameof(NavigationToggleName))]
    public partial bool IsNavigationCollapsed { get; set; }

    /// <summary>Phase 35A: below this window width the sidebar shows icons only, so pages keep their working width.</summary>
    public const double NavigationCompactBelowWidth = 1100;

    /// <summary>
    /// Phase 35A: the window is narrower than <see cref="NavigationCompactBelowWidth"/>. The sidebar then shows icons
    /// only without changing the saved Expanded/Collapsed choice, which applies again once the window is wider.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNavigationExpanded))]
    [NotifyPropertyChangedFor(nameof(IsNavigationShownCollapsed))]
    [NotifyPropertyChangedFor(nameof(NavigationToggleName))]
    [NotifyCanExecuteChangedFor(nameof(ToggleNavigationCommand))]
    public partial bool IsNavigationCompactForWidth { get; private set; }

    /// <summary>What the sidebar actually shows: icons only when collapsed by choice or by a narrow window.</summary>
    public bool IsNavigationShownCollapsed => IsNavigationCollapsed || IsNavigationCompactForWidth;

    public bool IsNavigationExpanded => !IsNavigationShownCollapsed;

    /// <summary>The toggle's accessible name and tooltip: what pressing it will do (or why it is unavailable).</summary>
    public string NavigationToggleName => IsNavigationCompactForWidth
        ? "Navigation labels need a wider window"
        : IsNavigationCollapsed ? "Expand navigation" : "Collapse navigation";

    /// <summary>Phase 35A: the window's client width changed (forwarded by the view). Presentation only.</summary>
    public void UpdateShellWidth(double width) => IsNavigationCompactForWidth = width > 0 && width < NavigationCompactBelowWidth;

    /// <summary>The last sidebar save; tests await it. A failed save keeps the state for this session.</summary>
    public Task PendingNavigationSave { get; private set; } = Task.CompletedTask;

    private bool CanToggleNavigation() => !IsNavigationCompactForWidth;

    [RelayCommand(CanExecute = nameof(CanToggleNavigation))]
    private void ToggleNavigation()
    {
        IsNavigationCollapsed = !IsNavigationCollapsed; // applies at once; the save never delays it
        if (_sidebarStore is { } store)
        {
            PendingNavigationSave = SaveNavigationAsync(store, IsNavigationCollapsed ? NavigationSidebarState.Collapsed : NavigationSidebarState.Expanded, PendingNavigationSave);
        }
    }

    private static async Task SaveNavigationAsync(INavigationSidebarPreferenceStore store, NavigationSidebarState state, Task previous)
    {
        try
        {
            await previous.ConfigureAwait(true); // writes in order, so the file ends on the last state
            await store.SaveAsync(state).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Local convenience only: the sidebar keeps its state for this session.
        }
    }

    /// <summary>Phase 35A: true while cosmetic interface transitions should run (bound to the window's <c>motion</c> class).</summary>
    public bool IsInterfaceMotionEnabled => Settings.Appearance.IsMotionEffective;

    /// <summary>Phase 35A: the inverse, bound to the window's <c>noMotion</c> class (which also removes Fluent's own button transitions).</summary>
    public bool IsInterfaceMotionDisabled => !IsInterfaceMotionEnabled;

    /// <summary>
    /// Phase 35A: the main window was activated. Re-reads the operating system's reduced-motion setting (changing it
    /// in Windows Settings means leaving this app). Never navigates, saves or refreshes anything.
    /// </summary>
    public void OnWindowActivated()
    {
        Settings.Appearance.RefreshSystemMotion();
        // Phase 35D follow-up: returning to the app after the Eastern date changed (e.g. the PC slept past midnight)
        // updates the date header's Today button at once. Presentation only — never loads or changes the date.
        Associate.RefreshTodayIndicators();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDashboardSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsOperationsCalendarSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsAssociateSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsOperationalNotesSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsHistorySectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsPlacementSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsMorningMessageSectionSelected))]
    public partial AppSection SelectedSection { get; set; } = AppSection.Dashboard;

    public bool IsDashboardSectionSelected => SelectedSection == AppSection.Dashboard;

    public bool IsOperationsCalendarSectionSelected => SelectedSection == AppSection.OperationsCalendar;

    public bool IsAssociateSectionSelected => SelectedSection == AppSection.AssociatePassdown;

    public bool IsOperationalNotesSectionSelected => SelectedSection == AppSection.OperationalNotes;

    public bool IsHistorySectionSelected => SelectedSection == AppSection.History;

    public bool IsSettingsSectionSelected => SelectedSection == AppSection.Settings;

    public bool IsPlacementSectionSelected => SelectedSection == AppSection.Placement;

    public bool IsMorningMessageSectionSelected => SelectedSection == AppSection.MorningMessage;

    [RelayCommand]
    private void ShowDashboardSection() => _ = LeaveToAsync(AppSection.Dashboard);

    [RelayCommand]
    private void ShowOperationsCalendarSection() => _ = LeaveToAsync(AppSection.OperationsCalendar);

    [RelayCommand]
    private void ShowAssociateSection() => _ = LeaveToAsync(AppSection.AssociatePassdown);

    [RelayCommand]
    private void ShowOperationalNotesSection() => _ = LeaveToAsync(AppSection.OperationalNotes);

    [RelayCommand]
    private void ShowHistorySection() => _ = LeaveToAsync(AppSection.History);

    [RelayCommand]
    private void ShowSettingsSection() => _ = LeaveToAsync(AppSection.Settings);

    [RelayCommand(CanExecute = nameof(HasPlacement))]
    private void ShowPlacementSection() => _ = LeaveToAsync(AppSection.Placement);

    [RelayCommand]
    private void ShowMorningMessageSection() => _ = LeaveToAsync(AppSection.MorningMessage);

    /// <summary>
    /// RC.19 (spec §16.4): the synchronization conflicts that wait for a decision here, Personal Sync's and Placement Sync's together.
    /// Finalized versions to look at aren't among them: History counts those, and nothing there is decided.
    /// </summary>
    public int ConflictCount => Settings.ConflictCount + (Settings.PlacementSync?.ConflictCount ?? 0);

    public bool HasConflicts => ConflictCount > 0;

    /// <summary>For the tooltip and the screen reader: what waits, and where.</summary>
    public string ConflictsText
    {
        get
        {
            var placement = Settings.PlacementSync?.ConflictCount ?? 0;
            string?[] parts =
            [
                Settings.ConflictCount == 0 ? null : $"{Settings.ConflictCount} in Personal Sync",
                placement == 0 ? null : $"{placement} in Placement Sync",
            ];
            return $"Sync conflicts to decide: {string.Join(", ", parts.OfType<string>())}";
        }
    }

    private void OnConflictCountChanged(string? property)
    {
        if (property == nameof(ConflictCount))
        {
            OnPropertyChanged(nameof(ConflictCount));
            OnPropertyChanged(nameof(HasConflicts));
            OnPropertyChanged(nameof(ConflictsText));
            ReviewConflictsCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Opens the review that is already there: Personal Sync's in Settings, or Placement Sync's over the page. Nothing is decided by this.
    /// Personal Sync comes first when both wait; its count then leaves the number, and the next click opens the other.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasConflicts))]
    private async Task ReviewConflictsAsync()
    {
        if (Settings.HasConflicts)
        {
            await LeaveToAsync(AppSection.Settings).ConfigureAwait(true);
            if (SelectedSection != AppSection.Settings)
            {
                return; // the user goes on editing
            }

            Settings.RequestSection(await Settings.ShowConflictsToDecideAsync().ConfigureAwait(true));
        }
        else
        {
            Settings.PlacementSync?.ReviewConflictsCommand.Execute(null);
        }
    }

    /// <summary>
    /// Phase 23A: closing could not save everything. Shows the first place that still holds unsaved text, with a message that names the
    /// others and says what closing again does, instead of closing as if the text were safe.
    /// </summary>
    internal void ShowCloseBlockedBySaveFailure()
    {
        Question.KeepEditingCommand.Execute(null); // the warning takes its place

        // An overlay without unsaved text would hide the message.
        PriceHistory?.CloseCommand.Execute(null);
        Associate.OfficialDetails.CloseCommand.Execute(null);
        Associate.GuestShows.CloseCommand.Execute(null);
        WhatsNew.CloseCommand.Execute(null);

        var places = PlacesToLose;
        var update = Settings.Updates.IsUpdaterWaiting ? " The update that is waiting is then installed." : string.Empty;
        string? Others(params string[] shown) => places.Except(shown).ToArray() is { Length: > 0 } others
            ? $" Also not saved, and discarded as well: {string.Join(", ", others)}.{update}"
            : update;

        if (Notes.IsDirty)
        {
            SelectedSection = AppSection.OperationalNotes;
            Notes.ShowCloseBlocked(OperationalNotesViewModel.CloseBlockedMessage + Others(NotePlace));
            if (!Associate.IsSaveFailed && !places.Any(IsOnPassdown))
            {
                return;
            }
        }
        else if (places is [PlacementPlace, ..])
        {
            SelectedSection = AppSection.Placement;
            _ = ShowPlacementCloseBlockedAsync(Placement!, "Closing the app again discards it and exits." + Others(PlacementPlace));
            return;
        }
        else if (places is [RosterPlace])
        {
            SelectedSection = AppSection.Settings;
            Settings.AdmissionsRoster.ShowCloseBlocked("Closing the app again discards it and exits." + Others(RosterPlace));
            Settings.RequestSection("AdmissionsRosterSection");
            return;
        }
        else if (places is [MorningMessagePlace, ..])
        {
            Associate.MorningMessage.ShowCloseBlocked("Not saved on this computer yet. Close the app again to discard the unsaved changes and exit." + Others(MorningMessagePlace));
            SelectedSection = AppSection.MorningMessage; // already open: nothing is read again over the text
            return;
        }
        else
        {
            SelectedSection = AppSection.AssociatePassdown;
        }

        if (places.Count > 0 && !places.Any(IsOnPassdown))
        {
            return; // said above
        }

        Associate.ShowCloseBlockedBySaveFailure(Others(places.FirstOrDefault(IsOnPassdown) ?? PassdownPlace));

        static bool IsOnPassdown(string place) => place is PassdownPlace or PricePlace or EarlyRideTimePlace;
    }

    private async Task ShowPlacementCloseBlockedAsync(PlacementViewModel placement, string closingAgain)
    {
        await PendingPlacementTransition.ConfigureAwait(true); // opening the screen tries to save once more, and has its own messages
        if (placement.HasEntriesToLose)
        {
            placement.ShowCloseBlocked(closingAgain);
        }
    }
}
