using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4: Settings → Placement Sync with the real coordinator, workflow, stores and files of a simulated computer (PlacementSyncLab).
/// No timer ever fires by itself here. Synthetic names; no cloud service.
/// </summary>
public sealed class Phase43D4PlacementSyncSettingsTests
{
    private sealed class Setup : IAsyncDisposable
    {
        private Setup(PlacementSyncLab lab)
        {
            Lab = lab;
            Store = new FilePlacementSyncSettingsStore(SettingsPath);
            Coordinator = new PlacementSyncCoordinator(
                lab.Here.Workflow, Store, lab.Here.Recovery, new PlacementLocalChanges(), new PlacementOpenEntries(), new Clock(), delay: (_, token) => Task.Delay(Timeout.Infinite, token));
            Settings = new PlacementSyncSettingsViewModel(Coordinator, Picker, new ImmediateUiDispatcher(), path => path.StartsWith(lab.Here.Local, StringComparison.Ordinal));
        }

        public PlacementSyncLab Lab { get; }

        public string SettingsPath => Path.Combine(Lab.Here.Local, "placement-sync.json");

        public FilePlacementSyncSettingsStore Store { get; }

        public FakeSyncFolderPicker Picker { get; } = new();

        public PlacementSyncCoordinator Coordinator { get; }

        public PlacementSyncSettingsViewModel Settings { get; }

        public static async Task<Setup> CreateAsync(string scenario, PlacementSyncSettings? saved = null, Action<PlacementSyncLab>? before = null)
        {
            var lab = await PlacementSyncLab.CreateAsync(scenario);
            before?.Invoke(lab);
            var setup = new Setup(lab);
            if (saved is not null)
            {
                await setup.Store.SaveAsync(saved with { Folder = saved.Folder ?? lab.Folder });
            }

            await setup.Coordinator.StartAsync();
            return setup;
        }

        public async ValueTask DisposeAsync()
        {
            await Coordinator.StopAsync(TimeSpan.Zero);
            Lab.Dispose();
        }

        /// <summary>Which files of this computer are in the folder: none until it confirmed.</summary>
        public bool HasPublished() => Directory.Exists(Path.Combine(Lab.Folder, "Carowinds Operations Sync", "admissions-placement"))
            && File.Exists(Path.Combine(Lab.Here.Local, "placement-sync-state", "computer.json"))
            && Directory.GetDirectories(Path.Combine(Lab.Folder, "Carowinds Operations Sync", "admissions-placement")).Length > Lab.Others.Count;
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public Task Off_by_default_with_nothing_to_review() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("NoConflicts");
        Assert.False(t.Settings.IsEnabled);
        Assert.Equal("Disabled", t.Settings.Status.Text);
        Assert.False(t.Settings.Notice.IsShown);
        Assert.False(t.Settings.SyncNowCommand.CanExecute(null));
        Assert.Null(t.Settings.Folder);
        Assert.False(File.Exists(t.SettingsPath));
    });

    [Fact]
    public Task Switching_on_opens_the_comparison_and_cancelling_leaves_it_off_with_nothing_shared() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("NoConflicts");
        t.Picker.NextResult = t.Lab.Folder;
        t.Settings.IsEnabled = true;
        await t.Settings.PendingAction;
        var screen = Assert.IsType<PlacementSyncViewModel>(t.Settings.Screen);
        await t.Settings.PendingAction;
        Assert.Equal(PlacementSyncStage.Preview, screen.Stage);
        Assert.False(t.Settings.IsEnabled); // the switch shows what is in force
        Assert.False(t.HasPublished());

        screen.CancelCommand.Execute(null);
        Assert.Null(t.Settings.Screen);
        Assert.False(t.Settings.IsEnabled);
        Assert.False(t.Coordinator.Current.IsEnabled);
        Assert.False(File.Exists(t.SettingsPath));
        Assert.False(t.HasPublished());
        Assert.Equal(t.Lab.Folder, t.Settings.Folder);
    });

    [Fact]
    public Task Confirming_turns_it_on_and_turning_off_keeps_everything() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("NoConflicts");
        t.Picker.NextResult = t.Lab.Folder;
        t.Settings.IsEnabled = true;
        await t.Settings.PendingAction;
        var screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(PlacementSyncStage.Connected, screen.Stage);
        screen.CancelCommand.Execute(null);

        Assert.True(t.Settings.IsEnabled);
        Assert.Equal("Local synchronization complete", t.Settings.Status.Text);
        Assert.True(t.HasPublished());
        Assert.True(t.Settings.SyncNowCommand.CanExecute(null));

        t.Settings.IsEnabled = false;
        await t.Settings.PendingAction;
        Assert.Equal("Disabled", t.Settings.Status.Text);
        Assert.Equal(t.Lab.Folder, t.Settings.Folder);
        Assert.Equal(new PlacementSyncSettings(false, t.Lab.Folder), await t.Store.LoadAsync());
        Assert.True(t.HasPublished()); // nothing removed from the folder
        Assert.NotEmpty(await t.Lab.Here.Workflow.ListBackupsAsync());

        t.Settings.IsEnabled = true; // the same, confirmed folder: on again without another comparison
        await t.Settings.PendingAction;
        Assert.Null(t.Settings.Screen);
        Assert.True(t.Settings.IsEnabled);
    });

    [Fact]
    public Task The_apps_own_data_folder_is_refused() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Empty");
        t.Picker.NextResult = Path.Combine(t.Lab.Here.Local, "inside");
        await t.Settings.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Null(t.Settings.Folder);
        Assert.Contains("must never be synchronized", t.Settings.Message, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_new_folder_while_on_opens_its_comparison_and_the_old_one_stays_until_confirmed() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Joined", new PlacementSyncSettings(true, null));
        Assert.True(t.Settings.IsEnabled);

        var other = Directory.CreateDirectory(Path.Combine(t.Lab.Root, "Second folder")).FullName;
        t.Picker.NextResult = other;
        await t.Settings.ChooseFolderCommand.ExecuteAsync(null);
        var screen = Assert.IsType<PlacementSyncViewModel>(t.Settings.Screen);
        await t.Settings.PendingAction;
        Assert.Equal(other, screen.Folder);
        screen.CancelCommand.Execute(null);
        Assert.Equal(t.Lab.Folder, t.Settings.Folder);
        Assert.Equal(t.Lab.Folder, t.Coordinator.Current.Folder);
        Assert.Empty(Directory.GetFileSystemEntries(other));
    });

    [Fact]
    public Task Backups_open_while_off_and_a_restore_says_so() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Backups");
        Assert.False(t.Settings.IsEnabled);
        t.Settings.OpenBackupsCommand.Execute(null);
        var screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        Assert.True(screen.IsBackups);
        Assert.False(screen.ShowsFolder);
        Assert.Equal("Close", screen.LeaveBackupsText);
        Assert.Equal(5, screen.Backups.Count);
        Assert.Contains(screen.Backups, b => !b.Backup.IsUsable);
        screen.ChooseBackupCommand.Execute(screen.Backups.First(b => !b.Backup.IsUsable));
        Assert.Null(screen.RestoreCandidate); // a damaged backup can't be restored
    });

    [Fact]
    public Task A_restore_turns_Placement_Sync_off() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Joined", new PlacementSyncSettings(true, null));
        Assert.True(t.Settings.IsEnabled);
        t.Settings.OpenBackupsCommand.Execute(null);
        var screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        screen.ChooseBackupCommand.Execute(screen.Backups[0]);
        await screen.RestoreCommand.ExecuteAsync(null);
        Assert.Contains("synchronization is off", screen.Notice, StringComparison.Ordinal);
        Assert.Contains("Personal Sync isn't affected", screen.Notice, StringComparison.Ordinal);
        screen.CancelCommand.Execute(null);
        Assert.False(t.Settings.IsEnabled);
        Assert.False((await t.Store.LoadAsync()).IsEnabled);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_unfinished_restore_is_reached_without_setup_even_when_its_note_is_damaged(bool damaged) => UiThreadPump.RunAsync(async () =>
    {
        string? marker = null;
        await using var t = await Setup.CreateAsync("InterruptedRestore", new PlacementSyncSettings(true, null), lab =>
        {
            marker = Path.Combine(lab.Here.Local, "placement-sync-state", "restore.json");
            if (damaged)
            {
                File.WriteAllText(marker, "{ damaged");
            }
        });
        var note = File.ReadAllText(marker!);
        Assert.Equal(PlacementSyncActivity.RecoveryRequired, t.Coordinator.Current.Activity);
        Assert.Equal("Recovery required", t.Settings.Status.Text);
        Assert.False(t.Settings.IsEnabled);
        Assert.False(t.Settings.SyncNowCommand.CanExecute(null));

        t.Settings.OpenBackupsCommand.Execute(null);
        var screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        Assert.Equal(note, File.ReadAllText(marker!)); // looked at, never removed or repaired by guessing
        if (damaged)
        {
            Assert.Equal(PlacementSyncStage.UnfinishedRestore, screen.Stage);
            Assert.False(screen.CanFinishRestore); // which backup it was can't be told, so it isn't guessed
            await screen.ShowBackupsCommand.ExecuteAsync(null);
            Assert.True(screen.IsBackups);
            Assert.NotEmpty(screen.Backups); // a backup is chosen again
            screen.ChooseBackupCommand.Execute(screen.Backups.First(b => b.Backup.IsUsable));
            await screen.RestoreCommand.ExecuteAsync(null);
        }
        else
        {
            Assert.Equal(PlacementSyncStage.UnfinishedRestore, screen.Stage);
            Assert.True(screen.CanFinishRestore);
            await screen.FinishRestoreCommand.ExecuteAsync(null);
        }

        Assert.Contains("synchronization is off", screen.Notice, StringComparison.Ordinal);
        Assert.Equal(PlacementRestoreState.None, t.Lab.Here.Recovery.Check());
        screen.CancelCommand.Execute(null);
        Assert.False(t.Settings.IsEnabled);
    });

    /// <summary>Phase 43D4A (owner decision 3): the whole way through the screen, without a folder, for data that can and that can't be kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task With_no_usable_backup_the_data_is_checked_first_and_kept_only_if_it_may_be(bool belongsTogether) => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("InterruptedRestore", new PlacementSyncSettings(true, null), lab =>
        {
            var backups = Path.Combine(lab.Here.Local, "placement-backups");
            if (!belongsTogether)
            {
                Directory.Delete(backups, recursive: true);
                return;
            }

            // The files are as they were before the restore; every backup is damaged, but its description still says what the files were.
            var before = Directory.GetDirectories(backups).Order(StringComparer.Ordinal).Last();
            foreach (var name in new[] { "admissions-placement.json", "admissions-placement-rules.json", "admissions-roster.json" })
            {
                var (from, to) = (Path.Combine(before, name), Path.Combine(lab.Here.Local, name));
                if (File.Exists(from))
                {
                    File.Copy(from, to, overwrite: true);
                }
                else
                {
                    File.Delete(to);
                }
            }

            foreach (var file in Directory.GetDirectories(backups).Select(b => Path.Combine(b, "admissions-placement.json")).Where(File.Exists))
            {
                File.WriteAllText(file, "{");
            }
        });
        t.Lab.HideFolder(true);
        t.Settings.OpenBackupsCommand.Execute(null);
        var screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        Assert.Equal(PlacementSyncStage.UnfinishedRestore, screen.Stage);
        Assert.Equal((true, false, false, false), (screen.MustCheckCurrent, screen.CanFinishRestore, screen.MustChooseBackup, screen.CanKeepCurrent));
        Assert.StartsWith("No usable backup is available. A previous restoration did not finish. The application can preserve and check the Placement files currently on this computer.", screen.CheckText, StringComparison.Ordinal);
        Assert.Equal("Check current Placement data", screen.CheckAction);

        await screen.CheckCurrentCommand.ExecuteAsync(null);
        Assert.Equal(belongsTogether, screen.CanKeepCurrent);
        Assert.True(screen.ShowsCheckResult);
        Assert.Equal(PlacementRestoreState.Unfinished, t.Lab.Here.Recovery.Check());

        // Closed after the check: nothing happened, and it starts over next time.
        screen.CancelCommand.Execute(null);
        t.Settings.OpenBackupsCommand.Execute(null);
        screen = t.Settings.Screen!;
        await t.Settings.PendingAction;
        Assert.False(screen.CanKeepCurrent);
        Assert.Equal(PlacementRestoreState.Unfinished, t.Lab.Here.Recovery.Check());

        await screen.CheckCurrentCommand.ExecuteAsync(null);
        if (belongsTogether)
        {
            await screen.KeepCurrentCommand.ExecuteAsync(null);
            Assert.Contains("Placement Sync is off", screen.Notice, StringComparison.Ordinal);
            Assert.False(Assert.Single(screen.Backups, b => b.Backup.Reason == PlacementBackupReason.Preserved).Backup.IsUsable);
        }
        else
        {
            Assert.False(screen.KeepCurrentCommand.CanExecute(null) && screen.CanKeepCurrent);
        }

        Assert.Equal(belongsTogether ? PlacementRestoreState.None : PlacementRestoreState.Unfinished, t.Lab.Here.Recovery.Check());
        Assert.False(t.Settings.IsEnabled);
        Assert.False((await t.Store.LoadAsync()).IsEnabled);
        Assert.Equal(belongsTogether ? "Disabled" : "Recovery required", t.Settings.Status.Text);
    });

    [Fact]
    public Task An_unreadable_saved_choice_is_off_says_why_and_is_left_as_it_is() => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Joined", before: lab => File.WriteAllText(Path.Combine(lab.Here.Local, "placement-sync.json"), "{ not json"));
        Assert.False(t.Settings.IsEnabled);
        Assert.Contains("couldn't be read", t.Settings.Status.Detail, StringComparison.Ordinal);
        Assert.Equal("{ not json", File.ReadAllText(t.SettingsPath));
    });

    /// <summary>Phase 43D4 §8, §42: the four combinations. Each switch changes its own feature only, also when both use one folder.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Personal_Sync_and_Placement_Sync_never_switch_each_other(bool personal, bool placement) => UiThreadPump.RunAsync(async () =>
    {
        await using var t = await Setup.CreateAsync("Joined", placement ? new PlacementSyncSettings(true, null) : null);
        var service = new FakePersonalSyncSettingsService { PersonalSyncEnabled = personal, SyncRootPath = t.Lab.Folder, Status = personal ? PersonalSyncStatus.Ready : PersonalSyncStatus.Off };
        var personalCoordinator = new FakePersonalSyncCoordinator();
        var settings = new PersonalSyncSettingsViewModel(service, new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), personalCoordinator, placementSync: t.Settings);
        await settings.PendingLoad;
        Assert.Equal(personal, settings.PersonalSyncEnabled);
        Assert.Equal(placement, t.Settings.IsEnabled);
        Assert.Same(t.Settings, settings.PlacementSync);
        if (placement)
        {
            Assert.Contains("Personal Sync uses the same folder", t.Settings.FolderNote, StringComparison.Ordinal);
        }

        // Placement Sync off (or a Sync Now while on): Personal Sync is not asked anything.
        if (placement)
        {
            await t.Settings.SyncNowCommand.ExecuteAsync(null);
            t.Settings.IsEnabled = false;
            await t.Settings.PendingAction;
        }

        Assert.Equal((0, 0, 0), (service.SetEnabledCallCount, personalCoordinator.SyncNowCallCount, personalCoordinator.RequestedReasons.Count));
        Assert.Equal(personal, settings.PersonalSyncEnabled);

        // Personal Sync switched: Placement Sync is as it was.
        var placementBefore = t.Coordinator.Current.IsEnabled;
        var saved = File.Exists(t.SettingsPath) ? File.ReadAllText(t.SettingsPath) : null;
        settings.PersonalSyncEnabled = !personal;
        await settings.PendingLoad;
        Assert.Equal(placementBefore, t.Coordinator.Current.IsEnabled);
        Assert.Equal(saved, File.Exists(t.SettingsPath) ? File.ReadAllText(t.SettingsPath) : null);
    });

    // ----- The notice -----

    [Fact]
    public void The_notice_is_one_quiet_line_that_comes_back_only_for_more()
    {
        var (reviews, resumes) = (0, 0);
        var notice = new PlacementSyncNoticeViewModel(() => reviews++, () => resumes++, () => { });
        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.LocalComplete, true, "/synthetic", Conflicts: 0));
        Assert.False(notice.IsShown);

        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.ConflictsNeedReview, true, "/synthetic", Conflicts: 2));
        Assert.Equal("2 synchronization conflicts need review.", notice.Text);
        notice.ActCommand.Execute(null);
        Assert.Equal(1, reviews);

        notice.DismissCommand.Execute(null);
        Assert.False(notice.IsShown);
        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.Synchronizing, true, "/synthetic", Conflicts: 2));
        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.ConflictsNeedReview, true, "/synthetic", Conflicts: 2));
        Assert.False(notice.IsShown); // the same conflicts: still dismissed, and still open
        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.ConflictsNeedReview, true, "/synthetic", Conflicts: 3));
        Assert.Equal("3 synchronization conflicts need review.", notice.Text);

        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.ConfirmationRequired, true, "/synthetic", Conflicts: 3));
        Assert.Equal(("Placement synchronization waits for your confirmation.", "Open"), (notice.Text, notice.ActionText));
        notice.ActCommand.Execute(null);
        Assert.Equal(1, resumes);

        notice.Update(new PlacementSyncOverview(PlacementSyncActivity.Disabled, false, "/synthetic", Conflicts: 3));
        Assert.False(notice.IsShown);
    }

    /// <summary>Integration for RC.18: files of other computers that couldn't be used are never covered by a finished status.</summary>
    [Theory]
    [InlineData("LocalComplete", null)]
    [InlineData("ConflictsNeedReview", 2)]
    [InlineData("ChangesWaiting", null)]
    public void Files_that_could_not_be_used_are_said_and_nothing_claims_agreement(string activity, int? conflicts)
    {
        var overview = new PlacementSyncOverview(Enum.Parse<PlacementSyncActivity>(activity), true, "/synthetic", conflicts, SkippedFiles: 2);
        var shown = PlacementSyncStatusPresentation.Build(overview);
        Assert.Contains("2 files", shown.Detail, StringComparison.Ordinal);
        Assert.NotEqual("Local synchronization complete", shown.Text);
        Assert.DoesNotContain("agree", shown.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("everything else is synchronized", shown.Detail, StringComparison.Ordinal);

        var after = PlacementSyncStatusPresentation.Build(overview with { SkippedFiles = 0 });
        Assert.DoesNotContain("couldn't be used", after.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_status_speaks_only_of_this_computer()
    {
        foreach (var activity in Enum.GetValues<PlacementSyncActivity>())
        {
            foreach (var overview in new[]
            {
                new PlacementSyncOverview(activity, true, "/synthetic", 2, true, DateTimeOffset.UnixEpoch, PlacementSyncStatus.FolderUnavailable, "token"),
                new PlacementSyncOverview(activity, false, null, IsSettingUnreadable: true, IsSettingUnsaved: true),
            })
            {
                var shown = PlacementSyncStatusPresentation.Build(overview);
                var text = $"{shown.Text} {shown.Detail} {shown.LastText}";
                Assert.False(string.IsNullOrWhiteSpace(shown.Text));
                foreach (var claim in new[] { "up to date", "Uploaded", "uploaded", "All computers", "all computers", "received by" })
                {
                    Assert.DoesNotContain(claim, text, StringComparison.Ordinal);
                }
            }
        }

        Assert.Equal(
            ["Disabled", "Turning off", "Setup required", "Ready", "Synchronizing", "Local synchronization complete", "Changes waiting to synchronize", "Destination unavailable", "Confirmation required", "Conflicts need review", "Recovery required", "Synchronization interrupted", "Synchronization failed"],
            Enum.GetValues<PlacementSyncActivity>().Select(a => PlacementSyncStatusPresentation.Build(new PlacementSyncOverview(a, true, "/synthetic")).Text).Distinct());
    }
}
