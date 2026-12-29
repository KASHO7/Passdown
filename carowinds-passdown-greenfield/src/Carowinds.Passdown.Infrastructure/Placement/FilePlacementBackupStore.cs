using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D3 (approved Phase 43C design §8.3, decision D8): complete local copies made before a first synchronization, before another
/// folder and before a restore. One folder per backup under <c>placement-backups</c> in local app data; never in a synchronized folder.
/// <para>The three Placement files are copied while this store holds all their writer locks, so they belong together. Also copied:
/// this computer's synchronization records and entries that aren't saved yet. <c>backup.json</c>, written last, lists every file with its
/// hash: without it, or with any difference, a backup is damaged and is never restored or counted as usable.</para>
/// <para>Kept (Phase 43D3A, owner decision 4): the five newest usable ones, the newest damaged one, and any that an unfinished
/// synchronization or restore still needs. Beside them (Phase 43D4A) the newest copy of a guarded recovery, which is no backup. Only folders this store made, with only its own files in them, are ever removed.</para>
/// The caller holds the pass lock. Names are never logged.
/// </summary>
internal sealed partial class FilePlacementBackupStore(
    string directory, FilePlacementStore placement, FilePlacementRulesStore rules, FileAdmissionsRosterStore roster, string stateDirectory, string recoveryDirectory, TimeProvider time, ILogger? logger = null)
{
    public const int CurrentVersion = 1;
    public const int Kept = 5;
    public const int DamagedKept = 1;

    /// <summary>Phase 43D4A: of the finished restores' copies. While a restore is unfinished, the caller says that all are needed.</summary>
    public const int PreservedKept = 1;
    private const string ManifestName = "backup.json";
    private const string StateFolder = "state";

    /// <summary>For tests: called with each file about to be written.</summary>
    internal Action<string>? Writing { get; set; }

    /// <summary>The three local files, in the order their locks are taken.</summary>
    private string[] LocalFiles => [placement.FilePath, rules.FilePath, roster.FilePath];

    /// <summary>
    /// Phase 43D4A: a copy of everything as it is now, damaged or not, in the format of a backup but never usable as one. The same content is
    /// copied only once. Null when it could not be made, or not read back unchanged.
    /// </summary>
    public Task<string?> PreserveAsync(CancellationToken cancellationToken) => CreateAsync(PlacementBackupReason.Preserved, allowUnreadable: true, cancellationToken);

    /// <summary>The id of a new, complete and checked backup; null when it could not be made.</summary>
    /// <param name="allowUnreadable">Before a restore a damaged local file is kept too. Such a backup can't itself be restored.</param>
    public async Task<string?> CreateAsync(PlacementBackupReason reason, bool allowUnreadable, CancellationToken cancellationToken)
    {
        string? folder = null;
        try
        {
            RemoveIncomplete();
            var isPreserving = reason == PlacementBackupReason.Preserved;
            var captured = await CaptureAsync(isPreserving, cancellationToken).ConfigureAwait(false);
            if (captured is null)
            {
                return null;
            }

            if (isPreserving && Preserved().FirstOrDefault(p => IsIntact(p.Folder, p.Manifest) && p.Manifest.Files.ToHashSet().SetEquals(captured.Select(c => new Entry(c.Name, HashOf(c.Content))))) is { Manifest: not null } same)
            {
                return same.Manifest.Id;
            }

            var now = time.GetUtcNow();
            var number = Folders().Select(f => ReadManifest(f)?.Number ?? 0).DefaultIfEmpty().Max() + 1;
            // The number is in the name too: it orders backups of one second even when a description can't be read any more.
            var id = $"{now.UtcDateTime:yyyyMMdd-HHmmss}-{number & 0xFFFF:x4}{Guid.NewGuid():N}"[..24];
            folder = Path.Combine(directory, id);
            foreach (var (name, content) in captured)
            {
                Writing?.Invoke(name);
                await AtomicFileWriter.WriteBytesAsync(PathIn(folder, name), content, cancellationToken).ConfigureAwait(false);
            }

            var (isReadable, dates, people, locations) = await CheckContentsAsync(folder, cancellationToken).ConfigureAwait(false);
            if (!isReadable && !allowUnreadable)
            {
                Remove(folder);
                return null;
            }

            var manifest = new Manifest(CurrentVersion, id, number, now, reason.ToString(), isReadable && !isPreserving, dates, people, locations, [.. captured.Select(c => new Entry(c.Name, HashOf(c.Content)))]);
            Writing?.Invoke(ManifestName);
            await AtomicFileWriter.WriteTextAsync(Path.Combine(folder, ManifestName), JsonSerializer.Serialize(manifest, PlacementJsonFile<Manifest>.Options), cancellationToken).ConfigureAwait(false);
            if (IsIntact(folder, ReadManifest(folder)) && (!isPreserving || ReadManifest(folder)!.Files.Count == captured.Count))
            {
                logger?.LogInformation("Placement backup made: {Files} files, {Dates} dates.", captured.Count, dates);
                return id;
            }

            Remove(folder);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("A placement backup could not be made ({ExceptionType}).", ex.GetType().Name);
            if (folder is not null)
            {
                Remove(folder);
            }

            return null;
        }
    }

    /// <summary>
    /// Newest first, damaged ones included; one without a description was cut off while it was made and never was a backup. The order is that of the numbers, not of the clock; only a backup whose description can't be
    /// read is placed by the time in its folder's name, after the numbered ones before it.
    /// </summary>
    public IReadOnlyList<PlacementSyncBackup> List(IReadOnlyCollection<string>? needed = null)
    {
        var found = Folders().Where(f => File.Exists(Path.Combine(f, ManifestName))).Select(f => (Id: Path.GetFileName(f), Folder: f, Manifest: ReadManifest(f))).OrderBy(b => b.Id, StringComparer.Ordinal).ToArray();
        return [.. found
            .Select(b => b.Manifest is { } manifest
                ? new PlacementSyncBackup(
                    b.Id, manifest.Number, manifest.Created, Enum.TryParse<PlacementBackupReason>(manifest.Reason, out var reason) ? reason : PlacementBackupReason.Unknown,
                    manifest.Dates, manifest.People, manifest.Locations, manifest.IsReadable && IsIntact(b.Folder, manifest), needed?.Contains(b.Id) == true)
                : new PlacementSyncBackup(
                    b.Id, found.Where(o => string.CompareOrdinal(o.Id, b.Id) < 0).Select(o => o.Manifest?.Number ?? 0).DefaultIfEmpty().Max(),
                    DateTimeOffset.TryParseExact(b.Id[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var made) ? made : default,
                    PlacementBackupReason.Unknown, 0, 0, 0, false, needed?.Contains(b.Id) == true))
            .OrderByDescending(b => b.Number).ThenByDescending(b => b.Id, StringComparer.Ordinal)];
    }

    /// <summary>The backup's three files (null content: there was no such file) and its synchronization state, or null when it can't be used.</summary>
    public async Task<PlacementBackupContent?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        if (Folders().FirstOrDefault(f => Path.GetFileName(f) == id) is not { } folder || ReadManifest(folder) is not { IsReadable: true } manifest || !IsIntact(folder, manifest))
        {
            return null;
        }

        try
        {
            if (!(await CheckContentsAsync(folder, cancellationToken).ConfigureAwait(false)).IsReadable)
            {
                return null;
            }

            var files = new List<(string Path, byte[]? Content)>();
            foreach (var path in LocalFiles)
            {
                var entry = manifest.Files.FirstOrDefault(f => f.Name == Path.GetFileName(path));
                files.Add((path, entry is null ? null : await File.ReadAllBytesAsync(PathIn(folder, entry.Name), cancellationToken).ConfigureAwait(false)));
            }

            var state = PathIn(folder, $"{StateFolder}/computer.json");
            return new PlacementBackupContent(files, File.Exists(state) ? PlacementSyncStateFormat.Read(await File.ReadAllTextAsync(state, cancellationToken).ConfigureAwait(false)).State : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("A placement backup could not be read ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Each local file's hash as it was when this backup was made; null where there was no file.</summary>
    public IReadOnlyDictionary<string, string?>? HashesOf(string id) =>
        Folders().FirstOrDefault(f => Path.GetFileName(f) == id) is { } folder && ReadManifest(folder) is { } manifest
            ? LocalFiles.ToDictionary(f => f, f => manifest.Files.FirstOrDefault(e => e.Name == Path.GetFileName(f))?.Sha256)
            : null;

    /// <summary>Takes all three writer locks, always in this order; a save takes only one, so neither waits for the other for good. Null when one could not be had.</summary>
    public async Task<IDisposable?> LockLocalFilesAsync(CancellationToken cancellationToken)
    {
        var held = new HeldLocks();
        foreach (var path in LocalFiles)
        {
            if (await PlacementFileLock.AcquireAsync(path, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false) is not { } turn)
            {
                held.Dispose();
                return null;
            }

            held.Add(turn);
        }

        return held;
    }

    /// <summary>
    /// Keeps the five newest usable backups, the newest damaged one and any in <paramref name="needed"/>. Called only after a newer backup
    /// was checked, or nothing is taken away from the usable ones. One that can't be removed stays and is tried again next time.
    /// </summary>
    public void RemoveOld(IReadOnlyCollection<string> needed)
    {
        var all = List(needed);
        var damaged = all.Where(b => !b.IsUsable && b.Reason != PlacementBackupReason.Preserved).Skip(DamagedKept).Where(b => IsSurelyDamaged(Path.Combine(directory, b.Id)));
        var preserved = all.Where(b => b.Reason == PlacementBackupReason.Preserved).Skip(PreservedKept);
        foreach (var old in all.Where(b => b.IsUsable).Skip(Kept).Concat(damaged).Concat(preserved).Where(b => !b.IsNeeded))
        {
            Remove(Path.Combine(directory, old.Id));
        }
    }

    public void Remove(string folderOrId)
    {
        var folder = Path.IsPathRooted(folderOrId) ? folderOrId : Path.Combine(directory, folderOrId);
        try
        {
            if (Directory.Exists(folder) && HasOnlyOurs(folder))
            {
                File.Delete(Path.Combine(folder, ManifestName)); // first: what is left of a cut-off removal is then an incomplete backup
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("An old placement backup could not be removed ({ExceptionType}); it is tried again after the next backup.", ex.GetType().Name);
        }
    }

    internal static string HashOf(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public IReadOnlyList<string> PreservedIds() => [.. Preserved().Select(p => p.Manifest.Id)];

    /// <summary>There is no backup, or every one is surely damaged. False also when one could only not be read now.</summary>
    public bool HasNoUsable() => List().Where(b => b.Reason != PlacementBackupReason.Preserved).All(b => !b.IsUsable && IsSurelyDamaged(Path.Combine(directory, b.Id)));

    /// <summary>
    /// Phase 43D4A: a backup whose three files were, when it was made, byte for byte those of this copy. All three were read while no one could
    /// write them, so they were one state then, and the same three files are one now. Its own copies may be damaged; its description says it.
    /// </summary>
    public string? SameStateAs(string preserved) => HashesOf(preserved) is not { } files ? null
        : List().Where(b => b.Reason != PlacementBackupReason.Preserved).Select(b => b.Id).FirstOrDefault(id => HashesOf(id) is { } then && LocalFiles.All(f => then[f] == files[f]));

    /// <summary>Whether a copy is still exactly as it was made.</summary>
    public bool IsPreserved(string id) => Preserved().Any(p => p.Manifest.Id == id && IsIntact(p.Folder, p.Manifest));

    /// <summary>What the files of a copy are, read as strictly as the app reads its own.</summary>
    public async Task<PlacementCurrentData> ExamineAsync(string preserved, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(directory, preserved);
        var (placementRead, rulesRead, rosterRead) = await ReadContentsAsync(folder, cancellationToken).ConfigureAwait(false);
        var known = placementRead.Locations.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        var named = placementRead.Days.Values.SelectMany(d => d.Assignments).Select(a => a.LocationId)
            .Concat(rulesRead.Rules.Locations.Select(l => l.LocationId)).Concat(rulesRead.Rules.Exceptions.Select(e => e.LocationId));
        var unreadable = 0;
        using (var entries = new FilePlacementRecoveryStore(folder))
        {
            foreach (var file in Directory.GetFiles(folder, FilePlacementRecoveryStore.FilePattern))
            {
                unreadable += await entries.ReadAsync(file, cancellationToken).ConfigureAwait(false) is null ? 1 : 0;
            }
        }

        return new PlacementCurrentData(
            PlacementCurrentDataStatus.NotConsistent, preserved, placementRead.Days.Count(d => !d.Value.IsEmpty), rosterRead.Roster.Members.Count, placementRead.Locations.Count,
            named.Where(id => !known.Contains(id)).Distinct(StringComparer.Ordinal).Count(), unreadable)
        {
            Files = [(PlacementDataFile.Placement, placementRead.Status), (PlacementDataFile.Rules, rulesRead.Status), (PlacementDataFile.Roster, rosterRead.Status)],
        };
    }

    /// <summary>
    /// Whether the synchronization state in a copy is one this version knows, none, or damaged. The engine puts a damaged one aside and
    /// starts with a new reference, as always; one from a newer version is never replaced. Only reads the copy.
    /// </summary>
    public bool HasKnownState(string preserved)
    {
        var path = PathIn(Path.Combine(directory, preserved), StateFolder + "/computer.json");
        return !File.Exists(path) || PlacementSyncStateFormat.Read(File.ReadAllText(path)).Status is PlacementFileStatus.Valid or PlacementFileStatus.Malformed;
    }

    /// <summary>The synchronization state in a backup, if just that file is unchanged.</summary>
    public PlacementSyncState? StateIn(string id)
    {
        var folder = Path.Combine(directory, id);
        try
        {
            return ReadManifest(folder)?.Files.FirstOrDefault(f => f.Name == StateFolder + "/computer.json") is { } entry && File.ReadAllBytes(PathIn(folder, entry.Name)) is var bytes && HashOf(bytes) == entry.Sha256
                ? PlacementSyncStateFormat.Read(System.Text.Encoding.UTF8.GetString(bytes)).State : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private IEnumerable<(string Folder, Manifest Manifest)> Preserved() => Folders().OrderDescending(StringComparer.Ordinal)
        .Select(f => (Folder: f, Manifest: ReadManifest(f)!)).Where(f => f.Manifest?.Reason == nameof(PlacementBackupReason.Preserved));

    private async Task<List<(string Name, byte[] Content)>?> CaptureAsync(bool isEverything, CancellationToken cancellationToken)
    {
        using var turns = await LockLocalFilesAsync(cancellationToken).ConfigureAwait(false);
        if (turns is null)
        {
            return null;
        }

        var found = new List<(string, byte[])>();
        foreach (var path in LocalFiles)
        {
            await AddAsync(Path.GetFileName(path), path).ConfigureAwait(false);
        }

        foreach (var path in Directory.Exists(recoveryDirectory) ? Directory.GetFiles(recoveryDirectory, FilePlacementRecoveryStore.FilePattern).Order(StringComparer.Ordinal) : Enumerable.Empty<string>())
        {
            await AddAsync(Path.GetFileName(path), path).ConfigureAwait(false);
        }

        if (isEverything)
        {
            // Whatever is there, readable or not: the state, the note of the unfinished restore and every set of records.
            foreach (var path in Directory.Exists(stateDirectory) ? new[] { stateDirectory }.Concat(Directory.GetDirectories(stateDirectory)).SelectMany(d => Directory.GetFiles(d, "*.json")).Order(StringComparer.Ordinal) : Enumerable.Empty<string>())
            {
                var name = $"{StateFolder}/{Path.GetRelativePath(stateDirectory, path).Replace('\\', '/')}";
                if (IsPlainName(name))
                {
                    await AddAsync(name, path).ConfigureAwait(false);
                }
            }

            return found;
        }

        await AddAsync(StateFolder + "/computer.json", Path.Combine(stateDirectory, "computer.json")).ConfigureAwait(false);
        if (found.Count > 0 && found[^1] is (StateFolder + "/computer.json", var text) && PlacementSyncStateFormat.Read(System.Text.Encoding.UTF8.GetString(text)).State is { } state)
        {
            foreach (var part in state.Parts)
            {
                await AddAsync($"{StateFolder}/{state.Computer}/{part}.json", Path.Combine(stateDirectory, state.Computer, part + ".json")).ConfigureAwait(false);
            }
        }

        return found;

        async Task AddAsync(string name, string path)
        {
            try
            {
                found.Add((name, await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Nothing saved yet, or an entry that was saved just now.
            }
        }
    }

    /// <summary>Reads the copies as strictly as the app reads the originals.</summary>
    private async Task<(bool IsReadable, int Dates, int People, int Locations)> CheckContentsAsync(string folder, CancellationToken cancellationToken)
    {
        var (placementRead, rulesRead, rosterRead) = await ReadContentsAsync(folder, cancellationToken).ConfigureAwait(false);
        return (
            new[] { placementRead.Status, rulesRead.Status, rosterRead.Status }.All(s => s is PlacementFileStatus.Valid or PlacementFileStatus.Missing),
            placementRead.Days.Count(d => !d.Value.IsEmpty), rosterRead.Roster.Members.Count, placementRead.Locations.Count);
    }

    private async Task<((PlacementFileStatus Status, IReadOnlyList<PlacementLocation> Locations, IReadOnlyDictionary<DateOnly, PlacementDay> Days) Placement, PlacementRulesLoadResult Rules, AdmissionsRosterLoadResult Roster)> ReadContentsAsync(string folder, CancellationToken cancellationToken)
    {
        var placementRead = await new FilePlacementStore(PathIn(folder, Path.GetFileName(placement.FilePath))).LoadAllAsync(cancellationToken).ConfigureAwait(false);
        var rulesRead = await new FilePlacementRulesStore(PathIn(folder, Path.GetFileName(rules.FilePath))).LoadAsync(cancellationToken).ConfigureAwait(false);
        var rosterRead = await new FileAdmissionsRosterStore(PathIn(folder, Path.GetFileName(roster.FilePath))).LoadAsync(cancellationToken).ConfigureAwait(false);
        if (Directory.Exists(Path.Combine(folder, "locks")))
        {
            Directory.Delete(Path.Combine(folder, "locks"), recursive: true);
        }

        return (placementRead, rulesRead, rosterRead);
    }

    private bool IsIntact(string folder, Manifest? manifest)
    {
        try
        {
            return manifest is not null && manifest.Files.All(f => HashOf(File.ReadAllBytes(PathIn(folder, f.Name))) == f.Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>False when something could only not be read right now: that may still be a good backup.</summary>
    private bool IsSurelyDamaged(string folder)
    {
        try
        {
            _ = File.ReadAllBytes(Path.Combine(folder, ManifestName));
            return ReadManifest(folder) is not { IsReadable: true } manifest
                || manifest.Files.Any(f => !File.Exists(PathIn(folder, f.Name)) || HashOf(File.ReadAllBytes(PathIn(folder, f.Name))) != f.Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Manifest? ReadManifest(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(folder, ManifestName)), PlacementJsonFile<Manifest>.Options) is { Version: CurrentVersion, Files: { } files, Reason: not null } manifest
                && manifest.Id == Path.GetFileName(folder) && files.All(f => f is { Name: not null, Sha256: not null } && IsPlainName(f.Name)) ? manifest : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A name in a backup never leads outside its folder.</summary>
    private static bool IsPlainName(string name) => name.Split('/').All(p => p.Length > 0 && p is not ("." or "..") && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_'));

    private static string PathIn(string folder, string name) => Path.Combine([folder, .. name.Split('/')]);

    /// <summary>Nothing anyone else put there: the three files, unsaved entries, the state, the description and what a cut-off write leaves.</summary>
    private bool HasOnlyOurs(string folder)
    {
        var plain = LocalFiles.Select(f => Path.GetFileName(f)!).Append(ManifestName).ToArray();
        return Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).All(n => plain.Any(p => n == p || n.StartsWith(p + AtomicFileWriter.TempMarker, StringComparison.Ordinal)) || n.StartsWith(RecoveryPrefix, StringComparison.Ordinal))
            && Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)!).All(n => n is StateFolder or "locks");
    }

    private static string RecoveryPrefix { get; } = FilePlacementRecoveryStore.FilePattern[..FilePlacementRecoveryStore.FilePattern.IndexOf('*', StringComparison.Ordinal)];

    [GeneratedRegex("^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private string[] Folders()
    {
        try
        {
            return Directory.Exists(directory) ? [.. Directory.GetDirectories(directory).Where(d => IdPattern().IsMatch(Path.GetFileName(d)) && new DirectoryInfo(d).LinkTarget is null)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>What a cut-off backup or removal left: folders without <c>backup.json</c>. Only made here, while the pass lock is held.</summary>
    private void RemoveIncomplete()
    {
        foreach (var folder in Folders().Where(f => !File.Exists(Path.Combine(f, ManifestName))))
        {
            Remove(folder);
        }
    }

    private sealed class HeldLocks : IDisposable
    {
        private readonly List<FileStream> _turns = [];

        public void Add(FileStream turn) => _turns.Add(turn);

        public void Dispose() => _turns.ForEach(t => t.Dispose());
    }

    private sealed record Manifest(int Version, string Id, long Number, DateTimeOffset Created, string Reason, bool IsReadable, int Dates, int People, int Locations, IReadOnlyList<Entry> Files);

    private sealed record Entry(string Name, string Sha256);
}

internal sealed record PlacementBackupContent(IReadOnlyList<(string Path, byte[]? Content)> Files, PlacementSyncState? State);
