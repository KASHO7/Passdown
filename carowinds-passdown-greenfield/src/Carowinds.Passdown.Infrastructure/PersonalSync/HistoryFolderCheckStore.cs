using System.Text.Json;
using System.Text.Json.Serialization;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// The local file with what the checks of the sync folder remember. It holds the folder's path, file names, sizes, times and checksums, no texts
/// and no PDFs; it is never synced, and losing it only means that everything is checked again.
/// </summary>
public sealed class HistoryFolderCheckStore(string filePath)
{
    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "history-folder-check.json");

    /// <summary>
    /// Held by the instance of the app that checks, from reading this file until it is written. The system lets go of it when a process ends,
    /// however it ends. Not the lock of the sync: a sync never waits for a check of another window.
    /// </summary>
    /// <param name="isBusy">Another one holds it. False with null: no lock can be made here, and then nothing could be saved here either.</param>
    public IDisposable? TryLock(out bool isBusy)
    {
        var held = PersonalSyncProcessLock.TryAcquire(filePath + ".lock");
        isBusy = held is null && File.Exists(filePath + ".lock");
        return held;
    }

    /// <summary>More than sixty thousand files; one that is larger wasn't written by this.</summary>
    internal const long MaxFileBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>A file of a newer app is left alone, and so is one that can't be read at the moment.</summary>
    private bool _mayWrite = true;

    /// <summary>Null when there is nothing usable; <paramref name="problem"/> says whether something was there.</summary>
    public HistoryFolderMemory? Load(out HistoryFolderMemoryProblem problem)
    {
        problem = HistoryFolderMemoryProblem.None;
        _mayWrite = true;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            problem = HistoryFolderMemoryProblem.NotReadable; // unless it turns out to be usable
            if (stream.Length > MaxFileBytes)
            {
                return null;
            }

            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty(nameof(HistoryFolderMemory.Version), out var version) || !version.TryGetInt32(out var number))
            {
                return null;
            }

            if (number > HistoryFolderMemory.CurrentVersion)
            {
                _mayWrite = false;
                return null;
            }

            var read = document.Deserialize<HistoryFolderMemory>(Options)!;
            if (read.FolderPath is null || read.Report is { Findings: null } or { UnknownNames: null })
            {
                return null;
            }

            var memory = new HistoryFolderMemory
            {
                FolderPath = read.FolderPath,
                SyncSpaceId = read.SyncSpaceId,
                SetUpAnewAtUtc = read.SetUpAnewAtUtc,
                CheckNumber = read.CheckNumber,
                CheckedUptimeMs = read.CheckedUptimeMs,
                Report = read.Report,
                Files = new Dictionary<string, HistoryFileMemory>(read.Files.Where(IsWhole), StringComparer.OrdinalIgnoreCase),
                NotFoundAtFirst = new HashSet<string>(read.NotFoundAtFirst, StringComparer.OrdinalIgnoreCase),
                Suspicions = new Dictionary<string, HistoryFolderSuspicion>(read.Suspicions.Where(seen => IsWhole(seen.Value)), StringComparer.OrdinalIgnoreCase),
            };
            problem = HistoryFolderMemoryProblem.None;
            return memory;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = HistoryFolderMemoryProblem.NotReadable;
            _mayWrite = false;
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NotSupportedException or NullReferenceException)
        {
            problem = HistoryFolderMemoryProblem.NotReadable;
            return null;
        }
    }

    /// <summary>A record file that was read has what it declared; without that it is read again.</summary>
    private static bool IsWhole(KeyValuePair<string, HistoryFileMemory> file) =>
        file.Value is not null && (file.Value.Sha256 is null || !HistoryFolderRules.IsRecord(file.Key) || file.Value.Record is { State: not HistoryRecordFileState.Usable } or { Identity: not null });

    private static bool IsWhole(HistoryFolderSuspicion? seen) => seen is { Finding: not null, File: not null, Key: not null } && (seen.Before is null || IsWhole(seen.Before));

    /// <summary>False if it couldn't be stored. The file is then what it was before.</summary>
    public async Task<bool> SaveAsync(HistoryFolderMemory memory)
    {
        if (!_mayWrite)
        {
            return false;
        }

        try
        {
            if (Path.GetDirectoryName(filePath) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            await AtomicFileWriter.WriteTextAsync(filePath, JsonSerializer.Serialize(memory, Options)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
