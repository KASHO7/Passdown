using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Data.Sqlite;
using Computer = Carowinds.Passdown.Infrastructure.Tests.PersonalSync.Phase43S1LostEditTests.Computer;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// Drafts, notes and Early Ride Times after this computer lost its database, or got an older copy of it back, and kept its number and settings.
/// What it once sent is then an unknown version: taken back, or a question, never replaced unasked.
/// </summary>
public sealed class LostDatabaseRecoveryTests : IDisposable
{
    private static readonly Guid A = Guid.Parse("aaaaaaaa-4354-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("bbbbbbbb-4354-0000-0000-00000000000b");
    private readonly string _root = Directory.CreateTempSubdirectory("carowinds-lost-database-").FullName;

    public static TheoryData<int> Types => [(int)SyncEntityType.AssociateDraft, (int)SyncEntityType.OperationalNote, (int)SyncEntityType.MonthlyErt, (int)SyncEntityType.ErtDateOverride];

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task WhatWasSent_ComesBack_AndIsNotSentAgain(int type)
    {
        var (before, kind) = await SentAsync(type, 100);
        var file = File.ReadAllText(before.FileOf(kind));

        var after = Open("a-new", restarted: before);
        var first = await after.Sync.RunAsync();
        Assert.Equal((1, 0, 0), (first.ImportedCount, first.ExportedCount, first.ConflictCount));
        Assert.Equal(100, await after.ReadAsync(kind));

        var second = await after.Sync.RunAsync();
        Assert.Equal((0, 0, 0), (second.ImportedCount, second.ExportedCount, second.ConflictCount));
        Assert.Equal(file, File.ReadAllText(after.FileOf(kind)));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task FilledInAgainBeforeTheSync_IsAQuestion_AndTheFileStays(int type)
    {
        var (before, kind) = await SentAsync(type, 100);
        var file = File.ReadAllText(before.FileOf(kind));
        var after = Open("a-new", restarted: before);
        foreach (var value in new[] { 3, 5, 7 })
        {
            await after.SaveAsync(kind, value); // more edits than the file has numbers: the count alone proves nothing
        }

        Assert.Equal((0, 1), Counts(await after.Sync.RunAsync()));
        Assert.Equal((0, 1), Counts(await after.Sync.RunAsync())); // it goes on waiting
        Assert.Equal(7, await after.ReadAsync(kind));
        Assert.Equal(file, File.ReadAllText(after.FileOf(kind)));
        Assert.Contains("100", Assert.Single(await after.Conflicts.ListAsync()).RemotePayloadJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAnswer_GoesOutOnce_AndAnotherComputerTakesItOverUnasked(bool keepsNew)
    {
        var (before, kind) = await SentAsync((int)SyncEntityType.AssociateDraft, 100);
        var other = Open("b", B);
        await other.Sync.RunAsync();
        var after = Open("a-new", restarted: before);
        await after.SaveAsync(kind, 7);
        await after.Sync.RunAsync();
        var id = Assert.Single(await after.Conflicts.ListAsync()).EntityId;

        await (keepsNew ? after.Resolution.ResolveKeepLocalAsync(kind, id) : after.Resolution.ResolveUseRemoteAsync(kind, id));

        Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
        Assert.Equal((0, 0), Counts(await other.Sync.RunAsync()));
        var expected = keepsNew ? 7 : 100;
        Assert.Equal((expected, expected), (await after.ReadAsync(kind), await other.ReadAsync(kind)));

        await after.SaveAsync(kind, 8); // and ordinary work goes on
        Assert.Equal((1, 0), Counts(await after.Sync.RunAsync()));
        Assert.Equal((0, 0), Counts(await other.Sync.RunAsync()));
        Assert.Equal(8, await other.ReadAsync(kind));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOlderCopy_GetsTheLaterVersion(int type)
    {
        var (before, kind) = await SentAsync(type, 100);
        var copy = CopyOf("a");
        await before.SaveAsync(kind, 200);
        await before.Sync.RunAsync();

        var after = Open(copy, restarted: before);
        Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
        Assert.Equal(200, await after.ReadAsync(kind));
        Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOlderCopy_ThatWasEdited_IsAQuestion(int type)
    {
        var (before, kind) = await SentAsync(type, 100);
        var copy = CopyOf("a");
        await before.SaveAsync(kind, 200);
        await before.Sync.RunAsync();
        var file = File.ReadAllText(before.FileOf(kind));

        var after = Open(copy, restarted: before);
        foreach (var value in new[] { 3, 5, 7 })
        {
            await after.SaveAsync(kind, value);
        }

        Assert.Equal((0, 1), Counts(await after.Sync.RunAsync()));
        Assert.Equal((7, file), (await after.ReadAsync(kind), File.ReadAllText(after.FileOf(kind))));
    }

    /// <summary>The older copy holds the other computer's version, which this one had already changed and sent.</summary>
    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOlderCopy_WithAVersionThatWasReceived_IsNotTakenForTheLatest(int type)
    {
        var (other, kind) = await SentAsync(type, 100, B);
        var before = Open("a2");
        await before.Sync.RunAsync();
        var copy = CopyOf("a2");
        await before.SaveAsync(kind, 200);
        await before.Sync.RunAsync();
        var file = File.ReadAllText(before.FileOf(kind));

        var edited = Open(copy, restarted: before);
        foreach (var value in new[] { 3, 5, 7 })
        {
            await edited.SaveAsync(kind, value);
        }

        Assert.Equal((0, 1), Counts(await edited.Sync.RunAsync()));
        Assert.Equal(file, File.ReadAllText(other.FileOf(kind)));
    }

    [Fact]
    public async Task ADeletedRecord_StaysDeleted()
    {
        var (before, kind) = await SentAsync((int)SyncEntityType.OperationalNote, 100);
        var copy = CopyOf("a");
        await DeleteNoteAsync(before);
        await before.Sync.RunAsync();
        var file = File.ReadAllText(before.FileOf(kind));

        foreach (var after in new[] { Open("a-new", restarted: before), Open(copy, restarted: before) })
        {
            Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
            Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
            Assert.Null(await after.ReadAsync(kind));
            Assert.Equal(file, File.ReadAllText(after.FileOf(kind)));
        }
    }

    /// <summary>No database was lost here: a record deleted while another folder was in use is still in the first one.</summary>
    [Fact]
    public async Task DeletedWhileAnotherFolderWasUsed_DoesNotReturnByItself()
    {
        var (pc, kind) = await SentAsync((int)SyncEntityType.OperationalNote, 100);
        var first = pc.Folder;
        await pc.SaveAsync(SyncEntityType.AssociateDraft, 1);
        await pc.Sync.RunAsync();
        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = Directory.CreateDirectory(Path.Combine(_root, "second")).FullName };
        await pc.Sync.RunAsync();
        await DeleteNoteAsync(pc);
        await pc.Sync.RunAsync();

        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = first };
        Assert.Equal(1, Counts(await pc.Sync.RunAsync()).Conflicts); // the user is asked
        Assert.Null(await pc.ReadAsync(kind));
    }

    /// <summary>The first sync back in the folder may not see the file yet. Later ones, also after a restart, still know that it could be a deleted one.</summary>
    [Fact]
    public async Task DeletedWhileAnotherFolderWasUsed_DoesNotReturnLaterEither()
    {
        var (pc, kind) = await SentAsync((int)SyncEntityType.OperationalNote, 100);
        var (first, file) = (pc.Folder, pc.FileOf(kind));
        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = Directory.CreateDirectory(Path.Combine(_root, "second")).FullName };
        await pc.Sync.RunAsync();
        await DeleteNoteAsync(pc);
        await pc.Sync.RunAsync();

        File.Move(file, file + ".away");
        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = first };
        await pc.Sync.RunAsync();
        File.Move(file + ".away", file);

        var restarted = Open("a", restarted: pc);
        Assert.Equal(1, Counts(await restarted.Sync.RunAsync()).Conflicts);
        Assert.Null(await restarted.ReadAsync(kind));
    }

    /// <summary>The user said that a folder with another identity is still the same one. A record taken back before that can be edited and sent as usual.</summary>
    [Theory]
    [MemberData(nameof(Types))]
    public async Task TakenBack_ThenTheFolderConfirmedAsTheSame_AnEditStillGoesOut(int type)
    {
        var (before, kind) = await SentAsync(type, 100);
        var after = Open("a-new", restarted: before);
        await after.Sync.RunAsync();
        await after.States.ForgetRemoteRevisionsAsync();

        await after.SaveAsync(kind, 200);
        await after.Sync.RunAsync();
        await after.Sync.RunAsync();
        Assert.Contains("200", File.ReadAllText(after.FileOf(kind)), StringComparison.Ordinal);
        Assert.Equal((0, 0), Counts(await after.Sync.RunAsync()));
    }

    /// <summary>An edit that was undone looks like none, but its number says that something was saved here since the copy.</summary>
    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOlderCopy_WithAnEditThatWasUndone_DoesNotReplaceTheLaterVersion(int type)
    {
        var (_, kind) = await SentAsync(type, 100, B);
        var before = Open("a2");
        await before.Sync.RunAsync();
        var copy = CopyOf("a2");
        await before.SaveAsync(kind, 200);
        await before.Sync.RunAsync();
        var file = File.ReadAllText(before.FileOf(kind));

        var after = Open(copy, restarted: before);
        foreach (var value in new[] { 3, 5, 100 })
        {
            await after.SaveAsync(kind, value);
        }

        await after.Sync.RunAsync();
        await after.Sync.RunAsync();
        Assert.Equal(file, File.ReadAllText(after.FileOf(kind)));
    }

    /// <summary>
    /// "Keep This Device" reached the folder, the app ended, and the user then chose the other version. The file is the one just rejected, so
    /// this isn't the case above: nobody is asked again, and both computers get the choice.
    /// </summary>
    [Theory]
    [InlineData((int)SyncEntityType.AssociateDraft, false)]
    [InlineData((int)SyncEntityType.OperationalNote, false)]
    [InlineData((int)SyncEntityType.MonthlyErt, false)]
    [InlineData((int)SyncEntityType.ErtDateOverride, false)]
    [InlineData((int)SyncEntityType.OperationalNote, true)]
    public async Task AfterAnInterruptedKeep_TheOtherChoiceIsFinal(int type, bool otherDeleted)
    {
        var (a, kind) = await SentAsync(type, 100);
        var b = Open("b", B);
        await b.Sync.RunAsync();
        await (otherDeleted ? DeleteNoteAsync(b) : b.SaveAsync(kind, 200));
        await b.Sync.RunAsync();
        await a.SaveAsync(kind, 300);
        Assert.Equal((0, 1), Counts(await a.Sync.RunAsync()));
        var id = Assert.Single(await a.Conflicts.ListAsync()).EntityId;
        Sql("a", "CREATE TRIGGER g BEFORE UPDATE ON sync_entity_state WHEN NEW.synced_revision <> OLD.synced_revision BEGIN SELECT RAISE(FAIL, 'synthetic'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => a.Resolution.ResolveKeepLocalAsync(kind, id));
        Sql("a", "DROP TRIGGER g;");
        Assert.Contains("300", File.ReadAllText(a.FileOf(kind)), StringComparison.Ordinal);

        await (otherDeleted ? a.Resolution.ResolveAcceptDeletionAsync(kind, id) : a.Resolution.ResolveUseRemoteAsync(kind, id));
        foreach (var pc in new[] { a, b, a, b })
        {
            Assert.Equal(0, Counts(await pc.Sync.RunAsync()).Conflicts);
        }

        int? expected = otherDeleted ? null : 200;
        Assert.Equal((expected, expected), (await a.ReadAsync(kind), await b.ReadAsync(kind)));
    }

    /// <summary>Back in the first folder, its own file is one this database sent: an edit made meanwhile replaces it as before.</summary>
    [Theory]
    [MemberData(nameof(Types))]
    public async Task EditedWhileAnotherFolderWasUsed_NeedsNoQuestion(int type)
    {
        var (pc, kind) = await SentAsync(type, 100);
        var first = pc.Folder;
        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = Directory.CreateDirectory(Path.Combine(_root, "second")).FullName };
        await pc.Sync.RunAsync();
        await pc.SaveAsync(kind, 200);
        await pc.Sync.RunAsync();

        pc.Configuration.Current = pc.Configuration.Current with { SyncRootPath = first };
        Assert.Equal((1, 0), Counts(await pc.Sync.RunAsync()));
        Assert.Equal(200, await pc.ReadAsync(kind));
    }

    private static (int Exported, int Conflicts) Counts(PersonalSyncResult result)
    {
        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
        return (result.ExportedCount, result.ConflictCount);
    }

    private static async Task DeleteNoteAsync(Computer pc)
    {
        var note = Assert.Single(await pc.Notes.ListAsync());
        await pc.Notes.DeleteAsync(note.Id);
        await pc.Tracker.MarkLocalChangeAsync(SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(note.Id), unitOfWork: null);
    }

    private async Task<(Computer, SyncEntityType)> SentAsync(int type, int value, Guid? device = null)
    {
        var pc = Open(device is null ? "a" : "b", device);
        await pc.SaveAsync((SyncEntityType)type, value);
        Assert.Equal((1, 0), Counts(await pc.Sync.RunAsync()));
        return (pc, (SyncEntityType)type);
    }

    private Computer Open(string name, Guid? device = null, Computer? restarted = null) =>
        Phase43S1LostEditTests.CreateComputer(Path.Combine(_root, $"{name}.db"), Path.Combine(_root, "shared"), device ?? A, restarted: restarted);

    private string CopyOf(string name)
    {
        Sql(name, $"VACUUM INTO '{Path.Combine(_root, $"{name}-copy.db")}';");
        return $"{name}-copy";
    }

    private void Sql(string name, string text)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_root, $"{name}.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = text;
        command.ExecuteNonQuery();
    }
}
