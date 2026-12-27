using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests.PersonalSync;

/// <summary>Settings while the sync folder's identity is missing or another one.</summary>
public class SyncFolderPauseViewModelTests
{
    private const string Root = "/synthetic/folder";
    private static readonly Guid Found = Guid.Parse("33333333-0000-4000-8000-000000000001");

    private static async Task<(PersonalSyncSettingsViewModel Settings, FakePersonalSyncSettingsService Service)> PausedAsync(SyncFolderPause pause)
    {
        var service = new FakePersonalSyncSettingsService { PersonalSyncEnabled = true, SyncRootPath = Root };
        service.SnapshotFactory = () => new PersonalSyncSettingsSnapshot(true, Root, PersonalSyncStatus.Paused, "Synthetic reason", [], Guid.Empty, Found, Pause: pause);
        var settings = new PersonalSyncSettingsViewModel(service, new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator());
        await settings.PendingLoad;
        return (settings, service);
    }

    [Fact]
    public async Task EachReason_OffersOnlyItsOwnChoice()
    {
        var (unknown, _) = await PausedAsync(SyncFolderPause.IdentityUnknown);
        var (restorable, _) = await PausedAsync(SyncFolderPause.IdentityCanBeRestored);
        var (other, service) = await PausedAsync(SyncFolderPause.OtherIdentity);

        Assert.Equal((false, false), (unknown.CanRestoreIdentity, unknown.CanDecideIdentity));
        Assert.Equal((true, false), (restorable.CanRestoreIdentity, restorable.CanDecideIdentity));
        Assert.Equal((false, true), (other.CanRestoreIdentity, other.CanDecideIdentity));
        Assert.False(other.SyncNowCommand.CanExecute(null));
        Assert.True(other.ChooseFolderCommand.CanExecute(null));

        await other.UseFolderAgainCommand.ExecuteAsync(null); // not offered, so nothing happens
        Assert.Empty(service.FolderChoices);
    }

    [Fact]
    public async Task AChoice_IsAboutTheFolderAndIdentityOnScreen()
    {
        var (restorable, one) = await PausedAsync(SyncFolderPause.IdentityCanBeRestored);
        await restorable.UseFolderAgainCommand.ExecuteAsync(null);
        var (same, two) = await PausedAsync(SyncFolderPause.OtherIdentity);
        await same.SameFolderCommand.ExecuteAsync(null);
        var (different, three) = await PausedAsync(SyncFolderPause.OtherIdentity);
        await different.DifferentFolderCommand.ExecuteAsync(null);

        Assert.Equal([$"restore {Root}", $"same {Root} {Found}", $"different {Root} {Found}"], one.FolderChoices.Concat(two.FolderChoices).Concat(three.FolderChoices));
        Assert.Equal((PersonalSyncStatus.Ready, false), (same.Status, same.CanDecideIdentity));
    }

    [Fact]
    public async Task AFailedChoice_IsReported_AndStaysPaused()
    {
        var (settings, service) = await PausedAsync(SyncFolderPause.IdentityCanBeRestored);
        service.FolderChoiceException = new IOException("synthetic");

        await settings.UseFolderAgainCommand.ExecuteAsync(null);

        Assert.Equal("The sync folder could not be restored. Sync stays paused. Please try again.", settings.SyncResultSummary);
        Assert.True(settings.CanRestoreIdentity);
    }

    [Fact]
    public void ThePause_IsNamedEverywhere()
    {
        Assert.Equal("Paused", PersonalSyncStatusPresentation.Build(PersonalSyncStatus.Paused).Text);
        var automatic = PersonalSyncAutomationStatusPresentation.Build(PersonalSyncAutomationSnapshot.Initial with { State = PersonalSyncAutomationState.Paused });
        Assert.Equal(("Paused", true), (automatic.Text, automatic.IsProblem));
        Assert.Equal("Sync is paused. Nothing was sent or received.", PersonalSyncResultPresentation.Format(PersonalSyncResult.NotReady(PersonalSyncStatus.Paused, "x")));
    }
}
