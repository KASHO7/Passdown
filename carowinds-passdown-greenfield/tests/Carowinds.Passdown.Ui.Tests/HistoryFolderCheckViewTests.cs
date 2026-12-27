using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.FakeHistoryFolderCheckService;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The finalized files in the sync folder, in Settings and History (docs/finalized-history-preservation.md, Stage 3A): above all, that nothing
/// is called in order that wasn't checked, and nothing a problem that wasn't seen twice.
/// </summary>
public class HistoryFolderCheckViewTests
{
    private const string AllFine = "No problems found";

    private static HistoryFolderCheckPresentation Build(HistoryFolderReport report, bool showAll = false) => HistoryFolderCheckPresentation.Build(report, CheckedAt.AddMinutes(5), showAll);

    [Fact]
    public void AllFine_IsSaidOnlyWithoutAnyReservation()
    {
        var fine = Build(Report());
        Assert.Equal((AllFine, "All 424 files checked · Checked Oct 17 at 10:50 AM ET", false, true), (fine.Text, fine.DetailText, fine.NeedsAttention, fine.CanCheck));

        HistoryFolderReport[] reservations =
        [
            Report() with { CheckedFileCount = 423 },
            Report() with { NewerVersionCount = 1 },
            Report(Finding(0, null, HistoryFolderFindingStatus.NeverSeen)),
            Report() with { UnknownNames = ["copy.pdf"] },
            Report(Finding(0, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting)),
            Report(Finding(0, null, HistoryFolderFindingStatus.Unavailable)),
            Report(Finding(0, HistoryFolderProblem.PdfUnknown)),
            Report() with { State = HistoryFolderCheckState.FolderUnavailable },
            Report() with { State = HistoryFolderCheckState.Failed },
            Report() with { FileCount = 0, CheckedFileCount = 0 },
            new(HistoryFolderCheckState.NotCheckedYet),
            new(HistoryFolderCheckState.FolderUnavailable),
            new(HistoryFolderCheckState.Failed),
            new(HistoryFolderCheckState.Off),
        ];
        Assert.All(reservations, report => Assert.NotEqual(AllFine, Build(report).Text));
    }

    [Theory]
    [InlineData("partial", "No problems in the files checked so far", "120 of 424 files checked")]
    [InlineData("cloud", "No problems in the files checked so far", "304 files are only in OneDrive and not opened, so that nothing is downloaded.")]
    [InlineData("waiting", "Being checked again", "1 date looked wrong once.")]
    [InlineData("unavailable", "No problems in the files checked so far", "1 date can't be checked right now.")]
    [InlineData("not here", AllFine, "2 dates are in the folder but not on this computer, although this computer sent them. The next sync takes them back.")]
    [InlineData("taken back", AllFine, "3 dates were taken back from the folder after this computer's data was lost or replaced by an older copy. Records that had never reached the folder can't be.")]
    [InlineData("held", AllFine, "2 dates had files in the folder whose record couldn't be taken back yet, and aren't finalized again automatically: October 1, 2026, October 2, 2026.")]
    [InlineData("pending", "Can't be checked right now", "Until then, past dates that may be among them aren't finalized automatically.")]
    [InlineData("never seen", "No problems in the files checked so far", "3 dates: recorded as synced, but no check has seen the files in this folder.")]
    [InlineData("anew", AllFine, "The sync folder was set up anew on Oct 16. What was in it before can't be checked.")]
    [InlineData("not saved", AllFine, "This result could not be saved on this computer.")]
    [InlineData("folder", "Can't be checked right now", "Last checked Oct 17 at 10:50 AM ET: no problems counted, all 424 files checked.")]
    [InlineData("failed", "The check didn't finish", "This is tried again.")]
    public void WhatIsNoCountedProblem_IsSaidBesideTheResult(string what, string text, string detail)
    {
        var shown = Build(what switch
        {
            "partial" => Report() with { CheckedFileCount = 120 },
            "cloud" => Report() with { CheckedFileCount = 120, CloudOnlyCount = 304 },
            "waiting" => Report(Finding(0, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting)),
            "unavailable" => Report(Finding(0, null, HistoryFolderFindingStatus.Unavailable)) with { CheckedFileCount = 423 },
            "not here" => Report() with { DatesNotHereCount = 2 },
            "taken back" => Report() with { RecoveredCount = 3 },
            "held" => Report() with { DatesHeld = [new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2)] },
            "pending" => new HistoryFolderReport(HistoryFolderCheckState.FolderUnavailable) { IsRecoveryPending = true },
            "never seen" => Report([.. Enumerable.Range(0, 3).Select(day => Finding(day, null, HistoryFolderFindingStatus.NeverSeen))]),
            "anew" => Report() with { SetUpAnewAtUtc = CheckedAt.AddDays(-1) },
            "not saved" => Report() with { MemoryProblem = HistoryFolderMemoryProblem.NotSaved },
            "folder" => Report() with { State = HistoryFolderCheckState.FolderUnavailable },
            _ => Report() with { State = HistoryFolderCheckState.Failed },
        });

        Assert.Equal((text, false), (shown.Text, shown.NeedsAttention));
        Assert.Contains(detail, shown.DetailText, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatWaited_IsSaidAlsoWhileTheFolderCannotBeRead()
    {
        var shown = Build(Report(Finding(0, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting)) with { State = HistoryFolderCheckState.FolderUnavailable });
        Assert.Contains("1 date looked wrong once.", shown.DetailText, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOldResult_IsCalledOld()
    {
        var shown = HistoryFolderCheckPresentation.Build(Report(), CheckedAt.AddHours(25));
        Assert.Equal("No problems found when last checked", shown.Text);
        Assert.Contains("more than a day old", shown.DetailText, StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_AreCountedByDate_AndNoneIsCalledDeletedOrRepaired()
    {
        var shown = Build(Report(
            Finding(0, HistoryFolderProblem.RecordMissing), Finding(0, HistoryFolderProblem.PdfUnknown), Finding(1, HistoryFolderProblem.PdfIncomplete, HistoryFolderFindingStatus.ConfirmedNotCheckable) with { Reason = HistoryFileUnchecked.Unavailable },
            Finding(2, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting), Finding(3, null, HistoryFolderFindingStatus.Unavailable)));

        Assert.Equal(("2 dates with a problem · 3 files", true, 5), (shown.Text, shown.NeedsAttention, shown.Entries.Count));
        Assert.Equal(["Friday, October 16, 2026", null, "Thursday, October 15, 2026", "Wednesday, October 14, 2026", "Tuesday, October 13, 2026"], shown.Entries.Select(entry => entry.DateText));
        Assert.Equal([true, true, true, false, false], shown.Entries.Select(entry => entry.IsCounted));
        Assert.EndsWith("it can't be checked right now.", shown.Entries[2].Text, StringComparison.Ordinal);
        Assert.Contains("That doesn't mean it is damaged.", shown.Entries[4].Text, StringComparison.Ordinal);
        Assert.Contains("Nothing in History was changed, and nothing is repaired automatically.", shown.ExplanationText, StringComparison.Ordinal);
        Assert.DoesNotContain(shown.Entries, entry => entry.Text.Contains("deleted", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("Friday, October 16, 2026, PDF doesn't match.", shown.Entries[1].AccessibleSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoProblemsOfOneRecord_DoNotContradictEachOther()
    {
        var shown = Build(Report(Finding(0, HistoryFolderProblem.PdfMissing, HistoryFolderFindingStatus.ConfirmedNotCheckable), Finding(0, HistoryFolderProblem.RecordMissing, HistoryFolderFindingStatus.Waiting)));
        Assert.StartsWith("The PDF isn't in the sync folder.", shown.Entries[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("can't be checked", shown.Entries[0].Text, StringComparison.Ordinal);
        Assert.Equal("1 date with a problem · 1 file", shown.Text);
    }

    [Theory]
    [InlineData(true, true, "This computer has the original PDF.")]
    [InlineData(true, false, "The right PDF is not on this computer.")]
    [InlineData(false, true, "Whose it is wasn't checked yet.")]
    public void AWrongPdf_SaysWhatIsKnownAboutIt(bool isOwnerChecked, bool isPdfHere, string text) =>
        Assert.Contains(text, Assert.Single(Build(Report(Finding(0, HistoryFolderProblem.PdfUnknown) with { IsOwnerChecked = isOwnerChecked, IsPdfHere = isPdfHere })).Entries).Text, StringComparison.Ordinal);

    [Fact]
    public void AnOwner_IsNamedByDateAndComputer()
    {
        var computer = Guid.Parse("7c41e0b2-0000-4000-8000-000000000001");
        var finding = Finding(0, HistoryFolderProblem.PdfOfOtherVersion) with { Owners = [new(new(2026, 10, 9), computer), new(new(2026, 10, 8), null)], Computer = computer };
        Assert.StartsWith("From computer 7c41e0b2: The file in the sync folder is the PDF of October 9, 2026 from computer 7c41e0b2 and October 8, 2026.", Assert.Single(Build(Report(finding)).Entries).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ManyDates_ShowFiveFirst_AndMostMissingShowsNoneFirst()
    {
        var report = Report([.. Enumerable.Range(0, 7).Select(day => Finding(day, HistoryFolderProblem.RecordMissing))]) with { MissingRecordCount = 7 };
        Assert.Equal((5, "Show all 7 dates"), (Build(report).Entries.Count, Build(report).ShowAllText));
        Assert.Equal((7, "Show fewer"), (Build(report, showAll: true).Entries.Count, Build(report, showAll: true).ShowAllText));

        var most = report with { MissingRecordCount = 187 };
        Assert.Equal(("Most History files aren't in the folder", true, 0, "Show all 7 dates"), (Build(most).Text, Build(most).NeedsAttention, Build(most).Entries.Count, Build(most).ShowAllText));
        Assert.StartsWith("187 of 212 known records are missing.", Build(most).DetailText, StringComparison.Ordinal);
        Assert.Equal(7, Build(most, showAll: true).Entries.Count);

        // A very long list has pages of a hundred dates; the count stays whole.
        var many = Report([.. Enumerable.Range(0, 412).Select(day => Finding(day, HistoryFolderProblem.PdfMissing))]);
        Assert.Equal(("412 dates with a problem · 412 files", "Show all 412 dates", null), (Build(many).Text, Build(many).ShowAllText, Build(many).PageText));
        var all = Build(many, showAll: true);
        Assert.Equal((100, "Show fewer", "1–100 of 412 dates"), (all.Entries.Count, all.ShowAllText, all.PageText));
    }

    [Fact]
    public void EveryDate_IsOnExactlyOnePage_CountedOnesFirst()
    {
        // 150 counted dates, all older than 120 that only can't be checked, and two files without a date.
        var report = Report(
            [.. Enumerable.Range(0, 120).Select(day => Finding(day, null, HistoryFolderFindingStatus.Unavailable)), .. Enumerable.Range(120, 150).Select(day => Finding(day, HistoryFolderProblem.PdfMissing))])
            with { UnknownNames = ["2026-10-01 copy.pdf", "notes.json"] };
        Assert.All(Build(report).Entries, entry => Assert.True(entry.IsCounted)); // also the first five

        var pages = Enumerable.Range(0, 3).Select(page => HistoryFolderCheckPresentation.Build(report, CheckedAt, showAll: true, page)).ToList();

        Assert.Equal(["1–100 of 272 dates and files", "101–200 of 272 dates and files", "201–272 of 272 dates and files"], pages.Select(page => page.PageText));
        Assert.Equal([(false, true), (true, true), (true, false)], pages.Select(page => (page.HasPreviousPage, page.HasNextPage)));
        var entries = pages.SelectMany(page => page.Entries).ToList();
        Assert.Equal((272, 272), (entries.Count, entries.Select(entry => entry.DateText).Distinct().Count()));
        Assert.Equal((150, true), (entries.TakeWhile(entry => entry.IsCounted).Count(), entries.Skip(150).All(entry => !entry.IsCounted)));
        Assert.Equal(["2026-10-01 copy.pdf", "notes.json"], entries.TakeLast(2).Select(entry => entry.DateText));
        Assert.All(pages, page => Assert.Equal("150 dates with a problem · 150 files", page.Text));
    }

    [Fact]
    public void SeveralReasonsForOneFile_AreOneFile()
    {
        var pdf = Finding(0, HistoryFolderProblem.PdfUnknown);
        var report = Report(pdf, pdf with { Problem = HistoryFolderProblem.PdfWithoutRecord }, Finding(0, HistoryFolderProblem.RecordMissing), Finding(1, HistoryFolderProblem.PdfMissing, HistoryFolderFindingStatus.Waiting));
        Assert.Equal((1, 2, 1), (report.ProblemDateCount, report.ProblemFileCount, report.WaitingDateCount));
    }

    [Fact]
    public void WhileTheFolderIsUnavailable_EveryCountedDateStaysReachable()
    {
        var report = Report([.. Enumerable.Range(0, 150).Select(day => Finding(day, HistoryFolderProblem.PdfMissing))]) with { State = HistoryFolderCheckState.FolderUnavailable };
        var first = Build(report);
        Assert.Equal(("Can't be checked right now", 5, "Show all 150 dates"), (first.Text, first.Entries.Count, first.ShowAllText));
        Assert.Contains("150 dates with a problem · 150 files.", first.DetailText, StringComparison.Ordinal);
        Assert.Equal(150, Enumerable.Range(0, 2).Sum(page => HistoryFolderCheckPresentation.Build(report, CheckedAt, showAll: true, page).Entries.Count));
    }

    [Fact]
    public void WhatIsOnlyKnownFromAName_IsSaidSo()
    {
        var never = Assert.Single(Build(Report(Finding(0, null, HistoryFolderFindingStatus.NeverSeen))).Entries);
        Assert.Equal(("Not seen here", false), (never.TagText, never.IsCounted));
        Assert.Contains("the app can't tell which", never.Text, StringComparison.Ordinal);
        foreach (var gone in new[] { false, true })
        {
            Assert.Contains("The date comes only from the file name.", Assert.Single(Build(Report(Finding(0, HistoryFolderProblem.PdfWithoutRecord) with { IsPdfGone = gone })).Entries).Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnotherWindowThatChecks_IsNamed()
    {
        var shown = Build(Report() with { IsRunning = true, IsCheckedElsewhere = true });
        Assert.StartsWith("Another window of the app is checking now.", shown.DetailText, StringComparison.Ordinal);
        Assert.False(shown.CanCheck);
        Assert.StartsWith("Another window of the app was still checking after some minutes, so this one stopped waiting.", Build(Report() with { IsCheckedElsewhere = true }).DetailText, StringComparison.Ordinal);
    }

    // ----- Settings -----

    private static async Task<PersonalSyncSettingsViewModel> SettingsAsync(IHistoryFolderCheckService? check)
    {
        var vm = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(),
            new FakePersonalSyncCoordinator(), uiDispatcher: new ImmediateUiDispatcher(), folderCheck: check, clock: new FakeClock(CheckedAt));
        await vm.PendingLoad;
        await vm.PendingFolderRefresh;
        return vm;
    }

    [Fact]
    public async Task Settings_FollowTheCheck_AndCheckAgainChecksOnce()
    {
        var check = new FakeHistoryFolderCheckService(Report(Finding(0, HistoryFolderProblem.PdfMissing))) { Next = Report() };
        var vm = await SettingsAsync(check);
        Assert.Equal(("1 date with a problem · 1 file", true), (vm.FolderCheck!.Text, vm.CheckFolderAgainCommand.CanExecute(null)));

        await vm.CheckFolderAgainCommand.ExecuteAsync(null);
        Assert.Equal((1, AllFine), (check.ManualChecks, vm.FolderCheck!.Text)); // the problem has cleared

        check.Set(Report() with { IsRunning = true });
        Assert.False(vm.CheckFolderAgainCommand.CanExecute(null));
        Assert.StartsWith("Checking now…", vm.FolderCheck!.DetailText, StringComparison.Ordinal);
        check.Set(new HistoryFolderReport(HistoryFolderCheckState.Off));
        Assert.Equal(("Not checked", false), (vm.FolderCheck!.Text, vm.CheckFolderAgainCommand.CanExecute(null)));
    }

    [Fact]
    public async Task Settings_ShowAllAndFewer()
    {
        var vm = await SettingsAsync(new FakeHistoryFolderCheckService(Report([.. Enumerable.Range(0, 7).Select(day => Finding(day, HistoryFolderProblem.PdfMissing))])));
        await vm.ToggleAllFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal(7, vm.FolderCheck!.Entries.Count);
        await vm.ToggleAllFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal(5, vm.FolderCheck!.Entries.Count);
    }

    [Fact]
    public async Task Settings_GoThroughThePages_AlsoWhenTheListGetsShorter()
    {
        HistoryFolderReport Missing(int dates) => Report([.. Enumerable.Range(0, dates).Select(day => Finding(day, HistoryFolderProblem.PdfMissing))]);
        var check = new FakeHistoryFolderCheckService(Missing(250));
        var vm = await SettingsAsync(check);
        Assert.Equal((false, false), Can());
        await vm.ToggleAllFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal((false, true), Can());
        await vm.NextFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal(("101–200 of 250 dates", (true, true)), (vm.FolderCheck!.PageText, Can()));
        await vm.NextFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal((50, (true, false)), (vm.FolderCheck!.Entries.Count, Can()));

        check.Set(Missing(150)); // a new result while the third page is open
        Assert.Equal(("101–150 of 150 dates", (true, false)), (vm.FolderCheck!.PageText, Can()));
        await vm.PreviousFolderDatesCommand.ExecuteAsync(null);
        Assert.Equal(("1–100 of 150 dates", (false, true)), (vm.FolderCheck!.PageText, Can()));
        check.Set(Missing(3));
        Assert.Equal((null, 3, (false, false)), (vm.FolderCheck!.PageText, vm.FolderCheck!.Entries.Count, Can()));

        (bool, bool) Can() => (vm.PreviousFolderDatesCommand.CanExecute(null), vm.NextFolderDatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task WithoutTheCheck_NothingIsAdded()
    {
        Assert.Null((await SettingsAsync(null)).FolderCheck);
        var screen = new FinalizedVersionReviewViewTests.Screen();
        screen.AddOwn();
        Assert.Null((await screen.OpenAsync()).FolderProblemText);
    }

    // ----- History -----

    [Fact]
    public async Task History_NamesOnlyCountedProblems_AndLeavesTheRecordsAsTheyAre()
    {
        var screen = new FinalizedVersionReviewViewTests.Screen();
        screen.AddOwn();
        screen.AddOwn(1);
        var check = new FakeHistoryFolderCheckService(Report(Finding(0, HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Waiting), Finding(1, null, HistoryFolderFindingStatus.Unavailable)));
        screen.FolderCheck = check;
        var vm = await screen.OpenAsync(new DateOnly(2026, 10, 16));
        await vm.PendingFolderRefresh;
        Assert.Equal((null, null), (vm.FolderProblemText, vm.SelectedFolderProblemText));

        check.Set(Report(Finding(0, HistoryFolderProblem.PdfUnknown)));
        Assert.Equal("Sync folder: 1 date with a problem (1 file)", vm.FolderProblemText);
        Assert.EndsWith("This computer has the original PDF. Nothing in History was changed.", vm.SelectedFolderProblemText, StringComparison.Ordinal);
        Assert.Equal((0, null, true), (vm.ReviewCount?.Text is null ? 0 : 1, vm.DetailErrorMessage, vm.OpenFinalPdfCommand.CanExecute(null)));

        vm.SelectedItem = vm.HistoryItems[1];
        Assert.Null(vm.SelectedFolderProblemText);
        check.Set(Report(Finding(1, HistoryFolderProblem.PdfMissing)) with { State = HistoryFolderCheckState.FolderUnavailable });
        Assert.Equal("Sync folder: 1 date with a problem (1 file) on Oct 17, can't be checked now", vm.FolderProblemText);
        Assert.NotNull(vm.SelectedFolderProblemText);

        check.Set(Report());
        Assert.Equal((null, null), (vm.FolderProblemText, vm.SelectedFolderProblemText));
    }

    [Fact]
    public async Task Details_OpensSettingsAtTheList()
    {
        var screen = new FinalizedVersionReviewViewTests.Screen { FolderCheck = new FakeHistoryFolderCheckService(Report(Finding(0, HistoryFolderProblem.PdfMissing))) };
        screen.AddOwn();
        var history = await screen.OpenAsync();
        var settings = await SettingsAsync(screen.FolderCheck);
        var main = new MainViewModel(new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
            new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(DateTimeOffset.UnixEpoch)),
            new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(DateTimeOffset.UnixEpoch)),
            new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(DateTimeOffset.UnixEpoch)), history, settings);
        string? asked = null;
        settings.SectionRequested += (_, section) => asked = section;
        main.SelectedSection = AppSection.History;

        history.OpenFolderDetailsCommand.Execute(null);

        Assert.Equal((AppSection.Settings, "HistoryFolderRow"), (main.SelectedSection, asked));
    }
}
