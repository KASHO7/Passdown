using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Carowinds.Passdown.Ui.Tests.TestSupport.PassdownDatabaseLab;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Adding, removing or updating an operational note in a Passdown while something else happens to that Passdown
/// (docs/passdown-text-loss-fix.md, defect 9). Real services and a real SQLite file; the note change is held after it is stored
/// and before the editor learns of it. What is asserted is read back by a "restarted" editor.
/// </summary>
public sealed class OperationalNoteTextLossTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 9, 9);
    private static readonly DateOnly Day2 = Day1.AddDays(1);

    private readonly PassdownDatabaseLab _lab = new(new(2026, 9, 9, 14, 0, 0, TimeSpan.Zero));

    // Text, not an enum of this assembly: xUnit resolves such an attribute argument while it lists the tests, which loads this
    // assembly and sets up Avalonia on the wrong thread. Every real-window class of the project then fails.
    private const string Add = nameof(Add);
    private const string Remove = nameof(Remove);
    private const string Replace = nameof(Replace);

    public void Dispose() => _lab.Dispose();

    /// <summary>Day 1 open with attendance 1111 and one synthetic note, already included when it is to be removed or replaced.</summary>
    private async Task<App> StartAsync(string change)
    {
        var app = await _lab.StartAsync();
        var note = await app.Notes.CreateAsync(new OperationalNoteDraft("Synthetic note", null, default, default, Day1, Day2));
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        app.ViewModel.ProjectedAttendanceText = "1111";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        if (change != Add)
        {
            await Assert.Single(app.ViewModel.AvailableOperationalNoteSuggestions).AddCommand.ExecuteAsync(null);
            await app.Notes.UpdateAsync(note.Id, new OperationalNoteDraft("Synthetic note, newer", null, default, default, Day1, Day2));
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
        Add => Assert.Single(app.ViewModel.AvailableOperationalNoteSuggestions).AddCommand.ExecuteAsync(null),
        Remove => Assert.Single(app.ViewModel.SelectedOperationalNotes).RemoveCommand.ExecuteAsync(null),
        _ => Assert.Single(app.ViewModel.SelectedOperationalNotes).ReplaceCommand.ExecuteAsync(null),
    };

    private static string[] Expected(string change) => change switch
    {
        Add => ["Synthetic note"],
        Remove => [],
        _ => ["Synthetic note, newer"],
    };

    /// <summary>Presses the note action and returns when it is stored but not yet on screen.</summary>
    private static async Task<(Task Pressed, TaskCompletionSource Release)> PressAndHoldAsync(App app, string change)
    {
        var release = app.Gate.AfterNoteChange = new();
        var reached = app.Gate.NoteChangeReached = new();
        var pressed = Press(app, change);
        await reached.Task;
        return (pressed, release);
    }

    /// <summary>Lets everything that can run now run; an autosave that has to wait for the note change keeps waiting.</summary>
    private static async Task RunWaitingWorkAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            await Task.Yield();
        }
    }

    private static string[] Titles(AssociateDraftPayload draft) => [.. draft.SelectedOperationalNotes.Select(note => note.Title)];

    [Theory]
    [InlineData(Add, false)]
    [InlineData(Add, true)]
    [InlineData(Remove, false)]
    [InlineData(Remove, true)]
    [InlineData(Replace, false)]
    [InlineData(Replace, true)]
    public Task TextTypedDuringANoteChange_IsKeptWithTheNoteChange(string change, bool autosaveElapsesMeanwhile) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        var (pressed, release) = await PressAndHoldAsync(app, change);

        app.ViewModel.PreSoldsText = "77";
        app.ViewModel.OperationalNotesText = "Synthetic text";
        if (autosaveElapsesMeanwhile)
        {
            app.Autosave.ElapseLatest();
            await RunWaitingWorkAsync();
        }

        release.SetResult();
        await pressed;
        Assert.Equal(("77", "Synthetic text"), (app.ViewModel.PreSoldsText, app.ViewModel.OperationalNotesText));
        Assert.Equal(Expected(change), app.ViewModel.SelectedOperationalNotes.Select(row => row.Title));
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        app.ViewModel.PreSoldsText = "78"; // the next edit must not bring anything older back either.
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var restarted = await _lab.StartAsync();
        var stored = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 78), (stored.ProjectedAttendance, stored.PreSolds));
        Assert.Equal(["Synthetic text"], stored.OperationalNotes);
        Assert.Equal(Expected(change), Titles(stored));
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    /// <summary>The note is the first thing ever stored for the date, so the text typed meanwhile has no earlier version to compare with.</summary>
    [Fact]
    public Task TextTypedWhileTheFirstNoteOfAnUnsavedDateIsStored_IsKept() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        await SelectAsync(app, Day2);
        Assert.Null(await StoredAsync(app, Day2));
        var (pressed, release) = await PressAndHoldAsync(app, Add);
        app.ViewModel.PreSoldsText = "77";
        release.SetResult();
        await pressed;
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var stored = (await StoredAsync(app, Day2))!;
        Assert.Equal(77, stored.PreSolds);
        Assert.Equal(["Synthetic note"], Titles(stored));
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    [Theory]
    [InlineData(Add)]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task TypingThenAnotherDateDuringANoteChange_KeepsBothOnTheirOwnDate(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        var (pressed, release) = await PressAndHoldAsync(app, change);

        app.ViewModel.PreSoldsText = "77";
        app.ViewModel.SelectedDate = Day2;
        await RunWaitingWorkAsync();
        release.SetResult();
        await pressed;
        await app.ViewModel.PendingLoad;
        Assert.Equal((Day2, null), (app.ViewModel.Workspace!.OperatingDate, app.ViewModel.PreSoldsText));
        Assert.Empty(app.ViewModel.SelectedOperationalNotes);

        var restarted = await _lab.StartAsync();
        var one = (await StoredAsync(restarted, Day1))!;
        Assert.Equal((1111, 77), (one.ProjectedAttendance, one.PreSolds));
        Assert.Equal(Expected(change), Titles(one));
        Assert.Null(await StoredAsync(restarted, Day2));
        Assert.Empty(await restarted.Conflicts.ListAsync());
    });

    [Fact]
    public Task ANotePressedWhileTheNextDateIsLoading_BelongsToTheDateItWasShownFor() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        var hold = app.Gate.AfterRead = new();
        var reached = app.Gate.ReadReached = new();
        app.ViewModel.SelectedDate = Day2;
        await reached.Task;

        await Press(app, Add);
        hold.SetResult();
        await app.ViewModel.PendingLoad;

        Assert.Equal(["Synthetic note"], Titles((await StoredAsync(app, Day1))!));
        Assert.Null(await StoredAsync(app, Day2));
        Assert.Empty(app.ViewModel.SelectedOperationalNotes);
        await SelectAsync(app, Day1);
        Assert.Equal("Synthetic note", Assert.Single(app.ViewModel.SelectedOperationalNotes).Title);
    });

    /// <summary>Back on the note's date before the note is stored: whichever ends first, the note is on screen and stays stored.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AwayAndBackDuringANoteChange_ShowsTheNote(bool noteEndsBeforeTheRead) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        var (pressed, release) = await PressAndHoldAsync(app, Add);
        await SelectAsync(app, Day2);
        var hold = app.Gate.AfterRead = new();
        var reached = app.Gate.ReadReached = new();
        app.ViewModel.SelectedDate = Day1;
        await reached.Task;

        (noteEndsBeforeTheRead ? release : hold).SetResult();
        await RunWaitingWorkAsync();
        (noteEndsBeforeTheRead ? hold : release).SetResult();
        await pressed;
        await app.ViewModel.PendingLoad;

        Assert.Equal("Synthetic note", Assert.Single(app.ViewModel.SelectedOperationalNotes).Title);
        Assert.Empty(app.ViewModel.AvailableOperationalNoteSuggestions);
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        Assert.Equal(["Synthetic note"], Titles((await StoredAsync(app, Day1))!));
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    /// <summary>An official-data reload that read the Passdown before the note was stored must not take the note off the screen.</summary>
    [Fact]
    public Task AReloadThatReadBeforeTheNoteChange_DoesNotHideTheNote() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        var hold = app.Gate.AfterRead = new();
        var reached = app.Gate.ReadReached = new();
        var reload = app.ViewModel.HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, Day1));
        await reached.Task;

        await Press(app, Add);
        hold.SetResult();
        await reload;

        Assert.Equal("Synthetic note", Assert.Single(app.ViewModel.SelectedOperationalNotes).Title);
    });

    /// <summary>Another computer's version was imported but is not on screen yet: the note change reads it, so it must be shown or become a conflict.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnImportedVersion_IsNeverOverwrittenAfterANoteChange(bool typedMeanwhile) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        var record = (await app.Drafts.GetAsync(Day1))!;
        var imported = AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson) with { ProjectedAttendance = 4444, DailyFeatureText = "Synthetic import" };
        await app.Drafts.SaveAsync(record with { PayloadJson = JsonSerializer.Serialize(imported) });

        var (pressed, release) = await PressAndHoldAsync(app, Add);
        if (typedMeanwhile)
        {
            app.ViewModel.PreSoldsText = "77";
        }

        release.SetResult();
        await pressed;
        Assert.Equal("Synthetic note", Assert.Single(app.ViewModel.SelectedOperationalNotes).Title);
        Assert.Equal(typedMeanwhile ? "77" : null, app.ViewModel.PreSoldsText);
        app.ViewModel.OperationalNotesText = "Synthetic text";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var stored = (await StoredAsync(app, Day1))!;
        Assert.Equal(["Synthetic note"], Titles(stored));
        Assert.Equal(["Synthetic text"], stored.OperationalNotes);
        var conflicts = await app.Conflicts.ListAsync();
        if (typedMeanwhile)
        {
            Assert.Equal((1111, 77), (stored.ProjectedAttendance, stored.PreSolds));
            var kept = AssociateDraftPayloadSerializer.Deserialize(Assert.Single(conflicts).RemotePayloadJson!);
            Assert.Equal((4444, "Synthetic import"), (kept.ProjectedAttendance, kept.DailyFeatureText));
        }
        else
        {
            Assert.Equal((4444, "Synthetic import"), (stored.ProjectedAttendance, stored.DailyFeatureText));
            Assert.Empty(conflicts);
        }
    });

    /// <summary>
    /// The imported version lacks a note this Passdown includes; it differs in that alone or in more. With unsaved text the import becomes a
    /// conflict, whichever note action ran, and this side keeps every note the associate did not remove.
    /// </summary>
    [Theory]
    [InlineData(Add, false, false)]
    [InlineData(Add, false, true)]
    [InlineData(Add, true, false)]
    [InlineData(Remove, false, false)]
    [InlineData(Replace, false, false)]
    [InlineData(Replace, false, true)]
    [InlineData(Replace, true, false)]
    public Task AnImportWithoutAnIncludedNote_DoesNotTakeItFromTheUnsavedPassdown(string change, bool onlyNotesDiffer, bool changeFails) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Remove); // "Synthetic note" is included.
        await app.Notes.CreateAsync(new OperationalNoteDraft("Synthetic second note", null, default, default, Day1, Day2));
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        await app.ViewModel.AvailableOperationalNoteSuggestions.Single(row => row.Title == "Synthetic second note").AddCommand.ExecuteAsync(null);
        await app.Notes.CreateAsync(new OperationalNoteDraft("Synthetic third note", null, default, default, Day1, Day2));
        await SelectAsync(app, Day2);
        await SelectAsync(app, Day1);
        var before = app.ViewModel.SelectedOperationalNotes.Select(row => row.Title).ToArray();
        Assert.Equal(["Synthetic note", "Synthetic second note"], before);
        var record = (await app.Drafts.GetAsync(Day1))!;
        var imported = AssociateDraftPayloadSerializer.Deserialize(record.PayloadJson) with { SelectedOperationalNotes = [] };
        imported = onlyNotesDiffer ? imported : imported with { ProjectedAttendance = 4444 };
        await app.Drafts.SaveAsync(record with { PayloadJson = JsonSerializer.Serialize(imported) });

        var release = app.Gate.AfterNoteChange = new();
        var reached = app.Gate.NoteChangeReached = new();
        var selected = app.ViewModel.SelectedOperationalNotes[0];
        var pressed = change switch
        {
            Add => app.ViewModel.AvailableOperationalNoteSuggestions.Single(row => row.Title == "Synthetic third note").AddCommand.ExecuteAsync(null),
            Remove => selected.RemoveCommand.ExecuteAsync(null),
            _ => selected.ReplaceCommand.ExecuteAsync(null),
        };
        await reached.Task;
        app.ViewModel.PreSoldsText = "77";
        if (changeFails)
        {
            release.SetException(new IOException("Synthetic disk problem"));
        }
        else
        {
            release.SetResult();
        }

        await pressed;
        string[] expected = change switch
        {
            Add => [.. before, "Synthetic third note"],
            Remove => ["Synthetic second note"],
            _ => before,
        };
        Assert.Equal(expected, app.ViewModel.SelectedOperationalNotes.Select(row => row.Title));
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());

        var stored = (await StoredAsync(app, Day1))!;
        Assert.Equal((1111, 77), (stored.ProjectedAttendance, stored.PreSolds));
        Assert.Equal(expected, Titles(stored));
        var kept = AssociateDraftPayloadSerializer.Deserialize(Assert.Single(await app.Conflicts.ListAsync()).RemotePayloadJson!);
        Assert.Equal(onlyNotesDiffer ? 1111 : 4444, kept.ProjectedAttendance);
        Assert.Equal(change == Add ? ["Synthetic third note"] : [], Titles(kept));
    });

    [Fact]
    public Task ANoteChange_LeavesAnOpenEarlyRideTimePanelAndItsText() => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        await app.ViewModel.EarlyRideTimeEditor.OpenErtEditorCommand.ExecuteAsync(null);
        app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText = "Synthetic Ride";

        await Press(app, Add);

        Assert.True(app.ViewModel.EarlyRideTimeEditor.IsErtEditorOpen);
        Assert.Equal("Synthetic Ride", app.ViewModel.EarlyRideTimeEditor.MonthlyErtRidesText);
        Assert.Single(app.ViewModel.SelectedOperationalNotes);
    });

    /// <summary>The note is stored, but a later step of the change fails: the next save must neither undo it nor report a conflict.</summary>
    [Theory]
    [InlineData(Add)]
    [InlineData(Remove)]
    [InlineData(Replace)]
    public Task ANoteChangeThatFailsAfterStoring_IsShownAndKept(string change) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(change);
        var (pressed, release) = await PressAndHoldAsync(app, change);
        app.ViewModel.PreSoldsText = "77";
        release.SetException(new IOException("Synthetic disk problem"));
        await pressed;

        Assert.Equal("77", app.ViewModel.PreSoldsText);
        Assert.Equal(Expected(change), app.ViewModel.SelectedOperationalNotes.Select(row => row.Title));
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        var stored = (await StoredAsync(app, Day1))!;
        Assert.Equal(77, stored.PreSolds);
        Assert.Equal(Expected(change), Titles(stored));
        Assert.Empty(await app.Conflicts.ListAsync());
    });

    /// <summary>A note that could not be stored at all, also when the Passdown cannot be read either: nothing else changes and saving still works.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ANoteChangeThatStoresNothing_LeavesEverythingAndDoesNotBlockSaving(bool readFailsToo) => UiThreadPump.RunAsync(async () =>
    {
        var app = await StartAsync(Add);
        app.Gate.FailNoteChanges = true;
        app.Gate.FailFor = readFailsToo ? Day1 : null;
        await Press(app, Add);

        Assert.Empty(app.ViewModel.SelectedOperationalNotes);
        Assert.Single(app.ViewModel.AvailableOperationalNoteSuggestions);
        app.ViewModel.PreSoldsText = "77";
        Assert.True(await app.ViewModel.FlushPendingAutosaveAsync());
        var stored = (await StoredAsync(app, Day1))!;
        Assert.Equal((1111, 77), (stored.ProjectedAttendance, stored.PreSolds));
        Assert.Empty(Titles(stored));
        Assert.Empty(await app.Conflicts.ListAsync());
    });
}
