using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Finalized versions of other computers in History and Settings (docs/finalized-history-preservation.md): what is counted and shown, which text
/// and PDF belong to a choice, and what is said when something fails. The real lists are tested in Phase15ERealWindowLayoutTests.
/// </summary>
public class FinalizedVersionReviewViewTests
{
    private static readonly DateOnly Day = new(2026, 10, 16);
    private static readonly Guid Computer = Guid.Parse("7c41e0b2-0000-4000-8000-000000000001");

    internal sealed class Screen
    {
        public FakePassdownHistoryService History { get; } = new();
        public FakeFinalizedVersionReviewService Versions { get; } = new();
        public FakeFinalizedPassdownPdfRetrievalService OwnPdfs { get; } = new();
        public FakeFinalizedPdfLauncher Launcher { get; } = new();
        public FakePdfSaveFilePicker Picker { get; } = new();
        public FakePersonalSyncCoordinator Coordinator { get; } = new();
        public IHistoryFolderCheckService? FolderCheck { get; set; }
        public PassdownHistoryViewModel Vm { get; private set; } = null!;

        public FinalizedPassdownSnapshot AddOwn(int daysBefore = 0)
        {
            var text = Text(daysBefore);
            var summary = new FinalizedPassdownSummary(text.PassdownDate, new DateTimeOffset(2026, 10, 17, 10, 2, 0, TimeSpan.Zero), FinalizationOrigin.Scheduled, true, 100);
            History.Summaries.Add(summary);
            History.Details[text.PassdownDate] = new PassdownHistoryDetail(summary, text, null);
            Versions.Own[text.PassdownDate] = text;
            return text;
        }

        public IUiDispatcher Dispatcher { get; init; } = new ImmediateUiDispatcher();

        public async Task<PassdownHistoryViewModel> OpenAsync(DateOnly? select = null)
        {
            Vm = new PassdownHistoryViewModel(History, OwnPdfs, null, Picker, Launcher, Versions, Coordinator, Dispatcher, FolderCheck);
            await Vm.PendingLoad;
            if (select is { } date)
            {
                Vm.SelectedItem = Vm.HistoryItems.Single(item => item.PassdownDate == date);
                await Vm.PendingDetailLoad;
            }

            return Vm;
        }

        public async Task ChooseAsync(long? versionId)
        {
            Vm.SelectedVersion = Vm.Versions.Single(version => version.Review?.VersionId == versionId);
            await Vm.PendingDetailLoad;
        }
    }

    internal static FinalizedPassdownSnapshot Text(int daysBefore = 0, params string[] notes) => new(
        FinalizedPassdownSnapshot.CurrentSchemaVersion, Day.AddDays(-daysBefore), "Synthetic day",
        new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "10:00 AM - 9:00 PM", "Open", null, null, null, null),
        new FinalizedAttendanceSnapshot(12000, 500), new FinalizedEarlyRideTimeSnapshot(false, null, []), new FinalizedDailyFeatureSnapshot(null, null),
        notes.Length == 0 ? ["Synthetic own note"] : notes, [], false, "Oct 17 • 6:02 AM");

    private static string Line(PassdownHistorySummaryPresentation item) => item.OtherVersionsText + item.ToReviewText;

    // ------------------------------------------------------------------ list, count and finding

    [Fact]
    public async Task List_NamesOtherVersionsOfEachDate_AndCountsOnlyWhatIsToReview()
    {
        var screen = new Screen();
        for (var day = 0; day < 5; day++)
        {
            screen.AddOwn(day);
        }

        screen.Versions.Add(Text(0, "Other"));
        screen.Versions.Add(Text(1, "One"));
        screen.Versions.Add(Text(1, "Two"));
        screen.Versions.Add(Text(1) with { GeneratedAtText = "later" });
        screen.Versions.Add(Text(2, "Seen"), reviewedAtUtc: DateTimeOffset.UnixEpoch);
        screen.Versions.Add(Text(3) with { GeneratedAtText = "later" });
        screen.Versions.Add(Text(5), FinalizedVersionPdfState.Missing);
        screen.Versions.Add(Text(6), FinalizedVersionPdfState.Missing);
        screen.Versions.Add(Text(6, "Another"), FinalizedVersionPdfState.Unverified);
        var vm = await screen.OpenAsync();

        Assert.Equal(
            ["1 other version · To review", "3 other versions · 2 to review", "1 other version · Reviewed", "1 other version · Same content", "", "", "2 versions"],
            vm.HistoryItems.Select(Line));
        Assert.Equal("5 records · 2 waiting", vm.RecordCountText);
        Assert.Equal(("3 other versions to review", "on 2 dates · 6 more kept", true), (vm.ReviewCount!.Text, vm.ReviewCount.DetailText, vm.ShowReviewCount));
        var waiting = vm.HistoryItems[5];
        Assert.Equal(("Not in History yet · Waiting for its PDF", "No PDF yet", true), (waiting.ListDetailText, waiting.PdfTagText, waiting.IsWaiting));

        vm.ToggleOnlyToReviewCommand.Execute(null);
        Assert.Equal([Day, Day.AddDays(-1)], vm.HistoryItems.Select(item => item.PassdownDate));
        Assert.Equal("Show all", vm.ShowOnlyToReviewText);
        vm.ToggleOnlyToReviewCommand.Execute(null);
        Assert.Equal(7, vm.HistoryItems.Count);
        vm.ShowOtherVersionsCommand.Execute(null);
        Assert.Equal(6, vm.HistoryItems.Count); // all but the date with nothing beside its record
        Assert.False(vm.IsAllOriginsSelected);
        vm.SetOriginFilterCommand.Execute(null);
        Assert.Equal((7, true), (vm.HistoryItems.Count, vm.IsAllOriginsSelected));
        foreach (var (search, count) in new[] { ("reviewed", 1), ("same content", 2), ("waiting", 2), ("not verified", 1), ("other version", 6) })
        {
            vm.SearchText = search;
            Assert.True(count == vm.HistoryItems.Count, $"{search}: {vm.HistoryItems.Count}");
        }
    }

    [Fact]
    public async Task NothingToReview_StillLeadsToWhatIsKept()
    {
        var screen = new Screen();
        screen.AddOwn();
        screen.AddOwn(1);
        screen.Versions.Add(Text(0, "Seen"), reviewedAtUtc: DateTimeOffset.UnixEpoch);
        var vm = await screen.OpenAsync();
        Assert.Equal((false, true), (vm.ShowReviewCount, vm.HasOtherVersions));
        Assert.Equal(("No versions to review", "1 other version kept in History."), (vm.ReviewCount!.Text, vm.ReviewCount.DetailText));
        vm.ShowOtherVersionsCommand.Execute(null);
        Assert.Equal(Day, Assert.Single(vm.HistoryItems).PassdownDate);
        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(2, vm.HistoryItems.Count);
    }

    [Fact]
    public async Task WithoutOtherVersions_NothingIsAdded()
    {
        var screen = new Screen();
        screen.AddOwn();
        var vm = await screen.OpenAsync(Day);
        Assert.Equal((null, false, false, false, "1 record"), (vm.ReviewCount, vm.ShowReviewCount, vm.HasOtherVersions, vm.ShowVersions, vm.RecordCountText));
        Assert.Equal((true, "PDF available", null), (vm.SelectedVersion!.IsRecordInHistory, vm.PdfStatusText, vm.MarkText));
        Assert.Equal("Finalized Oct 17, 2026 at 6:02 AM ET · Scheduled · Original saved record", vm.SelectedVersion.HeaderText);
        Assert.Equal(("FINALIZED ASSOCIATE PASSDOWN", "Scheduled", "Read-only historical snapshot."), (vm.SelectedVersion.EyebrowText, vm.SelectedVersion.OriginText, vm.SelectedVersion.NoticeTitle));
        Assert.Contains("never updated with today's prices", vm.SelectedVersion.NoticeText, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ texts of an entry

    [Fact]
    public async Task EachVersion_SaysWhatDiffers_WhereItCameFrom_AndWhatItsPdfIs()
    {
        var screen = new Screen();
        var own = screen.AddOwn();
        var several = screen.Versions.Add(own with { Attendance = new FinalizedAttendanceSnapshot(1, 2), HasUnverifiedProductPricing = true, OperationalNotes = [] }, computer: Computer);
        var same = screen.Versions.Add(own with { GeneratedAtText = "later" }, FinalizedVersionPdfState.Missing);
        var newer = screen.Versions.Add(own with { SchemaVersion = FinalizedPassdownSnapshot.CurrentSchemaVersion + 1 }, FinalizedVersionPdfState.Unverified, origin: FinalizationOrigin.Recovery);
        var late = screen.Versions.Add(own with { OperationalNotes = [] }, reviewedAtUtc: new DateTimeOffset(2026, 10, 18, 12, 0, 0, TimeSpan.Zero), pdfArrivedUtc: new DateTimeOffset(2026, 10, 19, 13, 5, 0, TimeSpan.Zero));
        var vm = await screen.OpenAsync(Day);
        FinalizedVersionPresentation Version(long id) => vm.Versions.Single(version => version.Review?.VersionId == id);

        Assert.Equal("Versions of this date · 5", vm.VersionsTitle);
        Assert.True(vm.Versions[0].IsRecordInHistory);
        Assert.Equal(("From computer 7c41e0b2", "Different in: Attendance, Price check note, Operational notes", "To review", "PDF"),
            (Version(several).TitleText, Version(several).DifferenceText, Version(several).StateText, Version(several).PdfTagText));
        Assert.Contains(Computer.ToString(), Version(several).ComputerText, StringComparison.Ordinal);
        Assert.Equal(("Computer not known", "Same content", "No PDF yet"), (Version(same).TitleText, Version(same).StateText, Version(same).PdfTagText));
        Assert.Contains("creation time", Version(same).DifferenceText, StringComparison.Ordinal);
        Assert.Equal(("The texts can't be compared.", "To review", "PDF not verified"), (Version(newer).DifferenceText, Version(newer).StateText, Version(newer).PdfTagText));
        Assert.Contains("Recovery", Version(newer).FinalizedText, StringComparison.Ordinal);
        Assert.Contains("can't be opened", Version(newer).NoticeText, StringComparison.Ordinal);
        Assert.Equal(("Reviewed", "Reviewed Oct 18"), (Version(late).StateText, Version(late).StateChipText));
        Assert.StartsWith("PDF arrived later, ", Version(late).PdfArrivedText, StringComparison.Ordinal);
        Assert.Null(Version(several).PdfArrivedText);
        Assert.Contains("To review", Version(several).AccessibleSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWaitingDate_ShowsItsText_AndJoinsHistoryByItself()
    {
        var screen = new Screen();
        var id = screen.Versions.Add(Text(0, "Waiting text"), FinalizedVersionPdfState.Missing);
        var vm = await screen.OpenAsync(Day);
        Assert.Equal(("Version from another computer", id, null), (vm.VersionsTitle, vm.SelectedVersion!.Review!.VersionId, vm.MarkText));
        Assert.Equal(["Waiting text"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
        Assert.Empty(screen.History.GetCalls);
        Assert.False(vm.OpenFinalPdfCommand.CanExecute(null));
        Assert.Contains("joins History by itself", vm.SelectedVersion.NoticeText, StringComparison.Ordinal);
        Assert.Null(vm.ReviewCount!.NeedsAttention ? "counted" : null);
    }

    [Fact]
    public async Task AWaitingDateWhosePdfIsKept_DoesNotSayItWaitsForThePdf()
    {
        var screen = new Screen();
        var id = screen.Versions.Add(Text(0, "Waiting text"));
        var vm = await screen.OpenAsync(Day);
        Assert.Equal(("Not in History yet", "PDF", true), (vm.SelectedItem!.ListDetailText, vm.SelectedItem.PdfTagText, vm.SelectedItem.IsWaiting));
        Assert.DoesNotContain("hasn't", vm.SelectedVersion!.NoticeText, StringComparison.Ordinal);
        await vm.OpenFinalPdfCommand.ExecuteAsync(null);
        AssertPdf(id, Assert.Single(screen.Launcher.Calls));
    }

    [Fact]
    public async Task ASingleWaitingVersion_IsFoundAndNamesItsPdf()
    {
        var screen = new Screen();
        screen.Versions.Add(Text(0, "Waiting text"), FinalizedVersionPdfState.Unverified, Computer);
        var vm = await screen.OpenAsync();
        var item = Assert.Single(vm.HistoryItems);
        Assert.Equal(("Not in History yet · PDF not verified", "PDF not verified", "PDF not verified", null), (item.ListDetailText, item.PdfTagText, item.PdfAvailabilityText, item.OtherVersionsText));
        foreach (var search in new[] { "not verified", "7c41e0b2", "other version", "not in history", "waiting" })
        {
            vm.SearchText = search;
            Assert.True(vm.HistoryItems.Count == 1, search);
        }
    }

    [Theory]
    [InlineData(1, "Same record number as October 15, 2026", "NOT IN HISTORY")]
    [InlineData(2, "Same record number as October 15, 2026 · Same text as the record of this date", "OTHER VERSION OF THIS PASSDOWN")]
    [InlineData(3, "Same record number as October 15, 2026 · Different in: Operational notes", "OTHER VERSION OF THIS PASSDOWN")]
    public async Task ATakenRecordNumber_IsCounted_NamesTheOtherDate_AndCanBeMarked(int kind, string difference, string eyebrow)
    {
        var screen = new Screen();
        screen.AddOwn(1);
        var text = kind == 1 ? Text(0, "Sent") : screen.AddOwn();
        var id = screen.Versions.Add(kind == 3 ? text with { OperationalNotes = ["Sent"] } : text, computer: Computer, numberUsedOn: Day.AddDays(-1));
        var vm = await screen.OpenAsync();
        Assert.Equal(("1 other version to review", "on 1 date", true), (vm.ReviewCount!.Text, vm.ReviewCount.DetailText, vm.ShowReviewCount));
        Assert.Equal(kind == 1 ? "1 record · 1 not in History" : "2 records", vm.RecordCountText);
        vm.ToggleOnlyToReviewCommand.Execute(null);
        Assert.Equal(Day, Assert.Single(vm.HistoryItems).PassdownDate);
        vm.ShowOtherVersionsCommand.Execute(null);
        var item = Assert.Single(vm.HistoryItems);
        Assert.Equal((kind == 1 ? "1 version · To review" : "1 other version · To review", false), (Line(item), item.IsWaiting));
        Assert.Contains("To review", item.AccessibleSummary, StringComparison.Ordinal);
        if (kind == 1)
        {
            Assert.Equal(("Not in History · Record number already used", "PDF"), (item.ListDetailText, item.PdfTagText));
        }

        vm.SearchText = "same record number october 15";
        Assert.Single(vm.HistoryItems);
        vm.SelectedItem = vm.HistoryItems[0];
        await vm.PendingDetailLoad;
        await screen.ChooseAsync(id);
        var version = vm.SelectedVersion!;
        Assert.Equal((difference, "To review", eyebrow), (version.DifferenceText, version.StateText, version.EyebrowText));
        Assert.Equal("Its record number already belongs to the record of October 15, 2026.", version.NoticeTitle);
        Assert.Contains("can't join History", version.NoticeText, StringComparison.Ordinal);
        Assert.DoesNotContain("by itself", version.NoticeText, StringComparison.Ordinal);
        Assert.Equal((Day, kind == 2 ? "Synthetic own note" : "Sent"), (vm.SelectedDetail!.Snapshot!.PassdownDate, vm.SelectedDetail.Snapshot.OperationalNotes[0]));
        await vm.OpenFinalPdfCommand.ExecuteAsync(null);
        AssertPdf(id, Assert.Single(screen.Launcher.Calls));
        Assert.Empty(screen.OwnPdfs.Calls);

        Assert.Equal("Mark as Reviewed", vm.MarkText);
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.Equal(("No versions to review", "Mark as Not Reviewed", "Reviewed"), (vm.ReviewCount!.Text, vm.MarkText, vm.SelectedVersion!.StateText));
        Assert.Equal(kind == 1 ? "1 version · Reviewed" : "1 other version · Reviewed", Line(Assert.Single(vm.HistoryItems)));
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.Equal(("1 other version to review", "Mark as Reviewed"), (vm.ReviewCount!.Text, vm.MarkText));
    }

    [Fact]
    public async Task ADateWithAWaitingVersionAndATakenNumber_ShowsBoth()
    {
        var screen = new Screen();
        screen.Versions.Add(Text(0, "Waits"), FinalizedVersionPdfState.Missing);
        screen.Versions.Add(Text(0, "Taken"), numberUsedOn: Day.AddDays(-1));
        var vm = await screen.OpenAsync();
        var item = Assert.Single(vm.HistoryItems);
        Assert.Equal(("Not in History yet · Waiting for its PDF", "2 versions · 1 to review", "No PDF yet", true), (item.ListDetailText, Line(item), item.PdfTagText, item.IsWaiting));
        Assert.Equal(("0 records · 1 waiting", "1 other version to review", "on 1 date · 1 more kept"), (vm.RecordCountText, vm.ReviewCount!.Text, vm.ReviewCount.DetailText));
        Assert.Contains("joins History by itself", item.Versions[0].NoticeText, StringComparison.Ordinal);
        Assert.Equal(["Same record number as October 15, 2026"], item.Versions.Select(version => version.DifferenceText).OfType<string>());
    }

    [Fact]
    public async Task ScheduledAgainstRecoveryOfOneRecord_IsShown_AndNotCounted()
    {
        var screen = new Screen();
        var id = screen.Versions.Add(screen.AddOwn(), origin: FinalizationOrigin.Recovery, onlyOrigin: true);
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        Assert.Equal(("No versions to review", "Same content", null), (vm.ReviewCount!.Text, vm.SelectedVersion!.StateText, vm.MarkText));
        Assert.Equal("Same text, record number and PDF. Only Scheduled or Recovery differs.", vm.SelectedVersion.DifferenceText);
        Assert.EndsWith("Recovery", vm.SelectedVersion.FinalizedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScheduledAgainstRecoveryOfTwoRecords_IsNotSaidToBeOnlyTheTimeOrTheStyle()
    {
        var screen = new Screen();
        var id = screen.Versions.Add(screen.AddOwn(), origin: FinalizationOrigin.Recovery);
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        Assert.Equal(("Same content", "Same text. Only the creation time, Scheduled or Recovery, and the PDF's style can differ."), (vm.SelectedVersion!.StateText, vm.SelectedVersion.DifferenceText));
    }

    // ------------------------------------------------------------------ PDF of the choice

    private static void AssertPdf(long versionId, (byte[] Bytes, string Name) file)
    {
        Assert.Equal(FakeFinalizedVersionReviewService.Pdf(versionId), file.Bytes);
        Assert.Equal($"version-{versionId}.pdf", file.Name);
    }

    [Fact]
    public async Task OpenAndSave_UseThePdfOfTheChosenVersion_AndOfNoOther()
    {
        var screen = new Screen();
        screen.AddOwn();
        var (one, two) = (screen.Versions.Add(Text(0, "One")), screen.Versions.Add(Text(0, "Two")));
        var vm = await screen.OpenAsync(Day);
        foreach (var id in new[] { one, two })
        {
            await screen.ChooseAsync(id);
            await vm.OpenFinalPdfCommand.ExecuteAsync(null);
            await vm.SavePdfCopyCommand.ExecuteAsync(null);
            AssertPdf(id, screen.Launcher.Calls[^1]);
            AssertPdf(id, screen.Picker.Calls[^1]);
        }

        Assert.Empty(screen.OwnPdfs.Calls);
        await screen.ChooseAsync(null);
        await vm.OpenFinalPdfCommand.ExecuteAsync(null);
        await vm.SavePdfCopyCommand.ExecuteAsync(null);
        Assert.Equal([Day, Day], screen.OwnPdfs.Calls);
        Assert.Equal([one, one, two, two], screen.Versions.PdfCalls);
        Assert.Equal("Carowinds-Operations-2026-10-16.pdf", screen.Launcher.Calls[^1].SuggestedFileName);
    }

    [Fact]
    public async Task WhileAnotherVersionLoads_NoPdfCanBeOpened()
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"), FinalizedVersionPdfState.Missing);
        var vm = await screen.OpenAsync(Day);
        Assert.True(vm.OpenFinalPdfCommand.CanExecute(null));
        var gate = new TaskCompletionSource();
        screen.Versions.GetGate = _ => gate.Task;
        vm.SelectedVersion = vm.Versions[1];
        Assert.False(vm.OpenFinalPdfCommand.CanExecute(null));
        Assert.False(vm.SavePdfCopyCommand.CanExecute(null));
        await vm.OpenFinalPdfCommand.ExecuteAsync(null);
        await vm.SavePdfCopyCommand.ExecuteAsync(null);
        gate.SetResult();
        await vm.PendingDetailLoad;
        Assert.Equal((id, false), (vm.SelectedVersion!.Review!.VersionId, vm.OpenFinalPdfCommand.CanExecute(null)));
        Assert.Empty(screen.Launcher.Calls);
        Assert.Empty(screen.Picker.Calls);
        Assert.Empty(screen.OwnPdfs.Calls);
    }

    [Fact]
    public async Task AChoiceMadeWhileAPdfIsRead_ChangesNeitherThePdfNorTheOtherPage()
    {
        var screen = new Screen();
        screen.AddOwn();
        var (one, two) = (screen.Versions.Add(Text(0, "One")), screen.Versions.Add(Text(0, "Two")));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(one);
        var gate = new TaskCompletionSource();
        screen.Versions.PdfGate = () => gate.Task;
        var saving = vm.SavePdfCopyCommand.ExecuteAsync(null);
        await screen.ChooseAsync(two);
        gate.SetResult();
        await saving;
        AssertPdf(one, Assert.Single(screen.Picker.Calls));
        Assert.Null(vm.PdfActionMessage); // "PDF saved." would be read as being about the other one
        Assert.Equal(["Two"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
    }

    [Fact]
    public async Task ThePdf_FollowsTheTextOnThePage_EvenWithoutAChoice()
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        vm.SelectedVersion = null;
        await vm.OpenFinalPdfCommand.ExecuteAsync(null);
        AssertPdf(id, Assert.Single(screen.Launcher.Calls));
        Assert.Empty(screen.OwnPdfs.Calls);
    }

    [Theory]
    [InlineData(1, "PDF not received yet")]
    [InlineData(2, "PDF not verified")]
    [InlineData(3, "PDF not verified")]
    public async Task WithoutTheDeclaredPdf_NothingIsOffered_AndNothingIsTakenInstead(int kind, string status)
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"), kind switch { 1 => FinalizedVersionPdfState.Missing, 2 => FinalizedVersionPdfState.Unverified, _ => FinalizedVersionPdfState.Kept });
        if (kind == 3)
        {
            screen.Versions.DamagedPdfs.Add(id); // only seen when it is read
        }

        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        Assert.Equal((status, false, false), (vm.PdfStatusText, vm.OpenFinalPdfCommand.CanExecute(null), vm.SavePdfCopyCommand.CanExecute(null)));
        Assert.Equal(["One"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
        Assert.Empty(screen.OwnPdfs.Calls);
    }

    // ------------------------------------------------------------------ the mark

    [Fact]
    public async Task Mark_IsShownOnceStored_AndCanBeTakenBack()
    {
        var screen = new Screen();
        screen.AddOwn();
        var (one, two) = (screen.Versions.Add(Text(0, "One")), screen.Versions.Add(Text(0, "Two")));
        var vm = await screen.OpenAsync(Day);
        Assert.Null(vm.MarkText);
        vm.ToggleOnlyToReviewCommand.Execute(null);
        await screen.ChooseAsync(one);
        Assert.Equal("Mark as Reviewed", vm.MarkText);
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.Equal((true, false), (screen.Versions.IsMarked(one), screen.Versions.IsMarked(two)));
        Assert.Equal(("Mark as Not Reviewed", "Marked as reviewed on this computer.", one), (vm.MarkText, vm.ReviewMessage, vm.SelectedVersion!.Review!.VersionId));
        Assert.Equal("1 other version to review", vm.ReviewCount!.Text);

        await screen.ChooseAsync(two);
        Assert.Null(vm.ReviewMessage);
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.Equal((Day, two), (Assert.Single(vm.HistoryItems).PassdownDate, vm.SelectedVersion!.Review!.VersionId)); // still there, to take it back
        Assert.Equal(("No versions to review", true, "Show all"), (vm.ReviewCount!.Text, vm.ShowReviewCount, vm.ShowOnlyToReviewText));
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.False(screen.Versions.IsMarked(two));
        Assert.Equal("1 other version to review", vm.ReviewCount!.Text);
    }

    [Theory]
    [InlineData(false, false, "The mark could not be saved. Try again.", "Mark as Reviewed")]
    [InlineData(true, false, "Marked as reviewed on this computer.", "Mark as Not Reviewed")]
    [InlineData(false, true, "It is not certain whether the mark was saved. Open History again to check it.", "Mark as Reviewed")]
    public async Task AMarkThatFails_IsNotShownAsSet(bool storedAnyway, bool readingFailsToo, string message, string button)
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        screen.Versions.MarkException = new InvalidOperationException("Synthetic");
        screen.Versions.StoresDespiteException = storedAnyway;
        screen.Versions.OverviewException = readingFailsToo ? new InvalidOperationException("Synthetic") : null;
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.Equal((message, button, false), (vm.ReviewMessage, vm.MarkText, vm.IsMarking));
        Assert.Equal(["One"], vm.SelectedDetail!.Snapshot!.OperationalNotes);

        (screen.Versions.MarkException, screen.Versions.OverviewException) = (null, null);
        if (!storedAnyway)
        {
            await vm.ToggleReviewedCommand.ExecuteAsync(null);
            Assert.True(screen.Versions.IsMarked(id));
        }
    }

    [Fact]
    public async Task AStoredMarkThatCannotBeReadBack_IsNotCalledUncertain()
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        screen.Versions.OverviewException = new InvalidOperationException("Synthetic");
        await vm.ToggleReviewedCommand.ExecuteAsync(null);
        Assert.True(screen.Versions.IsMarked(id));
        Assert.Equal("The mark was saved, but History could not be read again. Open it again to see the mark.", vm.ReviewMessage);
        screen.Versions.OverviewException = null;
        await SyncEndsAsync(screen);
        Assert.Equal("Mark as Not Reviewed", vm.MarkText);
    }

    [Fact]
    public async Task ASyncAndAnotherChoiceDuringAMark_MixNothingUp()
    {
        var screen = new Screen();
        screen.AddOwn();
        var (one, two) = (screen.Versions.Add(Text(0, "One")), screen.Versions.Add(Text(0, "Two")));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(one);
        var gate = new TaskCompletionSource();
        screen.Versions.OverviewGate = () => gate.Task;
        var marking = vm.ToggleReviewedCommand.ExecuteAsync(null);
        await vm.ToggleReviewedCommand.ExecuteAsync(null); // a second press meanwhile does nothing
        await screen.ChooseAsync(two);
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate });
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate });
        gate.SetResult();
        await marking;
        await vm.PendingLoad;
        await vm.PendingDetailLoad;
        Assert.Equal((true, false, false), (screen.Versions.IsMarked(one), screen.Versions.IsMarked(two), vm.IsMarking));
        Assert.Equal((two, "Mark as Reviewed", null, "1 other version to review"), (vm.SelectedVersion!.Review!.VersionId, vm.MarkText, vm.ReviewMessage, vm.ReviewCount!.Text));
        Assert.Equal(["Two"], vm.SelectedDetail!.Snapshot!.OperationalNotes);
    }

    [Fact]
    public async Task APdfThatArrivesForAReviewedVersion_IsShown_AndTheMarkStays()
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"), FinalizedVersionPdfState.Missing, reviewedAtUtc: DateTimeOffset.UnixEpoch);
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        Assert.False(vm.OpenFinalPdfCommand.CanExecute(null));
        screen.Versions.PdfArrives(id, new DateTimeOffset(2026, 10, 19, 13, 5, 0, TimeSpan.Zero));
        await SyncEndsAsync(screen);
        Assert.Equal((id, "Reviewed", "PDF available", true), (vm.SelectedVersion!.Review!.VersionId, vm.SelectedVersion.StateText, vm.PdfStatusText, vm.OpenFinalPdfCommand.CanExecute(null)));
        Assert.NotNull(vm.SelectedVersion.PdfArrivedText);
        Assert.Equal((2, "No versions to review"), (vm.Versions.Count, vm.ReviewCount!.Text));
    }

    // ------------------------------------------------------------------ reading again

    private static async Task SyncEndsAsync(Screen screen)
    {
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate });
        await screen.Vm.PendingLoad;
        await screen.Vm.PendingDetailLoad;
    }

    [Fact]
    public async Task AfterASync_NewVersionsAppear_AndTheChoiceSearchAndFilterStay()
    {
        var screen = new Screen();
        screen.AddOwn();
        screen.AddOwn(1);
        var id = screen.Versions.Add(Text(0, "One"));
        var vm = await screen.OpenAsync(Day);
        await screen.ChooseAsync(id);
        vm.SearchText = "october 16";
        var rows = vm.HistoryItems;
        var detail = vm.SelectedDetail;
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { IsSyncRunning = true });
        await vm.PendingLoad;
        Assert.Equal(1, screen.Versions.OverviewCalls);
        await SyncEndsAsync(screen);
        Assert.Equal(2, screen.Versions.OverviewCalls);
        Assert.Same(rows, vm.HistoryItems); // nothing new: nothing moves

        screen.Versions.Add(Text(0, "Two"));
        await SyncEndsAsync(screen);
        Assert.NotSame(rows, vm.HistoryItems);
        Assert.Equal((id, 3, "october 16", "2 other versions to review"), (vm.SelectedVersion!.Review!.VersionId, vm.Versions.Count, vm.SearchText, vm.ReviewCount!.Text));
        Assert.Same(detail, vm.SelectedDetail); // the page didn't load again
        Assert.Same(vm.HistoryItems.Single(), vm.SelectedItem);
    }

    [Fact]
    public async Task ACountThatCannotBeRead_IsNotZero_AndHidesNoRow()
    {
        var screen = new Screen();
        screen.AddOwn();
        screen.Versions.Add(Text(0, "One"));
        screen.Versions.OverviewException = new InvalidOperationException("Synthetic");
        var vm = await screen.OpenAsync();
        Assert.Equal(("Other versions could not be read", true, null), (vm.ReviewCount!.Text, vm.ShowReviewCount, vm.ShowOnlyToReviewText));
        Assert.Single(vm.HistoryItems);
        Assert.Null(vm.ListErrorMessage);

        screen.Versions.OverviewException = null;
        await SyncEndsAsync(screen);
        Assert.Equal("1 other version to review", vm.ReviewCount!.Text);
        screen.Versions.OverviewException = new InvalidOperationException("Synthetic");
        await SyncEndsAsync(screen);
        Assert.Equal("Other versions could not be read", vm.ReviewCount!.Text);
        Assert.Equal("1 other version · To review", Line(vm.HistoryItems[0])); // what was read before

        screen.Versions.OverviewException = null;
        screen.History.ListException = new InvalidOperationException("Synthetic");
        await SyncEndsAsync(screen);
        Assert.Single(vm.HistoryItems);
        Assert.Equal("Other versions could not be read", vm.ReviewCount!.Text);
    }

    private sealed class CollectingDispatcher : IUiDispatcher
    {
        public List<Action> Posted { get; } = [];

        public void Post(Action action) => Posted.Add(action);
    }

    [Fact]
    public async Task TheEndOfASync_IsHandledOnTheScreensThread()
    {
        var dispatcher = new CollectingDispatcher();
        var screen = new Screen { Dispatcher = dispatcher };
        screen.AddOwn();
        var vm = await screen.OpenAsync();
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial);
        Assert.Equal(1, screen.Versions.OverviewCalls);
        Assert.Single(dispatcher.Posted)();
        await vm.PendingLoad;
        Assert.Equal(2, screen.Versions.OverviewCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryThatFailedAtFirst_IsReadLater(bool cancelled)
    {
        var screen = new Screen();
        screen.AddOwn();
        screen.History.ListException = cancelled ? new OperationCanceledException("Synthetic") : new InvalidOperationException("Synthetic");
        var vm = await screen.OpenAsync();
        Assert.NotNull(vm.ListErrorMessage);
        screen.History.ListException = null;
        await SyncEndsAsync(screen);
        Assert.Null(vm.ListErrorMessage);
        Assert.Single(vm.HistoryItems);
    }

    // ------------------------------------------------------------------ Settings

    private static async Task<PersonalSyncSettingsViewModel> SettingsAsync(Screen screen, FakePersonalSyncConflictResolutionService? conflicts = null)
    {
        var vm = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), conflicts ?? new FakePersonalSyncConflictResolutionService(),
            screen.Coordinator, uiDispatcher: new ImmediateUiDispatcher(), versionReviews: screen.Versions);
        await vm.PendingLoad;
        return vm;
    }

    [Fact]
    public async Task Settings_ShowTheStoredCount_WithSyncOff_AndApartFromTheSyncStatus()
    {
        var screen = new Screen();
        screen.AddOwn();
        var vm = await SettingsAsync(screen);
        Assert.Null(vm.FinalizedReview);
        Assert.False(vm.PersonalSyncEnabled);
        var id = screen.Versions.Add(Text(0, "One"));
        var synced = new DateTimeOffset(2026, 10, 17, 11, 48, 0, TimeSpan.Zero);
        screen.Coordinator.RaiseStatusChanged(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.UpToDate, LastSuccessfulSyncUtc = synced });
        Assert.Equal(("1 other version to review", "on 1 date", true), (vm.FinalizedReview!.Text, vm.FinalizedReview.DetailText, vm.FinalizedReview.NeedsAttention));
        Assert.Equal((PersonalSyncAutomationState.UpToDate, synced, 0), (screen.Coordinator.CurrentStatus.State, screen.Coordinator.CurrentStatus.LastSuccessfulSyncUtc, screen.Coordinator.CurrentStatus.ConflictCount));

        await screen.Versions.SetReviewedAsync(id, true);
        vm.ShowCurrentConflicts();
        Assert.Equal(("No versions to review", false), (vm.FinalizedReview!.Text, vm.FinalizedReview.NeedsAttention));
        screen.Versions.OverviewException = new InvalidOperationException("Synthetic");
        vm.ShowCurrentConflicts();
        Assert.Equal(("Other versions could not be read", true), (vm.FinalizedReview!.Text, vm.FinalizedReview.NeedsAttention));
    }

    [Fact]
    public async Task ACancelledRead_LeavesNoTextOfOneVersionWithThePdfOfAnother()
    {
        var screen = new Screen();
        screen.AddOwn();
        var id = screen.Versions.Add(Text(0, "One"));
        var vm = await screen.OpenAsync(Day);
        screen.Versions.GetGate = _ => throw new OperationCanceledException("Synthetic");
        await screen.ChooseAsync(id);
        Assert.Equal((null, false), (vm.SelectedDetail, vm.OpenFinalPdfCommand.CanExecute(null)));
        Assert.NotNull(vm.DetailErrorMessage);
    }

    [Fact]
    public async Task Settings_OpenHistory_ShowsHistory_WhichReadsAgain()
    {
        var screen = new Screen();
        screen.AddOwn();
        var history = await screen.OpenAsync();
        var settings = await SettingsAsync(screen);
        var main = new MainViewModel(new OperationsDashboardViewModel(new FakeOperationsDashboardService()),
            new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(DateTimeOffset.UnixEpoch)),
            new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(DateTimeOffset.UnixEpoch)),
            new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(DateTimeOffset.UnixEpoch)), history, settings);
        main.SelectedSection = AppSection.Settings;
        screen.Versions.Add(Text(0, "One"));
        settings.OpenHistoryCommand.Execute(null);
        await history.PendingLoad;
        Assert.Equal(AppSection.History, main.SelectedSection);
        Assert.Equal("1 other version to review", history.ReviewCount!.Text);
    }
}
