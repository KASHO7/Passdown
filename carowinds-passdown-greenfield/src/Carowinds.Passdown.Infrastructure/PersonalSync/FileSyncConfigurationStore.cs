using System.Diagnostics;
using System.Text.Json;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// <see cref="ISyncConfigurationStore"/> backed by one small local JSON file (Phase 16B §2, §18) —
/// deliberately not a SQLite table, matching CLAUDE.md's "prefer no SQLite schema change" and the
/// same flat-file-under-<see cref="AppPaths.LocalApplicationDataDirectory"/> convention as
/// <see cref="FileDeviceIdProvider"/>. A missing or unreadable file is treated as
/// <see cref="SyncConfiguration.Disabled"/>, never a thrown exception — a corrupt local settings
/// file must never block normal app startup or normal (non-sync) app functionality.
/// </summary>
public sealed class FileSyncConfigurationStore(string configFilePath) : ISyncConfigurationStore
{
    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "sync-config.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
    };

    public string ConfigFilePath { get; } = configFilePath;

    /// <summary>One reader or writer at a time in this process; other processes are kept out by the lock file while something is changed.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>How long another process may be busy with the file before a change is given up (and reported) instead of guessed.</summary>
    private static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(3);

    public async Task<SyncConfiguration> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SyncConfiguration.Disabled;
        }
        finally
        {
            _turn.Release();
        }
    }

    public Task SaveAsync(SyncConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return UpdateAsync(_ => configuration, cancellationToken);
    }

    public Task KeepDamagedManifestAsync(string manifestPath, CancellationToken cancellationToken = default)
    {
        var copy = Path.Combine(Path.GetDirectoryName(ConfigFilePath) ?? string.Empty, $"damaged-sync-manifest-{Guid.NewGuid():N}.json");
        File.Copy(manifestPath, copy, overwrite: false);
        return Task.CompletedTask;
    }

    public async Task<SyncConfiguration> UpdateAsync(Func<SyncConfiguration, SyncConfiguration> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Path.GetDirectoryName(ConfigFilePath) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            await using var otherProcesses = await WhenFreeAsync(
                () => Task.FromResult(new FileStream(ConfigFilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)), cancellationToken).ConfigureAwait(false);
            // A file that can't be read right now fails the change: going on from the defaults would drop the user's folder.
            var updated = change(await ReadAsync(cancellationToken).ConfigureAwait(false));
            var json = JsonSerializer.Serialize(updated, Options);
            await WhenFreeAsync(
                async () =>
                {
                    await AtomicFileWriter.WriteTextAsync(ConfigFilePath, json, cancellationToken).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<SyncConfiguration> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(ConfigFilePath))
        {
            return SyncConfiguration.Disabled;
        }

        var json = await WhenFreeAsync(() => File.ReadAllTextAsync(ConfigFilePath, cancellationToken), cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<SyncConfiguration>(json, Options) ?? SyncConfiguration.Disabled;
        }
        catch (JsonException)
        {
            return SyncConfiguration.Disabled;
        }
    }

    /// <summary>Another window may hold the file for a moment (Windows refuses to replace a file that is being read).</summary>
    private static async Task<T> WhenFreeAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Stopwatch.GetElapsedTime(started) < BusyLimit)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
