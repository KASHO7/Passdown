using System.Diagnostics.CodeAnalysis;
using Carowinds.Passdown.Application.Persistence;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>What this computer has, for comparing.</summary>
/// <param name="Records">Its finalized records that have a PDF.</param>
/// <param name="Versions">The versions of other computers it keeps.</param>
/// <param name="Exchanged">The records the sync calls sent or received, own and kept, by file name without its ending.</param>
public sealed record HistoryFolderKnown(
    Guid DeviceId, IReadOnlyList<FinalizedVersionIdentity> Records, IReadOnlyList<FinalizedVersionSummary> Versions, IReadOnlyDictionary<string, HistoryExchange> Exchanged)
{
    /// <summary>Records of this computer that came back from the folder.</summary>
    public int RecoveredCount { get; init; }
}

/// <param name="Computer">Whose record it is; null for this one's.</param>
/// <param name="WithPdf">Its PDF was sent or received too.</param>
public readonly record struct HistoryExchange(Guid? Computer, bool WithPdf);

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
            var last = memory.Suspicions.GetValueOrDefault(record.Stem);
            var open = Unroll(last).Select(seen => WhatIsLeft(seen, memory, byName, now)).OfType<HistoryFolderSuspicion>().ToList();
            var counted = open.Where(seen => seen.IsConfirmed).ToList();
            if (record.Problem is { } problem)
            {
                var finding = record.Finding! with { Problem = problem, Date = record.Date };
                var isNewLook = record.IsAbsence || readNow.Contains(record.File!);
                var seen = counted.FirstOrDefault(earlier => IsSame(earlier, record)) ?? open.FirstOrDefault(earlier => IsSame(earlier, record));
                if (seen is not null)
                {
                    seen = seen with { Key = record.Key!, IsConfirmed = seen.IsConfirmed || (isNewLook && HasPassed(SecondLookAfter, seen.FirstUptimeMs, uptimeMs)) };
                }
                else if (isNewLook)
                {
                    seen = new HistoryFolderSuspicion(record.Key!, record.File!, record.IsAbsence, uptimeMs, now, IsConfirmed: false, finding);
                }

                finding = finding with { SinceUtc = seen?.FirstAtUtc ?? now, Status = seen?.IsConfirmed == true ? HistoryFolderFindingStatus.Confirmed : HistoryFolderFindingStatus.Waiting };
                findings.Add(finding);
                counted.RemoveAll(earlier => IsSame(earlier, record));
                AddCounted(counted, reason: null, said: finding.IsCounted ? finding.Files : null);
                Note(record.Stem, seen is null ? counted : [seen with { Finding = finding }, .. counted]);
            }
            else if (record.Unchecked is not null || record.IsNewerVersion)
            {
                var waiting = open.FirstOrDefault(seen => !seen.IsConfirmed);
                Note(record.Stem, waiting is null ? counted : [waiting, .. counted]);
                if (counted.Count > 0)
                {
                    AddCounted(counted, record.Unchecked ?? HistoryFileUnchecked.NotReached, said: null);
                }
                else if (record.Unchecked is HistoryFileUnchecked.Unavailable or HistoryFileUnchecked.TooSlow)
                {
                    findings.Add(new HistoryFolderFinding(record.Date, null, HistoryFolderFindingStatus.Unavailable, record.UncheckedSinceUtc ?? now, record.Unchecked, IsAboutPdf: record.IsAboutPdf));
                }
                else if (waiting is not null && record.Unchecked is (HistoryFileUnchecked.NotReached or HistoryFileUnchecked.Changing))
                {
                    findings.Add(waiting.Finding with { Reason = record.Unchecked }); // for the other reasons no second look can be promised
                }
            }
            else
            {
                memory.Suspicions.Remove(record.Stem);
            }
        }

        var derived = records.Select(record => record.Stem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (stem, exchange) in known.Exchanged.Where(record => memory.NotFoundAtFirst.Contains(record.Key) && !derived.Contains(record.Key)))
        {
            if (SyncPathService.TryParseHistoryFileName(stem, out var date, out _))
            {
                findings.Add(new HistoryFolderFinding(date, null, HistoryFolderFindingStatus.NeverSeen, now, Computer: exchange.Computer));
            }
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
            RecoveredCount = known.RecoveredCount,
            DatesNotHereCount = records.Where(record => record.IsNotHere).Select(record => record.Date).Distinct().Count(),
            MissingRecordCount = findings.Count(finding => finding is { Problem: HistoryFolderProblem.RecordMissing, Status: HistoryFolderFindingStatus.Confirmed }),
            KnownRecordCount = memory.Files.Count(file => file.Value.WasHere && IsRecord(file.Key)),
        };

        // What is said already, or by a later one, about the same files isn't said again.
        void AddCounted(List<HistoryFolderSuspicion> counted, HistoryFileUnchecked? reason, IReadOnlyList<string>? said)
        {
            var named = new HashSet<string>(said ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var finding in counted.Select(seen => seen.Finding).Where(finding => finding.Files is not { } wrong || !wrong.All(named.Contains)))
            {
                findings.Add(finding with { Status = HistoryFolderFindingStatus.ConfirmedNotCheckable, Reason = reason });
                named.UnionWith(finding.Files ?? []);
            }
        }

        void Note(string stem, IReadOnlyList<HistoryFolderSuspicion> latestFirst)
        {
            if (latestFirst.Count == 0)
            {
                memory.Suspicions.Remove(stem);
            }
            else
            {
                memory.Suspicions[stem] = latestFirst.Reverse().Aggregate((earlier, later) => later with { Before = earlier });
            }
        }
    }

    private static IEnumerable<HistoryFolderSuspicion> Unroll(HistoryFolderSuspicion? latest)
    {
        for (var seen = latest; seen is not null; seen = seen.Before)
        {
            yield return seen with { Before = null };
        }
    }

    /// <summary>
    /// Notes which files were in this folder. Being listed shows it, and so does the sync calling a record exchanged, but only since the first check:
    /// what is called exchanged then and isn't there may as well have gone to another folder before the settings were lost.
    /// </summary>
    /// <param name="listed">What a complete listing of this check showed; exchanged records are looked for in it.</param>
    /// <param name="exchanged">At the first check read before that listing, so that nothing counts as not found that was only just sent.</param>
    public static void NotePresence(HistoryFolderMemory memory, IReadOnlyList<HistoryFolderFile> listed, IReadOnlyDictionary<string, HistoryExchange> exchanged, bool isFirstCheck)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(exchanged);
        var isNew = exchanged.Where(record => !IsKnownHere(record.Key) && !memory.NotFoundAtFirst.Contains(record.Key)).ToList(); // before the listing: a new record tells of its PDF too
        foreach (var file in listed)
        {
            NoteHere(file.Name);
            if (IsRecord(file.Name))
            {
                memory.NotFoundAtFirst.Remove(Path.GetFileNameWithoutExtension(file.Name));
            }
        }

        if (isFirstCheck)
        {
            memory.NotFoundAtFirst.UnionWith(isNew.Select(record => record.Key).Where(stem => !IsKnownHere(stem)));
            return;
        }

        foreach (var (stem, exchange) in isNew)
        {
            NoteHere(stem + ".json");
            if (exchange.WithPdf)
            {
                NoteHere(stem + ".pdf");
            }
        }

        bool IsKnownHere(string stem) => memory.Files.GetValueOrDefault(stem + ".json") is { WasHere: true };

        void NoteHere(string name)
        {
            if (memory.Files.GetValueOrDefault(name) is not { WasHere: true })
            {
                memory.Files[name] = (memory.Files.GetValueOrDefault(name) ?? new HistoryFileMemory()) with { WasHere = true };
            }
        }
    }

    /// <summary>The same thing seen again: the same content, or the same file still missing.</summary>
    private static bool IsSame(HistoryFolderSuspicion earlier, Files record) => earlier.Key == record.Key
        || (earlier.IsAbsence && record.IsAbsence && earlier.File == record.File && (earlier.Finding.IsPdfGone || !record.Finding!.IsPdfGone));

    /// <summary>
    /// What was seen, without what is certainly not so any more; null when nothing is left. A wrong file is refuted by reading something else in its
    /// place, not by its absence and not by a change nobody could read. Of two missing files, one that comes back says nothing about the other.
    /// </summary>
    private static HistoryFolderSuspicion? WhatIsLeft(HistoryFolderSuspicion seen, HistoryFolderMemory memory, Dictionary<string, HistoryFolderFile> files, DateTimeOffset now)
    {
        if (!seen.IsAbsence)
        {
            return files.TryGetValue(seen.File, out var file) && memory.Files.GetValueOrDefault(file.Name) is var read && IsCurrent(read, file, now)
                && !seen.Key.StartsWith(ContentKey(read), StringComparison.Ordinal) ? null : seen;
        }

        var isBack = files.ContainsKey(seen.File);
        if (!seen.Finding.IsPdfGone)
        {
            return isBack ? null : seen;
        }

        var pdf = Path.ChangeExtension(seen.File, ".pdf");
        return (isBack, files.ContainsKey(pdf)) switch
        {
            (true, true) => null,
            (true, false) => seen with
            {
                Key = "no pdf", File = pdf, Finding = seen.Finding with { Problem = HistoryFolderProblem.PdfMissing, Files = [pdf], IsAboutPdf = true, IsPdfGone = false },
            },
            (false, true) => seen with
            {
                Key = "no record", Finding = seen.Finding with { Files = [seen.Finding.Problem == HistoryFolderProblem.RecordMissing ? seen.File : pdf], IsPdfGone = false },
            },
            _ => seen,
        };
    }

    /// <summary>The beginning of the key of a wrong file. Its time is no part of it: the same content written again is as wrong as before.</summary>
    private static string ContentKey(HistoryFileMemory read) => $"{read.Sha256} {read.Size} ";

    private static HistoryFileUnchecked Reason(HistoryFolderMemory memory, HistoryFolderFile file) =>
        file.IsCloudOnly ? HistoryFileUnchecked.CloudOnly : memory.Files.GetValueOrDefault(file.Name)?.Unchecked ?? HistoryFileUnchecked.NotReached;

    /// <summary>The name of both files of a record, without the ending.</summary>
    public static string StemOf(FinalizedVersionIdentity record) => Path.GetFileNameWithoutExtension(SyncPathService.GetHistoryJsonFilePath(".", record.PassdownDate, record.RecordId));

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

        return files.Keys.Concat(memory.Files.Where(file => file.Value.WasHere).Select(file => file.Key))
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
                var wasHere = remembered is { WasHere: true }; // whatever it was or became before it went away
                var declared = wasHere && remembered!.Record?.Identity is not null ? remembered.Record : null;
                var isPdfGone = !isPdfListed && memory.Files.GetValueOrDefault(pdfName) is { WasHere: true };
                return state with
                {
                    Problem = wasHere ? HistoryFolderProblem.RecordMissing : HistoryFolderProblem.PdfWithoutRecord,
                    Key = isPdfGone ? "no record, no pdf" : "no record",
                    File = recordName,
                    IsAbsence = true,
                    Finding = About(declared, isAboutPdf: false) with
                    {
                        Owners = wasHere || pdfRead is null ? null : OwnersOf(pdfRead, except: null),
                        IsOwnerChecked = pdfRead is not null && areAllRecordsRead,
                        Files = !wasHere ? [pdfName] : isPdfGone ? [recordName, pdfName] : [recordName],
                        IsPdfGone = isPdfGone,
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
                    Problem = HistoryFolderProblem.PdfMissing, Key = $"no pdf {identity.PdfSha256}", File = pdfName, IsAbsence = true, Finding = About(record, isAboutPdf: true) with { Files = [pdfName] },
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
                Problem = what, Key = ContentKey(read) + expected, File = file.Name, Finding = finding with { Files = [file.Name] },
            };

            Files Open(HistoryFolderFile file, bool isAboutPdf) => state with
            {
                Unchecked = Reason(memory, file), UncheckedSinceUtc = memory.Files.GetValueOrDefault(file.Name)?.UncheckedSinceUtc, IsAboutPdf = isAboutPdf,
            };

            HistoryFolderFinding About(HistoryRecordFacts? whose, bool isAboutPdf) => new(date, null, HistoryFolderFindingStatus.Waiting, now, IsAboutPdf: isAboutPdf,
                Computer: whose is null ? known.Exchanged.GetValueOrDefault(stem).Computer : whose.DeviceId == known.DeviceId ? null : whose.DeviceId,
                IsPdfHere: whose?.Identity is { } version ? pdfsHere.Contains(version) : pdfsHere.Any(some => some.RecordId == id && some.PassdownDate == date));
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

    /// <summary>
    /// Records that were called exchanged at the first check of this folder and weren't in it, by file name without its ending. Whether they ever
    /// were can't be known, so they are named and not counted, until they are seen here.
    /// </summary>
    public HashSet<string> NotFoundAtFirst { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>By file name without its ending.</summary>
    public Dictionary<string, HistoryFolderSuspicion> Suspicions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
