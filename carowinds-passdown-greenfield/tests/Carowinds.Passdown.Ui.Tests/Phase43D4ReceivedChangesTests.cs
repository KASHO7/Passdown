using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4: the roster screen and the Morning Message while synchronization changes saved data under them. Synthetic names only.
/// </summary>
public sealed class Phase43D4ReceivedChangesTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-43d4r-{Guid.NewGuid():N}");

    public Phase43D4ReceivedChangesTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string RosterPath => Path.Combine(_directory, "admissions-roster.json");

    // ----- Roster settings -----

    private async Task<(AdmissionsRosterSettingsViewModel Screen, AdmissionsRosterState State)> OpenRosterAsync()
    {
        var store = new FileAdmissionsRosterStore(RosterPath);
        var seed = AdmissionsRoster.Empty.Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead).Add("Synthetic Lopez", AdmissionsRosterGroup.TeamLead);
        if (!File.Exists(RosterPath))
        {
            Assert.Empty((await store.ApplyEditAsync(AdmissionsRosterEdit.Between(AdmissionsRoster.Empty, seed))).Conflicts);
        }

        var state = new AdmissionsRosterState(store);
        var screen = new AdmissionsRosterSettingsViewModel(state);
        await screen.PendingLoad;
        screen.ShowInactive = true;
        return (screen, state);
    }

    /// <summary>What a pass does to the roster file, then the reading again that follows it.</summary>
    private async Task ArriveAsync(AdmissionsRosterState state, Func<AdmissionsRoster, AdmissionsRoster> change)
    {
        var other = new FileAdmissionsRosterStore(RosterPath);
        var before = (await other.LoadAsync()).Roster;
        Assert.Empty((await other.ApplyEditAsync(AdmissionsRosterEdit.Between(before, change(before)))).Conflicts);
        await state.ReloadAsync();
    }

    private static AdmissionsRosterMemberViewModel Row(AdmissionsRosterSettingsViewModel screen, string id) => screen.Supervisors.Concat(screen.TeamLeads).Single(r => r.Id == id);

    private static string IdOf(AdmissionsRoster roster, string name) => roster.Find(name)!.Id;

    [Fact]
    public Task Received_roster_changes_show_in_place_and_other_rows_stay() => UiThreadPump.RunAsync(async () =>
    {
        var (screen, state) = await OpenRosterAsync();
        var roster = state.Current;
        var (kim, lopez) = (IdOf(roster, "Synthetic Kim"), IdOf(roster, "Synthetic Lopez"));
        var kimRow = Row(screen, kim);

        await ArriveAsync(state, r => r.Rename(lopez, "Synthetic Lopez-Hart").SetActive(lopez, false));
        Assert.Same(kimRow, Row(screen, kim));
        Assert.Equal(("Synthetic Lopez-Hart", false), (Row(screen, lopez).Name, Row(screen, lopez).IsActive));
    });

    [Fact]
    public Task A_rename_in_progress_keeps_what_was_typed_and_saving_it_asks_instead_of_replacing() => UiThreadPump.RunAsync(async () =>
    {
        var (screen, state) = await OpenRosterAsync();
        var kim = IdOf(state.Current, "Synthetic Kim");
        var row = Row(screen, kim);
        row.StartRenameCommand.Execute(null);
        row.EditName = "Synthetic Kimberly";

        await ArriveAsync(state, r => r.Rename(kim, "Synthetic Kimball"));
        Assert.Same(row, Row(screen, kim));
        Assert.True(row.IsEditing);
        Assert.Equal("Synthetic Kimberly", row.EditName);

        await row.SaveRenameCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Kimball", (await new FileAdmissionsRosterStore(RosterPath).LoadAsync()).Roster.Members.Single(m => m.Id == kim).DisplayName);
        Assert.True(screen.MessageIsError);
        Assert.Equal("Synthetic Kimball", Row(screen, kim).Name); // now shows what is saved, and the user decides again
    });

    [Fact]
    public Task Giving_up_a_rename_shows_what_arrived_meanwhile() => UiThreadPump.RunAsync(async () =>
    {
        var (screen, state) = await OpenRosterAsync();
        var kim = IdOf(state.Current, "Synthetic Kim");
        var row = Row(screen, kim);
        row.StartRenameCommand.Execute(null);
        await ArriveAsync(state, r => r.Rename(kim, "Synthetic Kimball"));
        row.CancelRenameCommand.Execute(null);
        Assert.Equal("Synthetic Kimball", Row(screen, kim).Name);
    });

    // ----- Morning Message -----

    [Fact]
    public async Task The_Morning_Message_picture_follows_received_placements_and_keeps_what_was_typed()
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        var writer = new PlacementViewModelTests.FakeFormattedWriter();
        var service = new FakeAssociatePassdownService();
        var associate = new AssociateViewModel(service, new FakeClock(FixedNow), placementStore: store, formattedClipboardWriter: writer);
        await associate.PendingLoad;
        await UiThreadPump.RunAsync(() => associate.OpenMorningMessageCommand.ExecuteAsync(null));
        var message = associate.MorningMessage;
        Assert.False(message.ShowPlacementPicture);
        message.Reminders = "- Synthetic reminder";
        var saves = service.SaveCalls.Count;
        message.PlacementNote = _ => Task.FromResult<string?>("2 synchronization conflicts affect this date's placement. Review in Placement.");

        store.Days[associate.SelectedDate] = new([new PlacementAssignment("admissions-one", "Synthetic Rivera", "Synthetic Kim", false)], ["", "", "", ""]);
        message.RefreshPlacement(new HashSet<DateOnly> { associate.SelectedDate.AddDays(1) });
        await message.PendingPlacementRefresh;
        Assert.False(message.ShowPlacementPicture); // another date: nothing read

        await UiThreadPump.RunAsync(async () =>
        {
            message.RefreshPlacement(new HashSet<DateOnly> { associate.SelectedDate });
            await message.PendingPlacementRefresh;
        });
        Assert.True(message.ShowPlacementPicture);
        Assert.Equal("- Synthetic reminder", message.Reminders);
        Assert.Contains("Synthetic reminder", message.PreviewText, StringComparison.Ordinal);
        Assert.Contains("2 synchronization conflicts affect this date's placement. Review in Placement. The placement picture uses the values saved on this computer.", message.Notices);
        Assert.DoesNotContain("synchronization", message.PreviewText, StringComparison.Ordinal);
        Assert.Equal(saves, service.SaveCalls.Count);

        await UiThreadPump.RunAsync(() => message.CopyFormattedCommand.ExecuteAsync(null));
        var (html, plain) = Assert.Single(writer.Writes);
        Assert.DoesNotContain("synchronization", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synchronization", plain, StringComparison.OrdinalIgnoreCase);
    }
}
