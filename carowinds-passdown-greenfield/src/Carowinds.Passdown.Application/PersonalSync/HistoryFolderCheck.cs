using System.Text.Json.Serialization;
using Carowinds.Passdown.Application.Persistence;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>What is wrong with the files of one finalized record in the sync folder (docs/finalized-history-preservation.md, Stage 3A). Never a cause: a missing file is not called deleted.</summary>
public enum HistoryFolderProblem
{
    RecordMissing,
    PdfMissing,

    /// <summary>Read completely; not valid, or it doesn't match its own checksum or file name.</summary>
    RecordUnusable,

    /// <summary>Exactly the beginning of the original, which this computer has.</summary>
    PdfIncomplete,

    /// <summary>Checksum and size are those another known version declares.</summary>
    PdfOfOtherVersion,
    PdfUnknown,
    EmptyFile,
    PdfWithoutRecord,

    /// <summary>Valid and sent under this computer's number, but neither its record nor kept here.</summary>
    OtherVersion,
}

/// <summary>Why a file has no current result. None of these says anything about its content.</summary>
public enum HistoryFileUnchecked
{
    NotReached,
    Changing,
    Unavailable,
    TooSlow,
    CloudOnly,
    TooLarge,
}

public enum HistoryRecordFileState
{
    Usable,
    Unusable,
    NewerVersion,
}

/// <summary>What a record file declares, without its text.</summary>
public sealed record HistoryRecordFacts(HistoryRecordFileState State, Guid DeviceId = default, FinalizedVersionIdentity? Identity = null);

/// <summary>One file of the History folder as the listing shows it.</summary>
public sealed record HistoryFolderFile(string Name, long Size, DateTime ModifiedUtc, bool IsCloudOnly = false);

/// <summary>
/// What a file was when it was last read completely, and how the last try went. Never whether it is right: that depends on the other files and
/// on this computer's records, and is worked out anew every time.
/// </summary>
public sealed record HistoryFileMemory
{
    public string? Sha256 { get; init; }

    public long Size { get; init; }

    public DateTime ModifiedUtc { get; init; }

    public DateTimeOffset ReadAtUtc { get; init; }

    public HistoryRecordFacts? Record { get; init; }

    /// <summary>Has the beginning and the end of a PDF. A hint for the reader, never proof.</summary>
    public bool LooksComplete { get; init; }

    /// <summary>The checksum of the original this file is the beginning of.</summary>
    public string? BeginningOf { get; init; }

    /// <summary>The number of the check that last tried this file; the one tried longest ago comes first.</summary>
    public long LastTried { get; init; }

    public HistoryFileUnchecked? Unchecked { get; init; }

    public DateTimeOffset? UncheckedSinceUtc { get; init; }

    /// <summary>The file was in this folder: a listing showed it, or the sync put it there or took it from there since the first check. So its absence means something.</summary>
    public bool WasHere { get; init; }
}

public enum HistoryFolderFindingStatus
{
    /// <summary>Seen twice; counted.</summary>
    Confirmed,

    /// <summary>Counted, because nothing has refuted it, but its present state can't be checked.</summary>
    ConfirmedNotCheckable,

    /// <summary>Seen once; not counted.</summary>
    Waiting,

    /// <summary>Can't be read. Not counted, and never called damaged.</summary>
    Unavailable,

    /// <summary>The database calls the record exchanged, but nothing shows that its file was ever in this folder. Not counted, and never called missing.</summary>
    NeverSeen,
}

/// <summary>A version that declares the PDF that was found. <paramref name="Computer"/> is null for this one.</summary>
public sealed record HistoryPdfOwner(DateOnly Date, Guid? Computer);

/// <param name="Date">From the file name, which proves nothing about whose the file is.</param>
/// <param name="Computer">Whose record it is; null for this computer's or when it isn't known.</param>
/// <param name="Files">The names of the files that are wrong or missing.</param>
/// <param name="IsPdfGone">The PDF isn't there any more either.</param>
public sealed record HistoryFolderFinding(
    DateOnly Date, HistoryFolderProblem? Problem, HistoryFolderFindingStatus Status, DateTimeOffset SinceUtc, HistoryFileUnchecked? Reason = null, Guid? Computer = null,
    bool IsAboutPdf = false, bool IsPdfHere = false, bool LooksComplete = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool IsOwnerChecked = true, IReadOnlyList<HistoryPdfOwner>? Owners = null,
    IReadOnlyList<string>? Files = null, bool IsPdfGone = false)
{
    public bool IsCounted => Status is HistoryFolderFindingStatus.Confirmed or HistoryFolderFindingStatus.ConfirmedNotCheckable;
}

/// <summary>A problem that was seen, and what would refute it: the missing <paramref name="File"/> being there, or the wrong one being another.</summary>
/// <param name="Before">The counted problems of the same record that nothing has refuted, the latest first. They go on counting beside this one.</param>
/// <param name="FirstUptimeMs">Time since the computer started. The clock can be changed, so it only serves for display.</param>
public sealed record HistoryFolderSuspicion(
    string Key, string File, bool IsAbsence, long FirstUptimeMs, DateTimeOffset FirstAtUtc, bool IsConfirmed, HistoryFolderFinding Finding,
    HistoryFolderSuspicion? Before = null);

public enum HistoryFolderCheckState
{
    NotCheckedYet,
    Off,
    Done,

    /// <summary>The folder couldn't be read; the rest of the report is the last result.</summary>
    FolderUnavailable,

    /// <summary>The check itself failed; the rest of the report is the last result.</summary>
    Failed,
}

public enum HistoryFolderMemoryProblem
{
    None,
    NotReadable,
    NotSaved,
}

/// <summary>What is known about the finalized files in the sync folder. A number of problems says nothing about files that weren't checked; see <see cref="IsComplete"/>.</summary>
public sealed record HistoryFolderReport(HistoryFolderCheckState State)
{
    /// <summary>When the numbers below were found, not when a check was last tried.</summary>
    public DateTimeOffset? CheckedAtUtc { get; init; }

    public IReadOnlyList<HistoryFolderFinding> Findings { get; init; } = [];

    public int FileCount { get; init; }

    public int CheckedFileCount { get; init; }

    public int CloudOnlyCount { get; init; }

    public int TooLargeCount { get; init; }

    public int NewerVersionCount { get; init; }

    /// <summary>Usable files under this computer's own number whose record it doesn't have. The folder is fine then; never a problem of it.</summary>
    public int DatesNotHereCount { get; init; }

    /// <summary>Records of this computer that came back from the folder after its database was lost or replaced by an older copy.</summary>
    public int RecoveredCount { get; init; }

    /// <summary>The loss was noticed, and no complete sync has taken anything back yet.</summary>
    public bool IsRecoveryPending { get; init; }

    /// <summary>Dates that aren't finalized automatically because their record may still come back (<see cref="HistoryRecovery"/>).</summary>
    public IReadOnlyList<DateOnly> DatesHeld { get; init; } = [];

    /// <summary>Record files and PDFs whose names say neither date nor record. They aren't checked and not among <see cref="FileCount"/>.</summary>
    public IReadOnlyList<string> UnknownNames { get; init; } = [];

    /// <summary>The folder got another identity at this time; nothing is known about what was in it before.</summary>
    public DateTimeOffset? SetUpAnewAtUtc { get; init; }

    public int MissingRecordCount { get; init; }

    public int KnownRecordCount { get; init; }

    public HistoryFolderMemoryProblem MemoryProblem { get; init; }

    public bool IsRunning { get; init; }

    /// <summary>Another instance of the app on this computer was checking when this one wanted to. Only one does at a time.</summary>
    public bool IsCheckedElsewhere { get; init; }

    public int ProblemDateCount => DatesWith(HistoryFolderFindingStatus.Confirmed, HistoryFolderFindingStatus.ConfirmedNotCheckable);

    /// <summary>Every file once, whatever and however much is wrong with it.</summary>
    public int ProblemFileCount => Findings.Where(finding => finding.IsCounted).SelectMany(finding => finding.Files ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    public int WaitingDateCount => DatesWith(HistoryFolderFindingStatus.Waiting);

    public int UnavailableDateCount => DatesWith(HistoryFolderFindingStatus.Unavailable);

    public int DatesNeverSeenCount => DatesWith(HistoryFolderFindingStatus.NeverSeen);

    public bool AreMostMissing => MissingRecordCount * 2 > KnownRecordCount;

    /// <summary>Every file has a current result and nothing is open. Only then may a report without problems say so without a condition.</summary>
    public bool IsComplete => State == HistoryFolderCheckState.Done && CheckedFileCount == FileCount && NewerVersionCount == 0 && UnknownNames.Count == 0
        && Findings.All(finding => finding.Status == HistoryFolderFindingStatus.Confirmed);

    private int DatesWith(params HistoryFolderFindingStatus[] statuses) => Findings.Where(finding => statuses.Contains(finding.Status)).Select(finding => finding.Date).Distinct().Count();
}

/// <summary>
/// Looks at the finalized files in the sync folder and says what is wrong there. It only reads that folder: it never writes, moves or removes
/// anything in it, never makes a manifest, and never starts a sync.
/// </summary>
public interface IHistoryFolderCheckService
{
    /// <summary>Raised on any thread when <see cref="GetReportAsync"/> has something new.</summary>
    event EventHandler? Changed;

    /// <summary>The last result, if it belongs to the folder chosen now. Never waits for the folder and never throws.</summary>
    Task<HistoryFolderReport> GetReportAsync(CancellationToken cancellationToken = default);

    /// <summary>"Check Again". Never throws; does nothing while a check runs.</summary>
    Task CheckNowAsync();

    /// <summary>The same after files were sent again, but waits for a running check, which may have begun before that. Never throws.</summary>
    Task CheckAfterRepairAsync();

    /// <summary>A sync begins; a running check waits.</summary>
    void SyncStarting();

    /// <summary>A sync has ended and let go of everything. Starts a check when one is due; null when the sync was stopped.</summary>
    void SyncEnded(PersonalSyncOutcome? outcome);

    /// <summary>The app closes. Doesn't wait.</summary>
    void Stop();

    /// <summary>The app stays open after all (an update was postponed): checks run again as before.</summary>
    void Start();
}
