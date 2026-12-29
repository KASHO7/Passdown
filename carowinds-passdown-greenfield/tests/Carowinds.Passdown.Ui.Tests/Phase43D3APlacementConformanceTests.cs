using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D3A: the corrected synchronization screens, and the ordinary Placement screen and Morning Message while a restore is unfinished.
/// Real services on simulated computers, no window; synthetic names only.
/// </summary>
public sealed class Phase43D3APlacementConformanceTests
{
    private static readonly DateOnly Day = PlacementSyncLab.Day;

    private static Task WithAsync(string scenario, Func<PlacementSyncLab, PlacementSyncViewModel, Task> test) => UiThreadPump.RunAsync(async () =>
    {
        using var lab = await PlacementSyncLab.CreateAsync(scenario);
        var screen = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
        await screen.LoadCommand.ExecuteAsync(null);
        await test(lab, screen);
    });

    private static async Task<int> KiosksAsync(LabComputer computer) => (await computer.Placement.LoadLocationsAsync()).Count(l => l.Name == "Synthetic Kiosk");

    // Locations with one name

    [Fact]
    public Task Same_named_locations_stay_separate_unless_the_user_decides() => WithAsync("Places", async (lab, screen) =>
    {
        Assert.Single(screen.SamePlaces);
        Assert.Empty(screen.ChosenPlaces);
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
        Assert.Equal(2, await KiosksAsync(lab.Here));
        Assert.Single(screen.SamePlaces); // still offered afterwards
    });

    [Fact]
    public Task The_question_says_what_each_location_has_and_selects_nothing() => WithAsync("Places", (_, screen) =>
    {
        var place = Assert.Single(screen.SamePlaces);
        screen.ReviewCombineCommand.Execute(place);
        Assert.True(screen.IsCombining);
        Assert.False(place.IsOne || place.IsSeparate);
        Assert.False(screen.SaveCombineCommand.CanExecute(null));
        Assert.Equal(2, place.Sides.Count);
        Assert.Equal(["Found on: This computer", "Found on: The other computer"], place.Sides.Select(s => s.Lines[1])); // whatever their ids
        Assert.NotEqual(place.Sides[0].Lines, place.Sides[1].Lines);
        Assert.All(place.Sides, s => Assert.Contains("Has an operating rule", s.Lines));
        Assert.Contains("1 entry is the same in both and counted once", place.Together.Lines);
        Assert.Contains("Every entry of both is kept", place.Together.Lines);
        Assert.Equal(3, place.Conflicts.Count); // a name, closed against a name, and the whole rule
        Assert.Contains("Nothing is chosen for you", place.ConflictText, StringComparison.Ordinal);
        var all = string.Join('\n', place.Sides.Append(place.Together).SelectMany(s => s.Lines).Concat(place.Conflicts.Select(c => c.Where + c.Value)));
        Assert.DoesNotMatch("custom-|[0-9a-f]{16}|same-as|place/|day/", all);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Cancelling_or_keeping_separate_changes_nothing_and_the_next_look_starts_empty() => WithAsync("PlacesJoined", async (lab, screen) =>
    {
        var place = Assert.Single(screen.SamePlaces);
        screen.ReviewCombineCommand.Execute(place);
        place.IsOne = true;
        screen.CancelCombineCommand.Execute(null);
        screen.ReviewCombineCommand.Execute(place);
        Assert.False(place.IsOne);
        place.IsSeparate = true;
        await screen.SaveCombineCommand.ExecuteAsync(null);
        Assert.False(screen.IsCombining);
        Assert.Equal(2, await KiosksAsync(lab.Here));
        Assert.Single(await lab.Here.Workflow.ListBackupsAsync());
    });

    [Fact]
    public Task Chosen_in_the_comparison_it_waits_for_the_confirmation_and_can_be_taken_back() => WithAsync("Places", async (lab, screen) =>
    {
        async Task ChooseAsync()
        {
            var place = Assert.Single(screen.SamePlaces);
            screen.ReviewCombineCommand.Execute(place);
            place.IsOne = true;
            await screen.SaveCombineCommand.ExecuteAsync(null);
        }

        await ChooseAsync();
        Assert.Empty(screen.SamePlaces);
        Assert.Equal(1, await KiosksAsync(lab.Here)); // nothing done yet
        await screen.KeepSeparateCommand.ExecuteAsync(Assert.Single(screen.ChosenPlaces));
        Assert.Empty(screen.ChosenPlaces);

        await ChooseAsync();
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
        Assert.Equal(1, await KiosksAsync(lab.Here));
        Assert.Equal(3, screen.ConflictCount);
        await lab.ExchangeAsync();
        Assert.Equal(1, await KiosksAsync(lab.Others[0]));
    });

    [Fact]
    public Task Data_that_changed_after_choosing_makes_the_choice_void() => WithAsync("Places", async (lab, screen) =>
    {
        var place = screen.SamePlaces[0];
        screen.ReviewCombineCommand.Execute(place);
        place.IsOne = true;
        await screen.SaveCombineCommand.ExecuteAsync(null);
        await lab.OtherComputerChangesAsync("Synthetic Newer");
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsPreview);
        Assert.Empty(screen.ChosenPlaces);
        Assert.Single(screen.SamePlaces);
        Assert.Contains("look at them once more", screen.Notice, StringComparison.Ordinal);
    });

    [Fact]
    public Task Combined_later_it_is_done_at_once_after_a_backup() => WithAsync("PlacesJoined", async (lab, screen) =>
    {
        var place = screen.SamePlaces[0];
        screen.ReviewCombineCommand.Execute(place);
        place.IsOne = true;
        await screen.SaveCombineCommand.ExecuteAsync(null);
        Assert.Equal((true, 0, 3), (screen.IsConnected, screen.SamePlaces.Count, screen.ConflictCount));
        Assert.Equal(1, await KiosksAsync(lab.Here));
        Assert.Contains(await lab.Here.Workflow.ListBackupsAsync(), b => b is { Reason: PlacementBackupReason.Locations, IsUsable: true });
        await screen.ReviewCommand.ExecuteAsync(null);
        Assert.All(screen.Review!.Items, i => Assert.Equal(i.Choices.Count, i.Choices.Select(c => c.Choice.Action).Distinct().Count())); // the remaining row can show either one's entry
    });

    [Fact]
    public Task Combined_later_with_something_newer_there_it_is_shown_again_first() => WithAsync("PlacesJoined", async (lab, screen) =>
    {
        var place = screen.SamePlaces[0];
        screen.ReviewCombineCommand.Execute(place);
        place.IsOne = true;
        var mine = (await lab.Here.Placement.LoadLocationsAsync()).First(l => l.Name == "Synthetic Kiosk").Id;
        await lab.Here.SetAsync(Day.AddDays(5), PlacementField.Open(mine), "Synthetic Newer");
        await screen.SaveCombineCommand.ExecuteAsync(null);
        Assert.Equal(2, await KiosksAsync(lab.Here));
        Assert.Contains("were not combined", screen.Notice, StringComparison.Ordinal);
        Assert.NotEqual(place.Merge.Token, Assert.Single(screen.SamePlaces).Merge.Token);
    });

    // Roster records with one name

    [Fact]
    public Task Duplicate_names_can_only_be_renamed_or_made_inactive() => WithAsync("Joined", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        var item = review.Items.Single(i => i.Text.Group == PlacementSyncGroup.Roster);
        Assert.Equal(["Make this record inactive", "Make this record inactive", "Rename this record", "Rename this record"], item.Choices.Select(c => c.Choice.Action).Order());
        Assert.DoesNotContain(item.Choices, c => c.Choice.AutomationName.Contains("one person", StringComparison.OrdinalIgnoreCase));
        review.Current = item;
        item.Choices[0].IsSelected = true;
        Assert.True(item.NeedsName);
        Assert.False(review.UseSelectedCommand.CanExecute(null));
        item.NewName = "synthetic morgan";
        Assert.NotNull(item.NameProblem);
        item.NewName = "Synthetic Morgan/Hayes";
        Assert.False(review.UseSelectedCommand.CanExecute(null));
        item.NewName = "Synthetic Morgan B";
        await review.UseSelectedCommand.ExecuteAsync(null);
        var members = (await lab.Here.Roster.LoadAsync()).Roster.Members;
        Assert.Equal(["Synthetic Morgan", "Synthetic Morgan B"], members.Select(m => m.DisplayName).Order());
        Assert.Equal(2, members.Select(m => m.Id).Distinct().Count());
    });

    [Fact]
    public Task Making_one_inactive_says_that_the_name_is_still_open() => WithAsync("Joined", async (_, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        review.Current = review.Items.Single(i => i.Text.Group == PlacementSyncGroup.Roster);
        review.Current.Choices.First(c => c.Choice.Action == "Make this record inactive").IsSelected = true;
        await review.UseSelectedCommand.ExecuteAsync(null);
        Assert.Contains("stays open", review.Message, StringComparison.Ordinal);
        Assert.Contains(review.Items, i => i.Text.Group == PlacementSyncGroup.Roster && i.IsOpen && i.Choices.Any(c => c.Choice.Text.Contains("Inactive", StringComparison.Ordinal)));
    });

    // Folder, details, backups

    [Fact]
    public Task A_copy_whose_original_is_gone_is_compared_and_confirmed_again() => WithAsync("CopiedFolder", async (lab, screen) =>
    {
        Assert.True(screen.IsPreview);
        Assert.Contains("It may be a copy", screen.DestinationText, StringComparison.Ordinal);
        Assert.Equal(PlacementSyncStatus.OtherFolder, (await lab.Here.Workflow.FinishAsync(lab.Folder)).Status); // not used until then
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
    });

    [Fact]
    public Task The_details_button_says_what_it_does() => WithAsync("NoConflicts", (_, screen) =>
    {
        Assert.Equal("Show details", screen.DetailsText);
        screen.ShowsDetails = true;
        Assert.Equal("Hide details", screen.DetailsText);
        return Task.CompletedTask;
    });

    /// <summary>Steps 7 to 9 of the Windows plan: an unrelated change doesn't stop it, the other computer follows, and a restore here isn't an undo.</summary>
    [Fact]
    public async Task Combining_holds_on_the_other_computer_and_after_a_restore_here()
    {
        using var lab = await PlacementSyncLab.CreateAsync("PlacesJoined");
        var screen = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
        await screen.LoadCommand.ExecuteAsync(null);
        screen.ReviewCombineCommand.Execute(Assert.Single(screen.SamePlaces));
        await lab.Here.SetAsync(PlacementSyncLab.Day, PlacementField.Close("guest-services"), "Synthetic Unrelated");
        screen.CombineCandidate!.IsOne = true;
        await screen.SaveCombineCommand.ExecuteAsync(null);
        Assert.Empty(screen.SamePlaces);
        await lab.ExchangeAsync();
        await lab.ExchangeAsync();
        async Task<int> Kiosks(LabComputer c) => (await c.Placement.LoadLocationsAsync()).Count(l => l.Name == "Synthetic Kiosk");
        Assert.Equal((1, 1), (await Kiosks(lab.Here), await Kiosks(lab.Others[0])));

        var backup = (await lab.Here.Workflow.ListBackupsAsync())[0];
        Assert.Equal(PlacementBackupReason.Locations, backup.Reason);
        Assert.Equal(PlacementRestoreStatus.Restored, await lab.Here.Workflow.RestoreAsync(backup.Id));
        await lab.Here.JoinAsync();
        await lab.ExchangeAsync();
        Assert.Equal((1, 1), (await Kiosks(lab.Here), await Kiosks(lab.Others[0])));
    }

    [Fact]
    public void Backups_of_one_minute_show_seconds_and_damaged_ones_cannot_be_restored()
    {
        var at = new DateTimeOffset(2027, 1, 1, 4, 30, 5, TimeSpan.Zero);
        var shown = PlacementSyncBackupViewModel.From(
        [
            new PlacementSyncBackup("c", 3, at.AddSeconds(20), PlacementBackupReason.BeforeRestore, 1, 1, 11, true) { IsNeeded = true },
            new PlacementSyncBackup("b", 2, at, PlacementBackupReason.Unknown, 0, 0, 0, false),
            new PlacementSyncBackup("a", 1, at.AddHours(-1), PlacementBackupReason.FirstSync, 1, 1, 11, true),
        ]);
        Assert.Equal(
            ["Thursday, December 31, 2026 at 11:30:25 PM ET", "Thursday, December 31, 2026 at 11:30:05 PM ET", "Thursday, December 31, 2026 at 10:30 PM ET"],
            shown.Select(b => b.Title));
        Assert.Equal(["Usable", "Damaged", "Usable"], shown.Select(b => b.StateText));
        Assert.Equal("Damaged — cannot be restored.", shown[1].Contents);
        Assert.NotNull(shown[0].KeptText);
        Assert.Null(shown[2].KeptText);
    }

    // An unfinished restore, seen from the ordinary screens

    private sealed class StaysFailed : IPlacementRestoreRecovery
    {
        public PlacementRestoreState State { get; set; } = PlacementRestoreState.Unfinished;

        public PlacementRestoreStatus Answer { get; set; } = PlacementRestoreStatus.Interrupted;

        public PlacementRestoreState Check() => State;

        public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => Task.FromResult(Answer);
    }

    private static PlacementViewModel Placement(LabComputer computer, IPlacementRestoreRecovery restore) => new(
        computer.Placement, null, null, null, null, () => Day, delay: (_, token) => Task.Delay(Timeout.Infinite, token), renderPng: _ => [1],
        rulesStore: computer.Rules, roster: new AdmissionsRosterState(computer.Roster), restore: restore);

    [Fact]
    public Task Placement_shows_nothing_mixed_changes_nothing_and_can_finish_the_restore() => WithAsync("InterruptedRestore", async (lab, _) =>
    {
        var files = Directory.GetFiles(lab.Here.Local, "*.json").ToDictionary(f => f, File.ReadAllText);
        var placement = Placement(lab.Here, lab.Here.Recovery);
        await placement.ActivateAsync();
        Assert.True(placement.IsRestoreUnfinished);
        Assert.True(placement.CanFinishRestore);
        Assert.False(placement.IsEditingPlacement || placement.IsDayPreviewShown || placement.IsRosterPanelShown);
        await placement.CopyImageCommand.ExecuteAsync(null);
        Assert.True(placement.StatusIsError);
        Assert.Contains("nothing was changed", placement.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(files, Directory.GetFiles(lab.Here.Local, "*.json").ToDictionary(f => f, File.ReadAllText));

        await placement.FinishRestoreCommand.ExecuteAsync(null);
        Assert.False(placement.IsRestoreUnfinished);
        Assert.False(placement.StatusIsError);
        Assert.Equal("Synthetic Kim", placement.DayEditor!.Rows.Single(r => r.LocationId == "guest-services").Open);
    });

    [Fact]
    public Task A_restore_that_starts_while_placement_is_open_stops_its_saving() => WithAsync("Empty", async (lab, _) =>
    {
        var restore = new StaysFailed { State = PlacementRestoreState.None };
        var placement = Placement(lab.Here, restore);
        await placement.ActivateAsync();
        placement.DayEditor!.Rows.Single(r => r.LocationId == "guest-services").Open = "Synthetic Typed";
        restore.State = PlacementRestoreState.Unfinished;
        await placement.FlushForCloseAsync();
        Assert.Equal("Synthetic Rivera", (await lab.Here.Placement.LoadDayAsync(Day)).Value(PlacementField.Open("guest-services")));
        Assert.True(placement.IsRestoreUnfinished);

        restore.State = PlacementRestoreState.None;
        restore.Answer = PlacementRestoreStatus.Restored;
        Assert.True(await placement.FlushForCloseAsync()); // the entry wasn't lost: it is saved once the restore is done
        Assert.Equal("Synthetic Typed", (await lab.Here.Placement.LoadDayAsync(Day)).Value(PlacementField.Open("guest-services")));
    });

    [Fact]
    public Task Newer_changes_are_explained_before_the_backup_replaces_them() => WithAsync("InterruptedRestore", async (lab, _) =>
    {
        await lab.Here.SetAsync(Day.AddDays(3), PlacementField.Open("guest-services"), "Synthetic Newer");
        var placement = Placement(lab.Here, lab.Here.Recovery);
        await placement.ActivateAsync();
        await placement.FinishRestoreCommand.ExecuteAsync(null);
        Assert.True(placement.IsRestoreUnfinished);
        Assert.Equal("Back up and restore again", placement.RestoreActionText);
        Assert.Equal("Synthetic Newer", (await lab.Here.Placement.LoadDayAsync(Day.AddDays(3))).Value(PlacementField.Open("guest-services")));
        await placement.FinishRestoreCommand.ExecuteAsync(null);
        Assert.False(placement.IsRestoreUnfinished);
        Assert.Contains(Directory.GetFiles(lab.Here.Backups, "admissions-placement.json", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("Synthetic Newer", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(PlacementRestoreStatus.Interrupted)]
    [InlineData(PlacementRestoreStatus.Busy)]
    [InlineData(PlacementRestoreStatus.BackupUnusable)]
    [InlineData(PlacementRestoreStatus.BackupFailed)]
    public Task A_restore_that_still_cannot_finish_stays_unfinished_and_says_why(PlacementRestoreStatus answer) => WithAsync("Empty", async (lab, _) =>
    {
        var placement = Placement(lab.Here, new StaysFailed { Answer = answer });
        await placement.ActivateAsync();
        await placement.FinishRestoreCommand.ExecuteAsync(null);
        Assert.True(placement.IsRestoreUnfinished);
        Assert.True(placement.StatusIsError);
        Assert.NotEmpty(placement.StatusMessage!);
    });

    [Fact]
    public Task When_the_backup_is_not_known_there_is_nothing_to_finish_here() => WithAsync("Empty", async (lab, _) =>
    {
        var placement = Placement(lab.Here, new StaysFailed { State = PlacementRestoreState.UnfinishedUnknown });
        await placement.ActivateAsync();
        Assert.True(placement.IsRestoreUnfinished);
        Assert.False(placement.CanFinishRestore);
        Assert.Contains("has to be chosen again", placement.RestoreText, StringComparison.Ordinal);
    });

    private sealed class AnswersInTurn(params PlacementRestoreState[] answers) : IPlacementRestoreRecovery
    {
        private int _asked;

        public PlacementRestoreState Check() => answers[Math.Min(_asked++, answers.Length - 1)];

        public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => Task.FromResult(PlacementRestoreStatus.Interrupted);
    }

    [Theory]
    [InlineData(PlacementRestoreState.None, PlacementRestoreState.None, true)]
    [InlineData(PlacementRestoreState.Unfinished, PlacementRestoreState.Unfinished, false)]
    [InlineData(PlacementRestoreState.UnfinishedUnknown, PlacementRestoreState.UnfinishedUnknown, false)]
    [InlineData(PlacementRestoreState.None, PlacementRestoreState.Unfinished, false)] // interrupted while the picture's data was being read
    public Task The_morning_message_leaves_out_a_picture_of_partly_restored_data(PlacementRestoreState before, PlacementRestoreState after, bool isShown) => WithAsync("Empty", async (lab, _) =>
    {
        var associate = new AssociateViewModel(
            new FakeAssociatePassdownService(), new FakeClock(new DateTimeOffset(Day.ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero)),
            placementStore: lab.Here.Placement, placementRestore: new AnswersInTurn(before, after));
        await associate.PendingLoad;
        await associate.OpenMorningMessageCommand.ExecuteAsync(null);
        var message = associate.MorningMessage;
        Assert.True(message.IsOpen);
        Assert.Equal(isShown, message.ShowPlacementPicture);
        Assert.Equal(isShown, message.PlacementPicturePng is not null);
        Assert.Equal(!isShown, message.Notices.Any(n => n.Contains("only partly restored", StringComparison.Ordinal)));
    });
}
