using System.Reflection;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// RC.19 Stage 1 (docs/rc19-stage1-shared-look.md): one set of text sizes, the Morning Message as a page, and "To decide" for the
/// sync conflicts that wait. Made-up data; no database, folder or network.
/// </summary>
public sealed class Rc19SharedLookTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ text sizes

    [Fact]
    public void NoViewStyleOrControl_SetsATextSizeOfItsOwn()
    {
        var desktop = Path.GetDirectoryName(Path.GetDirectoryName(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/MainWindow.axaml")))!;
        var found = new List<string>();
        foreach (var folder in new[] { "Views", "Themes", "Controls" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(desktop, folder)).Where(f => f.EndsWith(".axaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)))
            {
                found.AddRange(Regex.Matches(File.ReadAllText(file), "FontSize=\"[\\d.]+\"|Property=\"(?:TextElement\\.)?FontSize\" Value=\"[\\d.]+\"|\\bFontSize = [\\d.]+")
                    .Select(m => $"{Path.GetFileName(file)}: {m.Value}"));
            }
        }

        // The number inside the Calendar's 12-pixel Pass Perk mark is part of the drawing; the day's details say it in words.
        Assert.Equal(["OperationsCalendarView.axaml: Property=\"FontSize\" Value=\"7\""], found);
    }

    [Fact]
    public void TheTextSizes_AreFive()
    {
        var tokens = File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Themes/PassdownTokens.axaml"));
        var sizes = Regex.Matches(tokens, "x:Key=\"PassdownFontSize\\w+\">([\\d.]+)<").Select(m => m.Groups[1].Value).Distinct().Order();
        Assert.Equal(["13", "14", "16", "20", "28"], sizes);
        Assert.Contains("x:Key=\"PassdownFontSizeBody\">14<", tokens, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Morning Message page

    [Fact]
    public Task MorningMessage_OpensFromTheSidebarAndFromPassdown_OnTheOpenDate_WithoutCheckingOnline() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var (date, checks) = (app.Main.Associate.SelectedDate, app.Passdowns.CheckOnlineCalls.Count);

        app.Main.ShowMorningMessageSectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        Assert.True(app.Main.IsMorningMessageSectionSelected);
        Assert.True(app.Message.IsOpen);

        app.Main.ShowDashboardSectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        Assert.False(app.Message.IsOpen);

        app.Main.ShowAssociateSectionCommand.Execute(null);
        await app.Main.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        Assert.True(app.Main.IsMorningMessageSectionSelected);
        Assert.True(app.Message.IsOpen);
        Assert.Equal((date, checks), (app.Main.Associate.SelectedDate, app.Passdowns.CheckOnlineCalls.Count));
    });

    [Fact]
    public Task LeavingTheMorningMessage_SavesIt_AndComingBackShowsIt() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Main.ShowMorningMessageSectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        app.Message.Reminders = "Synthetic reminder";

        app.Main.ShowHistorySectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        Assert.Equal("Synthetic reminder", app.Messages.Content.Reminders);

        app.Main.ShowMorningMessageSectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        Assert.Equal("Synthetic reminder", app.Message.Reminders);
    });

    [Fact]
    public Task LeavingAndComingStraightBack_KeepsThePageOpenWithItsText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        app.Main.ShowMorningMessageSectionCommand.Execute(null);
        await app.Main.PendingMorningMessage;
        app.Message.Reminders = "Synthetic reminder";
        app.Messages.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        app.Main.ShowHistorySectionCommand.Execute(null);
        app.Main.ShowMorningMessageSectionCommand.Execute(null); // before the first save has ended
        app.Messages.Gate.SetResult();
        await app.Main.PendingMorningMessage;

        Assert.True(app.Message.IsOpen);
        Assert.Equal("Synthetic reminder", app.Message.Reminders);
        Assert.False(string.IsNullOrEmpty(app.Message.PreviewText));
    });

    [Fact]
    public Task TheMorningMessagePage_WaitsForThePassdown_AndThenOpensByItself() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        var workspace = app.Main.Associate.Workspace;
        app.Main.Associate.Workspace = null;

        app.Main.ShowMorningMessageSectionCommand.Execute(null);
        Assert.True(app.Message.IsWaitingForPassdown);
        Assert.False(app.Message.IsOpen);

        app.Main.Associate.Workspace = workspace;
        await app.Main.PendingMorningMessage;
        Assert.False(app.Message.IsWaitingForPassdown);
        Assert.True(app.Message.IsOpen);
    });

    // ------------------------------------------------------------------ To decide

    [Fact]
    public Task WithoutAConflict_NothingIsShown() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync();
        Assert.False(app.Main.HasConflicts);
        Assert.False(app.Main.ReviewConflictsCommand.CanExecute(null));
    });

    [Fact]
    public Task BothSyncs_AreCountedTogether_AndTheTextSaysWhere() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(personal: 2, placement: 1);
        Assert.Equal(3, app.Main.ConflictCount);
        Assert.Equal("Sync conflicts to decide: 2 in Personal Sync, 1 in Placement Sync", app.Main.ConflictsText);
        Assert.Equal(AppSection.Dashboard, app.Main.SelectedSection); // nothing opens by itself
    });

    [Fact]
    public Task APersonalSyncConflict_IsOneClickFromAnyPage_AndNothingIsDecided() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(personal: 2);
        string? shown = null;
        app.Main.Settings.SectionRequested += (_, name) => shown = name;
        app.Main.SelectedSection = AppSection.History;

        await app.Main.ReviewConflictsCommand.ExecuteAsync(null);

        Assert.Equal(AppSection.Settings, app.Main.SelectedSection);
        Assert.True(app.Main.Settings.IsReviewingConflicts);
        Assert.Equal("ConflictList", shown);
        Assert.Null(app.Conflicts.LastResolvedEntity);
    });

    [Fact]
    public Task APlacementSyncConflict_OpensItsReview_OverThePage() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(placement: 1);
        await app.Main.ReviewConflictsCommand.ExecuteAsync(null);
        Assert.True(app.Main.Settings.PlacementSync!.IsScreenOpen);
        Assert.Equal(AppSection.Dashboard, app.Main.SelectedSection);
    });

    [Fact]
    public Task WhenTheLastConflictIsGone_TheNumberGoesToo() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(personal: 1);
        var changed = new List<string?>();
        app.Main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        app.Conflicts.NextConflicts = [];
        app.Main.Settings.ShowCurrentConflicts();
        await app.Main.Settings.PendingConflictRefresh;
        Assert.False(app.Main.HasConflicts);
        Assert.Contains(nameof(MainViewModel.HasConflicts), changed);
    });

    [Fact]
    public Task AnOpenNote_IsNeverLeftBehindForAPersonalSyncConflict() => UiThreadPump.RunAsync(async () =>
    {
        var app = await OpenAsync(personal: 1);
        app.Main.ShowOperationalNotesSectionCommand.Execute(null);
        app.Main.Notes.NewNoteCommand.Execute(null);
        app.Main.Notes.EditorTitle = "Synthetic note";
        foreach (var command in new System.Windows.Input.ICommand[] { app.Main.ReviewConflictsCommand, app.Main.ShowMorningMessageSectionCommand })
        {
            command.Execute(null);
            Assert.True(app.Main.Question.IsOpen);
            app.Main.Question.KeepEditingCommand.Execute(null);
            await app.Main.Question.Pending;
            Assert.Equal((AppSection.OperationalNotes, "Synthetic note", true), (app.Main.SelectedSection, app.Main.Notes.EditorTitle, app.Main.Notes.IsEditing));
        }
    });

    public class StandIn : DispatchProxy
    {
        internal PlacementSyncOverview Now { get; set; } = new(PlacementSyncActivity.Disabled, false, null);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod!.ReturnType;
            return targetMethod.Name == "get_Current" ? Now
                : targetMethod.Name == "get_Workflow" ? Create<IPlacementSyncWorkflow, StandIn>()
                : type == typeof(Task) ? Task.CompletedTask
                : type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private sealed record Shell(MainViewModel Main, FakeAssociatePassdownService Passdowns, UnsavedTextProtectionTests.MessageStore Messages, FakePersonalSyncConflictResolutionService Conflicts)
    {
        public MorningMessageViewModel Message => Main.Associate.MorningMessage;
    }

    private static async Task<Shell> OpenAsync(int personal = 0, int placement = 0)
    {
        var clock = new FakeClock(Now);
        var passdowns = new FakeAssociatePassdownService { WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) };
        var messages = new UnsavedTextProtectionTests.MessageStore();
        var associate = new AssociateViewModel(passdowns, clock, autosaveDelay: new ManualDebounceScheduler().Delay, morningMessageStore: messages);
        await associate.PendingLoad;
        var conflicts = new FakePersonalSyncConflictResolutionService
        {
            NextConflicts = Enumerable.Range(1, personal)
                .Select(i => new SyncConflictSummary(SyncEntityType.AssociateDraft, $"2026-08-{i:00}", $"Synthetic {i}", false, false, Guid.NewGuid(), 1, Now, Now, false)).ToList(),
        };
        var coordinator = DispatchProxy.Create<IPlacementSyncCoordinator, StandIn>();
        if (placement > 0)
        {
            ((StandIn)(object)coordinator).Now = new(PlacementSyncActivity.ConflictsNeedReview, true, "/synthetic", placement);
        }

        var settings = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), conflicts, new FakePersonalSyncCoordinator(),
            placementSync: new PlacementSyncSettingsViewModel(coordinator, new FakeSyncFolderPicker(), new ImmediateUiDispatcher()));
        var main = new MainViewModel(
            new OperationsDashboardViewModel(new FakeOperationsDashboardService()), new OperationsCalendarViewModel(new FakeOperationsCalendarService(), clock), associate,
            new OperationalNotesViewModel(new FakeOperationalNotesService(), clock),
            new PassdownHistoryViewModel(new FakePassdownHistoryService(), new FakeFinalizedPassdownPdfRetrievalService()), settings);
        settings.ShowCurrentConflicts();
        await settings.PendingConflictRefresh;
        return new Shell(main, passdowns, messages, conflicts);
    }
}
