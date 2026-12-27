using System.Text.Json;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Domain.Ert;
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
        AsRc17Numbers(file, 2);
        var sent = File.ReadAllText(file);

        await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder: true);
        await a.Sync.RunAsync();
        await a.Sync.RunAsync();

        Assert.Equal(sent, File.ReadAllText(file));
        var conflict = await a.Conflicts.GetAsync(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(Day));
        Assert.Contains("100", conflict?.RemotePayloadJson ?? "no question");
    }

    /// <summary>The same with a question that was open before: the decision is about the version on screen, not about what was sent since.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SameFolder_WithAnOpenQuestion_DecidesNothingAboutWhatWasSentSince(bool keepsOwn, bool syncsFirst)
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await DraftAsync(a, 200);
        for (var edit = 1; edit <= 5; edit++)
        {
            await DraftAsync(b, edit);
        }

        await b.Sync.RunAsync();
        await a.Sync.RunAsync();
        Assert.Single(await a.Conflicts.ListAsync());
        var other = Guid.NewGuid();
        WriteManifest(a.Folder, other);
        await b.Settings.DecideIdentityAsync(b.Folder, other, isSameFolder: false);
        await DraftAsync(b, 100);
        await b.Sync.RunAsync();
        var file = SyncPathService.GetDraftFilePath(a.Folder, Day);
        AsRc17Numbers(file, 2);

        await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder: true);
        if (syncsFirst)
        {
            await a.Sync.RunAsync();
        }

        var id = SyncEntityIdentity.ForDraft(Day);
        var decided = keepsOwn ? await a.Decisions.ResolveKeepLocalAsync(SyncEntityType.AssociateDraft, id) : await a.Decisions.ResolveUseRemoteAsync(SyncEntityType.AssociateDraft, id);
        Assert.Equal(ConflictResolutionOutcome.Resolved, decided.Outcome);
        await a.Sync.RunAsync();

        if (keepsOwn)
        {
            // Sent as decided, but it doesn't claim to include the other edit, so its author is asked.
            var sent = JsonSerializer.Deserialize<SyncEnvelope>(File.ReadAllText(file), SyncEnvelopeSerializer.Options)!;
            Assert.NotEqual(b.Id, sent.DeviceId);
            Assert.False(SyncVersions.IncludesVersion(sent, b.Id, 2));
        }
        else
        {
            Assert.Contains("100", Assert.Single(await a.Conflicts.ListAsync()).RemotePayloadJson);
        }
    }

    [Fact]
    public async Task SameFolder_AsksAboutEveryKindThatWasChangedUnderAnOldNumber()
    {
        var (a, b) = (Start(1, "one"), Start(2, "one"));
        await FillAsync(b);
        await b.Sync.RunAsync();
        await a.Sync.RunAsync();
        await DraftAsync(b, 100);
        await MonthAsync(b, "Synthetic Swings");
        await b.Days.UpsertAsync(new ErtDateOverride(Day, ErtConfigurationState.Configured, new TimeOnly(11, 0), ["Synthetic Swings"], null, Now));
        await ChangedAsync(b, SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(Day));
        await DeleteNoteAsync(b);
        Assert.Equal(4, (await b.Sync.RunAsync()).ExportedCount);
        foreach (var file in new[]
                 {
                     SyncPathService.GetDraftFilePath(a.Folder, Day), SyncPathService.GetOperationalNoteFilePath(a.Folder, Note),
                     SyncPathService.GetMonthlyErtFilePath(a.Folder, Day.Year, Day.Month), SyncPathService.GetErtDateOverrideFilePath(a.Folder, Day),
                 })
        {
            AsRc17Numbers(file, 1);
        }

        var other = Guid.NewGuid();
        WriteManifest(a.Folder, other);
        await a.Settings.DecideIdentityAsync(a.Folder, other, isSameFolder: true);

        Assert.Equal(0, (await a.Sync.RunAsync()).ExportedCount);
        var asked = await a.Conflicts.ListAsync();
        Assert.Equal(4, asked.Count);
        Assert.True(asked.Single(conflict => conflict.EntityType == SyncEntityType.OperationalNote).RemoteIsDeleted);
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

    private static void AsRc17Numbers(string file, int revision)
    {
        var envelope = JsonSerializer.Deserialize<SyncEnvelope>(File.ReadAllText(file), SyncEnvelopeSerializer.Options)! with { Revision = revision, Includes = null };
        File.WriteAllText(file, SyncEnvelopeSerializer.Serialize(envelope));
    }

    private static async Task DeleteNoteAsync(Pc pc)
    {
        await pc.Notes.DeleteAsync(Note);
        await ChangedAsync(pc, SyncEntityType.OperationalNote, SyncEntityIdentity.ForNote(Note));
    }
}
