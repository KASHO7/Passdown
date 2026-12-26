using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.PassdownDatabaseLab;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Note changes that fail (docs/passdown-text-loss-fix.md, defect 10): the associate is told, a note change that was stored
/// is never undone by the next save, a waiting Personal Sync conflict is never replaced by a false one, and this Passdown keeps
/// its wording of a note. The faults are real ones of a temporary SQLite file; what is stored is read from that file.
/// </summary>
public sealed class OperationalNoteFailurePathTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateOnly Day2 = Day1.AddDays(1);

    // Text, not an enum of this assembly: see OperationalNoteTextLossTests.
    private const string Add = nameof(Add);
    private const string Remove = nameof(Remove);
    private const string Replace = nameof(Replace);

    private const string RefuseDrafts =
        "CREATE TRIGGER t1 BEFORE INSERT ON associate_drafts BEGIN SELECT RAISE(ABORT,'synthetic'); END; CREATE TRIGGER t2 BEFORE UPDATE ON associate_drafts BEGIN SELECT RAISE(ABORT,'synthetic'); END;";
    private const string AcceptDrafts = "DROP TRIGGER t1; DROP TRIGGER t2;";
    private const string RefuseSyncState =
        "CREATE TRIGGER t3 BEFORE INSERT ON sync_entity_state BEGIN SELECT RAISE(ABORT,'synthetic'); END; CREATE TRIGGER t4 BEFORE UPDATE ON sync_entity_state BEGIN SELECT RAISE(ABORT,'synthetic'); END;";
    private const string AcceptSyncState = "DROP TRIGGER t3; DROP TRIGGER t4;";
    private const string HidePrices = "ALTER TABLE dated_results RENAME TO dated_results_away;";
    private const string ShowPrices = "ALTER TABLE dated_results_away RENAME TO dated_results;";
    private const string HideDrafts = "ALTER TABLE associate_drafts RENAME TO associate_drafts_away;";
    private const string ShowDrafts = "ALTER TABLE associate_drafts_away RENAME TO associate_drafts;";

    private readonly PassdownDatabaseLab _lab = new(new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero));

    public void Dispose() => _lab.Dispose();

    /// <summary>Day 1 open with attendance 1111 and the note "Wording one", included and since changed to "Wording two" unless it is to be added.</summary>
    private async Task<App> StartAsync(string change)
    {
        var app = await _lab.StartAsync();
        var note = await app.Notes.CreateAsync(new OperationalNoteDraft("Wording one", null, default, default, Day1, Day2));
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        app.ViewModel.ProjectedAttendanceText = "1111";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        if (change != Add)
        {
            await Assert.Single(app.ViewModel.AvailableOperationalNoteSuggestions).AddCommand.ExecuteAsync(null);
            await app.Notes.UpdateAsync(note.Id, new OperationalNoteDraft("Wording two", null, default, default, Day1, Day2));
        }

        return app;
    }

    private static async Task SelectAsync(App app, DateOnly date)
    {
        app.ViewModel.SelectedDate = date;
        await app.ViewModel.PendingLoad;
    }

    private static Task Press(App app, string change) => change switch
    {
        Add => app.ViewModel.AvailableOperationalNoteSuggestions[0].AddCommand.ExecuteAsync(null),
        Remove => Assert.Single(app.ViewModel.SelectedOperationalNotes).RemoveCommand.ExecuteAsync(null),
        _ => Assert.Single(app.ViewModel.SelectedOperationalNotes).ReplaceCommand.ExecuteAsync(null),
    };

    /// <summary>The note change has ended in the database, well or badly; the editor learns of it when the release completes.</summary>
    private static async Task<(Task Pressed, TaskCompletionSource Release)> PressAndHoldAsync(App app, string change)
    {
        var release = app.Gate.AfterNoteChange = new();
        var reached = app.Gate.NoteChangeReached = new();
        var pressed = Press(app, change);
        await reached.Task;
        app.Gate.AfterNoteChange = null;
        return (pressed, release);
    }

    private static string[] Before(string change) => change == Add ? [] : ["Wording one"];

    private static string[] After(string change) => change switch
    {
        Add => ["Wording one"],
        Remove => [],
        _ => ["Wording two"],
    };

    private static string[] Titles(AssociateDraftPayload draft) => [.. draft.SelectedOperationalNotes.Select(note => note.Title)];

    /// <summary>The note list and its check boxes: included rows are checked, offered ones are not.</summary>
    private static void AssertScreenNotes(App app, string[] expected)
    {
        Assert.Equal(expected, app.ViewModel.SelectedOperationalNotes.Select(row => row.Title));
        Assert.All(app.ViewModel.SelectedOperationalNotes, row => Assert.True(row.IsIncluded));
        Assert.All(app.ViewModel.AvailableOperationalNoteSuggestions, row => Assert.False(row.IsIncluded));
    }

    private static async Task AssertStoredAsync(App app, DateOnly date, int? attendance, int? preSolds, string[] notes)
    {
        var stored = (await StoredAsync(app, date))!;
        Assert.Equal((attendance, preSolds), (stored.ProjectedAttendance, stored.PreSolds));
        Assert.Equal(notes, Titles(stored));
    }

    private static async Task<AssociateDraftPayload> ConflictAsync(App app) =>
        AssociateDraftPayloadSerializer.Deserialize(Assert.Single(await app.Conflicts.ListAsync()).RemotePayloadJson!);

    /// <summary>Another computer's version arrives underneath the open editor.</summary>
    private static async Task ImportAsync(App app, Func<AssociateDraftPayload, AssociateDraftPayload> other)
    {
        var record = (await app.Drafts.GetAsync(Day1))!;
        await app.Drafts.SaveAsync(record with { PayloadJson = JsonSerializer.Serialize(other(AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson))) });
    }

    private static AssociateDraftPayload WithOtherWording(AssociateDraftPayload draft) =>
        draft with { SelectedOperationalNotes = [.. draft.SelectedOperationalNotes.Select(note => note with { Title = "Wording of the import" })] };

    private async Task AssertAfterRestartAsync(int? attendance, int? preSolds, string[] notes)
    {
        var app = await _lab.StartAsync();
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        AssertScreenNotes(app, notes);
        await AssertStoredAsync(app, Day1, attendance, preSolds, notes);
    }

    // ---- A: the associate is told ---------------------------------------------------------------------

    [Theory]
    [InlineData(Add, false)]
    [InlineData(Add, true)]
    [InlineData(Remove, false)]
    [InlineData(Remove, true)]
    [InlineData(Replace, false)]
    [InlineData(Replace, true)]
    public Task ANoteChangeThatIsNotStored_SaysSoUntilItSucceeds(string change, bool typedMeanwhile) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        _lab.Sql(RefuseDrafts);
        var (pressed, release) = await PressAndHoldAsync(app, change);
        _lab.Sql(AcceptDrafts);
        if (typedMeanwhile)
        {
            app.ViewModel.PreSoldsText = "70";
        }

        release.SetResult();
        await pressed;

        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, Before(change));

        // Saving something else works, and says nothing about the note.
        app.ViewModel.PreSoldsText = "77";
        app.Autosave.ElapseLatest();
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        Assert.Equal(AssociateAutosaveState.Saved, app.ViewModel.AutosaveState);
        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        await AssertStoredAsync(app, Day1, 1111, 77, Before(change));

        await Press(app, change);
        Assert.Null(app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, After(change));
        await AssertStoredAsync(app, Day1, 1111, 77, After(change));
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    [Fact]
    public Task TheFailureMessage_LeavesWithItsDate() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        await Press(app, Add);
        _lab.Sql(AcceptDrafts);
        Assert.NotNull(app.ViewModel.NoteChangeMessage);

        await SelectAsync(app, Day2);

        Assert.Null(app.ViewModel.NoteChangeMessage);
    });

    // ---- B: a stored note change is never undone ------------------------------------------------------

    /// <summary>Prices cannot be read after the note was stored.</summary>
    [Theory]
    [InlineData(Add, false)]
    [InlineData(Add, true)]
    [InlineData(Remove, false)]
    [InlineData(Remove, true)]
    [InlineData(Replace, false)]
    [InlineData(Replace, true)]
    public Task ANoteStoredBeforeALaterStepFails_IsShownAndKept(string change, bool typedMeanwhile) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        _lab.Sql(HidePrices);
        var (pressed, release) = await PressAndHoldAsync(app, change);
        if (typedMeanwhile)
        {
            app.ViewModel.PreSoldsText = "70";
        }

        release.SetResult();
        await pressed;
        AssertScreenNotes(app, After(change)); // while prices still cannot be read.
        Assert.Null(app.ViewModel.NoteChangeMessage);
        _lab.Sql(ShowPrices);

        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await AssertStoredAsync(app, Day1, 1111, 77, After(change));
        Assert.Empty(await app.Conflicts.ListAsync());
        await AssertAfterRestartAsync(1111, 77, After(change));
    });

    /// <summary>The note and its sync state are stored together: when the state cannot be written, the change did not happen, and the associate is told.</summary>
    [Theory]
    [InlineData(Add)]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task ANoteWhoseSyncStateCannotBeWritten_IsNotStored_AndTheTextTypedMeanwhileIsKept(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        _lab.Sql(RefuseSyncState);
        var (pressed, release) = await PressAndHoldAsync(app, change);
        app.ViewModel.PreSoldsText = "70";
        release.SetResult();
        await pressed;
        AssertScreenNotes(app, Before(change));
        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        _lab.Sql(AcceptSyncState);

        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await Press(app, change);
        await AssertStoredAsync(app, Day1, 1111, 70, After(change));
        Assert.Empty(await app.Conflicts.ListAsync());
        await AssertAfterRestartAsync(1111, 70, After(change));
    });

    /// <summary>
    /// Nothing can be read for a while. Until the stored Passdown is known the editor must not write, although writing would
    /// work ("reads"); text stays, Retry Save works once reading does, and autosave goes on.
    /// </summary>
    [Theory]
    [InlineData(Add, "database", true)]
    [InlineData(Remove, "database", true)]
    [InlineData(Replace, "database", true)]
    [InlineData(Add, "reads", true)]
    [InlineData(Remove, "reads", true)]
    [InlineData(Replace, "reads", true)]
    [InlineData(Add, "database", false)]
    [InlineData(Remove, "database", false)]
    [InlineData(Replace, "database", false)]
    [InlineData(Add, "reads", false)]
    [InlineData(Remove, "reads", false)]
    [InlineData(Replace, "reads", false)]
    public Task RepeatedReadFailures_KeepTheTextAndTheNote_AndSavingResumes(string change, string fault, bool noteStored) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        var expected = noteStored ? After(change) : Before(change);
        if (!noteStored)
        {
            _lab.Sql(RefuseDrafts);
        }

        var (pressed, release) = await PressAndHoldAsync(app, change);
        if (!noteStored)
        {
            _lab.Sql(AcceptDrafts);
        }

        Break();
        release.TrySetException(new IOException("Synthetic disk problem"));
        await pressed;
        Assert.Equal(AssociateViewModel.NoteChangeUnconfirmedMessage, app.ViewModel.NoteChangeMessage);
        Assert.Equal(AssociateAutosaveState.Saved, app.ViewModel.AutosaveState); // nothing on screen is unsaved.

        var attempts = app.Gate.SaveAttempts;
        foreach (var text in new[] { "71", "72", "73" })
        {
            app.ViewModel.PreSoldsText = text;
            app.Autosave.ElapseLatest();
            Assert.False(await app.ViewModel.FlushPendingAutosaveAsync());
            await app.ViewModel.RetrySaveCommand.ExecuteAsync(null);
            Assert.Equal(text, app.ViewModel.PreSoldsText);
            Assert.True(app.ViewModel.IsSaveFailed);
            Assert.True(app.ViewModel.RetrySaveCommand.CanExecute(null));
        }

        Assert.Equal(attempts, app.Gate.SaveAttempts);

        // Works for a moment and fails again: still nothing is lost.
        Repair();
        await AssertStoredAsync(app, Day1, 1111, null, expected);
        Break();
        app.ViewModel.PreSoldsText = "74";
        Assert.False(await app.ViewModel.FlushPendingAutosaveAsync());
        Repair();

        await app.ViewModel.RetrySaveCommand.ExecuteAsync(null);
        Assert.Equal(AssociateAutosaveState.Saved, app.ViewModel.AutosaveState);
        AssertScreenNotes(app, expected);
        Assert.Equal(noteStored ? null : AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        await AssertStoredAsync(app, Day1, 1111, 74, expected);

        app.ViewModel.PreSoldsText = "75";
        app.Autosave.ElapseLatest();
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await AssertStoredAsync(app, Day1, 1111, 75, expected);
        Assert.Empty(await app.Conflicts.ListAsync());
        await AssertAfterRestartAsync(1111, 75, expected);

        void Break()
        {
            app.Gate.FailStoredReads = fault == "reads";
            if (fault == "database")
            {
                _lab.Sql(HideDrafts);
            }
        }

        void Repair()
        {
            app.Gate.FailStoredReads = false;
            if (fault == "database")
            {
                _lab.Sql(ShowDrafts);
            }
        }
    });

    /// <summary>With nothing typed, the next press of a note action settles the earlier one first.</summary>
    [Theory]
    [InlineData(Add)]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task PressingAgainAfterAnUnconfirmedChange_Works(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        await PressWithoutReadBackAsync(app, change);
        app.Gate.FailStoredReads = true;
        await Press(app, change);
        Assert.Equal(AssociateViewModel.NoteChangeUnconfirmedMessage, app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, Before(change));

        app.Gate.FailStoredReads = false;
        await Press(app, change);

        Assert.Null(app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, After(change));
        await AssertStoredAsync(app, Day1, 1111, null, After(change));
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    /// <summary>
    /// The first change was not stored and could not be checked. When the same note succeeds later, nothing says that it failed; when
    /// another note succeeds, the failure is still said, but not as if it were about that one.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ASuccessAfterAnUnconfirmedChange_SaysOnlyWhatStillFailed(bool typed, bool otherNote) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        await app.Notes.CreateAsync(new OperationalNoteDraft("Second note", null, default, default, Day1, Day2));
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        _lab.Sql(RefuseDrafts);
        app.Gate.FailStoredReads = true;
        await PressAddAsync("Wording one");
        Assert.Equal(AssociateViewModel.NoteChangeUnconfirmedMessage, app.ViewModel.NoteChangeMessage);
        _lab.Sql(AcceptDrafts);
        app.Gate.FailStoredReads = false;
        if (typed)
        {
            app.ViewModel.PreSoldsText = "77";
        }

        var second = otherNote ? "Second note" : "Wording one";
        await PressAddAsync(second);

        Assert.Equal(otherNote ? AssociateViewModel.EarlierNoteChangeFailedMessage : null, app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, [second]);
        await AssertStoredAsync(app, Day1, 1111, typed ? 77 : null, [second]);

        Task PressAddAsync(string title) => app.ViewModel.AvailableOperationalNoteSuggestions.Single(row => row.Title == title).AddCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task AnotherDateShownDuringTheReadBack_StillSaysThatTheChangeFailed() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        var hold = app.Gate.BeforeStoredRead = new();
        var reached = app.Gate.StoredReadReached = new();
        var pressed = Press(app, Add);
        await reached.Task;
        _lab.Sql(AcceptDrafts);
        await SelectAsync(app, Day2);
        Assert.Null(app.ViewModel.NoteChangeMessage);

        hold.SetResult();
        await pressed;

        Assert.Equal(AssociateViewModel.NoteChangeOnOtherDateMessage(Day1), app.ViewModel.NoteChangeMessage);
        app.ViewModel.ProjectedAttendanceText = "2222";
        app.Gate.BeforeStoredRead = null;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await AssertStoredAsync(app, Day2, 2222, null, []);
        await AssertStoredAsync(app, Day1, 1111, null, []);
    });

    /// <summary>Away and back, both loads ending during one read back: the notes are right, and the failure is still said.</summary>
    [Fact]
    public Task AwayAndBackDuringTheReadBack_StillSaysThatTheChangeFailed() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        var hold = app.Gate.BeforeStoredRead = new();
        var reached = app.Gate.StoredReadReached = new();
        var pressed = Press(app, Add);
        await reached.Task;
        _lab.Sql(AcceptDrafts);
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);

        hold.SetResult();
        await pressed;

        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        AssertScreenNotes(app, []);
        await AssertStoredAsync(app, Day1, 1111, null, []);
    });

    /// <summary>The successful retry is made while the next date is still loading: that date must not say that it may have failed.</summary>
    [Fact]
    public Task ARetryThatSucceedsWhileTheNextDateLoads_LeavesNoMessage() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        app.Gate.FailStoredReads = true;
        await Press(app, Add);
        _lab.Sql(AcceptDrafts);
        app.Gate.FailStoredReads = false;
        var load = app.Gate.BeforeRead = new();
        app.ViewModel.SelectedDate = Day2;

        await Press(app, Add);
        load.SetResult();
        await app.ViewModel.PendingLoad;

        Assert.Equal(Day2, app.ViewModel.Workspace!.OperatingDate);
        Assert.Null(app.ViewModel.NoteChangeMessage);
        await AssertStoredAsync(app, Day1, 1111, null, ["Wording one"]);
    });

    /// <summary>One note, two dates at once: the success on the second date must not withdraw the failure of the first.</summary>
    [Fact]
    public Task TheSameNoteOnAnotherDate_DoesNotWithdrawTheFailure() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        var (first, release) = await PressAndHoldAsync(app, Add);
        _lab.Sql(AcceptDrafts);
        await SelectAsync(app, Day2);
        var second = Press(app, Add); // waits for the first.
        release.SetResult();
        await first;
        await second;

        Assert.Equal(AssociateViewModel.NoteChangeOnOtherDateMessage(Day1), app.ViewModel.NoteChangeMessage);
        await AssertStoredAsync(app, Day1, 1111, null, []);
        Assert.Equal(["Wording one"], Titles((await StoredAsync(app, Day2))!));
    });

    /// <summary>The source note was changed once more before the editor could learn that its Update had been stored.</summary>
    [Fact]
    public Task AnUpdateStoredEarlier_IsRecognizedAfterItsSourceChangedAgain() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Replace);
        await PressWithoutReadBackAsync(app, Replace);
        var note = Assert.Single(await app.Notes.ListAsync());
        await app.Notes.UpdateAsync(note.Id, new OperationalNoteDraft("Wording three", null, default, default, Day1, Day2));

        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        AssertScreenNotes(app, ["Wording two"]);
        await AssertStoredAsync(app, Day1, 1111, 77, ["Wording two"]);
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    [Theory]
    [InlineData(Add, false)]
    [InlineData(Add, true)]
    [InlineData(Remove, false)]
    [InlineData(Remove, true)]
    [InlineData(Replace, false)]
    [InlineData(Replace, true)]
    public Task AWaitingConflict_KeepsTheOtherComputersVersion(string change, bool readBackFails) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        await ImportAsync(app, draft => draft with { ProjectedAttendance = 4444, DailyFeatureText = "Text of the other computer" });
        app.ViewModel.PreSoldsText = "70";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        Assert.Equal("Text of the other computer", (await ConflictAsync(app)).DailyFeatureText);

        _lab.Sql(HidePrices);
        app.Gate.FailStoredReads = readBackFails;
        await Press(app, change);
        app.ViewModel.PreSoldsText = "77";
        Assert.Equal(!readBackFails, await app.ViewModel.FlushPendingAutosaveAsync());
        app.Gate.FailStoredReads = false;
        app.ViewModel.PreSoldsText = "78";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        _lab.Sql(ShowPrices);

        await AssertStoredAsync(app, Day1, 1111, 78, After(change));
        var other = await ConflictAsync(app);
        Assert.Equal((4444, "Text of the other computer"), (other.ProjectedAttendance, other.DailyFeatureText));
        Assert.Equal(Before(change), Titles(other));

        await AssertAfterRestartAsync(1111, 78, After(change));
        await _lab.Resolution().ResolveUseRemoteAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1));
        Assert.Equal("Text of the other computer", (await StoredAsync(app, Day1))!.DailyFeatureText);
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnotherDate_AfterAnUnconfirmedChange_KeepsBothDates(bool typed) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        await PressWithoutReadBackAsync(app, Add);
        app.Gate.FailStoredReads = true;
        if (typed)
        {
            app.ViewModel.PreSoldsText = "77";
            await SelectAsync(app, Day2);
            Assert.Equal(Day1, app.ViewModel.SelectedDate); // refused: the text could not be saved.
            Assert.Equal("77", app.ViewModel.PreSoldsText);
            app.Gate.FailStoredReads = false;
        }

        await SelectAsync(app, Day2);
        Assert.Equal(Day2, app.ViewModel.SelectedDate);
        Assert.Null(app.ViewModel.NoteChangeMessage);
        app.ViewModel.ProjectedAttendanceText = "2222";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        await AssertStoredAsync(app, Day1, 1111, typed ? 77 : null, ["Wording one"]);
        await AssertStoredAsync(app, Day2, 2222, null, []);
        await SelectAsync(app, Day1);
        AssertScreenNotes(app, ["Wording one"]);
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    /// <summary>The change fails when the next date is already on screen: it is named there, and that date can be edited and saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFailureThatArrivesOnAnotherDate_NamesItsDate_AndDoesNotBlockSaving(bool readBackFails) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        _lab.Sql(RefuseDrafts);
        var (pressed, release) = await PressAndHoldAsync(app, Add);
        _lab.Sql(AcceptDrafts);
        await SelectAsync(app, Day2);
        app.Gate.FailStoredReads = readBackFails;
        release.SetResult();
        await pressed;

        Assert.Equal(AssociateViewModel.NoteChangeOnOtherDateMessage(Day1), app.ViewModel.NoteChangeMessage);
        app.ViewModel.ProjectedAttendanceText = "2222";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await AssertStoredAsync(app, Day2, 2222, null, []);
        await AssertStoredAsync(app, Day1, 1111, null, []);
    });

    [Fact]
    public Task SettlingANoteChange_KeepsTheEarlyRideTimePanel_AndReachesPdfAndCopy() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        await PressWithoutReadBackAsync(app, Add);
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";
        app.ViewModel.PreSoldsText = "77";

        await app.ViewModel.CreatePdfCommand.ExecuteAsync(null);
        await app.ViewModel.CopyForTeamsCommand.ExecuteAsync(AssociateTeamsCopyKind.OperationsSummary);

        var printed = _lab.Pdf.Calls[^1].Draft;
        Assert.Equal(77, printed.PreSolds);
        Assert.Equal(["Wording one"], Titles(printed));
        Assert.Contains("77", _lab.Clipboard.Texts[^1], StringComparison.Ordinal);
        Assert.True(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
        Assert.Equal("Synthetic Ride", app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText);
        await AssertStoredAsync(app, Day1, 1111, 77, ["Wording one"]);
    });

    // ---- C: this Passdown keeps its wording ------------------------------------------------------------

    /// <summary>The import has another wording of the note, and Remove or Update could not be stored: each side of the conflict keeps its own wording.</summary>
    [Theory]
    [InlineData(Remove, false, false)]
    [InlineData(Remove, false, true)]
    [InlineData(Remove, true, false)]
    [InlineData(Replace, false, false)]
    [InlineData(Replace, false, true)]
    [InlineData(Replace, true, false)]
    [InlineData(Replace, true, true)]
    public Task AFailedChangeOfANoteTheImportWordsDifferently_KeepsBothWordings(string change, bool onlyWordingDiffers, bool readBackFails) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        await ImportAsync(app, draft => WithOtherWording(draft) with { ProjectedAttendance = onlyWordingDiffers ? 1111 : 4444 });
        _lab.Sql(RefuseDrafts);
        var (pressed, release) = await PressAndHoldAsync(app, change);
        _lab.Sql(AcceptDrafts);
        app.ViewModel.PreSoldsText = "70";
        app.Gate.FailStoredReads = readBackFails;
        release.SetResult();
        await pressed;
        app.Gate.FailStoredReads = false;

        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        AssertScreenNotes(app, ["Wording one"]);
        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        await AssertStoredAsync(app, Day1, 1111, 77, ["Wording one"]);
        var other = await ConflictAsync(app);
        Assert.Equal(onlyWordingDiffers ? 1111 : 4444, other.ProjectedAttendance);
        Assert.Equal(["Wording of the import"], Titles(other));
        await AssertAfterRestartAsync(1111, 77, ["Wording one"]);

        await _lab.Resolution().ResolveUseRemoteAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day1));
        await AssertStoredAsync(app, Day1, onlyWordingDiffers ? 1111 : 4444, null, ["Wording of the import"]);
    });

    /// <summary>With nothing typed there is no conflict: the import is shown as always, and the associate is told that the note was not changed.</summary>
    [Theory]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task AFailedChangeWithoutUnsavedText_ShowsTheImport(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        await ImportAsync(app, draft => WithOtherWording(draft) with { ProjectedAttendance = 4444 });
        _lab.Sql(RefuseDrafts);
        await Press(app, change);
        _lab.Sql(AcceptDrafts);

        AssertScreenNotes(app, ["Wording of the import"]);
        Assert.Equal("4,444", app.ViewModel.ProjectedAttendanceText);
        Assert.Equal(AssociateViewModel.NoteChangeFailedMessage, app.ViewModel.NoteChangeMessage);
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        await AssertStoredAsync(app, Day1, 4444, 77, ["Wording of the import"]);
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    /// <summary>An import and prices that cannot be read: the import cannot be shown yet, but it is never overwritten.</summary>
    [Theory]
    [InlineData(Add)]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task AnImportThatCannotBeShown_StaysAvailable(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        await ImportAsync(app, draft => draft with { ProjectedAttendance = 4444 });
        _lab.Sql(HidePrices);
        await Press(app, change);
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        _lab.Sql(ShowPrices);

        await AssertStoredAsync(app, Day1, 1111, 77, After(change));
        var other = await ConflictAsync(app);
        Assert.Equal(4444, other.ProjectedAttendance);
        Assert.Equal(After(change), Titles(other));
    });

    /// <summary>The note change is stored; everything afterwards, reading it back included, fails.</summary>
    private static async Task PressWithoutReadBackAsync(App app, string change)
    {
        var (pressed, release) = await PressAndHoldAsync(app, change);
        app.Gate.FailStoredReads = true;
        release.SetException(new IOException("Synthetic disk problem"));
        await pressed;
        Assert.Equal(AssociateViewModel.NoteChangeUnconfirmedMessage, app.ViewModel.NoteChangeMessage);
        app.Gate.FailStoredReads = false;
    }
}
