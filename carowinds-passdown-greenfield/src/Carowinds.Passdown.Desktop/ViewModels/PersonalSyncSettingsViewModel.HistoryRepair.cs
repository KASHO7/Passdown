using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>"Send Again" for finalized files: a page that says what would happen, a confirmation, and the result. Never by itself.</summary>
public partial class PersonalSyncSettingsViewModel
{
    private readonly IHistoryFolderRepairService? _folderRepair;
    private readonly ILocalFolderLauncher? _folderLauncher;

    /// <summary>Exactly what is on screen; only this can be confirmed.</summary>
    private HistoryRepairPlan? _shownRepair;

    [ObservableProperty]
    public partial HistoryRepairPresentation? FolderRepair { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendAllAgainCommand), nameof(SendDateAgainCommand), nameof(ConfirmSendAgainCommand), nameof(CloseSendAgainCommand), nameof(CheckFolderAgainCommand))]
    public partial bool IsSendingAgain { get; set; }

    /// <summary>Null while no file was ever kept.</summary>
    [ObservableProperty]
    public partial string? KeptFilesText { get; set; }

    [ObservableProperty]
    public partial string? KeptFilesMessage { get; set; }

    [RelayCommand(CanExecute = nameof(CanSendAgain))]
    private Task SendAllAgainAsync() => PreviewSendAgainAsync(null);

    [RelayCommand(CanExecute = nameof(CanSendAgain))]
    private Task SendDateAgainAsync(DateOnly? date) => date is null ? Task.CompletedTask : PreviewSendAgainAsync(date);

    private bool CanSendAgain() => !IsSendingAgain && FolderCheck is { CanCheck: true, CanSendAgain: true };

    private async Task PreviewSendAgainAsync(DateOnly? date)
    {
        IsSendingAgain = true;
        try
        {
            var all = await _folderRepair!.PreviewAsync(date).ConfigureAwait(true);
            _shownRepair = HistoryRepairPresentation.Limit(all);
            FolderRepair = HistoryRepairPresentation.Preview(_shownRepair, all.Items.Count(item => item.IsPossible));
        }
        finally
        {
            IsSendingAgain = false;
        }

        RequestSection("CloseSendAgain");
    }

    [RelayCommand(CanExecute = nameof(CanConfirmSendAgain))]
    private async Task ConfirmSendAgainAsync()
    {
        if (_shownRepair is not { } plan || FolderRepair?.ConfirmText is null)
        {
            return;
        }

        _shownRepair = null; // confirmed once
        IsSendingAgain = true;
        FolderRepair = HistoryRepairPresentation.Working(plan.Items.Count(item => item.IsPossible));
        try
        {
            FolderRepair = HistoryRepairPresentation.Result(await _folderRepair!.RepairAsync(plan).ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Sending finalized records again ended early: {Reason}", ex.GetType().Name);
            FolderRepair = new HistoryRepairPresentation("Sending again ended early", "Some records may have been sent. Use Check Again to see which ones are still wrong.", []);
        }
        finally
        {
            IsSendingAgain = false;
        }

        RequestSection("CloseSendAgain");
        await RefreshKeptFilesAsync().ConfigureAwait(true);
        if (_folderCheck is not null)
        {
            await _folderCheck.CheckAfterRepairAsync().ConfigureAwait(true); // only a look at the folder ends a counted problem
        }
    }

    private bool CanConfirmSendAgain() => !IsSendingAgain;

    [RelayCommand(CanExecute = nameof(CanConfirmSendAgain))]
    private void CloseSendAgain()
    {
        (_shownRepair, FolderRepair) = (null, null);
        RequestSection("CheckFolderAgain"); // the button that is always there
    }

    [RelayCommand]
    private async Task ShowKeptFilesAsync()
    {
        var isShown = _folderRepair is not null && _folderLauncher is not null && await _folderLauncher.OpenAsync((await _folderRepair.GetKeptFilesAsync().ConfigureAwait(true)).Folder).ConfigureAwait(true);
        KeptFilesMessage = isShown ? null : "The folder couldn't be opened.";
    }

    private async Task RefreshKeptFilesAsync()
    {
        if (_folderRepair is not null)
        {
            KeptFilesText = HistoryRepairPresentation.KeptFiles(await _folderRepair.GetKeptFilesAsync().ConfigureAwait(true));
        }
    }
}
