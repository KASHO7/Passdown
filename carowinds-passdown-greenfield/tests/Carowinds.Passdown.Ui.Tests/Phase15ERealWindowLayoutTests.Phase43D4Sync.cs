using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43D4 (§22): a received change while a name is being typed in a real window. The open suggestion list, the keyboard focus and the
/// typed text stay; the other fields show the change; the pick still works. Synthetic names only.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    private static async Task ArriveAsync(PlacementHarness h, PlacementDay day)
    {
        h.Store.Days[h.Placement.Date] = day;
        h.Placement.Receive(new PlacementSyncReceivedEventArgs([$"day/{h.Placement.Date:yyyy-MM-dd}/x"]));
        await h.Placement.PendingReceive;
        Dispatcher.UIThread.RunJobs();
    }

    private static bool HasFocusIn(PlacementHarness h, Control box) =>
        TopLevel.GetTopLevel(box)!.FocusManager!.GetFocusedElement() is Visual focused && (ReferenceEquals(focused, box) || focused.GetVisualAncestors().Contains(box));

    [Fact]
    public async Task Phase43D4_ReceivedChange_WhileTyping_KeepsTheListFocusAndText_AndThePickWorks()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Pa");
            Assert.True(box.IsDropDownOpen);

            // Another computer named the closing shift and a Breaker / Float.
            var stored = h.Store.Days.GetValueOrDefault(h.Placement.Date)?.For(GuestServices)?.Open ?? string.Empty;
            await ArriveAsync(h, new PlacementDay([new PlacementAssignment(GuestServices, stored, "Synthetic Hayes", false)], ["Synthetic Vance", "", "", ""]));

            Assert.True(box.IsDropDownOpen);
            Assert.True(HasFocusIn(h, box));
            Assert.Equal("Pa", box.Text);
            Assert.Equal("Synthetic Hayes", h.Row(GuestServices).Close);
            Assert.Equal("Synthetic Vance", h.FieldValue("breaker", "AM 1"));
            Assert.Same(box, h.DayField(GuestServices, "Open"));

            var row = h.Row(GuestServices);
            h.ClickSuggestion(box, "Synthetic Patel");
            Assert.Same(row, h.Row(GuestServices)); // not under the pick
            Assert.Equal("Synthetic Patel", h.Row(GuestServices).Open);
            Assert.True(await h.Placement.FlushAsync());
            await h.Placement.PendingReceive;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Patel", h.Row(GuestServices).Open);
            await h.LeaveAndReturnAsync();
            Assert.False(h.Placement.IsReceivedWaiting);
            Assert.Equal(("Synthetic Patel", "Synthetic Hayes"), (h.Stored(GuestServices, "Open"), h.Stored(GuestServices, "Close")));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Phase 43D4A: the same with the keyboard, also when the change arrives while the selection is already in the list, or the list is closed.</summary>
    [Theory]
    [InlineData(PhysicalKey.Enter, "Synthetic Patel")]
    [InlineData(PhysicalKey.Tab, "Synthetic Patel")]
    [InlineData(PhysicalKey.Escape, null)]
    public async Task Phase43D4_ReceivedChange_WhileChoosingWithTheKeyboard_KeepsTheChoice(PhysicalKey key, string? picked)
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Patel");
            h.Key(PhysicalKey.ArrowDown);
            var typed = box.Text;
            var stored = h.Store.Days.GetValueOrDefault(h.Placement.Date)?.For(GuestServices)?.Open ?? string.Empty;
            await ArriveAsync(h, new PlacementDay([new PlacementAssignment(GuestServices, stored, "Synthetic Hayes", false)], ["", "", "", ""]));
            Assert.True(box.IsDropDownOpen);
            Assert.Equal(typed, box.Text);
            h.Key(key);
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("Synthetic Hayes", h.Row(GuestServices).Close);
            if (picked is null)
            {
                Assert.True(HasFocusIn(h, box)); // the list is closed, the field is still being worked on
                await ArriveAsync(h, new PlacementDay([new PlacementAssignment(GuestServices, "Synthetic Patton", "Synthetic Vance", false)], ["", "", "", ""]));
                Assert.NotEqual("Synthetic Patton", box.Text);
                Assert.Equal("Synthetic Vance", h.Row(GuestServices).Close);
                return;
            }

            Assert.Equal(picked, h.Row(GuestServices).Open);
            Assert.True(await h.Placement.FlushAsync());
            await h.LeaveAndReturnAsync();
            Assert.Equal((picked, "Synthetic Hayes"), (h.Stored(GuestServices, "Open"), h.Stored(GuestServices, "Close")));
        }
        finally
        {
            h.Close();
        }
    }

    [Fact]
    public async Task Phase43D4_ReceivedName_ForTheFieldBeingTyped_NeverReplacesIt_AndTheSaveAsks()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Va");
            await ArriveAsync(h, new PlacementDay([new PlacementAssignment(GuestServices, "Synthetic Patton", "", false)], ["", "", "", ""]));
            Assert.Equal("Va", box.Text);
            Assert.True(HasFocusIn(h, box));

            h.ClickSuggestion(box, "Synthetic Valdez");
            Assert.Equal("Synthetic Valdez", h.Row(GuestServices).Open);
            Assert.False(await h.Placement.FlushAsync());
            Assert.True(h.Placement.HasSaveConflict); // both names are offered; nothing chose
            Assert.Equal("Synthetic Patton", h.Stored(GuestServices, "Open"));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Phase 43D4: with a damaged restore note, the way to choose the backup again is in the note itself and in view.</summary>
    [Theory]
    [InlineData(1280, 860)]
    [InlineData(960, 640)]
    public void Phase43D4_DamagedRestoreNote_OffersChoosingTheBackupInTheNote(double width, double height) => WithSyncScreen("InterruptedRestore", width, height, async (lab, screen, window) =>
    {
        var note = Path.Combine(lab.Here.Local, "placement-sync-state", "restore.json");
        await File.WriteAllTextAsync(note, "{ damaged");
        await screen.LoadCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.IsUnfinishedRestore);
        Assert.False(screen.CanFinishRestore);
        AssertInside(window, "ChooseRestoreBackupButton");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), c => c.Name == "FinishRestoreButton" && c.IsEffectivelyVisible);
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ChooseRestoreBackupButton");
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)button.Command!).ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.IsBackups);
        Assert.Equal("{ damaged", await File.ReadAllTextAsync(note)); // looking changes nothing
    });

    /// <summary>With a readable note it isn't offered: the restore is finished with the same backup.</summary>
    [Fact]
    public void Phase43D4_ReadableRestoreNote_DoesNotOfferChoosingAnotherBackup() => WithSyncScreen("InterruptedRestore", 960, 640, (lab, screen, window) =>
    {
        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.CanFinishRestore);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), c => c.Name == "ChooseRestoreBackupButton" && c.IsEffectivelyVisible);
        return Task.CompletedTask;
    });
}
