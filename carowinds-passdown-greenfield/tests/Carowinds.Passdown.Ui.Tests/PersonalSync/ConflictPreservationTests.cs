using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Ui.Tests.PersonalSync;

/// <summary>
/// Every way in which the audit of 2026-12-26 lost a saved or waiting version without a decision (docs/personal-sync-conflict-preservation.md; the
/// names start with its case numbers). Simulated computers, each with its own SQLite file, share one local folder; editors, saves, sync passes and
/// decisions are the real ones. Faults are database triggers. Versions are named after the computer that wrote them.
/// </summary>
public sealed class ConflictPreservationTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 9, 9);
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero); // 10:00 AM Eastern on Date.
    private static readonly Guid[] Ids = [Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc")];
    private static readonly string DraftId = SyncEntityIdentity.ForDraft(Date);

    private const string BreakState =
        "CREATE TRIGGER f1 BEFORE UPDATE ON sync_entity_state BEGIN SELECT RAISE(FAIL,'synthetic'); END; CREATE TRIGGER f2 BEFORE INSERT ON sync_entity_state BEGIN SELECT RAISE(FAIL,'synthetic'); END;";
    private const string RepairState = "DROP TRIGGER f1; DROP TRIGGER f2;";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-conflicts-{Guid.NewGuid():N}");
    private string SharedFolder => Path.Combine(_root, "shared");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ------------------------------------------------------------------ several genuine versions

    [Fact]
    public Task A1_KeepingThisDevice_AsksTheAuthorOfANewerVersion() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));

        await KeepAsync(a);
        await SyncAsync(b);
        Assert.Equal(("Y-from-B", "L-from-A"), await VersionsAsync(b));
    });

    [Fact]
    public Task A3_ThreeComputers_EachKeepingItsOwn_LoseNothing() => UiThreadPump.RunAsync(async () =>
    {
        var c = Start(2);
        var (a, b) = await ConflictAsync(c);
        await EditAsync(c, "Z-from-C");
        await SyncAsync(c);
        await KeepAsync(c);
        await SyncAsync(a);
        await KeepAsync(a);
        await SyncAsync(b, c);
        Assert.Equal(("Z-from-C", "L-from-A"), await VersionsAsync(c));
    });

    /// <summary>A types the shared text back (A6), or B arrives at A's text (A7); both then edit again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A6_A7_AfterAnAgreement_TheNextConflictKeepsBothVersions(bool undone) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await EditAsync(undone ? a : b, undone ? "BASE" : "L-from-A");
        await SyncAsync(b, a);
        await EditAsync(a, "M-from-A");
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a, b);

        Assert.Equal(("M-from-A", undone ? "X-from-B" : "Y-from-B"), await VersionsAsync(a));
        Assert.Equal("Y-from-B", (await VersionsAsync(b)).Stored);
        Assert.Contains("Y-from-B", FolderText(), StringComparison.Ordinal);
    });

    // ------------------------------------------------------------------ the status can't be written

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task B1_B2_AFailedStatusWrite_StoresNothing_AndNeverReplacesTheWaitingVersion(bool keep) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        var editor = await OpenAsync(a);
        await FailAsync(a, editor, "F1-from-A");
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));
        Assert.Equal("F1-from-A", editor.OperationalNotesText);
        Assert.NotNull(editor.SaveFailureReason);

        editor.OperationalNotesText = "F2-from-A";
        Assert.True(await editor.FlushPendingAutosaveAsync());
        Assert.Null(editor.SyncConflictMessage); // it was no conflict
        Assert.Equal(("F2-from-A", "X-from-B"), await VersionsAsync(a));

        await (keep ? KeepAsync(a) : UseOtherAsync(a));
        await SyncAsync(a, b, a);
        await AssertAgreedAsync(keep ? "F2-from-A" : "X-from-B", a, b);
    });

    [Fact]
    public Task B4_B5_RepeatedFailures_ThenRetry_SaveTheLastText_AndAutosaveGoesOn() => UiThreadPump.RunAsync(async () =>
    {
        var (a, _) = await ConflictAsync();
        var editor = await OpenAsync(a);
        await FailAsync(a, editor, "F1-from-A", "F2-from-A", "F3-from-A");
        await editor.RetrySaveCommand.ExecuteAsync(null);
        Assert.Equal(AssociateAutosaveState.Saved, editor.AutosaveState);
        Assert.Equal(("F3-from-A", "X-from-B"), await VersionsAsync(a));

        editor.OperationalNotesText = "F4-from-A";
        Assert.True(await editor.FlushPendingAutosaveAsync());
        Assert.Equal(("F4-from-A", "X-from-B"), await VersionsAsync(Restart(a)));
    });

    /// <summary>B3 with a second computer whose version arrives afterwards, B6 without sync.</summary>
    [Fact]
    public Task B3_B6_AFailedStatusWrite_MakesNoConflictOfItsOwn() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await AgreeingAsync();
        var editor = await OpenAsync(a);
        await FailAsync(a, editor, "F1-from-A");
        editor.OperationalNotesText = "F2-from-A";
        Assert.True(await editor.FlushPendingAutosaveAsync());
        Assert.Equal(("F2-from-A", null), await VersionsAsync(a));

        await EditAsync(b, "X-from-B");
        await SyncAsync(b, a);
        Assert.Equal(("F2-from-A", "X-from-B"), await VersionsAsync(a));
    });

    /// <summary>The app ends after the failure. Before, the text went out under a number the other computer had seen, and its next edit replaced it.</summary>
    [Fact]
    public Task D2_D4_AFailedStatusWrite_ThenTheEndOfTheApp_LeavesBothComputersConsistent() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await AgreeingAsync();
        await FailAsync(a, await OpenAsync(a), "F1-from-A");
        a = Restart(a);
        await SyncAsync(a, b);
        await AssertAgreedAsync("BASE", a, b); // the save was reported as failed, and nothing of it is stored

        await EditAsync(a, "F2-from-A");
        await SyncAsync(a, b);
        await EditAsync(b, "X-from-B");
        await SyncAsync(b, a);
        await AssertAgreedAsync("X-from-B", a, b);
    });

    [Fact]
    public Task E1_TheOnlyCopyOfAnEarlierVersion_SurvivesAFailedStatusWrite() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a);
        var editor = await OpenAsync(a);
        await FailAsync(a, editor, "F1-from-A");
        editor.OperationalNotesText = "F2-from-A";
        Assert.True(await editor.FlushPendingAutosaveAsync());
        Assert.Equal(("F2-from-A", "X-from-B"), await VersionsAsync(a));
    });

    [Fact]
    public Task B8_AnImportWhoseStatusFails_IsRepeatedLater() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await AgreeingAsync();
        await EditAsync(b, "X-from-B");
        await SyncAsync(b);
        Sql(a, BreakState);
        await Assert.ThrowsAsync<SqliteException>(() => a.Sync.RunAsync());
        Sql(a, RepairState);
        Assert.Equal(("BASE", null), await VersionsAsync(a));
        await SyncAsync(a);
        await AssertAgreedAsync("X-from-B", a, b);
    });

    /// <summary>B7 and R6: every way a note or an Early Ride Time is stored, with and without an open editor.</summary>
    [Theory]
    [InlineData("note create")]
    [InlineData("note update")]
    [InlineData("note update in editor")]
    [InlineData("note resolve")]
    [InlineData("month")]
    [InlineData("month in editor")]
    [InlineData("day")]
    [InlineData("day in editor")]
    [InlineData("day removed")]
    [InlineData("day removed in editor")]
    public Task B7_R6_NotesAndEarlyRideTime_AreStoredWithTheirStatusOrNotAtAll(string save) => UiThreadPump.RunAsync(async () =>
    {
        var a = Start(0);
        var note = await a.Notes.CreateAsync(Note("BASE"));
        var month = (await a.Ert.SaveMonthlyFromEditorAsync(Month("BASE"), null)).ContentHash;
        var day = (await a.Ert.SaveOverrideFromEditorAsync(Day("BASE"), null)).ContentHash;
        var before = Everything(a);
        Func<Task> store = save switch
        {
            "note create" => () => a.Notes.CreateAsync(Note("NEW")),
            "note update" => () => a.Notes.UpdateAsync(note.Id, Note("NEW")),
            "note update in editor" => () => a.Notes.UpdateFromEditorAsync(note, Note("NEW")),
            "note resolve" => () => a.Notes.ResolveAsync(note.Id),
            "month" => () => a.Ert.SaveMonthlyAsync(Month("NEW")),
            "month in editor" => () => a.Ert.SaveMonthlyFromEditorAsync(Month("NEW"), month),
            "day" => () => a.Ert.SaveOverrideAsync(Day("NEW")),
            "day in editor" => () => a.Ert.SaveOverrideFromEditorAsync(Day("NEW"), day),
            "day removed" => () => a.Ert.RemoveOverrideAsync(Date),
            _ => () => a.Ert.RemoveOverrideFromEditorAsync(Date, day),
        };

        Sql(a, BreakState);
        await Assert.ThrowsAsync<SqliteException>(store);
        await Assert.ThrowsAsync<SqliteException>(store);
        Sql(a, RepairState);
        Assert.Equal(before, Everything(a));

        await store();
        Assert.NotEqual(before, Everything(a));
        Assert.Empty(await a.Conflicts.ListAsync());
    });

    // ------------------------------------------------------------------ the place of the waiting version is taken

    /// <summary>R1, no fault at all: two windows on one computer. The second save is refused, says where to decide, and goes through afterwards.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task R1_ASaveThatWouldReplaceTheWaitingVersion_IsRefused_AndPossibleAfterTheDecision(bool keep) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        var (one, two) = (await OpenAsync(a), await OpenAsync(a));
        two.OperationalNotesText = "W2-from-A";
        Assert.True(await two.FlushPendingAutosaveAsync());
        one.OperationalNotesText = "W1-from-A";

        Assert.False(await one.FlushPendingAutosaveAsync());
        Assert.Equal(("W2-from-A", "X-from-B"), await VersionsAsync(a));
        Assert.Equal("W1-from-A", one.OperationalNotesText);
        Assert.True(one.IsSaveFailed);
        Assert.Contains("Review Conflicts", one.SyncConflictMessage, StringComparison.Ordinal);

        await (keep ? KeepAsync(a) : UseOtherAsync(a));
        await one.RetrySaveCommand.ExecuteAsync(null);
        Assert.False(one.IsSaveFailed);
        Assert.Equal(AssociateViewModel.DraftSyncConflictMessage, one.SyncConflictMessage);
        Assert.Equal(("W1-from-A", keep ? "W2-from-A" : "X-from-B"), await VersionsAsync(a));

        await KeepAsync(a);
        await SyncAsync(a, b);
        await AssertAgreedAsync("W1-from-A", a, b);
    });

    /// <summary>The waiting version itself is no reason to refuse: the same content needs no second place.</summary>
    [Fact]
    public Task ASaveOverTheVersionThatIsWaitingAnyway_IsStored() => UiThreadPump.RunAsync(async () =>
    {
        var (a, _) = await ConflictAsync();
        var editor = await OpenAsync(a);
        await a.Drafts.SaveAsync(new AssociateDraft(Date, AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(Text("X-from-B")), Now));
        editor.OperationalNotesText = "N-from-A";
        Assert.True(await editor.FlushPendingAutosaveAsync());
        Assert.Equal(("N-from-A", "X-from-B"), await VersionsAsync(a));
    });

    /// <summary>R1b: the panel read the month before another save of it was stored.</summary>
    [Fact]
    public Task R1b_AMonthSavedFromAnOldBase_NeverReplacesTheWaitingVersion() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (Start(0), Start(1));
        var old = (await a.Ert.SaveMonthlyFromEditorAsync(Month("BASE"), null)).ContentHash;
        await SyncAsync(a, b);
        old = (await a.Ert.SaveMonthlyFromEditorAsync(Month("L-from-A"), old)).ContentHash;
        await b.Ert.SaveMonthlyAsync(Month("X-from-B"));
        await SyncAsync(b, a);
        await a.Ert.SaveMonthlyFromEditorAsync(Month("S1-from-A"), old);

        var refused = await Record.ExceptionAsync(() => a.Ert.SaveMonthlyFromEditorAsync(Month("S2-from-A"), old));
        Assert.Contains("Review Conflicts", refused?.Message, StringComparison.Ordinal);
        Assert.Equal("S1-from-A", (await a.Ert.GetMonthlyAsync(2026, 9))!.Note);
        Assert.Contains("X-from-B", Assert.Single(await a.Conflicts.ListAsync()).RemotePayloadJson, StringComparison.Ordinal);
    });

    // ------------------------------------------------------------------ rows left behind by RC.17 and earlier

    [Fact]
    public Task R3_A8_E2_AWaitingVersionWithoutItsState_IsProtectedBeforeTheFirstImport() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        Sql(a, "UPDATE sync_entity_state SET conflict_state = 'None', synced_content_hash = NULL");
        Sql(a, "UPDATE associate_drafts SET payload_json = replace(payload_json, 'L-from-A', 'BASE')");
        var hash = (await a.Associate.LoadAssociateDateAsync(Date)).DraftContentHash;
        Sql(a, $"UPDATE sync_entity_state SET synced_content_hash = '{hash}', synced_revision = 0"); // RC.17 after an agreement: Y would be taken over at once
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b);
        a = Restart(a);
        var editor = await OpenAsync(a);
        editor.OperationalNotesText = "N-from-A";

        await SyncAsync(a);
        Assert.Equal(("BASE", "X-from-B"), await VersionsAsync(a)); // Y waits in the folder, with its author
        Assert.True(await editor.FlushPendingAutosaveAsync());
        await SyncAsync(a, b);
        Assert.Equal(("N-from-A", "X-from-B"), await VersionsAsync(a));
        Assert.Equal(("Y-from-B", null), await VersionsAsync(b));

        await UseOtherAsync(a);
        await SyncAsync(a, b);
        await AssertAgreedAsync("Y-from-B", a, b);
    });

    [Fact]
    public Task AStateWithoutItsWaitingVersion_IsComparedWithTheFolderAgain() => UiThreadPump.RunAsync(async () =>
    {
        var (a, _) = await ConflictAsync();
        Sql(a, "DELETE FROM sync_conflicts");
        await SyncAsync(a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));
    });

    // ------------------------------------------------------------------ another sync folder

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task R2_AnotherSyncFolder_KeepsTheWaitingVersion_AndTheDecisionArrives(bool keep) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a); // from now on X is only in A's conflict

        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        foreach (var computer in new[] { a, b })
        {
            await computer.Config.SaveAsync((await computer.Config.LoadAsync()) with { SyncRootPath = other });
        }

        await SyncAsync(a, a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));

        await SyncAsync(b, a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));
        await (keep ? KeepAsync(a) : UseOtherAsync(a));
        await SyncAsync(a, b, a, b);

        // B's Y was never reviewed on A, so somebody is asked about it; nothing is replaced.
        var (onA, onB) = (await VersionsAsync(a), await VersionsAsync(b));
        Assert.Contains("Y-from-B", new[] { onA.Waiting, onB.Stored });
        Assert.Contains(keep ? "L-from-A" : "X-from-B", new[] { onA.Stored, onB.Waiting });
        Assert.True(onA.Waiting is not null || onB.Waiting is not null);
    });

    /// <summary>With an empty new folder the chosen version goes out, although it once came from another computer.</summary>
    [Fact]
    public Task R2_TheOtherVersionChosenAfterAFolderChange_IsSent() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        await a.Config.SaveAsync((await a.Config.LoadAsync()) with { SyncRootPath = other });
        await SyncAsync(a);
        await UseOtherAsync(a);
        await SyncAsync(a);
        await b.Config.SaveAsync((await b.Config.LoadAsync()) with { SyncRootPath = other });
        await SyncAsync(b, a);
        await AssertAgreedAsync("X-from-B", a, b);
    });

    // ------------------------------------------------------------------ interrupted decisions

    /// <summary>C2: "Keep This Device" reaches the folder, but the app ends before it is recorded. Either answer afterwards settles both computers.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task C2_AnInterruptedKeep_NeverLeavesTheComputersDifferentAndUpToDate(bool otherSyncsBetween, bool keepAgain) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await InterruptKeepAsync(a);
        Assert.Contains("L-from-A", FolderText(), StringComparison.Ordinal);
        a = Restart(a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));
        if (otherSyncsBetween)
        {
            await SyncAsync(b);
        }

        await (keepAgain ? KeepAsync(a) : UseOtherAsync(a));
        await SyncAsync(a, b, a, b);
        await AssertAgreedAsync(keepAgain ? "L-from-A" : "X-from-B", a, b);
    });

    /// <summary>The same, but B has moved on from the version it received: its edit is never replaced.</summary>
    [Fact]
    public Task C2_AnInterruptedKeep_ThenAnEditOnTheOtherComputer_LosesNothing() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await InterruptKeepAsync(a);
        await SyncAsync(b);
        await EditAsync(b, "Y-from-B");
        await UseOtherAsync(a);
        await SyncAsync(a, b, a);
        Assert.Equal("Y-from-B", (await VersionsAsync(b)).Stored);
        Assert.Equal("X-from-B", (await VersionsAsync(b)).Waiting ?? "X-from-B");
    });

    /// <summary>RC.17 already recorded the false agreement: the first pass finds that its own file isn't what this computer holds.</summary>
    [Fact]
    public Task C2_AFalseAgreementRecordedByRC17_IsSettledByTheNextPass() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await InterruptKeepAsync(a);
        await SyncAsync(b);
        await UseOtherAsync(a);
        Sql(a, "UPDATE sync_entity_state SET local_revision = local_revision + 1, synced_revision = local_revision + 1");
        await SyncAsync(a, b);
        await AssertAgreedAsync("X-from-B", a, b);
    });

    // ------------------------------------------------------------------ found by the independent review of this correction

    /// <summary>A version saved here in a second window waits. It never had a number of the other computer, so it is sent when chosen.</summary>
    [Fact]
    public Task P1_AnOwnVersionThatWaited_IsSentWhenChosen() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await TwoWindowsAsync();
        await UseOtherAsync(a);
        await SyncAsync(a, b, a, b);
        await AssertAgreedAsync("W2", a, b);
    });

    [Fact]
    public Task P1_AnOwnVersionThatWaits_StaysWhenTheOtherComputerAgreesWithTheStoredOne() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await TwoWindowsAsync();
        await EditAsync(b, "W1");
        await SyncAsync(b, a, b);
        Assert.Equal(("W1", "W2"), await VersionsAsync(a));
    });

    [Fact]
    public Task P1_ADayRemovedInAnotherWindow_IsRemovedEverywhereWhenAccepted() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (Start(0), Start(1));
        await b.Ert.SaveOverrideAsync(Day("BASE"));
        await SyncAsync(b, a);
        var hash = SyncContentHash.ComputeErtDateOverrideHash(ErtDateOverrideSyncPayload.FromDomain((await a.Ert.GetOverrideAsync(Date))!));
        await a.Ert.RemoveOverrideFromEditorAsync(Date, hash);
        await a.Ert.SaveOverrideFromEditorAsync(Day("W1"), hash);
        Assert.Equal(ConflictResolutionOutcome.Resolved, (await a.Resolution.ResolveAcceptDeletionAsync(SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(Date))).Outcome);
        await SyncAsync(a, b, a, b);
        Assert.Null(await a.Ert.GetOverrideAsync(Date));
        Assert.Null(await b.Ert.GetOverrideAsync(Date));
    });

    /// <summary>The folder's file was made from a higher number of this computer than it remembers after changing folders twice.</summary>
    [Fact]
    public Task P2_KeepAfterReturningToAnEarlierFolder_IsNeverTakenForAnOldVersion() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await AgreeingAsync();
        foreach (var text in new[] { "E1", "E2", "E3", "E4" })
        {
            await EditAsync(a, text);
            await SyncAsync(a, b);
        }

        await EditAsync(a, "L-from-A");
        await EditAsync(b, "X-from-B");
        await SyncAsync(b, a);
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a);
        await UseFolderAsync("other", a);
        await SyncAsync(a);
        await UseFolderAsync("shared", a);
        await SyncAsync(a);
        await KeepAsync(a);
        await SyncAsync(b, a, b);
        Assert.Equal(("L-from-A", null), await VersionsAsync(a));
        Assert.Equal(("Y-from-B", "L-from-A"), await VersionsAsync(b));
    });

    [Fact]
    public Task P3_AnInterruptedRideEdit_ThenAnotherOne_IsNeverTakenForAnOldVersion() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = (Start(0), Start(1));
        await a.Ert.SaveMonthlyAsync(Month("BASE"));
        await SyncAsync(a, b);
        await a.Ert.SaveMonthlyAsync(Month("L-from-A"));
        await b.Ert.SaveMonthlyAsync(Month("X-from-B"));
        await SyncAsync(b, a);
        Task<ConflictResolutionResult> ChooseAsync(string ride) => a.Resolution.ResolveWithEditedErtRidesAsync(
            SyncEntityType.MonthlyErt, SyncEntityIdentity.ForMonthlyErt(2026, 9), new ErtConflictEditedResolution(ErtResolutionBase.ThisDevice, [ride]));
        Sql(a, "CREATE TRIGGER g BEFORE UPDATE ON sync_entity_state WHEN NEW.synced_revision <> OLD.synced_revision BEGIN SELECT RAISE(FAIL,'synthetic'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => ChooseAsync("Ride One"));
        Sql(a, "DROP TRIGGER g;");
        await SyncAsync(b);
        await b.Ert.SaveMonthlyAsync(Month("Y-from-B"));
        await SyncAsync(b);
        Assert.Equal(ConflictResolutionOutcome.Resolved, (await ChooseAsync("Ride Two")).Outcome);
        await SyncAsync(b, a, b);
        Assert.Equal(["Ride Two"], (await a.Ert.GetMonthlyAsync(2026, 9))!.Rides);
        Assert.Equal("Y-from-B", (await b.Ert.GetMonthlyAsync(2026, 9))!.Note);
        Assert.Contains("Ride Two", Assert.Single(await b.Conflicts.ListAsync()).RemotePayloadJson, StringComparison.Ordinal);
    });

    /// <summary>Until the first sync with another folder, what this computer has recorded says nothing about the files there.</summary>
    [Fact]
    public Task P4_NoDecisionIsSentToAnotherFolderBeforeTheFirstSync() => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await ConflictAsync();
        await UseFolderAsync("other", a, b);
        await EditAsync(b, "Y-from-B");
        await SyncAsync(b);
        var result = await a.Resolution.ResolveKeepLocalAsync(SyncEntityType.AssociateDraft, DraftId);
        Assert.Equal(ConflictResolutionOutcome.ExportUnavailable, result.Outcome);
        Assert.Contains("Sync Now", result.Message, StringComparison.Ordinal);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));

        await SyncAsync(a);
        await KeepAsync(a);
        await SyncAsync(b, a, b);
        Assert.Equal(("L-from-A", null), await VersionsAsync(a));
        Assert.Equal(("Y-from-B", "L-from-A"), await VersionsAsync(b));
    });

    /// <summary>The file of RC.17 doesn't say which numbers this computer has used, so it has to remember them itself.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task P5_AnOrdinaryEditAfterReturningToAnEarlierFolder_ReachesTheOtherComputer(bool fileFromRC17) => UiThreadPump.RunAsync(async () =>
    {
        var (a, b) = await AgreeingAsync();
        foreach (var text in new[] { "E1", "E2", "E3", "E4" })
        {
            await EditAsync(a, text);
            await SyncAsync(a, b);
        }

        await EditAsync(b, "Y-from-B");
        await SyncAsync(b, a, b);
        if (fileFromRC17)
        {
            var path = Directory.GetFiles(SharedFolder, $"{DraftId}.json", SearchOption.AllDirectories).Single();
            var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            Assert.True(file.Remove(file.Single(field => field.Key.Equals("includes", StringComparison.OrdinalIgnoreCase)).Key));
            await File.WriteAllTextAsync(path, file.ToJsonString());
        }

        await UseFolderAsync("other", a);
        await SyncAsync(a);
        await UseFolderAsync("shared", a);
        await SyncAsync(a, b, a);
        await EditAsync(a, "E5");
        await SyncAsync(a, b, a, b);
        Assert.Equal("E5", (await VersionsAsync(a)).Stored);
        var onB = await VersionsAsync(b);
        Assert.True(onB is ("E5", null) or ("Y-from-B", "E5"), onB.ToString()); // B has it, or is asked about it
    });

    /// <summary>B wrote last. On A one window saves W2, then another that was open before saves W1, so W2 waits.</summary>
    private async Task<(Device A, Device B)> TwoWindowsAsync()
    {
        var (a, b) = (Start(0), Start(1));
        await EditAsync(b, "BASE");
        await SyncAsync(b, a);
        var (one, two) = (await OpenAsync(a), await OpenAsync(a));
        two.OperationalNotesText = "W2";
        Assert.True(await two.FlushPendingAutosaveAsync());
        one.OperationalNotesText = "W1";
        Assert.True(await one.FlushPendingAutosaveAsync());
        Assert.Equal(("W1", "W2"), await VersionsAsync(a));
        return (a, b);
    }

    private async Task UseFolderAsync(string name, params Device[] devices)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        foreach (var device in devices)
        {
            await device.Config.SaveAsync((await device.Config.LoadAsync()) with { SyncRootPath = folder });
        }
    }

    // ------------------------------------------------------------------ the simulated computers

    private sealed class Device
    {
        public required int Number { get; init; }
        public required string Db { get; init; }
        public required FakeClock Clock { get; init; }
        public required IAssociateDraftRepository Drafts { get; init; }
        public required ISyncConflictRepository Conflicts { get; init; }
        public required AssociatePassdownService Associate { get; init; }
        public required ErtConfigurationService Ert { get; init; }
        public required OperationalNotesService Notes { get; init; }
        public required PersonalSyncService Sync { get; init; }
        public required PersonalSyncConflictResolutionService Resolution { get; init; }
        public required InMemorySyncConfiguration Config { get; init; }
    }

    private Device Start(int number, InMemorySyncConfiguration? configuration = null)
    {
        Directory.CreateDirectory(SharedFolder);
        var path = Path.Combine(_root, $"computer{number}.db");
        var clock = new FakeClock(Now.AddMinutes(number));
        var db = new SqliteConnectionFactory(path);
        new MigrationRunner(db,
        [
            new Migration0001CreateSchemaVersionTable(), new Migration0002CreateSourceStateTable(), new Migration0003CreateDatedResultsTable(),
            new Migration0004CreateCatalogProductsTable(), new Migration0005CreateProductHistoryTable(), new Migration0006CreateAssociateDraftsTable(),
            new Migration0007CreateManagerDraftsTable(), new Migration0008CreateFinalizedPassdownsTable(), new Migration0009AddFinalizedPassdownPdfColumns(),
            new Migration0010CreateOperationalNotesTable(), new Migration0011CreateDeepRefreshStatusTable(), new Migration0012CreateSyncEntityStateTable(),
            new Migration0013CreateSyncConflictsTable(), new Migration0014CreateMonthlyErtConfigurationsTable(), new Migration0015CreateErtDateOverridesTable(),
        ], NullLogger<MigrationRunner>.Instance).Run();

        var drafts = new SqliteAssociateDraftRepository(db);
        var noteRepository = new SqliteOperationalNoteRepository(db);
        var monthly = new SqliteMonthlyErtRepository(db);
        var overrides = new SqliteErtDateOverrideRepository(db);
        var states = new SqliteSyncEntityStateRepository(db);
        var conflicts = new SqliteSyncConflictRepository(db);
        var unitOfWork = new SqliteUnitOfWorkFactory(db);
        var tracker = new SyncChangeTracker(states, clock);
        var recorder = new OpenEditorConflictRecorder(states, conflicts, clock);
        var notes = new OperationalNotesService(noteRepository, clock, tracker, unitOfWork, recorder);
        var deviceIds = new FixedDeviceId(Ids[number]);
        var config = configuration ?? new InMemorySyncConfiguration(new SyncConfiguration(true, SharedFolder));
        var settings = new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), deviceIds, clock);
        return new Device
        {
            Number = number, Db = path, Clock = clock, Drafts = drafts, Conflicts = conflicts, Notes = notes, Config = config,
            Associate = new AssociatePassdownService(
                drafts, new SqliteDatedResultRepository(db), new SqliteCatalogProductRepository(db), new UnreachableRefreshOrchestrator(),
                notes, clock, syncChangeTracker: tracker, effectiveErtResolver: new EffectiveErtResolver(monthly, overrides),
                unitOfWorkFactory: unitOfWork, openEditorConflictRecorder: recorder),
            Ert = new ErtConfigurationService(monthly, overrides, clock, tracker, unitOfWork, recorder),
            Sync = new PersonalSyncService(settings, config, deviceIds, drafts, noteRepository, new SqliteFinalizedPassdownRepository(db),
                states, conflicts, clock, monthly, overrides, unitOfWork),
            Resolution = new PersonalSyncConflictResolutionService(settings, deviceIds, drafts, noteRepository, states, conflicts, unitOfWork, clock, monthly, overrides),
        };
    }

    private Device Restart(Device device) => Start(device.Number, device.Config);

    private async Task<(Device A, Device B)> AgreeingAsync(params Device[] others)
    {
        var (a, b) = (Start(0), Start(1));
        await EditAsync(a, "BASE");
        await SyncAsync([a, b, .. others]);
        return (a, b);
    }

    /// <summary>A has its own version L, B's version X waits on A for a decision.</summary>
    private async Task<(Device A, Device B)> ConflictAsync(params Device[] others)
    {
        var (a, b) = await AgreeingAsync(others);
        await EditAsync(a, "L-from-A");
        await EditAsync(b, "X-from-B");
        await SyncAsync(b, a);
        Assert.Equal(("L-from-A", "X-from-B"), await VersionsAsync(a));
        return (a, b);
    }

    private static AssociateDraftPayload Text(string text) => AssociateDraftPayload.CreateDefault() with { OperationalNotes = [text] };

    private static OperationalNoteDraft Note(string text) => new(text, text, default, default, Date, null);

    private static MonthlyErtDraft Month(string text) => new(2026, 9, ErtConfigurationState.Configured, null, ["Synthetic Coaster"], text);

    private static ErtDateOverrideDraft Day(string text) => new(Date, ErtConfigurationState.Configured, null, ["Synthetic Coaster"], text);

    private static async Task EditAsync(Device device, string text)
    {
        device.Clock.UtcNow = device.Clock.UtcNow.AddMinutes(1);
        var hash = (await device.Associate.LoadAssociateDateAsync(Date)).DraftContentHash;
        Assert.False((await device.Associate.SaveEditorDraftAsync(Date, Text(text), hash)).ConflictDetected);
    }

    /// <summary>The open editor. Autosave never fires on its own; a test saves like a date switch or closing would.</summary>
    private static async Task<AssociateViewModel> OpenAsync(Device device)
    {
        var editor = new AssociateViewModel(
            device.Associate, device.Clock, autosaveDelay: (_, token) => Task.Delay(Timeout.Infinite, token),
            ertConfigurationService: device.Ert, templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore());
        await editor.PendingLoad;
        Assert.Equal(Date, editor.SelectedDate);
        return editor;
    }

    private static async Task FailAsync(Device device, AssociateViewModel editor, params string[] texts)
    {
        Sql(device, BreakState);
        foreach (var text in texts)
        {
            editor.OperationalNotesText = text;
            Assert.False(await editor.FlushPendingAutosaveAsync());
        }

        Sql(device, RepairState);
    }

    private static async Task SyncAsync(params Device[] devices)
    {
        foreach (var device in devices)
        {
            Assert.Equal(PersonalSyncOutcome.Completed, (await device.Sync.RunAsync()).Outcome); // a pass that did not run proves nothing
        }
    }

    private static async Task KeepAsync(Device device) =>
        Assert.Equal(ConflictResolutionOutcome.Resolved, (await device.Resolution.ResolveKeepLocalAsync(SyncEntityType.AssociateDraft, DraftId)).Outcome);

    private static async Task UseOtherAsync(Device device) =>
        Assert.Equal(ConflictResolutionOutcome.Resolved, (await device.Resolution.ResolveUseRemoteAsync(SyncEntityType.AssociateDraft, DraftId)).Outcome);

    /// <summary>The last write to the database fails, after the file has gone out.</summary>
    private static async Task InterruptKeepAsync(Device device)
    {
        Sql(device, "CREATE TRIGGER g BEFORE UPDATE ON sync_entity_state WHEN NEW.synced_revision <> OLD.synced_revision BEGIN SELECT RAISE(FAIL,'synthetic'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => device.Resolution.ResolveKeepLocalAsync(SyncEntityType.AssociateDraft, DraftId));
        Sql(device, "DROP TRIGGER g;");
    }

    /// <summary>What the computer has stored, and what waits for a decision and is shown as such.</summary>
    private static async Task<(string? Stored, string? Waiting)> VersionsAsync(Device device)
    {
        var stored = await device.Drafts.GetAsync(Date);
        var waiting = await device.Conflicts.GetAsync(SyncEntityType.AssociateDraft, DraftId);
        Assert.Equal(waiting is null ? 0 : 1, (await device.Resolution.GetConflictsAsync()).Count);
        return (TextOf(stored?.PayloadJson), TextOf(waiting?.RemotePayloadJson));

        static string? TextOf(string? json) => json is null ? null : AssociateDraftPayloadSerializer.Deserialize(json).OperationalNotes.Single();
    }

    private async Task AssertAgreedAsync(string text, params Device[] devices)
    {
        foreach (var device in devices)
        {
            Assert.Equal((text, null), await VersionsAsync(device));
        }

        Assert.Contains(text, FolderText(devices[0]), StringComparison.Ordinal);
    }

    private string FolderText(Device? device = null) => string.Concat(
        Directory.GetFiles(device?.Config.Current.SyncRootPath ?? SharedFolder, $"{DraftId}.json", SearchOption.AllDirectories).Select(File.ReadAllText));

    private static string Everything(Device device)
    {
        using var connection = new SqliteConnection($"Data Source={device.Db}");
        connection.Open();
        var text = new System.Text.StringBuilder();
        foreach (var table in new[] { "operational_notes", "monthly_ert_configurations", "ert_date_overrides", "sync_entity_state", "sync_conflicts" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY 1, 2";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    text.Append(reader.GetValue(i)).Append('|');
                }
            }
        }

        return text.ToString();
    }

    private static void Sql(Device device, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={device.Db}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class FixedDeviceId(Guid id) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => id;
    }

    private sealed class InMemorySyncConfiguration(SyncConfiguration initial) : ISyncConfigurationStore
    {
        public SyncConfiguration Current { get; private set; } = initial;

        public Task<SyncConfiguration> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(SyncConfiguration configuration, CancellationToken cancellationToken = default)
        {
            Current = configuration;
            return Task.CompletedTask;
        }
    }

    private sealed class NoSuggestions : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }
}
