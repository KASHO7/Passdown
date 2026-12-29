using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D3: the comparison, review and restore screens' view models over the real services on simulated computers (no window).
/// Synthetic names only.
/// </summary>
public sealed class Phase43D3PlacementSyncTests
{
    private static readonly DateOnly Day = PlacementSyncLab.Day;

    private static Task RunAsync(Func<Task> test) => UiThreadPump.RunAsync(test);

    private static async Task WithAsync(string scenario, Func<PlacementSyncLab, PlacementSyncViewModel, Task> test) => await RunAsync(async () =>
    {
        using var lab = await PlacementSyncLab.CreateAsync(scenario);
        var screen = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
        await screen.LoadCommand.ExecuteAsync(null);
        await test(lab, screen);
    });

    private static PlacementSyncConflictViewModel Find(PlacementSyncReviewViewModel review, string title, string field) =>
        review.Items.Single(i => i.Text.Title.StartsWith(title, StringComparison.Ordinal) && i.Text.Field == field);

    private static async Task ChooseAsync(PlacementSyncReviewViewModel review, PlacementSyncConflictViewModel item, string action)
    {
        review.Current = item;
        item.Choices.First(c => c.Choice.Action == action).IsSelected = true;
        await review.UseSelectedCommand.ExecuteAsync(null);
    }

    private static Task<string> OpeningAsync(LabComputer computer, int days = 0) => GetAsync(computer, PlacementField.Open("guest-services"), days);

    private static async Task<string> GetAsync(LabComputer computer, PlacementField field, int days = 0) => (await computer.Placement.LoadDayAsync(Day.AddDays(days))).Value(field);

    [Fact]
    public Task An_empty_folder_is_explained_and_confirming_needs_no_review() => WithAsync("Empty", async (lab, screen) =>
    {
        Assert.True(screen.IsPreview);
        Assert.Contains("no Placement data yet", screen.DestinationText, StringComparison.Ordinal);
        Assert.Equal("No Placement data yet", screen.ThereText);
        Assert.False(screen.ReviewCommand.CanExecute(null));
        Assert.True(screen.ConfirmCommand.CanExecute(null));
        Assert.Empty(Directory.GetFileSystemEntries(lab.Folder));
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
        Assert.Contains("still has to send it", screen.ConnectedText, StringComparison.Ordinal); // never claims the other computers have it
    });

    [Fact]
    public Task The_preview_counts_both_sides_and_lists_the_additions() => WithAsync("NoConflicts", (_, screen) =>
    {
        Assert.Contains("from 1 computer.", screen.DestinationText, StringComparison.Ordinal);
        Assert.StartsWith("2 dates", screen.HereText, StringComparison.Ordinal);
        Assert.Equal("Oct 17, 2026 – Oct 24, 2026", screen.HereDates);
        Assert.Equal("1 assignment on 1 date", screen.Summary.Single(r => r.Label == "Added to this computer").Value);
        Assert.Equal("None", screen.Summary.Single(r => r.Label == "Conflicts").Value);
        Assert.Empty(screen.Details); // only built when opened
        screen.ShowsDetails = true;
        Assert.Contains(screen.Details[0].Rows, r => r is { Where: "Oct 25, 2026 · Guest Services (1230) · Closing", Value: "Synthetic Kim" });
        return Task.CompletedTask;
    });

    [Fact]
    public Task Cancel_changes_nothing() => WithAsync("Conflicts", async (lab, screen) =>
    {
        var closed = 0;
        screen.Closed += (_, _) => closed++;
        screen.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        Assert.Equal("Synthetic Kim", await OpeningAsync(lab.Here));
        Assert.False((await lab.Here.Workflow.LookAsync(lab.Folder)).IsJoined);
        Assert.Empty(await lab.Here.Workflow.ListBackupsAsync());
    });

    [Fact]
    public Task Nothing_is_preselected_and_every_kind_is_described_in_words() => WithAsync("Conflicts", async (_, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        Assert.All(review.Items, i => Assert.All(i.Choices, c => Assert.False(c.IsSelected)));
        Assert.False(review.UseSelectedCommand.CanExecute(null));
        Assert.True(review.HasFilters);

        var names = review.Items.First(i => i.Text.Title == "Guest Services (1230)" && i.Text.Date == "Saturday, October 17, 2026");
        Assert.Equal("Opening · Saturday, October 17, 2026", names.Text.Context);
        Assert.Equal(["Keep this computer's value", "Use the other computer's value"], names.Choices.Select(c => c.Choice.Action));
        Assert.Equal(["Synthetic Kim", "Synthetic Rivera"], names.Choices.Select(c => c.Choice.Text));
        Assert.Equal("This computer · shown here now", names.Choices[0].Choice.Source);

        var cleared = review.Items.Single(i => i.Text.Date == "Sunday, October 18, 2026");
        Assert.Contains(cleared.Choices, c => c.Choice is { Action: "Keep it cleared", Text: "No name (cleared)" });
        Assert.Contains(review.Items, i => i.Text.Title.StartsWith("Toll Plaza", StringComparison.Ordinal));
        Assert.Contains(review.Items, i => i.Text is { Group: PlacementSyncGroup.Roster, Title: "Synthetic Morgan" });
        var rule = review.Items.Single(i => i.Text.Field == "Operating rule");
        Assert.Contains(rule.Choices, c => c.Choice.Text.Contains("opens with the park", StringComparison.Ordinal));
        Assert.Contains(rule.Choices, c => c.Choice.Text.Contains("closed until you reopen it", StringComparison.Ordinal));
        Assert.NotNull(review.SameNamedPlaces);

        // Nothing technical reaches the screen.
        var all = string.Join('\n', review.Items.SelectMany(i => i.Choices.Select(c => c.Choice.AutomationName).Append(i.AutomationName).Append(i.Text.Explanation)));
        Assert.DoesNotMatch("custom-|[0-9a-f]{16}|guest-services|person/|day/|sequence|version vector|tombstone", all);
    });

    [Fact]
    public Task Choices_in_the_preview_survive_closing_the_review_and_are_saved_by_confirming() => WithAsync("Conflicts", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        var total = review.Items.Count;
        await ChooseAsync(review, review.Items.First(i => i.Text.Date == "Saturday, October 17, 2026"), "Use the other computer's value");
        Assert.Equal($"{total - 1} conflicts open · 1 chosen", review.ProgressText);
        Assert.Equal("Synthetic Kim", await OpeningAsync(lab.Here)); // not before confirming
        review.CloseCommand.Execute(null);
        Assert.True(screen.IsPreview);
        Assert.Equal(1, screen.PreparedCount);

        await screen.ReviewCommand.ExecuteAsync(null);
        Assert.Single(screen.Review!.Items, i => i is { IsPrepared: true, StatusText: "Chosen" });
        screen.Review.CloseCommand.Execute(null);
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
        Assert.Equal("Synthetic Rivera", await OpeningAsync(lab.Here));
        Assert.Equal("Synthetic Avery", await OpeningAsync(lab.Here, 1)); // an open one keeps this computer's value
        Assert.Equal(total - 1, screen.ConflictCount);
    });

    [Fact]
    public Task Taking_a_choice_back_leaves_the_conflict_open() => WithAsync("Conflicts", async (_, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        var item = review.Items[0];
        await ChooseAsync(review, item, item.Choices[0].Choice.Action);
        Assert.Single(review.Prepared);
        review.Current = item;
        review.ReviewLaterCommand.Execute(null);
        Assert.Empty(review.Prepared);
        Assert.Equal("Later", item.StatusText);
    });

    [Fact]
    public Task A_changed_comparison_is_shown_again_and_must_be_confirmed_again() => WithAsync("Conflicts", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        await ChooseAsync(screen.Review!, screen.Review!.Items[0], "Use the other computer's value");
        await lab.OtherComputerChangesAsync("Synthetic Newer"); // while the review is open
        screen.Review!.CloseCommand.Execute(null);
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsPreview);
        Assert.Contains("nothing was combined", screen.Notice, StringComparison.Ordinal);
        Assert.False((await lab.Here.Workflow.LookAsync(lab.Folder)).IsJoined);
        Assert.Equal(1, screen.PreparedCount); // the same conflict with the same values keeps its choice
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
    });

    [Fact]
    public Task Without_a_backup_it_says_so_and_can_be_tried_again() => WithAsync("Conflicts", async (lab, screen) =>
    {
        lab.BlockBackups(true);
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsProblem);
        Assert.Equal("The backup couldn't be made", screen.ProblemTitle);
        lab.BlockBackups(false);
        await screen.LoadCommand.ExecuteAsync(null);
        await screen.ConfirmCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
    });

    [Fact]
    public Task An_unavailable_folder_is_not_called_empty() => WithAsync("Conflicts", async (lab, screen) =>
    {
        lab.HideFolder(true);
        await screen.LoadCommand.ExecuteAsync(null);
        Assert.True(screen.IsProblem);
        Assert.Contains("not treated as empty", screen.ProblemText, StringComparison.Ordinal);
        Assert.False(screen.ConfirmCommand.CanExecute(null));
    });

    [Fact]
    public Task What_is_in_conflict_is_not_also_counted_as_added() => WithAsync("Conflicts", (_, screen) =>
    {
        var added = screen.Summary.Single(r => r.Label == "Added to this computer");
        Assert.Equal(("1 location", null), (added.Value, added.Note)); // the closed location and the cleared name are conflicts
        Assert.Equal("1 assignment on 1 date, 1 location", screen.Summary.Single(r => r.Label == "Added to the sync folder").Value);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Resolving_each_conflict_saves_it_at_once_and_reaches_the_other_computer() => WithAsync("Joined", async (lab, screen) =>
    {
        Assert.True(screen.IsConnected);
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        for (var i = 0; !review.IsAllSettled; i++)
        {
            Assert.True(i < 20, "The review never finished.");
            var item = review.Items.First(x => x.IsOpen);
            item.NewName = item.Text.Group == PlacementSyncGroup.Roster ? "Synthetic Morgan B" : string.Empty; // two records with one name: one is renamed
            await ChooseAsync(review, item, item.Choices[0].Choice.Action);
        }

        Assert.EndsWith("are settled", review.ProgressText, StringComparison.Ordinal);
        Assert.False(review.Current!.CanChoose);
        Assert.False(review.ReviewLaterCommand.CanExecute(null));
        review.CloseCommand.Execute(null);
        Assert.Equal((true, 0), (screen.IsConnected, screen.ConflictCount));
        await lab.ExchangeAsync();
        Assert.Equal(await lab.Here.ShowAsync(), await lab.Others[0].ShowAsync());
        Assert.Equal("Synthetic Kim", await OpeningAsync(lab.Others[0]));
    });

    [Fact]
    public Task Review_later_moves_on_and_the_conflict_is_still_there_after_a_restart() => WithAsync("Joined", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        var (first, count) = (review.Current!, review.OpenCount);
        review.ReviewLaterCommand.Execute(null);
        Assert.NotSame(first, review.Current);
        Assert.Equal("Later", first.StatusText);
        review.CloseCommand.Execute(null);
        lab.Here.Restart();
        var again = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
        await again.LoadCommand.ExecuteAsync(null);
        Assert.Equal(count, again.ConflictCount);
    });

    [Fact]
    public Task A_decision_on_changed_values_is_refused_and_the_current_ones_are_shown() => WithAsync("Joined", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var review = screen.Review!;
        var item = review.Items.First(i => i.Text.Date == "Saturday, October 17, 2026");
        review.Current = item;
        item.Choices[1].IsSelected = true;
        await lab.Others[0].SetAsync(Day, PlacementField.Open("guest-services"), "Synthetic Newer");
        await lab.Others[0].FinishAsync();
        lab.FolderArrives(lab.Others[0]);
        await lab.Here.FinishAsync();
        await review.UseSelectedCommand.ExecuteAsync(null);
        Assert.Contains("nothing was saved", review.Message, StringComparison.Ordinal);
        Assert.Equal("Synthetic Kim", await OpeningAsync(lab.Here));
        Assert.Contains(review.Current!.Choices, c => c.Choice.Text == "Synthetic Newer" && !c.IsSelected);
    });

    [Fact]
    public Task Closed_and_names_offers_both_and_each() => WithAsync("Joined", async (lab, screen) =>
    {
        await screen.ReviewCommand.ExecuteAsync(null);
        var item = screen.Review!.Items.First(i => i.Text.Title.StartsWith("Toll Plaza", StringComparison.Ordinal));
        Assert.Equal(["Keep it closed", "Keep the names", "Keep both"], item.Choices.Select(c => c.Choice.Action));
        await ChooseAsync(screen.Review, item, "Keep it closed");
        Assert.Equal(string.Empty, await GetAsync(lab.Here, PlacementField.Open("toll-plaza"), 2));
        Assert.Equal(PlacementDay.ClosedValue, await GetAsync(lab.Here, PlacementField.Closed("toll-plaza"), 2));
    });

    [Fact]
    public Task Three_computers_are_told_apart() => WithAsync("ThreeComputers", async (_, screen) =>
    {
        Assert.Contains("from 2 computers", screen.DestinationText, StringComparison.Ordinal);
        await screen.ReviewCommand.ExecuteAsync(null);
        var item = Assert.Single(screen.Review!.Items);
        Assert.Equal(["Keep this computer's value", "Use Computer 2's value", "Use Computer 3's value"], item.Choices.Select(c => c.Choice.Action));
        Assert.Equal(3, item.Choices.Select(c => c.Choice.Text).Distinct().Count());
        Assert.False(screen.Review.HasFilters);
    });

    [Fact]
    public Task An_interrupted_first_synchronization_is_finished_from_where_it_stopped() => WithAsync("Interrupted", async (lab, screen) =>
    {
        Assert.True(screen.IsUnfinished);
        Assert.False(screen.ConfirmCommand.CanExecute(null));
        await screen.FinishCommand.ExecuteAsync(null);
        Assert.True(screen.IsConnected);
        Assert.Single(await lab.Here.Workflow.ListBackupsAsync());
    });

    [Fact]
    public Task An_interrupted_restore_comes_first() => WithAsync("InterruptedRestore", async (_, screen) =>
    {
        Assert.True(screen.IsUnfinishedRestore);
        Assert.True(screen.CanFinishRestore);
        await screen.FinishRestoreCommand.ExecuteAsync(null);
        Assert.Contains("synchronization is off", screen.Notice, StringComparison.Ordinal);
        Assert.True(screen.IsPreview); // compare and confirm again
    });

    [Fact]
    public Task Restoring_is_asked_first_and_needs_a_new_confirmation_afterwards() => WithAsync("Joined", async (lab, screen) =>
    {
        await lab.Here.SetAsync(Day, PlacementField.Open("guest-services"), "Synthetic Later");
        await screen.ShowBackupsCommand.ExecuteAsync(null);
        var backup = Assert.Single(screen.Backups);
        screen.ChooseBackupCommand.Execute(backup);
        Assert.True(screen.IsConfirmingRestore);
        screen.CancelRestoreCommand.Execute(null);
        Assert.False(screen.IsConfirmingRestore);
        Assert.Equal("Synthetic Later", await OpeningAsync(lab.Here));
        screen.ChooseBackupCommand.Execute(backup);
        await screen.RestoreCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Kim", await OpeningAsync(lab.Here));
        Assert.True(screen.IsPreview);
        Assert.Equal(2, (await lab.Here.Workflow.ListBackupsAsync()).Count);
    });

    [Fact]
    public Task A_damaged_backup_is_listed_and_cannot_be_chosen() => WithAsync("Backups", async (_, screen) =>
    {
        await screen.ShowBackupsCommand.ExecuteAsync(null);
        Assert.Equal(5, screen.Backups.Count);
        var damaged = Assert.Single(screen.Backups, b => !b.Backup.IsUsable);
        Assert.Equal("Damaged — cannot be restored.", damaged.Contents);
        screen.ChooseBackupCommand.Execute(damaged);
        Assert.False(screen.IsConfirmingRestore);
        screen.CloseBackupsCommand.Execute(null);
        Assert.True(screen.IsConnected);
    });

    [Fact]
    public void A_backup_shows_the_park_s_time()
    {
        var backup = new PlacementSyncBackup("b", 1, new DateTimeOffset(2027, 1, 1, 4, 30, 0, TimeSpan.Zero), PlacementBackupReason.FirstSync, 1, 1, 11, true);
        Assert.Equal("Thursday, December 31, 2026 at 11:30 PM ET", new PlacementSyncBackupViewModel(backup).Title);
    }

    [Fact]
    public void Every_status_has_words_of_its_own()
    {
        foreach (var status in Enum.GetValues<PlacementSyncStatus>())
        {
            var (title, text) = PlacementSyncPresentation.Problem(status);
            Assert.NotEmpty(title);
            Assert.NotEmpty(text);
        }
    }

    [Theory]
    [InlineData("day/2026-10-17/guest-services/open", "", "No name (cleared)")]
    [InlineData("day/2026-10-17/guest-services/closed", "", "Not closed")]
    [InlineData("person/p1/role", "TeamLead", "Team Lead")]
    [InlineData("choice/guest-services/2026-10-17", "", "No choice for this date (removed)")]
    [InlineData("rule/guest-services", "not a rule", "A rule this version can't show")]
    public void Values_are_said_in_words(string key, string value, string expected) => Assert.Equal([expected], PlacementSyncPresentation.ValueLines(key, value));
}
