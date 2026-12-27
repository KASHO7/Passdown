using System.Text.Json;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Application.Tests.PersonalSync;

/// <summary>
/// Phase 16C §10-§13/§31: the pure decision function behind every import — every conflict/idempotence
/// scenario the phase spec calls out (§30/§31 A-G), verified without any filesystem or database.
/// </summary>
public class SyncReconciliationTests
{
    private static readonly Guid LocalDeviceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid RemoteDeviceId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly JsonElement EmptyPayload = JsonDocument.Parse("{}").RootElement;
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 6, 0, 0, TimeSpan.Zero);

    private static SyncEnvelope Envelope(Guid deviceId, int revision, bool isDeleted = false) => new()
    {
        SyncSchemaVersion = 1,
        EntityType = SyncEntityType.AssociateDraft,
        EntityId = "2026-09-09",
        DeviceId = deviceId,
        Revision = revision,
        ModifiedUtc = Now,
        IsDeleted = isDeleted,
        PayloadSchemaVersion = isDeleted ? 0 : 3,
        Payload = EmptyPayload,
    };

    private static Dictionary<Guid, int> Versions(params (Guid Device, int Revision)[] versions) => versions.ToDictionary(v => v.Device, v => v.Revision);

    /// <summary>Phase 43S2: the held version, published here as 4 or received as the other computer's 4, against what the file includes. Unchanged content alone is no longer enough.</summary>
    [Theory]
    [InlineData(4, null, false)] // RC.16 wrote it: nobody knows what it was made from
    [InlineData(4, 3, false)]
    [InlineData(4, 4, true)]
    [InlineData(4, 9, true)]
    [InlineData(0, null, true)] // received from the same computer, which has moved on
    public void Decide_Unchanged_IsReplacedOnlyByAFileThatIncludesTheHeldVersion(int publishedAs, int? included, bool isReplaced)
    {
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 6, SyncedRevision = publishedAs, SyncedContentHash = "held", LastRemoteDeviceId = RemoteDeviceId, LastRemoteRevision = 4,
        };
        var includes = included is { } revision ? Versions((LocalDeviceId, revision)) : null;

        var update = SyncReconciliation.Decide(LocalDeviceId, Envelope(RemoteDeviceId, 5) with { Includes = includes }, true, "held", state, "new");
        var deletion = SyncReconciliation.Decide(LocalDeviceId, Envelope(RemoteDeviceId, 5, isDeleted: true) with { Includes = includes }, true, "held", state, "");

        Assert.Equal(isReplaced ? SyncImportDecision.SafeRemoteUpdate : SyncImportDecision.Conflict, update);
        Assert.Equal(isReplaced ? SyncImportDecision.RemoteDeletionSafeApply : SyncImportDecision.RemoteDeletionConflict, deletion);
    }

    [Fact]
    public void Decide_WhileAConflictIsOpen_NothingIsAppliedUnderneathIt()
    {
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            SyncedRevision = 4, SyncedContentHash = "held", ConflictState = SyncConflictState.Conflicting,
        };
        var envelope = Envelope(RemoteDeviceId, 5) with { Includes = Versions((LocalDeviceId, 4)) };

        Assert.Equal(SyncImportDecision.Conflict, SyncReconciliation.Decide(LocalDeviceId, envelope, true, "held", state, "new"));
    }

    [Fact]
    public void Stamp_NeverReusesANumber_AndListsEveryVersionItWasMadeFrom()
    {
        var third = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 2, SyncedRevision = 2, LastRemoteDeviceId = RemoteDeviceId, LastRemoteRevision = 4,
        };
        var replaced = Envelope(RemoteDeviceId, 4) with { Includes = Versions((LocalDeviceId, 7), (third, 3)) };

        var stamped = SyncVersions.Stamp(Envelope(LocalDeviceId, 0), state, replaced);

        Assert.Equal(8, stamped.Revision);
        Assert.Equal(Versions((LocalDeviceId, 8), (RemoteDeviceId, 4), (third, 3)), stamped.Includes);
        Assert.Equal(1, SyncVersions.Stamp(Envelope(LocalDeviceId, 0), null, null).Revision);
    }

    [Fact]
    public void Decide_SelfAuthoredEnvelope_IsIgnored()
    {
        var envelope = Envelope(LocalDeviceId, revision: 5);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "hashA", Sent(5), remoteContentHash: "hashB");

        Assert.Equal(SyncImportDecision.Ignored, decision);
    }

    /// <summary>The database was lost or replaced by an older copy: the own file is as unknown as another computer's.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(4)]
    public void Decide_SelfAuthoredButUnknownToTheDatabase_IsNeverIgnored(int? sent)
    {
        var state = sent is { } revision ? Sent(revision) : null;

        Assert.Equal(SyncImportDecision.Conflict, SyncReconciliation.Decide(LocalDeviceId, Envelope(LocalDeviceId, revision: 5), true, "edited", state, "sent before"));
        Assert.Equal(SyncImportDecision.Converged, SyncReconciliation.Decide(LocalDeviceId, Envelope(LocalDeviceId, revision: 5), true, "same", state, "same"));
        Assert.Equal(SyncImportDecision.RemoteDeletionConflict, SyncReconciliation.Decide(LocalDeviceId, Envelope(LocalDeviceId, revision: 5, isDeleted: true), true, "edited", state, ""));
        Assert.Equal(
            state is null ? SyncImportDecision.RemoteOnlyImport : SyncImportDecision.LocalDeletionConflict,
            SyncReconciliation.Decide(LocalDeviceId, Envelope(LocalDeviceId, revision: 5), false, null, state, "sent before"));
    }

    /// <summary>RC.17 could send a version made from the other computer's without recording it. Nothing was edited since, so nothing is lost: it is known.</summary>
    [Fact]
    public void Decide_SelfAuthoredWhileAnotherVersionIsHeld()
    {
        var held = SyncVersions.Received(null, SyncEntityType.AssociateDraft, "2026-09-09", RemoteDeviceId, 3, "held", DateTimeOffset.UnixEpoch) with { LocalRevision = 9 };
        var madeFromIt = Envelope(LocalDeviceId, revision: 5) with { Includes = new Dictionary<Guid, int> { [RemoteDeviceId] = 3, [LocalDeviceId] = 5 } };

        Assert.Equal(SyncImportDecision.Ignored, SyncReconciliation.Decide(LocalDeviceId, madeFromIt, true, "held", held, "sent"));
        Assert.Equal(SyncImportDecision.Conflict, SyncReconciliation.Decide(LocalDeviceId, madeFromIt, true, "edited", held, "sent"));
        Assert.Equal(SyncImportDecision.SafeRemoteUpdate, SyncReconciliation.Decide(LocalDeviceId, madeFromIt with { Revision = 10 }, true, "held", held, "sent"));
        Assert.Equal(SyncImportDecision.Ignored, SyncReconciliation.Decide(LocalDeviceId, Envelope(LocalDeviceId, revision: 2), true, "edited", held, "older")); // the folder went back
    }

    private static SyncEntityState Sent(int revision) => SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", DateTimeOffset.UnixEpoch) with
    {
        LocalRevision = 20, SyncedRevision = revision, SyncedContentHash = "shared",
    };

    [Fact]
    public void Decide_NoLocalEntity_IsRemoteOnlyImport()
    {
        var envelope = Envelope(RemoteDeviceId, revision: 1);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: false, localContentHash: null, state: null, remoteContentHash: "hashA");

        Assert.Equal(SyncImportDecision.RemoteOnlyImport, decision);
    }

    [Fact]
    public void Decide_LocalAndRemoteIdentical_FirstEverContact_Converges()
    {
        // Bootstrap Case B (§17): both devices independently created the exact same content before ever syncing.
        var envelope = Envelope(RemoteDeviceId, revision: 1);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "sameHash", state: null, remoteContentHash: "sameHash");

        Assert.Equal(SyncImportDecision.Converged, decision);
    }

    [Fact]
    public void Decide_LocalAndRemoteDiffer_NoSharedBaseline_IsConflict()
    {
        // Bootstrap Case B, divergent content: neither side may be silently overwritten (§12/§17).
        var envelope = Envelope(RemoteDeviceId, revision: 1);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "localHash", state: null, remoteContentHash: "remoteHash");

        Assert.Equal(SyncImportDecision.Conflict, decision);
    }

    [Fact]
    public void Decide_LocalUnchangedSinceLastSync_RemoteAdvanced_IsSafeRemoteUpdate()
    {
        // §12's worked example: Device B imported revision 4, no local edits, A now produces revision 5.
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 4,
            SyncedRevision = 0, // received, not published here (Phase 43S2)
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 5);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "baseHash", state, remoteContentHash: "newRemoteHash");

        Assert.Equal(SyncImportDecision.SafeRemoteUpdate, decision);
    }

    [Fact]
    public void Decide_LocalDivergedSinceLastSync_RemoteAlsoAdvanced_IsConflict()
    {
        // §12's worked example: Device B imported revision 4, then edited locally; A also produces revision 5 — conflict.
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 5,
            SyncedRevision = 4,
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 5);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "locallyEditedHash", state, remoteContentHash: "newRemoteHash");

        Assert.Equal(SyncImportDecision.Conflict, decision);
    }

    [Fact]
    public void Decide_LocalDivergedButRemoteMatchesLocal_Converges()
    {
        // Local edited such that it now happens to byte-match remote — convergence, not a conflict (§12/§13).
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 5,
            SyncedRevision = 4,
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 5);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "sameAsRemote", state, remoteContentHash: "sameAsRemote");

        Assert.Equal(SyncImportDecision.Converged, decision);
    }

    [Fact]
    public void Decide_SameOrOlderRevisionAlreadyIncorporatedFromSameDevice_IsIgnored()
    {
        // Idempotence (§15/§30): re-scanning the same file twice, or an older file appearing after a newer one was already applied, must not re-process it.
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 5,
            SyncedRevision = 5,
            SyncedContentHash = "currentHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 5,
        };
        var sameRevision = Envelope(RemoteDeviceId, revision: 5);
        var olderRevision = Envelope(RemoteDeviceId, revision: 4);

        Assert.Equal(SyncImportDecision.Ignored, SyncReconciliation.Decide(LocalDeviceId, sameRevision, true, "currentHash", state, "currentHash"));
        Assert.Equal(SyncImportDecision.Ignored, SyncReconciliation.Decide(LocalDeviceId, olderRevision, true, "currentHash", state, "someOldHash"));
    }

    [Fact]
    public void Decide_NewRevisionFromADifferentRemoteDevice_IsNotShortCircuited_AndFallsBackToContentComparison()
    {
        // A third device's envelope must still be compared on content, even though state only tracks "the last remote device" (16C's 2-device scope; §12).
        var otherRemoteDeviceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 4,
            SyncedRevision = 4,
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(otherRemoteDeviceId, revision: 1) with { Includes = Versions((RemoteDeviceId, 4), (LocalDeviceId, 4)) }; // Phase 43S2: made from what is held here

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "baseHash", state, remoteContentHash: "thirdDeviceHash");

        Assert.Equal(SyncImportDecision.SafeRemoteUpdate, decision);
    }

    // ------------------------------------------------------------------
    // Phase 16D §11-§18: tombstone-aware decisions.
    // ------------------------------------------------------------------

    [Fact]
    public void Decide_RemoteTombstone_NoLocalEntity_NeverTracked_IsRemoteDeletionAlreadyAbsent()
    {
        // Never seen this entity at all — its deletion is moot.
        var envelope = Envelope(RemoteDeviceId, revision: 1, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: false, localContentHash: null, state: null, remoteContentHash: "");

        Assert.Equal(SyncImportDecision.RemoteDeletionAlreadyAbsent, decision);
    }

    [Fact]
    public void Decide_RemoteTombstone_LocalAlreadyDeleted_IsRemoteDeletionAlreadyAbsent()
    {
        // This device already incorporated an earlier deletion (or deleted locally itself) — both sides agree.
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 2,
            SyncedRevision = 2,
            SyncedContentHash = SyncContentHash.TombstoneMarker,
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 1,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 2, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: false, localContentHash: null, state, remoteContentHash: "");

        Assert.Equal(SyncImportDecision.RemoteDeletionAlreadyAbsent, decision);
    }

    [Fact]
    public void Decide_RemoteTombstone_LocalUnchangedSinceLastSync_IsRemoteDeletionSafeApply()
    {
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 4,
            SyncedRevision = 0, // received, not published here (Phase 43S2)
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 5, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "baseHash", state, remoteContentHash: "");

        Assert.Equal(SyncImportDecision.RemoteDeletionSafeApply, decision);
    }

    [Fact]
    public void Decide_RemoteTombstone_LocalDivergedSinceLastSync_IsRemoteDeletionConflict()
    {
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 5,
            SyncedRevision = 4,
            SyncedContentHash = "baseHash",
            LastRemoteDeviceId = RemoteDeviceId,
            LastRemoteRevision = 4,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 5, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "locallyEditedHash", state, remoteContentHash: "");

        Assert.Equal(SyncImportDecision.RemoteDeletionConflict, decision);
    }

    [Fact]
    public void Decide_RemoteTombstone_NoSharedBaselineEver_LocalExists_IsRemoteDeletionConflict()
    {
        // Bootstrap-shaped case: local created this independently, never synced; remote independently deleted it.
        var envelope = Envelope(RemoteDeviceId, revision: 1, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "localHash", state: null, remoteContentHash: "");

        Assert.Equal(SyncImportDecision.RemoteDeletionConflict, decision);
    }

    [Fact]
    public void Decide_LocalConsideredDeleted_RemoteSendsLiveContent_IsLocalDeletionConflict()
    {
        // Resurrection-risk case (§17): this device knows the entity is gone (state exists, no local row),
        // but a non-deletion envelope arrives — never silently resurrect, never silently drop it.
        var state = SyncEntityState.CreateNew(SyncEntityType.AssociateDraft, "2026-09-09", Now) with
        {
            LocalRevision = 2,
            SyncedRevision = 2,
            SyncedContentHash = SyncContentHash.TombstoneMarker,
        };
        var envelope = Envelope(RemoteDeviceId, revision: 1, isDeleted: false);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: false, localContentHash: null, state, remoteContentHash: "someHash");

        Assert.Equal(SyncImportDecision.LocalDeletionConflict, decision);
    }

    [Fact]
    public void Decide_SelfAuthoredTombstone_IsIgnored()
    {
        var envelope = Envelope(LocalDeviceId, revision: 3, isDeleted: true);

        var decision = SyncReconciliation.Decide(LocalDeviceId, envelope, localEntityExists: true, "hash", Sent(3), remoteContentHash: "");

        Assert.Equal(SyncImportDecision.Ignored, decision);
    }
}
