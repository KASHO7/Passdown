using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.FakeHistoryFolderRepairService;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>"Send Again" in Settings (Stage 3B): nothing without the page and its confirmation, and an honest result.</summary>
public sealed class HistoryFolderRepairViewTests
{
    private static async Task<(PersonalSyncSettingsViewModel Vm, FakeHistoryFolderCheckService Check)> SettingsAsync(FakeHistoryFolderRepairService? repair, params HistoryFolderFinding[] findings)
    {
        var check = new FakeHistoryFolderCheckService(FakeHistoryFolderCheckService.Report(findings.Length > 0 ? findings : [FakeHistoryFolderCheckService.Finding(0, HistoryFolderProblem.PdfMissing)]));
        var vm = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator(),
            uiDispatcher: new ImmediateUiDispatcher(), folderCheck: check, clock: new FakeClock(FakeHistoryFolderCheckService.CheckedAt), folderRepair: repair, folderLauncher: repair);
        await vm.PendingLoad;
        return (vm, check);
    }

    [Fact]
    public async Task ThePageComesFirst_AndOnlyItsConfirmationSendsExactlyWhatItShowed()
    {
        var plan = Plan(Item(0, ("pdf", HistoryRepairAction.KeepThenReplace)), Item(1, ("pdf", HistoryRepairAction.Add), ("json", HistoryRepairAction.Add)), Refused(2, HistoryRepairReason.CloudOnly));
        var repair = new FakeHistoryFolderRepairService(plan);
        var (vm, check) = await SettingsAsync(repair);
        var canCheckMeanwhile = true;
        repair.Answer = item =>
        {
            canCheckMeanwhile &= vm.CheckFolderAgainCommand.CanExecute(null);
            return new HistoryRepairResult(item, HistoryRepairOutcome.Repaired, null, item.Files.Select(file => file.Name).ToList(), 0);
        };

        await vm.SendAllAgainCommand.ExecuteAsync(null);

        Assert.Equal(("Send 2 records again?", "Send 2 records", "Cancel"), (vm.FolderRepair!.Title, vm.FolderRepair.ConfirmText, vm.FolderRepair.CloseText));
        Assert.Equal(["Will be replaced", "Will be added", "Can't be sent"], vm.FolderRepair.Entries.Select(entry => entry.TagText));
        Assert.Contains("1 record can't be sent and stays as it is.", vm.FolderRepair.Text, StringComparison.Ordinal);
        Assert.Empty(repair.Confirmed);
        vm.CloseSendAgainCommand.Execute(null);
        await vm.ConfirmSendAgainCommand.ExecuteAsync(null); // nothing is on screen any more
        Assert.Empty(repair.Confirmed);

        await vm.SendAllAgainCommand.ExecuteAsync(null);
        repair.Kept = repair.Kept with { FileCount = 1, Bytes = 1 };
        await vm.ConfirmSendAgainCommand.ExecuteAsync(null);
        await vm.ConfirmSendAgainCommand.ExecuteAsync(null); // once is once

        Assert.Equal(plan.Items, Assert.Single(repair.Confirmed).Items);
        Assert.Equal(("2 records sent again", null, "Close"), (vm.FolderRepair!.Title, vm.FolderRepair.ConfirmText, vm.FolderRepair.CloseText));
        Assert.Equal(1, check.ChecksAfterRepair); // the folder is looked at again
        Assert.Equal((false, true), (canCheckMeanwhile, vm.CheckFolderAgainCommand.CanExecute(null)));
        Assert.StartsWith("1 file kept before being replaced, less than 0.1 of 50 MB.", vm.KeptFilesText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OneDate_IsAskedForAlone()
    {
        var repair = new FakeHistoryFolderRepairService(Plan(Item(0, ("pdf", HistoryRepairAction.Add))));
        var (vm, _) = await SettingsAsync(repair);
        await vm.SendDateAgainCommand.ExecuteAsync(vm.FolderCheck!.Entries[0].SendDate);
        Assert.Equal([new DateOnly(2026, 10, 16)], repair.Asked);
    }

    [Fact]
    public async Task APartialResult_SaysOfEveryRecordWhatHappened()
    {
        var repair = new FakeHistoryFolderRepairService(Plan([.. Enumerable.Range(0, 3).Select(day => Item(day, ("pdf", HistoryRepairAction.KeepThenReplace), ("json", HistoryRepairAction.Add)))]))
        {
            Answer = item => item.Name switch
            {
                "0" => new HistoryRepairResult(item, HistoryRepairOutcome.Repaired, null, ["0.pdf", "0.json"], 1),
                "1" => new HistoryRepairResult(item, HistoryRepairOutcome.Refused, HistoryRepairReason.Changed, [], 0),
                _ => new HistoryRepairResult(item, HistoryRepairOutcome.Failed, HistoryRepairReason.CouldNotWrite, ["2.pdf"], 1),
            },
        };
        var (vm, _) = await SettingsAsync(repair);
        await vm.SendAllAgainCommand.ExecuteAsync(null);
        await vm.ConfirmSendAgainCommand.ExecuteAsync(null);

        Assert.Equal("1 of 3 records sent again", vm.FolderRepair!.Title);
        Assert.Equal("1 record written and read back. 1 record not sent; its files are as they were. 1 record not finished; send it again after the next check. 2 files were kept on this computer first.", vm.FolderRepair.Text);
        Assert.Equal(["Not sent", "Not finished", "Sent again"], vm.FolderRepair.Entries.Select(entry => entry.TagText)); // what needs attention first
        Assert.StartsWith("The PDF was written, the record file wasn't finished.", vm.FolderRepair.Entries[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureOfTheWholeRepair_ClaimsNothing()
    {
        var (vm, check) = await SettingsAsync(new FakeHistoryFolderRepairService(Plan(Item(0, ("pdf", HistoryRepairAction.Add)))) { Exception = new InvalidOperationException("Synthetic") });
        await vm.SendAllAgainCommand.ExecuteAsync(null);
        await vm.ConfirmSendAgainCommand.ExecuteAsync(null);
        Assert.Equal(("Sending again ended early", 1, false), (vm.FolderRepair!.Title, check.ChecksAfterRepair, vm.IsSendingAgain));
    }

    [Fact]
    public async Task ItIsOfferedOnlyWhereThisComputerMayBeAbleTo()
    {
        var (own, other) = (FakeHistoryFolderCheckService.Finding(0, HistoryFolderProblem.PdfMissing), FakeHistoryFolderCheckService.Finding(1, HistoryFolderProblem.PdfMissing) with { Computer = Guid.NewGuid() });
        var version = FakeHistoryFolderCheckService.Finding(2, HistoryFolderProblem.OtherVersion);
        var waiting = FakeHistoryFolderCheckService.Finding(3, HistoryFolderProblem.PdfMissing, HistoryFolderFindingStatus.Waiting);
        var repair = new FakeHistoryFolderRepairService(Plan());
        var (vm, check) = await SettingsAsync(repair, own, other, version, waiting);
        Assert.Equal([own.Date, null, null, null], vm.FolderCheck!.Entries.Select(entry => entry.SendDate));
        Assert.True(vm.SendAllAgainCommand.CanExecute(null));

        check.Set(FakeHistoryFolderCheckService.Report(own) with { State = HistoryFolderCheckState.FolderUnavailable });
        Assert.False(vm.SendAllAgainCommand.CanExecute(null));
        check.Set(FakeHistoryFolderCheckService.Report(own) with { IsRunning = true });
        Assert.False(vm.SendAllAgainCommand.CanExecute(null));
        check.Set(FakeHistoryFolderCheckService.Report(other, version, waiting));
        Assert.False(vm.SendAllAgainCommand.CanExecute(null));
        Assert.False((await SettingsAsync(null)).Vm.SendAllAgainCommand.CanExecute(null));
    }

    [Fact]
    public void ManyRecords_AreSentInParts_AndRefusalsDoNotTakeTheirPlaces()
    {
        var plan = Plan([.. Enumerable.Range(0, 250).Select(day => Refused(day, HistoryRepairReason.CloudOnly)), .. Enumerable.Range(250, 130).Select(day => Item(day, ("pdf", HistoryRepairAction.Add)))]);
        var limited = HistoryRepairPresentation.Limit(plan);
        var shown = HistoryRepairPresentation.Preview(limited, 130);

        Assert.Equal((100, "Send 100 records", 201), (limited.Items.Count(item => item.IsPossible), shown.ConfirmText, shown.Entries.Count));
        Assert.All(shown.Entries.Take(100), entry => Assert.Equal("Will be added", entry.TagText));
        Assert.Contains("These are the first 100 of 130; the others can be sent afterwards.", shown.Text, StringComparison.Ordinal);
        Assert.Equal("150 more", shown.Entries[^1].DateText);
    }

    [Fact]
    public void EveryReason_HasWordsOfItsOwn_AndNothingToConfirm()
    {
        var texts = Enum.GetValues<HistoryRepairReason>().Select(reason => HistoryRepairPresentation.Preview(Plan(Refused(0, reason)), 0)).ToList();
        Assert.All(texts, shown => Assert.Null(shown.ConfirmText));
        Assert.Equal(texts.Count, texts.Select(shown => shown.Entries[0].Text).Distinct().Count());
        Assert.Equal("Can't send again right now", HistoryRepairPresentation.Preview(Plan() with { Reason = HistoryRepairReason.Busy }, 0).Title);
        Assert.Equal("Nothing to send again", HistoryRepairPresentation.Preview(Plan(), 0).Title);
    }

    [Fact]
    public async Task KeptFiles_AreNamedOnlyWhenThereAreAny_AndTheirFolderOpens()
    {
        var repair = new FakeHistoryFolderRepairService(Plan());
        Assert.Null((await SettingsAsync(repair)).Vm.KeptFilesText);
        repair.Kept = repair.Kept with { FileCount = 12, Bytes = 2_200_000 };
        var (vm, _) = await SettingsAsync(repair);
        Assert.StartsWith("12 files kept before being replaced, 2.1 of 50 MB. They are only on this computer, and the app never removes them.", vm.KeptFilesText, StringComparison.Ordinal);

        await vm.ShowKeptFilesCommand.ExecuteAsync(null);
        Assert.Equal("/kept", Assert.Single(repair.Opened));
        Assert.Null(vm.KeptFilesMessage);
        repair.CanOpen = false;
        await vm.ShowKeptFilesCommand.ExecuteAsync(null);
        Assert.Equal("The folder couldn't be opened.", vm.KeptFilesMessage);
    }
}
