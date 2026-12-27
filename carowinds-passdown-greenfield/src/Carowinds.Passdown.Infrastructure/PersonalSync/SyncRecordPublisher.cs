using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

internal enum SyncPublishOutcome
{
    Published,

    /// <summary>The file in the folder can't be read, comes from a newer version, or hasn't been taken in yet. It was left as it is.</summary>
    HeldBack,

    /// <summary>The file could not be written.</summary>
    WriteFailed,
}

/// <summary>
/// Phase 43S2: the one way a draft, note or Early Ride Time record gets into the sync folder. It looks at the file it is about to replace,
/// so nothing this computer hasn't seen is lost. No lock spans two computers: a file that arrives in the moment between is still replaced,
/// but the new one doesn't say that it includes it, so its author is asked.
/// </summary>
internal static class SyncRecordPublisher
{
    /// <param name="envelope">Complete except for <see cref="SyncEnvelope.Revision"/> and <see cref="SyncEnvelope.Includes"/>.</param>
    /// <param name="contentHash">Of the version that is published.</param>
    /// <param name="reviewed">Set when the user has just decided a conflict: that decision goes out even if a still newer file has arrived.</param>
    public static async Task<(SyncPublishOutcome Outcome, SyncEnvelope Envelope)> PublishAsync(
        string path, SyncEnvelope envelope, string? contentHash, SyncEntityState? state, (Guid DeviceId, int Revision)? reviewed, CancellationToken cancellationToken)
    {
        var current = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
            path, SyncEnvelopeSerializer.Options, file => file.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion, cancellationToken).ConfigureAwait(false);
        if (current.Status is not (SyncFileReadStatus.Success or SyncFileReadStatus.Missing))
        {
            return (SyncPublishOutcome.HeldBack, envelope);
        }

        var replaced = current.Value;
        var alreadySeen = 0;
        if (replaced is not null && !SyncVersions.IsTakenIn(replaced, envelope.DeviceId, state, contentHash) && (replaced.DeviceId, replaced.Revision) != reviewed)
        {
            if (reviewed is null)
            {
                return (SyncPublishOutcome.HeldBack, envelope);
            }

            alreadySeen = Math.Max(replaced.Includes?.GetValueOrDefault(envelope.DeviceId) ?? 0, replaced.DeviceId == envelope.DeviceId ? replaced.Revision : 0);
            replaced = null;
        }

        envelope = SyncVersions.Stamp(envelope, state, replaced, reviewed, alreadySeen);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // Not cancelled halfway: what is written is also recorded.
            await AtomicFileWriter.WriteTextAsync(path, SyncEnvelopeSerializer.Serialize(envelope), CancellationToken.None).ConfigureAwait(false);
            return (SyncPublishOutcome.Published, envelope);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (SyncPublishOutcome.WriteFailed, envelope);
        }
    }
}
