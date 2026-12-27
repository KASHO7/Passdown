using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>One thing found about a date, or about a file whose name has none. Only the first of a date has a <paramref name="DateText"/>.</summary>
/// <param name="SendDate">Set on the first entry of a date whose record this computer may be able to send again.</param>
public sealed record HistoryFolderEntryPresentation(string? DateText, string TagText, string Text, bool IsCounted, string AccessibleSummary, DateOnly? SendDate = null);

/// <summary>
/// The line "History files in the sync folder" of Settings, and what History says of it. A result without problems is only given without a
/// condition when every file was checked; whatever wasn't checked stands beside the result.
/// </summary>
public sealed record HistoryFolderCheckPresentation(string Text, bool NeedsAttention, bool CanCheck)
{
    private const int DatesShown = 5;

    /// <summary>One page of the whole list: it isn't virtualized, and a thousand dates at once would keep the window busy for seconds.</summary>
    private const int DatesPerPage = 100;

    /// <summary>When it was checked, how much of it, and what is not a counted problem.</summary>
    public required string DetailText { get; init; }

    public string? ExplanationText { get; init; }

    public IReadOnlyList<HistoryFolderEntryPresentation> Entries { get; init; } = [];

    /// <summary>"101–200 of 412 dates"; null when the whole list is one page or isn't shown.</summary>
    public string? PageText { get; init; }

    /// <summary>The page that is shown, from 0. Another one than asked for when the list has become shorter.</summary>
    public int Page { get; init; }

    public bool HasPreviousPage => Page > 0;

    public bool HasNextPage { get; init; }

    /// <summary>Null when everything is shown anyway.</summary>
    public string? ShowAllText { get; init; }

    public bool HasEntries => Entries.Count > 0;

    /// <summary>A counted problem this computer may be able to repair. Whether it can is only found out when the user asks.</summary>
    public bool CanSendAgain { get; init; }

    public static HistoryFolderCheckPresentation Build(HistoryFolderReport report, DateTimeOffset now, bool showAll = false, int page = 0)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.State == HistoryFolderCheckState.Off)
        {
            return new HistoryFolderCheckPresentation("Not checked", NeedsAttention: false, CanCheck: false) { DetailText = "Not checked while Personal Sync is off." };
        }

        var canCheck = !report.IsRunning;
        if (report.CheckedAtUtc is not { } checkedAt)
        {
            return new HistoryFolderCheckPresentation(report.State switch
            {
                HistoryFolderCheckState.FolderUnavailable => "Can't be checked right now",
                HistoryFolderCheckState.Failed => "The check didn't finish",
                _ => "Not checked yet",
            }, NeedsAttention: false, canCheck)
            {
                DetailText = Join(
                    Running(report) ?? report.State switch
                    {
                        HistoryFolderCheckState.FolderUnavailable => "The sync folder can't be used right now. The folder status in Settings says why.",
                        HistoryFolderCheckState.Failed => "Nothing is known about these files yet. This is tried again.",
                        _ => "This happens after the next sync.",
                    },
                    Recovery(report), SetUpAnew(report), Memory(report)),
            };
        }

        var time = EasternTimestampFormat.DateAndTime(checkedAt);
        if (report.State != HistoryFolderCheckState.Done)
        {
            return new HistoryFolderCheckPresentation(report.State == HistoryFolderCheckState.Failed ? "The check didn't finish" : "Can't be checked right now", NeedsAttention: false, canCheck)
            {
                DetailText = Join(
                    Running(report),
                    (report.State == HistoryFolderCheckState.Failed ? "" : "The sync folder can't be used right now. ") + $"Last checked {time}: "
                        + (report.ProblemDateCount > 0 ? $"{Problems(report)}." : $"no problems counted, {Coverage(report)}."),
                    Waiting(report), report.UnavailableDateCount > 0 ? $"{Dates(report.UnavailableDateCount)} couldn't be checked then." : null,
                    report.State == HistoryFolderCheckState.Failed ? "This is tried again." : "Is OneDrive running and signed in? The check goes on by itself when the folder is back.",
                    Recovery(report), SetUpAnew(report), Memory(report)),
                ExplanationText = report.ProblemDateCount == 0 ? null : Explanation,
            }.WithList(report, now, showAll, page, first: DatesShown);
        }

        var problems = report.ProblemDateCount;
        var areMostMissing = problems > 0 && report.AreMostMissing;
        return new HistoryFolderCheckPresentation(
            areMostMissing ? "Most History files aren't in the folder"
                : problems > 0 ? Problems(report)
                : report.WaitingDateCount > 0 ? "Being checked again"
                : report.FileCount == 0 && report.IsComplete ? "No History files in the folder"
                : report.IsComplete ? now - checkedAt > TimeSpan.FromDays(1) ? "No problems found when last checked" : "No problems found"
                : "No problems in the files checked so far",
            NeedsAttention: problems > 0, canCheck)
        {
            DetailText = Join(
                Running(report),
                (areMostMissing ? $"{report.MissingRecordCount} of {report.KnownRecordCount} known records are missing. {Problems(report)}. " : null) + Sentence($"{Coverage(report)} · Checked {time}"),
                now - checkedAt > TimeSpan.FromDays(1) ? "This result is more than a day old." : null,
                Waiting(report), report.UnavailableDateCount > 0 ? $"{Dates(report.UnavailableDateCount)} can't be checked right now." : null,
                report.CloudOnlyCount > 0 ? $"{Files(report.CloudOnlyCount, "is", "are")} only in OneDrive and not opened, so that nothing is downloaded." : null,
                report.TooLargeCount > 0 ? $"{Files(report.TooLargeCount, "is", "are")} too large to check." : null,
                report.NewerVersionCount > 0 ? $"{Files(report.NewerVersionCount, "needs", "need")} a newer version of the app." : null,
                report.DatesNeverSeenCount > 0 ? $"{Dates(report.DatesNeverSeenCount)}: recorded as synced, but no check has seen the files in this folder. Whether they ever were in it can't be told, so they are listed and not counted." : null,
                report.UnknownNames.Count > 0 ? $"{Files(report.UnknownNames.Count, "has", "have")} a name that says neither date nor record, and {(report.UnknownNames.Count == 1 ? "isn't" : "aren't")} checked." : null,
                report.DatesNotHereCount > 0 ? $"{Dates(report.DatesNotHereCount)} {(report.DatesNotHereCount == 1 ? "is" : "are")} in the folder but not on this computer, although this computer sent them. The next sync takes them back." : null,
                Recovery(report), SetUpAnew(report), Memory(report)),
            ExplanationText = problems == 0 ? null
                : (areMostMissing ? "OneDrive may not have finished, or files were moved or deleted; the app can't tell which. " : null)
                    + Explanation,
        }.WithList(report, now, showAll, page, first: areMostMissing ? 0 : DatesShown);
    }

    /// <summary>Only what is known. Whether everything came back can't be told: what never reached the folder left no trace there.</summary>
    private static string? Recovery(HistoryFolderReport report)
    {
        var held = report.DatesHeld;
        var text = Join(
            report.IsRecoveryPending ? "This computer's data was lost or replaced by an older copy. Finalized records it had sent are taken back with the next complete sync. Until then, dates from before that aren't finalized automatically." : null,
            report.RecoveredCount > 0 ? $"{Dates(report.RecoveredCount)} {(report.RecoveredCount == 1 ? "was" : "were")} taken back from the folder after this computer's data was lost or replaced by an older copy. Records that had never reached the folder can't be." : null,
            held.Count > 0 ? $"{Dates(held.Count)} {(held.Count == 1 ? "has" : "have")} files whose record couldn't be taken back yet, and {(held.Count == 1 ? "isn't" : "aren't")} finalized again automatically: "
                + string.Join(", ", held.Take(DatesShown).Select(date => date.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates))) + (held.Count > DatesShown ? $" and {held.Count - DatesShown} more." : ".") : null);
        return text.Length == 0 ? null : text;
    }

    private const string Explanation = "This is about the copies in the sync folder. Nothing in History was changed, and nothing is repaired automatically.";

    /// <summary>What counts comes first, then what waits, what can't be checked and what was never seen, each with the latest date first; files without a date come last.</summary>
    private HistoryFolderCheckPresentation WithList(HistoryFolderReport report, DateTimeOffset now, bool showAll, int page, int first)
    {
        var groups = report.Findings.GroupBy(finding => finding.Date).OrderBy(date => date.Min(Rank)).ThenByDescending(date => date.Key)
            .Select(date => (Func<IEnumerable<HistoryFolderEntryPresentation>>)(() => date.OrderBy(Rank).Select((finding, index) =>
                Entry(finding, index == 0, now) with { SendDate = index == 0 && report.State == HistoryFolderCheckState.Done && date.Any(MayBeSentAgain) ? date.Key : null })))
            .Concat(report.UnknownNames.Select(name => (Func<IEnumerable<HistoryFolderEntryPresentation>>)(() => [WithoutDate(name)])))
            .ToList();
        page = showAll ? Math.Clamp(page, 0, Math.Max(0, (groups.Count - 1) / DatesPerPage)) : 0;
        var what = report.UnknownNames.Count == 0 ? Dates(groups.Count) : $"{groups.Count} dates and files";
        return this with
        {
            Entries = groups.Skip(page * DatesPerPage).Take(showAll ? DatesPerPage : first).SelectMany(group => group()).ToList(),
            ShowAllText = groups.Count <= first ? null : showAll ? "Show fewer" : $"Show all {what}",
            PageText = showAll && groups.Count > DatesPerPage ? $"{page * DatesPerPage + 1}–{Math.Min((page + 1) * DatesPerPage, groups.Count)} of {what}" : null,
            Page = page,
            HasNextPage = showAll && (page + 1) * DatesPerPage < groups.Count,
            CanSendAgain = report.State == HistoryFolderCheckState.Done && report.Findings.Any(MayBeSentAgain),
        };

        static bool MayBeSentAgain(HistoryFolderFinding finding) => finding is { IsCounted: true, Computer: null, IsPdfHere: true, Problem: not HistoryFolderProblem.OtherVersion };

        static int Rank(HistoryFolderFinding finding) => finding.Status switch
        {
            HistoryFolderFindingStatus.Confirmed or HistoryFolderFindingStatus.ConfirmedNotCheckable => 0,
            HistoryFolderFindingStatus.Waiting => 1,
            HistoryFolderFindingStatus.Unavailable => 2,
            _ => 3,
        };
    }

    /// <summary>The quiet line in History; null unless a problem is counted.</summary>
    public static string? HistoryLine(HistoryFolderReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.ProblemDateCount == 0 || report.CheckedAtUtc is not { } checkedAt ? null
            : $"Sync folder: {Dates(report.ProblemDateCount)} with a problem ({FileCount(report)})" + (report.State == HistoryFolderCheckState.Done ? string.Empty : $" on {Day(checkedAt)}, can't be checked now");
    }

    /// <summary>For the page of a date with a counted problem.</summary>
    public static string? DateNote(HistoryFolderReport report, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(report);
        var counted = report.Findings.Where(finding => finding.Date == date && finding.IsCounted).ToList();
        return counted.Count == 0 ? null : string.Join(" ", counted.Select(finding => What(finding)).Distinct()) + " Nothing in History was changed.";
    }

    private static HistoryFolderEntryPresentation Entry(HistoryFolderFinding finding, bool isFirst, DateTimeOffset now)
    {
        var date = finding.Date.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates);
        var file = finding.IsAboutPdf ? "PDF" : "record file";
        var (tag, text) = finding.Status switch
        {
            HistoryFolderFindingStatus.Unavailable => (
                "Can't be checked right now",
                (finding.Reason == HistoryFileUnchecked.TooSlow ? $"Reading the {file} took too long" : $"The {file} couldn't be opened")
                    + $", since {EasternTimestampFormat.DateAndTime(finding.SinceUtc)}. That doesn't mean it is damaged."
                    + (finding.Reason == HistoryFileUnchecked.Unavailable && now - finding.SinceUtc > TimeSpan.FromDays(1) ? " Is OneDrive running and signed in?" : string.Empty)),
            HistoryFolderFindingStatus.NeverSeen => (
                "Not seen here",
                (finding.Computer is { } from ? $"From computer {Short(from)}: " : string.Empty)
                    + "Recorded as synced, but not in the folder when it was first checked. It may never have been in this folder, or it was lost before; the app can't tell which."),
            HistoryFolderFindingStatus.Waiting => ("Being checked again", What(finding) + " Seen once so far."),
            HistoryFolderFindingStatus.ConfirmedNotCheckable when finding.Reason is not null => (Tag(finding), $"{What(finding)} First seen {Day(finding.SinceUtc)}; it can't be checked right now."),
            _ => (Tag(finding), $"{What(finding)} First seen {Day(finding.SinceUtc)}."),
        };
        return new HistoryFolderEntryPresentation(isFirst ? date : null, tag, text, finding.IsCounted, $"{date}, {tag}. {text}");
    }

    private static HistoryFolderEntryPresentation WithoutDate(string name)
    {
        const string text = "The name says neither date nor record, so the app doesn't know what this file is and doesn't check it.";
        return new HistoryFolderEntryPresentation(name, "Without a date", text, IsCounted: false, $"{name}, without a date. {text}");
    }

    private static string Tag(HistoryFolderFinding finding) => finding.Problem switch
    {
        HistoryFolderProblem.RecordMissing => "Not in the folder",
        HistoryFolderProblem.PdfMissing => "PDF not in the folder",
        HistoryFolderProblem.RecordUnusable => "Record file can't be used",
        HistoryFolderProblem.PdfIncomplete => "PDF incomplete",
        HistoryFolderProblem.PdfOfOtherVersion => "PDF of another version",
        HistoryFolderProblem.PdfUnknown => "PDF doesn't match",
        HistoryFolderProblem.EmptyFile => "File is empty",
        HistoryFolderProblem.PdfWithoutRecord => "PDF without its record",
        _ => "Another version",
    };

    private static string What(HistoryFolderFinding finding)
    {
        var owners = finding.Owners is { Count: > 0 } some
            ? string.Join(" and ", some.Select(owner => $"{owner.Date.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates)}{(owner.Computer is { } computer ? $" from computer {Short(computer)}" : string.Empty)}"))
            : null;
        var text = finding.Problem switch
        {
            HistoryFolderProblem.RecordMissing => (finding.IsPdfGone ? "The record file and its PDF were in the sync folder and aren't there any more." : "The record file was in the sync folder and isn't there any more.") + (finding.IsPdfHere ? " This computer has the record." : string.Empty),
            HistoryFolderProblem.PdfMissing => "The PDF isn't in the sync folder.",
            HistoryFolderProblem.RecordUnusable => "The record file in the sync folder can be read, but its content isn't valid." + (finding.IsPdfHere ? string.Empty : DateByName),
            HistoryFolderProblem.PdfIncomplete => "Only the first part of the PDF is in the sync folder.",
            HistoryFolderProblem.PdfOfOtherVersion => $"The file in the sync folder is the PDF of {owners}.",
            HistoryFolderProblem.PdfUnknown => "The PDF in the sync folder isn't the one this record was finalized with."
                + (finding.IsOwnerChecked ? " It belongs to no version known here." : " Whose it is wasn't checked yet.") + (finding.LooksComplete ? string.Empty : " It doesn't look complete."),
            HistoryFolderProblem.EmptyFile => $"The {(finding.IsAboutPdf ? "PDF" : "record file")} in the sync folder is empty. OneDrive may still be filling it.",
            HistoryFolderProblem.PdfWithoutRecord when finding.IsPdfGone => "A PDF without its record file was in the sync folder and isn't there any more." + DateByName,
            HistoryFolderProblem.PdfWithoutRecord => "A PDF is in the sync folder, its record file isn't."
                + (owners is not null ? $" It is the PDF of {owners}." : finding.IsOwnerChecked ? " Whose it is isn't known." : " Whose it is wasn't checked.") + DateByName,
            _ => "The file in the sync folder holds another version of this computer's record. That version isn't kept here.",
        };
        var isPdfWrong = finding.IsAboutPdf && finding.Problem is not HistoryFolderProblem.PdfWithoutRecord;
        return (finding.Computer is { } from ? $"From computer {Short(from)}: " : string.Empty) + text
            + (!isPdfWrong ? string.Empty : finding.IsPdfHere ? " This computer has the original PDF." : " The right PDF is not on this computer.");
    }

    private const string DateByName = " The date comes only from the file name.";

    private static string? Running(HistoryFolderReport report) => report.IsCheckedElsewhere
        ? report.IsRunning ? "Another window of the app is checking now. Its result is shown when it is done." : "Another window of the app was still checking after some minutes, so this one stopped waiting. This is the last result that was stored."
        : report.IsRunning ? "Checking now…" : null;

    private static string Problems(HistoryFolderReport report) => $"{Dates(report.ProblemDateCount)} with a problem · {FileCount(report)}";

    private static string FileCount(HistoryFolderReport report) => report.ProblemFileCount == 1 ? "1 file" : $"{report.ProblemFileCount} files";

    private static string? Waiting(HistoryFolderReport report) => report.WaitingDateCount == 0 ? null
        : $"{Dates(report.WaitingDateCount)} looked wrong once. A second look, at least 15 minutes later, decides whether that counts.";

    private static string Coverage(HistoryFolderReport report) => report.FileCount == 0 ? "no files there"
        : report.CheckedFileCount == report.FileCount ? $"all {report.FileCount} files checked"
        : $"{report.CheckedFileCount} of {report.FileCount} files checked";

    private static string? SetUpAnew(HistoryFolderReport report) => report.SetUpAnewAtUtc is { } day
        ? $"The sync folder was set up anew on {Day(day)}. What was in it before can't be checked."
        : null;

    private static string? Memory(HistoryFolderReport report) => report.MemoryProblem switch
    {
        HistoryFolderMemoryProblem.NotReadable => "What earlier checks had found could not be read on this computer, so everything is checked again.",
        HistoryFolderMemoryProblem.NotSaved => "This result could not be saved on this computer. After a restart, checking begins again.",
        _ => null,
    };

    private static string Join(params string?[] lines) => string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrEmpty(line)));

    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static string Dates(int count) => count == 1 ? "1 date" : $"{count} dates";

    private static string Files(int count, string one, string many) => count == 1 ? $"1 file {one}" : $"{count} files {many}";

    private static string Day(DateTimeOffset instant) => EasternTimeZone.ConvertFromUtc(instant).ToString("MMM d", PresentationCulture.UnitedStates);

    private static string Short(Guid computer) => computer.ToString()[..8];
}
