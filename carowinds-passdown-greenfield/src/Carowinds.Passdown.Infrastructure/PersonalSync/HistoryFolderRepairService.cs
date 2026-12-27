using System.Security.Cryptography;
using System.Text;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// The only thing in the app that replaces a finalized file that doesn't match (docs/finalized-history-preservation.md, Stage 3B). An ordinary sync
/// never does. Page and repair judge a record with the same code; a repair whose judgement differs from the confirmed one does nothing.
/// </summary>
public sealed class HistoryFolderRepairService(
    ISyncConfigurationStore configurationStore,
    SyncTransferGate gate,
    IDeviceIdProvider deviceIdProvider,
    IFinalizedPassdownRepository records,
    IFinalizedPassdownVersionRepository versions,
    ISyncEntityStateRepository states,
    IClock clock,
    HistoryFolderCheckStore store,
    KeptHistoryFiles keptFiles,
    ILogger<HistoryFolderRepairService>? logger = null,
    IHistoryFolderReader? folderReader = null) : IHistoryFolderRepairService
{
    /// <summary>For one file. The user waits for it, so it may take longer than in a check.</summary>
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(30);

    private readonly IHistoryFolderReader _reader = folderReader ?? new HistoryFolderReader();

    /// <summary>Tests only: called before each step that changes something, to interrupt it or to change the folder.</summary>
    internal Action<string>? Before { get; init; }

    public Task<KeptHistoryFilesInfo> GetKeptFilesAsync(CancellationToken cancellationToken = default) => Task.Run(keptFiles.GetInfo, cancellationToken);

    public Task<HistoryRepairPlan> PreviewAsync(DateOnly? date, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        string? root = null;
        var space = Guid.Empty;
        try
        {
            using var oneOnThisComputer = store.TryLock(out var isBusy);
            var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            (root, space) = (configuration.SyncRootPath, configuration.LastKnownSyncSpaceId ?? Guid.Empty);
            if (isBusy || !configuration.PersonalSyncEnabled || string.IsNullOrWhiteSpace(root) || space == Guid.Empty)
            {
                return Nothing(isBusy ? HistoryRepairReason.Busy : HistoryRepairReason.FolderNotUsable);
            }

            if (LoadCheck(root, space) is not { } check)
            {
                return Nothing(HistoryRepairReason.NotChecked);
            }

            var known = await ReadKnownAsync(cancellationToken).ConfigureAwait(false);
            var items = new List<HistoryRepairItem>();
            var free = keptFiles.LimitBytes - keptFiles.GetInfo().Bytes;
            var toKeep = new HashSet<string>();
            foreach (var name in Names(check.Report!).Where(name => date is null || DateOf(name) == date))
            {
                using var turn = await gate.EnterAsync(root, cancellationToken).ConfigureAwait(false);
                if (List(root, space) is not { } listing)
                {
                    return Nothing(HistoryRepairReason.FolderNotUsable);
                }

                var judged = await JudgeAsync(name, root, listing, check, known, cancellationToken).ConfigureAwait(false);
                var needed = new List<HistoryRepairFile>();
                foreach (var file in judged.ToKeep.Where(file => !toKeep.Contains(file.Sha256!) && !Has(file.Sha256!)))
                {
                    if (!await IsSafeWithItsOwnerAsync(file, judged.Present[file.Name], known, isPreview: true, cancellationToken).ConfigureAwait(false))
                    {
                        needed.Add(file);
                    }
                }

                if (needed.Sum(file => file.Size) > free)
                {
                    items.Add(judged.Item with { Files = [], Reason = HistoryRepairReason.NoRoom });
                    continue;
                }

                free -= needed.Sum(file => file.Size);
                toKeep.UnionWith(needed.Select(file => file.Sha256!));
                items.Add(judged.Item);
            }

            return new HistoryRepairPlan(root, space, items);
        }
        catch (SyncSettingsChangedException)
        {
            return Nothing(HistoryRepairReason.FolderNotUsable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning("What can be sent again could not be found out: {Reason}", ex.GetType().Name);
            return Nothing(HistoryRepairReason.Unreadable);
        }

        HistoryRepairPlan Nothing(HistoryRepairReason reason) => new(root, space, [], reason);
    }, cancellationToken);

    public Task<IReadOnlyList<HistoryRepairResult>> RepairAsync(HistoryRepairPlan confirmed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        return Task.Run<IReadOnlyList<HistoryRepairResult>>(async () =>
        {
            var items = confirmed.Items.Where(item => item.IsPossible).ToList();
            var results = new List<HistoryRepairResult>();
            using var oneOnThisComputer = store.TryLock(out var isBusy);
            foreach (var item in items)
            {
                var progress = new Progress();
                HistoryRepairReason? reason;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    reason = isBusy ? HistoryRepairReason.Busy : await RepairOneAsync(confirmed, item, progress, cancellationToken).ConfigureAwait(false);
                }
                catch (SyncSettingsChangedException)
                {
                    reason = HistoryRepairReason.FolderNotUsable;
                }
                catch (Exception ex) // whatever it is, the other records and the report of this one go on
                {
                    logger?.LogWarning("A finalized record could not be sent again: {Reason}", ex.GetType().Name);
                    reason = progress.HasBegunToWrite ? HistoryRepairReason.CouldNotWrite : progress.IsKeeping ? HistoryRepairReason.CouldNotKeep : HistoryRepairReason.Unreadable;
                }

                results.Add(new HistoryRepairResult(
                    item, reason is null ? HistoryRepairOutcome.Repaired : progress.HasBegunToWrite ? HistoryRepairOutcome.Failed : HistoryRepairOutcome.Refused, reason, progress.Written, progress.KeptCount));
            }

            logger?.LogInformation(
                "Sent {Repaired} finalized records again; {Refused} refused, {Failed} failed.", results.Count(result => result.Outcome == HistoryRepairOutcome.Repaired),
                results.Count(result => result.Outcome == HistoryRepairOutcome.Refused), results.Count(result => result.Outcome == HistoryRepairOutcome.Failed));
            return results;
        }, CancellationToken.None);
    }

    /// <summary>Null when every file was written and found right. Nothing is written before everything that must be kept is safe.</summary>
    private async Task<HistoryRepairReason?> RepairOneAsync(HistoryRepairPlan confirmed, HistoryRepairItem item, Progress progress, CancellationToken cancellationToken)
    {
        var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (confirmed.Folder is not { } root || configuration.LastKnownSyncSpaceId != confirmed.SyncSpaceId || LoadCheck(root, confirmed.SyncSpaceId) is not { } check)
        {
            return HistoryRepairReason.FolderNotUsable;
        }

        var known = await ReadKnownAsync(cancellationToken).ConfigureAwait(false);
        using var turn = await gate.EnterAsync(root, cancellationToken).ConfigureAwait(false);
        if (List(root, confirmed.SyncSpaceId) is not { } listing)
        {
            return HistoryRepairReason.FolderNotUsable;
        }

        var judged = await JudgeAsync(item.Name, root, listing, check, known, cancellationToken).ConfigureAwait(false);
        if (!judged.Item.IsSameAs(item))
        {
            return judged.Item.Reason ?? HistoryRepairReason.Changed;
        }

        progress.IsKeeping = true;
        foreach (var file in item.Files.Where(file => file.Action == HistoryRepairAction.KeepThenReplace))
        {
            Before?.Invoke($"keep {file.Name}");
            var bytes = judged.Present[file.Name];
            if (await IsSafeWithItsOwnerAsync(file, bytes, known, isPreview: false, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            if (await keptFiles.KeepAsync(file.Name, bytes, cancellationToken).ConfigureAwait(false) is { } why)
            {
                return why;
            }

            progress.KeptCount++;
        }

        progress.IsKeeping = false;
        foreach (var file in item.Files) // the PDF first: a record file says that its PDF is there
        {
            Before?.Invoke($"write {file.Name}");
            var path = Path.Combine(SyncPathService.GetHistoryDirectoryPath(root), file.Name);
            var content = judged.Contents[file.Name];

            // The folder may have been exchanged or the file changed while the other one was kept.
            if (List(root, confirmed.SyncSpaceId) is not { } now)
            {
                return HistoryRepairReason.FolderNotUsable;
            }

            var there = Find(now, file.Name);
            if (file.Action == HistoryRepairAction.Add ? there is not null : there is null || Look(root, there, cancellationToken).Read is not { } read || read.Sha256 != file.Sha256)
            {
                return HistoryRepairReason.Changed;
            }

            progress.HasBegunToWrite = true;
            try
            {
                await (file.Action == HistoryRepairAction.Add
                    ? AtomicFileWriter.WriteNewBytesAsync(path, content, cancellationToken)
                    : AtomicFileWriter.WriteBytesAsync(path, content, cancellationToken)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning("A finalized file could not be written to the sync folder: {Reason}", ex.GetType().Name);
                return HistoryRepairReason.CouldNotWrite;
            }

            Before?.Invoke($"verify {file.Name}");
            var written = new FileInfo(path);
            if (!written.Exists || Look(root, new HistoryFolderFile(file.Name, written.Length, written.LastWriteTimeUtc), cancellationToken).Read?.Sha256 != Sha256(content))
            {
                return HistoryRepairReason.NotVerified;
            }

            progress.Written.Add(file.Name);
        }

        return null;
    }

    /// <summary>What is wrong with the files of one record now, and what may be done about it. Only reads.</summary>
    private async Task<Judged> JudgeAsync(string name, string root, HistoryFolderListing listing, HistoryFolderMemory check, Known known, CancellationToken cancellationToken)
    {
        SyncPathService.TryParseHistoryFileName(name, out var date, out var id);
        var findings = check.Report!.Findings.Where(finding => finding.IsCounted && NameOf(finding) == name).ToList();
        var own = known.Records.FirstOrDefault(record => record.RecordId == id && record.PassdownDate == date);
        if (own is null)
        {
            return findings.Select(finding => finding.Computer).FirstOrDefault(computer => computer is not null) is { } from
                ? No(HistoryRepairReason.OtherComputer, from) : No(HistoryRepairReason.OriginalNotHere);
        }

        var state = await states.GetAsync(SyncEntityType.FinalizedPassdown, SyncEntityIdentity.ForFinalizedPassdown(id), cancellationToken).ConfigureAwait(false);
        if (state?.LastRemoteDeviceId is { } computer && computer != known.DeviceId)
        {
            return No(HistoryRepairReason.OtherComputer, computer);
        }

        // Another version of this very record: its files have the same names, so what is in this place, or was, may be that one.
        if (state is { ConflictState: SyncConflictState.Conflicting } || known.Versions.Any(version => version.Identity.RecordId == id && version.Identity != own))
        {
            return No(HistoryRepairReason.OtherVersion);
        }

        if (state?.SyncedContentHash != own.ContentHash)
        {
            return No(HistoryRepairReason.NotSentYet);
        }

        var original = await records.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (original?.PdfBytes is not { } pdf || !IsIntact(original, own))
        {
            return No(HistoryRepairReason.OriginalDamaged);
        }

        var (recordName, pdfName) = (name + ".json", name + ".pdf");
        var (record, recordBytes, recordReason) = Read(recordName, SyncFileReader.MaxJsonFileBytes);
        var (present, presentBytes, pdfReason) = Read(pdfName, keptFiles.LimitBytes);
        if ((recordReason ?? pdfReason) is { } unreadable)
        {
            return No(unreadable);
        }

        switch (record?.Record)
        {
            case { State: HistoryRecordFileState.NewerVersion }:
                return No(HistoryRepairReason.NewerFormat);
            case { State: HistoryRecordFileState.Usable } usable when usable.Identity != own:
                return No(HistoryRepairReason.OtherVersion);
            case { State: HistoryRecordFileState.Usable } usable when usable.DeviceId != known.DeviceId:
                return No(HistoryRepairReason.OtherComputer, usable.DeviceId);
        }

        // The record file may have gone since: what the check last read of it still says whose place this is.
        if (record is null && check.Files.GetValueOrDefault(recordName)?.Record is { State: HistoryRecordFileState.Usable } before && (before.Identity != own || before.DeviceId != known.DeviceId))
        {
            return before.Identity != own ? No(HistoryRepairReason.OtherVersion) : No(HistoryRepairReason.OtherComputer, before.DeviceId);
        }

        var files = new List<HistoryRepairFile>();
        var bytes = new Dictionary<string, byte[]>();
        if (present is null)
        {
            files.Add(new HistoryRepairFile(pdfName, HistoryRepairAction.Add, null, 0));
        }
        else if (present.Sha256 != own.PdfSha256)
        {
            var isNothingLost = present.Size < pdf.Length && pdf.AsSpan(0, (int)present.Size).SequenceEqual(presentBytes);
            files.Add(new HistoryRepairFile(pdfName, isNothingLost ? HistoryRepairAction.Replace : HistoryRepairAction.KeepThenReplace, present.Sha256, present.Size));
            bytes[pdfName] = presentBytes!;
        }

        if (record is null)
        {
            files.Add(new HistoryRepairFile(recordName, HistoryRepairAction.Add, null, 0));
        }
        else if (record.Record is not { State: HistoryRecordFileState.Usable })
        {
            files.Add(new HistoryRepairFile(recordName, record.Size == 0 ? HistoryRepairAction.Replace : HistoryRepairAction.KeepThenReplace, record.Sha256, record.Size));
            bytes[recordName] = recordBytes!;
        }

        if (files.Count == 0)
        {
            return No(HistoryRepairReason.AlreadyRight);
        }

        // Only what the check has confirmed, and only as long as it is still that: a counted problem of this record must be there, and whatever
        // would be replaced must be what the check read. A file that arrived or changed since is for the next check.
        if (!findings.Any(IsStillSo) || files.Any(file => file.Sha256 is { } now && check.Files.GetValueOrDefault(file.Name)?.Sha256 != now))
        {
            return No(HistoryRepairReason.Changed);
        }

        var payload = FinalizedPassdownSyncPayload.FromDomain(original);
        var contents = new Dictionary<string, byte[]>
        {
            [pdfName] = pdf,
            [recordName] = Encoding.UTF8.GetBytes(SyncEnvelopeSerializer.Serialize(HistoryFileProtection.CreateEnvelope(original, payload, known.DeviceId))),
        };
        return new Judged(new HistoryRepairItem(name, date, files), bytes, contents);

        Judged No(HistoryRepairReason reason, Guid? computer = null) => new(new HistoryRepairItem(name, date, [], reason, computer), [], []);

        bool IsStillSo(HistoryFolderFinding finding)
        {
            var isMissing = finding.Problem is HistoryFolderProblem.RecordMissing or HistoryFolderProblem.PdfMissing or HistoryFolderProblem.PdfWithoutRecord;
            var names = finding.Problem == HistoryFolderProblem.PdfWithoutRecord ? [recordName] : finding.Files ?? [];
            return names.Any(wrong => files.Any(file => string.Equals(file.Name, wrong, StringComparison.OrdinalIgnoreCase) && file.Sha256 is null == isMissing));
        }

        (HistoryFileMemory? Read, byte[]? Bytes, HistoryRepairReason? Reason) Read(string fileName, long largest)
        {
            if (Find(listing, fileName) is not { } file)
            {
                return default;
            }

            if (file.IsCloudOnly || file.Size > largest)
            {
                return (null, null, file.IsCloudOnly ? HistoryRepairReason.CloudOnly : HistoryRepairReason.TooLarge);
            }

            using var content = new MemoryStream((int)file.Size);
            var look = Look(root, file, cancellationToken, content);
            return look.Read is { } read ? (read, content.ToArray(), null) : (null, null, look.Unchecked switch
            {
                HistoryFileUnchecked.CloudOnly => HistoryRepairReason.CloudOnly,
                HistoryFileUnchecked.Changing => HistoryRepairReason.Changed,
                _ => HistoryRepairReason.Unreadable,
            });
        }
    }

    /// <summary>
    /// True if checksum and size are those of a finalized record or version known here whose own PDF is stored and intact, or could be completed with
    /// this one; a preview only finds out. A name, a date or a likeness never shows an owner; then the file is only kept as it is.
    /// </summary>
    private async Task<bool> IsSafeWithItsOwnerAsync(HistoryRepairFile file, byte[] bytes, Known known, bool isPreview, CancellationToken cancellationToken)
    {
        if (HistoryFolderRules.IsRecord(file.Name))
        {
            return false;
        }

        foreach (var record in known.Records.Where(IsOwner))
        {
            if ((await records.GetByIdAsync(record.RecordId, cancellationToken).ConfigureAwait(false))?.PdfBytes is { } stored && stored.AsSpan().SequenceEqual(bytes))
            {
                return true;
            }
        }

        foreach (var version in known.Versions.Where(version => IsOwner(version.Identity)))
        {
            var stored = await versions.GetAsync(version.VersionId, cancellationToken).ConfigureAwait(false);
            if (stored is not null && version.PdfState != FinalizedVersionPdfState.Kept)
            {
                if (isPreview)
                {
                    return true;
                }

                await versions.KeepAsync(
                    new FinalizedVersionToKeep(version.Identity, stored.PayloadSchemaVersion, stored.PayloadJson, version.PublishedByDeviceId, clock.UtcNow, FinalizedVersionPdfState.Kept, bytes),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                stored = await versions.GetAsync(version.VersionId, cancellationToken).ConfigureAwait(false);
            }

            if (stored?.PdfBytes is { } pdf && pdf.AsSpan().SequenceEqual(bytes))
            {
                return true;
            }
        }

        return false;

        bool IsOwner(FinalizedVersionIdentity version) => version.PdfSha256 == file.Sha256 && version.PdfSizeBytes == file.Size;
    }

    private static bool IsIntact(FinalizedPassdown record, FinalizedVersionIdentity identity)
    {
        try
        {
            var payload = FinalizedPassdownSyncPayload.FromDomain(record);
            return payload.ToIdentity() == identity && SyncPayloadValidator.IsValidFinalizedPassdown(payload)
                && record.PdfBytes!.Length == identity.PdfSizeBytes && Sha256(record.PdfBytes) == identity.PdfSha256
                && FinalizedPassdownSnapshotSerializer.ComputeContentHash(record.SnapshotJson) == record.ContentHash;
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
        {
            return false;
        }
    }

    private async Task<Known> ReadKnownAsync(CancellationToken cancellationToken) => new(
        deviceIdProvider.GetOrCreateDeviceId(),
        (await records.ListForSyncAsync(cancellationToken).ConfigureAwait(false)).Select(record => record.Identity).OfType<FinalizedVersionIdentity>().ToList(),
        await versions.ListAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>The stored result of the last check of this folder; read while holding the lock of the check.</summary>
    private HistoryFolderMemory? LoadCheck(string root, Guid space) =>
        store.Load(out _) is { Report: not null } memory && memory.FolderPath == root && memory.SyncSpaceId == space ? memory : null;

    /// <summary>Null if the folder can't be read or isn't the one this is about.</summary>
    private HistoryFolderListing? List(string root, Guid space)
    {
        try
        {
            return _reader.List(root) is { } listing && listing.SyncSpaceId == space ? listing : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private HistoryFileLook Look(string root, HistoryFolderFile file, CancellationToken cancellationToken, MemoryStream? content = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ReadLimit);
        return _reader.Look(root, file, limit.Token, content);
    }

    private bool Has(string sha256)
    {
        try
        {
            return keptFiles.Has(sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static HistoryFolderFile? Find(HistoryFolderListing listing, string name) => listing.Files.FirstOrDefault(file => string.Equals(file.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The records with a counted problem, the latest date first.</summary>
    private static IEnumerable<string> Names(HistoryFolderReport report) =>
        report.Findings.Where(finding => finding.IsCounted).Select(NameOf).OfType<string>().Distinct().OrderByDescending(DateOf).ThenBy(name => name, StringComparer.Ordinal);

    private static string? NameOf(HistoryFolderFinding finding) => finding.Files is [var first, ..]
        && SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(first), out _, out _) ? Path.GetFileNameWithoutExtension(first).ToLowerInvariant() : null;

    private static DateOnly DateOf(string name) => SyncPathService.TryParseHistoryFileName(name, out var date, out _) ? date : default;

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private sealed record Known(Guid DeviceId, IReadOnlyList<FinalizedVersionIdentity> Records, IReadOnlyList<FinalizedVersionSummary> Versions);

    /// <param name="Present">What was read of the files that would be replaced.</param>
    /// <param name="Contents">What belongs there.</param>
    private sealed record Judged(HistoryRepairItem Item, Dictionary<string, byte[]> Present, Dictionary<string, byte[]> Contents)
    {
        public IEnumerable<HistoryRepairFile> ToKeep => Item.Files.Where(file => file.Action == HistoryRepairAction.KeepThenReplace);
    }

    private sealed class Progress
    {
        public bool IsKeeping { get; set; }

        public bool HasBegunToWrite { get; set; }

        public List<string> Written { get; } = [];

        public int KeptCount { get; set; }
    }
}
