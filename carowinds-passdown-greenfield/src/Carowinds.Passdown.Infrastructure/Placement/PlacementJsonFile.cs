using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D2A: strict reading and one-at-a-time changing of a local Placement JSON file, shared by the placement, rules and
/// roster stores so they can't drift apart. A file that is damaged, cut short, from a newer version or not openable is
/// reported as such and never written; a missing file is the only thing that counts as "nothing saved yet". Only exception
/// types and versions are logged.
/// </summary>
internal sealed class PlacementJsonFile<T>(string path, string description, int currentVersion, Func<T, int?> versionOf, ILogger? logger, TimeProvider? time = null)
    where T : class
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
        AllowDuplicateProperties = false, // a date listed twice would otherwise silently lose one of the two
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PlacementTemporaryFileCleanup _leftovers = new(path, logger, time);

    /// <summary>The file and what reading it found; the content is null unless the status is <see cref="PlacementFileStatus.Valid"/>. Never throws.</summary>
    public async Task<(PlacementFileStatus Status, T? Content)> ReadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _leftovers.Look();
            if (!File.Exists(path) && !IsHidden())
            {
                return (PlacementFileStatus.Missing, null);
            }

            using var turn = await PlacementFileLock.AcquireAsync(path, PlacementFileLock.ReadWait, cancellationToken).ConfigureAwait(false);
            return await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("{File} could not be opened ({ExceptionType}).", description, ex.GetType().Name);
            return (PlacementFileStatus.Inaccessible, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reads, changes and replaces the file while no other save in this or another running copy can come between. Null content
    /// means there is no file; a null result means there is nothing to write.
    /// </summary>
    public Task UpdateAsync(Func<T?, T?> change, CancellationToken cancellationToken) => UpdateAsync(current => Task.FromResult(change(current)), cancellationToken);

    /// <summary>As above, where deciding what to write needs another file, whose lock the caller takes meanwhile (<see cref="HoldAsync"/>).</summary>
    public async Task UpdateAsync(Func<T?, Task<T?>> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var turn = await PlacementFileLock.AcquireAsync(path, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false)
                ?? throw new TimeoutException($"{description} is being changed by another copy of the app, or its folder can't be written.");
            var (status, current) = await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
            if (status is not (PlacementFileStatus.Missing or PlacementFileStatus.Valid))
            {
                logger?.LogError("{File} could not be read ({Status}); not saving over it.", description, status);
                throw new InvalidDataException($"{description} on this computer could not be read, so it was not changed.");
            }

            if (await change(current).ConfigureAwait(false) is { } updated)
            {
                await AtomicFileWriter.WriteTextAsync(path, JsonSerializer.Serialize(updated, Options), cancellationToken).ConfigureAwait(false);
                _leftovers.Remove();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Phase 43D4A: the file as it is, and nobody changes it until the result is disposed. For a save in another file that depends on
    /// this one. Always taken in the order placement, rules, roster.
    /// </summary>
    public async Task<HeldFile> HoldAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? turn = null;
        try
        {
            turn = await PlacementFileLock.AcquireAsync(path, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false)
                ?? throw new TimeoutException($"{description} is being changed by another copy of the app, or its folder can't be written.");
            var (status, content) = await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
            return new HeldFile(status, content, turn, _gate);
        }
        catch
        {
            turn?.Dispose();
            _gate.Release();
            throw;
        }
    }

    internal sealed class HeldFile(PlacementFileStatus status, T? content, FileStream turn, SemaphoreSlim gate) : IDisposable
    {
        private int _isDisposed;

        public PlacementFileStatus Status { get; } = status;

        public T? Content { get; } = content;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            {
                turn.Dispose();
                gate.Release();
            }
        }
    }

    private async Task<(PlacementFileStatus Status, T? Content)> ReadCoreAsync(CancellationToken cancellationToken)
    {
        string json;
        try
        {
            json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (PlacementFileStatus.Missing, null);
        }

        try
        {
            if (JsonSerializer.Deserialize<T>(json, Options) is { } content)
            {
                var version = versionOf(content) ?? 1; // files from before the version was written have none
                if (version > currentVersion)
                {
                    logger?.LogWarning("{File} is from a newer version; not changing it.", description);
                    return (PlacementFileStatus.UnsupportedVersion, null);
                }

                if (version >= 1)
                {
                    return (PlacementFileStatus.Valid, content);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            // A newer file may not fit today's shape at all, and must not be called damaged.
            if (IsNewer(json))
            {
                logger?.LogWarning("{File} is from a newer version; not changing it.", description);
                return (PlacementFileStatus.UnsupportedVersion, null);
            }

            logger?.LogWarning("{File} could not be read ({ExceptionType}).", description, ex.GetType().Name);
        }

        return (PlacementFileStatus.Malformed, null);
    }

    private bool IsNewer(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("Version", out var version)
                && version.ValueKind == JsonValueKind.Number
                && (!version.TryGetInt32(out var number) || number > currentVersion);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary><see cref="File.Exists"/> also says no when permission is missing; asking for the attributes tells the two apart.</summary>
    private bool IsHidden()
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
