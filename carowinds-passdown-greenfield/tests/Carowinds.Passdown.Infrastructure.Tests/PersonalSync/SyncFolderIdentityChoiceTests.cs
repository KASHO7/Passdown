using System.Text.Json;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>What the paused sync shows, and what each choice does and doesn't do.</summary>
public sealed partial class SyncFolderIdentityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("{ damaged")]
    public async Task RestoringTheKnownIdentity_KeepsWhatWasSynced_AndSendsThePendingDeletion(string? damaged)
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await FillAsync(a);
        await a.Sync.RunAsync();
        await b.Sync.RunAsync();
        await DeleteNoteAsync(b);
        var identity = Identity(b.Folder);
        TakeManifest(b);
        if (damaged is not null)
        {
            File.WriteAllText(Manifest(b), damaged);
        }

        var before = Files(b.Folder);
        Assert.Equal(PersonalSyncOutcome.Paused, (await b.Sync.RunAsync()).Outcome);
        var shown = await b.Settings.LoadAsync();
        Assert.Equal((PersonalSyncStatus.Paused, SyncFolderPause.IdentityCanBeRestored), (shown.Status, shown.Pause));
        Assert.Equal(before, Files(b.Folder));

        Assert.Equal(PersonalSyncStatus.Ready, (await b.Settings.RestoreIdentityAsync(b.Folder)).Status);
        Assert.Equal(identity, Identity(b.Folder));
        var kept = Directory.GetFiles(Folder("local-2"), "damaged-sync-manifest-*");
        Assert.Equal(damaged is null ? [] : [damaged], kept.Select(File.ReadAllText));

        var result = await b.Sync.RunAsync();
        Assert.Equal((PersonalSyncOutcome.Completed, 1), (result.Outcome, result.ExportedCount)); // the deletion and nothing else
        Assert.Equal(PersonalSyncOutcome.Completed, (await a.Sync.RunAsync()).Outcome); // the other computer notices nothing
        Assert.Null(await a.Notes.GetByIdAsync(Note));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restoring_WhenAValidManifestHasAppeared_LeavesItAlone(bool isTheKnownOne)
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        var known = Identity(a.Folder);
        TakeManifest(a);
        await a.Settings.LoadAsync();
        WriteManifest(a.Folder, isTheKnownOne ? known : Guid.NewGuid());
        var before = Files(a.Folder);

        var shown = await a.Settings.RestoreIdentityAsync(a.Folder);

        Assert.Equal(before, Files(a.Folder));
        Assert.Equal(isTheKnownOne ? SyncFolderPause.None : SyncFolderPause.OtherIdentity, shown.Pause);
    }

    /// <summary>Data without a known identity: nothing is offered, and asking for it does nothing.</summary>
    [Theory]
    [InlineData("never synced")]
    [InlineData("another folder's identity")]
    [InlineData("older settings")]
    public async Task WithoutAReliablyKnownIdentity_NoneIsRestoredOrInvented(string what)
    {
        var (a, b) = (Start(1, "one"), Start(2, what == "never synced" ? "one" : "two"));
        await FillAsync(a);
        await a.Sync.RunAsync();
        if (what != "never synced")
        {
            await b.Sync.RunAsync(); // in its own folder
            var settings = await b.Config.LoadAsync();
            await b.Config.SaveAsync(settings with { LastKnownSyncRootPath = what == "older settings" ? null : settings.LastKnownSyncRootPath, SyncRootPath = a.Folder });
        }

        TakeManifest(a);
        var before = Files(a.Folder);

        Assert.Equal(PersonalSyncOutcome.Paused, (await b.Sync.RunAsync()).Outcome);
        var shown = await b.Settings.RestoreIdentityAsync(a.Folder);

        Assert.Equal((PersonalSyncStatus.Paused, SyncFolderPause.IdentityUnknown), (shown.Status, shown.Pause));
        Assert.Equal(before, Files(a.Folder));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherIdentity_IsDecidedByTheUser(bool isSameFolder)
    {
        var (sender, a) = (Start(1, "one"), Start(2, "one"));
        await FillAsync(sender);
        await sender.Sync.RunAsync();
        await a.Sync.RunAsync();
        await DeleteNoteAsync(a);
        var other = Guid.NewGuid();
        WriteManifest(a.Folder, other);

        Assert.Equal(PersonalSyncOutcome.Paused, (await a.Sync.RunAsync()).Outcome);
        var shown = await a.Settings.LoadAsync();
        Assert.Equal((SyncFolderPause.OtherIdentity, other), (shown.Pause, shown.SyncSpaceId));

        Assert.Equal(PersonalSyncStatus.Ready, (await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder)).Status);
        var result = await a.Sync.RunAsync();

        Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
        Assert.Equal(other, Identity(a.Folder));
        // The same folder: only the deletion goes out. Another one: what is said beside the button; the note comes back.
        Assert.Equal(isSameFolder, await a.Notes.GetByIdAsync(Note) is null);
        Assert.Equal(isSameFolder ? 1 : 0, result.ExportedCount);
        Assert.Equal(PersonalSyncOutcome.Completed, (await a.Sync.RunAsync()).Outcome); // asked once
    }

    /// <summary>RC.17 forgets its numbers when it makes a new identity and starts at 1 again. What it sent since then must not be taken for something old.</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("an unsent edit")]
    [InlineData("shared last")]
    public async Task SameFolder_WhenAnotherComputerHasStartedItsNumbersAnew_LosesNothingOfIt(string here)
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        for (var edit = 1; edit <= 5; edit++)
        {
            await DraftAsync(b, edit);
        }

        await b.Sync.RunAsync();
        await a.Sync.RunAsync();
        if (here == "shared last")
        {
            await DraftAsync(a, 6);
            await a.Sync.RunAsync();
            await b.Sync.RunAsync();
        }

        var other = Guid.NewGuid();
        WriteManifest(a.Folder, other);
        await b.Settings.DecideIdentityAsync(b.Folder, other, isSameFolder: false); // what RC.17 does by itself
        await b.Sync.RunAsync();
        await DraftAsync(b, 100);
        Assert.Equal(1, (await b.Sync.RunAsync()).ExportedCount);
        if (here == "an unsent edit")
        {
            await DraftAsync(a, 200);
        }

        var file = SyncPathService.GetDraftFilePath(a.Folder, Day);
        var ofRc17 = JsonSerializer.Deserialize<SyncEnvelope>(File.ReadAllText(file), SyncEnvelopeSerializer.Options)! with { Revision = 2, Includes = null };
        File.WriteAllText(file, SyncEnvelopeSerializer.Serialize(ofRc17));
        var sent = File.ReadAllText(file);

        await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder: true);
        await a.Sync.RunAsync();
        await a.Sync.RunAsync();

        Assert.Equal(sent, File.ReadAllText(file));
        var conflict = await a.Conflicts.GetAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day));
        Assert.Contains("100", conflict?.RemotePayloadJson ?? "no question");
    }

    /// <summary>What the other computer hasn't changed is recognised by its content: no question about it.</summary>
    [Fact]
    public async Task SameFolder_SendsAnUnsentEdit_WithoutAQuestion_WhenNothingElseChanged()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await FillAsync(b);
        await b.Sync.RunAsync();
        await a.Sync.RunAsync();
        await DraftAsync(a, 200);
        await DeleteNoteAsync(a);
        var other = Guid.NewGuid();
        WriteManifest(a.Folder, other);
        await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder: true);

        Assert.Equal(2, (await a.Sync.RunAsync()).ExportedCount);
        Assert.Equal(0, (await a.Sync.RunAsync()).ExportedCount);
        Assert.Empty(await a.Conflicts.ListAsync());
        await b.Settings.DecideIdentityAsync(b.Folder, other, isSameFolder: true);
        await b.Sync.RunAsync();
        Assert.Contains("200", (await b.Drafts.GetAsync(Day))!.PayloadJson);
        Assert.Null(await b.Notes.GetByIdAsync(Note));
        Assert.Empty(await b.Conflicts.ListAsync());
    }

    [Fact]
    public async Task ADecisionAboutAnIdentityThatIsNoLongerThere_DecidesNothing()
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        var (shown, now) = (Guid.NewGuid(), Guid.NewGuid());
        WriteManifest(a.Folder, now);
        var before = await a.Config.LoadAsync();

        var result = await a.Settings.DecideIdentityAsync(a.Folder, shown, isSameFolder: true);

        Assert.Equal((SyncFolderPause.OtherIdentity, now), (result.Pause, result.SyncSpaceId));
        Assert.Equal(before, await a.Config.LoadAsync());
    }

    [Fact]
    public async Task SettingsOfRc17_TakeTheKnownIdentityOverOnce_AndAskAboutAnother()
    {
        var a = Start(1);
        await FillAsync(a);
        await a.Sync.RunAsync();
        var settings = await a.Config.LoadAsync();
        await a.Config.SaveAsync(settings with { LastKnownSyncRootPath = null });

        var result = await a.Sync.RunAsync();
        Assert.Equal((PersonalSyncOutcome.Completed, 0), (result.Outcome, result.ExportedCount));
        Assert.Equal(settings, await a.Config.LoadAsync());

        await a.Config.SaveAsync(settings with { LastKnownSyncRootPath = null });
        WriteManifest(a.Folder, Guid.NewGuid());
        Assert.Equal(PersonalSyncOutcome.Paused, (await a.Sync.RunAsync()).Outcome);

        await a.Settings.SetSyncRootAsync(Folder("new")); // chosen by the user: no question
        Assert.Equal(PersonalSyncOutcome.Completed, (await a.Sync.RunAsync()).Outcome);
    }

    [Fact]
    public async Task ANewerManifest_IsNotADamagedOne()
    {
        var a = Start(1);
        await a.Sync.RunAsync();
        File.WriteAllText(Manifest(a), SyncManifestSerializer.Serialize(new SyncManifest(99, SyncManifest.ProductName, Now, Guid.NewGuid())));

        Assert.Equal(PersonalSyncStatus.ConfigurationError, (await a.Settings.RestoreIdentityAsync(a.Folder)).Status);
        Assert.Contains("99", File.ReadAllText(Manifest(a)));
    }

    [Fact]
    public async Task RestoringIntoAFolderThatIsGone_DoesNotMakeItAnew()
    {
        var a = Start(1);
        await a.Sync.RunAsync();
        Directory.Move(a.Folder, Path.Combine(_root, "gone"));

        Assert.Equal(PersonalSyncStatus.FolderUnavailable, (await a.Settings.RestoreIdentityAsync(a.Folder)).Status);
        Assert.False(Directory.Exists(a.Folder));
    }

    private static async Task DeleteNoteAsync(Pc pc)
    {
        await pc.Notes.DeleteAsync(Note);
        await ChangedAsync(pc, SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(Note));
    }
}
