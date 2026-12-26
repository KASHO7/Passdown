using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>The user switched Personal Sync off or chose another folder since the running pass read the settings.</summary>
internal sealed class SyncSettingsChangedException : Exception;

/// <summary>
/// Whoever moves a record to or from the sync folder takes a turn for each one, and gets it only while the stored settings still name that
/// folder and sync is on. A change of the settings is stored at once and then waits for the turn that is running, so that nothing starts for
/// the earlier folder afterwards. One instance serves the whole app; the settings are read from the file each time, so a change made in
/// another window counts too. A turn is always taken before a database transaction, never inside one.
/// </summary>
public sealed class SyncTransferGate(ISyncConfigurationStore configurationStore)
{
    /// <summary>A file operation the system doesn't return from must not keep the user from switching sync off.</summary>
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>Shorter only in tests that make a choice inside a turn, where the wait can't end by itself.</summary>
    internal TimeSpan Limit { get; init; } = WaitLimit;

    /// <param name="root">The folder this transfer is for.</param>
    internal async Task<IDisposable> EnterAsync(string root, CancellationToken cancellationToken) =>
        (await EnterAsync(root, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false))!;

    /// <summary>For reading the settings, which must not hang on a transfer that hangs: null if none was free within <see cref="Limit"/>.</summary>
    internal Task<IDisposable?> TryEnterAsync(string root, CancellationToken cancellationToken) => EnterAsync(root, Limit, cancellationToken);

    private async Task<IDisposable?> EnterAsync(string root, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (!await _turn.WaitAsync(limit, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            var chosen = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!chosen.PersonalSyncEnabled || !string.Equals(chosen.SyncRootPath, root, StringComparison.Ordinal))
            {
                throw new SyncSettingsChangedException();
            }

            return new Turn(_turn);
        }
        catch
        {
            _turn.Release();
            throw;
        }
    }

    /// <summary>Returns once the transfer that was running has ended, at the latest after <see cref="Limit"/>; false if it is still running then.</summary>
    internal async Task<bool> WaitForRunningTransferAsync(CancellationToken cancellationToken)
    {
        if (await _turn.WaitAsync(Limit, cancellationToken).ConfigureAwait(false))
        {
            _turn.Release();
            return true;
        }

        return false;
    }

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        private SemaphoreSlim? _turn = turn;

        public void Dispose() => Interlocked.Exchange(ref _turn, null)?.Release();
    }
}
