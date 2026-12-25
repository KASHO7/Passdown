using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.PassdownDatabaseLab;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The three reported text-loss defects on the real service, the real Early Ride Time service and a real SQLite file
/// (docs/passdown-text-loss-fix.md). Each test ends by "restarting": a new editor over newly opened repositories reads the
/// same file, so what is asserted is what an associate would find the next day. Only the network check is a fake.
/// </summary>
public sealed class PassdownTextLossPersistenceTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateOnly Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero);

    private readonly PassdownDatabaseLab _lab = new(Now);

    public void Dispose() => _lab.Dispose();

    private Task<App> StartAsync() => _lab.StartAsync();

    private static async Task TypeAndSaveAsync(App app, DateOnly date, string attendance, string note)
    {
        app.ViewModel.SelectedDate = date;
        await app.ViewModel.PendingLoad;
        app.ViewModel.ProjectedAttendanceText = attendance;
        app.ViewModel.OperationalNotesText = note;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
    }

    [Fact]
    public Task CheckOnlineThenNextDay_TheDatabaseKeepsEachDatesOwnPassdown() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day2, "2222", "Synthetic day two");
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");

        var check = app.ViewModel.CheckOnlineCommand.ExecuteAsync(null);
        app.ViewModel.SelectedDate = Day2;
        await app.ViewModel.PendingLoad;
        _lab.Online.Gate.SetResult();
        await check;
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        var two = (await StoredAsync(restarted, Day2))!;
        Assert.Equal((1111, null), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic day one"], one.OperationalNotes);
        Assert.Equal((2222, 77), (two.ProjectedAttendance, two.PreSolds));
        Assert.Equal(["Synthetic day two"], two.OperationalNotes);
        Assert.Empty(await restarted.Conflicts.ListAsync());
        restarted.ViewModel.SelectedDate = Day2;
        await restarted.ViewModel.PendingLoad;
        Assert.Equal(("2,222", "77"), (restarted.ViewModel.ProjectedAttendanceText, restarted.ViewModel.PreSoldsText));
    });

    [Fact]
    public Task TypingDuringCheckOnline_TheDatabaseHoldsTheTypedText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");

        var check = app.ViewModel.CheckOnlineCommand.ExecuteAsync(null);
        app.ViewModel.PreSoldsText = "77";
        app.ViewModel.OperationalNotesText = "Synthetic day one, longer";
        _lab.Online.Gate.SetResult();
        await check;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 77), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic day one, longer"], one.OperationalNotes);
        Assert.Empty(await restarted.Conflicts.ListAsync());
        Assert.Equal("77", restarted.ViewModel.PreSoldsText);
    });

    [Fact]
    public Task SavingEarlyRideTimeRightAfterTyping_TheDatabaseHoldsBoth() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic day one");
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        app.ViewModel.PreSoldsText = "77";

        await app.ViewModel.EarlyRideTimeEditor.SaveMonthlyErtCommand.ExecuteAsync(null);
        app.Autosave.ElapseLatest();
        await app.ViewModel.PendingAutosave;

        var restarted = await StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 77), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(["Synthetic Ride"], restarted.ViewModel.Workspace!.EarlyRideTime.Rides);
        Assert.Equal("77", restarted.ViewModel.PreSoldsText);
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    /// <summary>
    /// Another computer's version lands in the database while the date is open (a direct write; the whole Personal Sync pass is in
    /// <see cref="OpenEditorSyncProtectionTests"/>). It may be shown or become a conflict, but never disappear.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnImportedVersion_IsNeverOverwrittenWithoutAConflict(bool officialReloadBeforeTheEdit) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync();
        await TypeAndSaveAsync(app, Day1, "1111", "Synthetic Day One");
        var stored = (await app.Drafts.GetAsync(Day1))!;
        var imported = AssociateDraftPayloadSerializer.Deserialize(stored.PayloadJson) with { PreSolds = 99, ProjectedAttendance = 4444 };
        await app.Drafts.SaveAsync(stored with { PayloadJson = JsonSerializer.Serialize(imported) });

        if (officialReloadBeforeTheEdit)
        {
            await app.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day1));
            Assert.Equal(("99", "4,444"), (app.ViewModel.PreSoldsText, app.ViewModel.ProjectedAttendanceText));
        }

        app.ViewModel.OperationalNotesText = "Synthetic edit";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await StartAsync();
        var after = (await StoredAsync(restarted, Day1))!;
        Assert.Contains("Synthetic edit", JsonSerializer.Serialize(after));
        var conflicts = await restarted.Conflicts.ListAsync();
        if (officialReloadBeforeTheEdit)
        {
            Assert.Equal((99, 4444), (after.PreSolds, after.ProjectedAttendance));
            Assert.Empty(conflicts);
        }
        else
        {
            var kept = AssociateDraftPayloadSerializer.Deserialize(Assert.Single(conflicts).RemotePayloadJson!);
            Assert.Equal((99, 4444), (kept.PreSolds, kept.ProjectedAttendance));
        }
    });
}
