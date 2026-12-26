using System.Diagnostics.CodeAnalysis;
using Carowinds.Passdown.Application.Persistence;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>What this computer has, for comparing.</summary>
/// <param name="Records">Its finalized records that have a PDF.</param>
/// <param name="Versions">The versions of other computers it keeps.</param>
/// <param name="SentRecordIds">Its records that the sync calls sent and unchanged.</param>
public sealed record HistoryFolderKnown(
    Guid DeviceId, IReadOnlyList<FinalizedVersionIdentity> Records, IReadOnlyList<FinalizedVersionSummary> Versions, IReadOnlySet<Guid> SentRecordIds);

/// <summary>
/// From what was seen to what is said, without any file access. A problem counts only after two looks at the same thing at least
/// <see cref="SecondLookAfter"/> apart; not being able to look never counts, and never takes a counted problem away.
/// </summary>
public static class HistoryFolderRules
{
    public static readonly TimeSpan SecondLookAfter = TimeSpan.FromMinutes(15);

    /// <summary>After this a file is read again although size and time are the same. Spread over two weeks, so that they don't all come at once.</summary>
    public static readonly TimeSpan ReadAgainAfter = TimeSpan.FromDays(90);

    /// <summary>A result older than this isn't current any more.</summary>
    public static readonly TimeSpan ResultIsOldAfter = TimeSpan.FromDays(100);

    /// <summary>
    /// Measured with the time since the computer started. After a restart that count begins again: then the time since that restart must itself
    /// be long enough. Either way the real time is at least as long, whatever happened to the clock.
    /// </summary>
    public static bool HasPassed(TimeSpan span, long sinceUptimeMs, long uptimeMs) =>
        (uptimeMs >= sinceUptimeMs ? uptimeMs - sinceUptimeMs : uptimeMs) >= span.TotalMilliseconds;

    public static bool IsCurrent([NotNullWhen(true)] HistoryFileMemory? memory, HistoryFolderFile file, DateTimeOffset now) =>
        !file.IsCloudOnly && memory is not null && memory.Sha256 is not null && memory.Unchecked is null && IsSameFile(memory, file) && Age(memory, now) < ResultIsOldAfter;

    public static bool IsDueAgain(string name, HistoryFileMemory memory, DateTimeOffset now) =>
        Age(memory, now) >= ReadAgainAfter - TimeSpan.FromDays(name.Sum(character => character) % 14);

    public static bool IsSameFile(HistoryFileMemory memory, HistoryFolderFile file) => memory.Size == file.Size && memory.ModifiedUtc == file.ModifiedUtc;

    /// <summary>A time in the future means that the clock was changed; how old the result is isn't known then.</summary>
    private static TimeSpan Age(HistoryFileMemory memory, DateTimeOffset now) => memory.ReadAtUtc > now ? TimeSpan.MaxValue : now - memory.ReadAtUtc;

    /// <summary>The files whose content looks wrong by what is remembered and that need a look (or a second one) now.</summary>
    public static IReadOnlyList<string> FilesToLookAtAgain(HistoryFolderMemory memory, IReadOnlyList<HistoryFolderFile> files, HistoryFolderKnown known, DateTimeOffset now, long uptimeMs, bool alsoConfirmed) =>
        Derive(memory, files, known, now)
            .Where(record => record is { Problem: not null, IsAbsence: false })
            .Where(record => memory.Suspicions.GetValueOrDefault(record.Stem) is not { } seen || seen.Key != record.Key
                || (seen.IsConfirmed ? alsoConfirmed || Age(memory.Files[record.File!], now) >= TimeSpan.FromDays(1) : HasPassed(SecondLookAfter, seen.FirstUptimeMs, uptimeMs)))
            .Select(record => record.File!)
            .ToList();

    /// <summary>Works out the report and notes in <paramref name="memory"/> what was seen for the first or second time.</summary>
    /// <param name="files">A complete listing.</param>
    /// <param name="readNow">The files read completely by this check. Only they are a new look at their content.</param>
    public static HistoryFolderReport Evaluate(
        HistoryFolderMemory memory, IReadOnlyList<HistoryFolderFile> files, HistoryFolderKnown known, IReadOnlySet<string> readNow, DateTimeOffset now, long uptimeMs)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(files);
        var byName = ByName(files);
        var records = Derive(memory, files, known, now);
        var findings = new List<HistoryFolderFinding>();
        foreach (var record in records)
        {
            var seen = memory.Suspicions.GetValueOrDefault(record.Stem);
            var counted = Counted(seen) ?? Counted(seen?.Before);
            if (record.Problem is { } problem)
            {
                var finding = record.Finding! with { Problem = problem, Date = record.Date };
                var isNewLook = record.IsAbsence || readNow.Contains(record.File!);
                if (seen is null || seen.Key != record.Key)
                {
                    seen = counted is not null && counted.Key == record.Key ? counted with { Before = null }
                        : !isNewLook ? null
                        : new HistoryFolderSuspicion(
                            record.Key!, record.File!, record.IsAbsence, record.IsAbsence ? 0 : byName[record.File!].Size, record.IsAbsence ? default : byName[record.File!].ModifiedUtc,
                            uptimeMs, now, IsConfirmed: false, finding, counted is null ? null : counted with { Before = null });
                }
                else
                {
                    seen = seen with
                    {
                        IsConfirmed = seen.IsConfirmed || (isNewLook && HasPassed(SecondLookAfter, seen.FirstUptimeMs, uptimeMs)),
                        Before = Counted(seen.Before),
                    };
                }

                finding = finding with { SinceUtc = seen?.FirstAtUtc ?? now, Status = seen?.IsConfirmed == true ? HistoryFolderFindingStatus.Confirmed : HistoryFolderFindingStatus.Waiting };
                findings.Add(finding);
                if (seen?.IsConfirmed != true && counted is not null)
                {
                    findings.Add(counted.Finding with { Status = HistoryFolderFindingStatus.ConfirmedNotCheckable }); // until the new one counts
                }

                Note(record.Stem, seen is null ? counted : seen with { Finding = finding });
            }
            else if (record.Unchecked is not null || record.IsNewerVersion)
            {
                seen = seen is not null && IsRefuted(seen, byName) ? counted : seen is null ? null : seen with { Before = Counted(seen.Before) };
                Note(record.Stem, seen);
                if (counted is not null)
                {
                    findings.Add(counted.Finding with { Status = HistoryFolderFindingStatus.ConfirmedNotCheckable, Reason = record.Unchecked ?? HistoryFileUnchecked.NotReached });
                }
                else if (record.Unchecked is HistoryFileUnchecked.Unavailable or HistoryFileUnchecked.TooSlow)
                {
                    findings.Add(new HistoryFolderFinding(record.Date, null, HistoryFolderFindingStatus.Unavailable, record.UncheckedSinceUtc ?? now, record.Unchecked, IsAboutPdf: record.IsAboutPdf));
                }
                else if (seen is not null && record.Unchecked is (HistoryFileUnchecked.NotReached or HistoryFileUnchecked.Changing))
                {
                    findings.Add(seen.Finding with { Reason = record.Unchecked }); // for the other reasons no second look can be promised
                }
            }
            else
            {
                Note(record.Stem, null);
            }
        }

        foreach (var gone in memory.Suspicions.Keys.Except(records.Select(record => record.Stem)).ToList())
        {
            memory.Suspicions.Remove(gone);
        }

        var isChecked = files.ToLookup(file => IsCurrent(memory.Files.GetValueOrDefault(file.Name), file, now));
        return new HistoryFolderReport(HistoryFolderCheckState.Done)
        {
            CheckedAtUtc = now,
            Findings = findings.OrderByDescending(finding => finding.Date).ThenBy(finding => finding.Status).ToList(),
            FileCount = files.Count,
            CheckedFileCount = isChecked[true].Count(),
            CloudOnlyCount = isChecked[false].Count(file => Reason(memory, file) == HistoryFileUnchecked.CloudOnly),
            TooLargeCount = isChecked[false].Count(file => Reason(memory, file) == HistoryFileUnchecked.TooLarge),
            NewerVersionCount = records.Count(record => record.IsNewerVersion),
            DatesNotHereCount = records.Where(record => record.IsNotHere).Select(record => record.Date).Distinct().Count(),
            DatesNeverSeenCount = known.Records
                .Where(record => known.SentRecordIds.Contains(record.RecordId) && RecordFile(record) is var name && !byName.ContainsKey(name) && memory.Files.GetValueOrDefault(name) is not { WasUsable: true })
                .Select(record => record.PassdownDate).Distinct().Count(),
            MissingRecordCount = findings.Count(finding => finding is { Problem: HistoryFolderProblem.RecordMissing, Status: HistoryFolderFindingStatus.Confirmed }),
            KnownRecordCount = memory.Files.Count(file => file.Value.WasUsable),
        };

        HistoryFolderSuspicion? Counted(HistoryFolderSuspicion? seen) => seen is { IsConfirmed: true } && !IsRefuted(seen, byName) ? seen : null;

        void Note(string stem, HistoryFolderSuspicion? suspicion)
        {
            if (suspicion is null)
            {
                memory.Suspicions.Remove(stem);
            }
            else
            {
                memory.Suspicions[stem] = suspicion;
            }
        }
    }

    /// <summary>What was seen is certainly not so any more, although what is there now couldn't be checked.</summary>
    private static bool IsRefuted(HistoryFolderSuspicion seen, Dictionary<string, HistoryFolderFile> files) =>
        files.TryGetValue(seen.File, out var file) ? seen.IsAbsence || file.Size != seen.Size || file.ModifiedUtc != seen.ModifiedUtc : !seen.IsAbsence;

    private static HistoryFileUnchecked Reason(HistoryFolderMemory memory, HistoryFolderFile file) =>
        file.IsCloudOnly ? HistoryFileUnchecked.CloudOnly : memory.Files.GetValueOrDefault(file.Name)?.Unchecked ?? HistoryFileUnchecked.NotReached;

    private static string RecordFile(FinalizedVersionIdentity record) => Path.GetFileName(SyncPathService.GetHistoryJsonFilePath(".", record.PassdownDate, record.RecordId));

    private static Dictionary<string, HistoryFolderFile> ByName(IReadOnlyList<HistoryFolderFile> files) => files.ToDictionary(file => file.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The state of one record's files. Neither a problem nor a reason means: in order.</summary>
    private sealed record Files(string Stem, DateOnly Date)
    {
        public HistoryFolderProblem? Problem { get; init; }

        public string? Key { get; init; }

        /// <summary>The file that is wrong or missing.</summary>
        public string? File { get; init; }

        public bool IsAbsence { get; init; }

        public HistoryFolderFinding? Finding { get; init; }

        public HistoryFileUnchecked? Unchecked { get; init; }

        public DateTimeOffset? UncheckedSinceUtc { get; init; }

        public bool IsAboutPdf { get; init; }

        public bool IsNewerVersion { get; init; }

        public bool IsNotHere { get; init; }
    }

    private static List<Files> Derive(HistoryFolderMemory memory, IReadOnlyList<HistoryFolderFile> listing, HistoryFolderKnown known, DateTimeOffset now)
    {
        var files = ByName(listing);
        var facts = files.Values
            .Where(file => IsRecord(file.Name) && IsCurrent(memory.Files.GetValueOrDefault(file.Name), file, now))
            .Select(file => memory.Files[file.Name].Record)
            .OfType<HistoryRecordFacts>()
            .Where(record => record.State == HistoryRecordFileState.Usable)
            .ToList();
        var areAllRecordsRead = files.Values.Where(file => IsRecord(file.Name)).All(file => IsCurrent(memory.Files.GetValueOrDefault(file.Name), file, now));

        // Every version that declares a PDF, by checksum and size: nothing else shows an owner.
        var owners = known.Records.Select(record => (Identity: record, Computer: (Guid?)null))
            .Concat(known.Versions.Select(version => (version.Identity, Computer: version.PublishedByDeviceId)))
            .Concat(facts.Select(record => (Identity: record.Identity!, Computer: record.DeviceId == known.DeviceId ? null : (Guid?)record.DeviceId)))
            .ToLookup(version => (version.Identity.PdfSha256, version.Identity.PdfSizeBytes));
        var own = known.Records.ToDictionary(record => record.RecordId);
        var kept = known.Versions.ToLookup(version => version.Identity);
        var pdfsHere = known.Records.Concat(known.Versions.Where(version => version.PdfState == FinalizedVersionPdfState.Kept).Select(version => version.Identity)).ToHashSet();

        return files.Keys.Concat(memory.Files.Where(file => file.Value.WasUsable).Select(file => file.Key))
            .Select(name => Path.GetFileNameWithoutExtension(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(One).OfType<Files>().ToList();

        Files? One(string stem)
        {
            if (!SyncPathService.TryParseHistoryFileName(stem, out var date, out var id))
            {
                return null;
            }

            var state = new Files(stem, date);
            var (recordName, pdfName) = (stem + ".json", stem + ".pdf");
            var remembered = memory.Files.GetValueOrDefault(recordName);
            var isPdfListed = files.TryGetValue(pdfName, out var pdf);
            var pdfRead = isPdfListed && IsCurrent(memory.Files.GetValueOrDefault(pdfName), pdf!, now) ? memory.Files[pdfName] : null;

            if (!files.TryGetValue(recordName, out var recordFile))
            {
                var wasUsable = remembered is { WasUsable: true }; // whatever it became before it went away
                if (!wasUsable && !isPdfListed)
                {
                    return null;
                }

                var declared = wasUsable && remembered!.Record?.Identity is not null ? remembered.Record : null;
                return state with
                {
                    Problem = wasUsable ? HistoryFolderProblem.RecordMissing : HistoryFolderProblem.PdfWithoutRecord,
                    Key = "no record",
                    File = recordName,
                    IsAbsence = true,
                    Finding = About(declared, isAboutPdf: false) with
                    {
                        Owners = wasUsable || pdfRead is null ? null : OwnersOf(pdfRead, except: null),
                        IsOwnerChecked = pdfRead is not null && areAllRecordsRead,
                    },
                };
            }

            if (!IsCurrent(remembered, recordFile, now))
            {
                return Open(recordFile, isAboutPdf: false);
            }

            if (recordFile.Size == 0)
            {
                return Wrong(HistoryFolderProblem.EmptyFile, recordFile, remembered!, About(null, isAboutPdf: false));
            }

            var record = remembered!.Record!;
            switch (record.State)
            {
                case HistoryRecordFileState.NewerVersion:
                    return state with { IsNewerVersion = true };
                case HistoryRecordFileState.Unusable:
                    return Wrong(HistoryFolderProblem.RecordUnusable, recordFile, remembered, About(null, isAboutPdf: false));
            }

            var identity = record.Identity!;
            if (record.DeviceId == known.DeviceId && own.GetValueOrDefault(id) != identity && !kept.Contains(identity))
            {
                if (own.ContainsKey(id))
                {
                    return Wrong(HistoryFolderProblem.OtherVersion, recordFile, remembered, About(record, isAboutPdf: false));
                }

                state = state with { IsNotHere = true };
            }

            if (!isPdfListed)
            {
                return state with
                {
                    Problem = HistoryFolderProblem.PdfMissing, Key = $"no pdf {identity.PdfSha256}", File = pdfName, IsAbsence = true, Finding = About(record, isAboutPdf: true),
                };
            }

            if (pdfRead is null)
            {
                return Open(pdf!, isAboutPdf: true);
            }

            if (pdfRead.Sha256 == identity.PdfSha256 && pdfRead.Size == identity.PdfSizeBytes)
            {
                return state;
            }

            var others = OwnersOf(pdfRead, except: identity);
            var problem = pdfRead.Size == 0 ? HistoryFolderProblem.EmptyFile
                : others.Count > 0 ? HistoryFolderProblem.PdfOfOtherVersion
                : pdfRead.BeginningOf == identity.PdfSha256 ? HistoryFolderProblem.PdfIncomplete
                : HistoryFolderProblem.PdfUnknown;
            return Wrong(problem, pdf!, pdfRead, About(record, isAboutPdf: true) with { Owners = others, LooksComplete = pdfRead.LooksComplete, IsOwnerChecked = areAllRecordsRead }, identity.PdfSha256);

            Files Wrong(HistoryFolderProblem what, HistoryFolderFile file, HistoryFileMemory read, HistoryFolderFinding finding, string? expected = null) => state with
            {
                Problem = what, Key = $"{read.Sha256} {read.Size} {read.ModifiedUtc.Ticks} {expected}", File = file.Name, Finding = finding,
            };

            Files Open(HistoryFolderFile file, bool isAboutPdf) => state with
            {
                Unchecked = Reason(memory, file), UncheckedSinceUtc = memory.Files.GetValueOrDefault(file.Name)?.UncheckedSinceUtc, IsAboutPdf = isAboutPdf,
            };

            HistoryFolderFinding About(HistoryRecordFacts? whose, bool isAboutPdf) => new(date, null, HistoryFolderFindingStatus.Waiting, now, IsAboutPdf: isAboutPdf,
                Computer: whose is null || whose.DeviceId == known.DeviceId ? null : whose.DeviceId,
                IsPdfHere: whose?.Identity is { } version ? pdfsHere.Contains(version) : own.GetValueOrDefault(id)?.PassdownDate == date);
        }

        List<HistoryPdfOwner> OwnersOf(HistoryFileMemory pdf, FinalizedVersionIdentity? except) => owners[(pdf.Sha256!, pdf.Size)]
            .Where(version => version.Identity != except)
            .DistinctBy(version => version.Identity) // this computer's own list comes first
            .Select(version => new HistoryPdfOwner(version.Identity.PassdownDate, version.Computer))
            .ToList();
    }

    public static bool IsRecord(string fileName) => fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the checks remember between them, for one folder (its path and identity). A memory aid, never proof that a file is right.</summary>
public sealed class HistoryFolderMemory
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public required string FolderPath { get; init; }

    public required Guid SyncSpaceId { get; init; }

    public DateTimeOffset? SetUpAnewAtUtc { get; set; }

    /// <summary>Counts the checks, for <see cref="HistoryFileMemory.LastTried"/>.</summary>
    public long CheckNumber { get; set; }

    /// <summary>When the last full check ended, in time since the computer started.</summary>
    public long CheckedUptimeMs { get; set; }

    public HistoryFolderReport? Report { get; set; }

    public Dictionary<string, HistoryFileMemory> Files { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>By file name without its ending.</summary>
    public Dictionary<string, HistoryFolderSuspicion> Suspicions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
