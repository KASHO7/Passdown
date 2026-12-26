using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>One thing found about a date. Only the first of a date has a <paramref name="DateText"/>.</summary>
public sealed record HistoryFolderEntryPresentation(string? DateText, string TagText, string Text, bool IsCounted, string AccessibleSummary);

/// <summary>
/// The line "History files in the sync folder" of Settings, and what History says of it. A result without problems is only given without a
/// condition when every file was checked; whatever wasn't checked stands beside the result.
/// </summary>
public sealed record HistoryFolderCheckPresentation(string Text, bool NeedsAttention, bool CanCheck)
{
    private const int DatesShown = 5;

    /// <summary>"All" ends here: the list isn't virtualized, and a thousand dates would keep the window busy for seconds.</summary>
    private const int MostDatesShown = 100;

    /// <summary>When it was checked, how much of it, and what is not a counted problem.</summary>
    public required string DetailText { get; init; }

    public string? ExplanationText { get; init; }

    public IReadOnlyList<HistoryFolderEntryPresentation> Entries { get; init; } = [];

    /// <summary>How many dates even the long list leaves out.</summary>
    public string? NotListedText { get; init; }

    /// <summary>Null when everything is shown anyway.</summary>
    public string? ShowAllText { get; init; }

    public bool HasEntries => Entries.Count > 0;

    public static HistoryFolderCheckPresentation Build(HistoryFolderReport report, DateTimeOffset now, bool showAll = false)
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
                    report.IsRunning ? "Checking now…" : report.State switch
                    {
                        HistoryFolderCheckState.FolderUnavailable => "The sync folder can't be read, or it isn't ready yet. Is OneDrive running and signed in?",
                        HistoryFolderCheckState.Failed => "Nothing is known about these files yet. This is tried again.",
                        _ => "This happens after the next sync.",
                    },
                    SetUpAnew(report), Memory(report)),
            };
        }

        var time = EasternTimestampFormat.DateAndTime(checkedAt);
        if (report.State != HistoryFolderCheckState.Done)
        {
            return new HistoryFolderCheckPresentation(report.State == HistoryFolderCheckState.Failed ? "The check didn't finish" : "Can't be checked right now", NeedsAttention: false, canCheck)
            {
                DetailText = Join(
                    report.IsRunning ? "Checking now…" : null,
                    (report.State == HistoryFolderCheckState.Failed ? "" : "The sync folder can't be read, or it isn't ready. ") + $"Last checked {time}: "
                        + (report.ProblemDateCount > 0 ? $"{Dates(report.ProblemDateCount)} with a problem." : $"no problems counted, {Coverage(report)}."),
                    Waiting(report), report.UnavailableDateCount > 0 ? $"{Dates(report.UnavailableDateCount)} couldn't be checked then." : null,
                    report.State == HistoryFolderCheckState.Failed ? "This is tried again." : "Is OneDrive running and signed in? The check goes on by itself when the folder is back.",
                    SetUpAnew(report), Memory(report)),
            };
        }

        var problems = report.ProblemDateCount;
        var areMostMissing = problems > 0 && report.AreMostMissing;
        var dates = report.Findings.GroupBy(finding => finding.Date).ToList();
        var shown = showAll ? MostDatesShown : areMostMissing ? 0 : DatesShown;
        return new HistoryFolderCheckPresentation(
            areMostMissing ? "Most History files aren't in the folder"
                : problems > 0 ? $"{Dates(problems)} with a problem"
                : report.WaitingDateCount > 0 ? "Being checked again"
                : report.FileCount == 0 && report.IsComplete ? "No History files in the folder"
                : report.IsComplete ? now - checkedAt > TimeSpan.FromDays(1) ? "No problems found when last checked" : "No problems found"
                : "No problems in the files checked so far",
            NeedsAttention: problems > 0, canCheck)
        {
            DetailText = Join(
                report.IsRunning ? "Checking now…" : null,
                (areMostMissing ? $"{report.MissingRecordCount} of {report.KnownRecordCount} known records are missing. " : null) + Sentence($"{Coverage(report)} · Checked {time}"),
                now - checkedAt > TimeSpan.FromDays(1) ? "This result is more than a day old." : null,
                Waiting(report), report.UnavailableDateCount > 0 ? $"{Dates(report.UnavailableDateCount)} can't be checked right now." : null,
                report.CloudOnlyCount > 0 ? $"{Files(report.CloudOnlyCount, "is", "are")} only in OneDrive and not opened, so that nothing is downloaded." : null,
                report.TooLargeCount > 0 ? $"{Files(report.TooLargeCount, "is", "are")} too large to check." : null,
                report.NewerVersionCount > 0 ? $"{Files(report.NewerVersionCount, "needs", "need")} a newer version of the app." : null,
                report.DatesNeverSeenCount > 0 ? $"{Dates(report.DatesNeverSeenCount)}: recorded as synced, but no check has seen the files in this folder." : null,
                report.DatesNotHereCount > 0 ? $"{Dates(report.DatesNotHereCount)} {(report.DatesNotHereCount == 1 ? "is" : "are")} in the folder but not on this computer, although this computer sent them. Nothing is taken back by itself." : null,
                SetUpAnew(report), Memory(report)),
            ExplanationText = problems == 0 ? null
                : (areMostMissing ? "OneDrive may not have finished, or files were moved or deleted; the app can't tell which. " : null)
                    + "This is about the copies in the sync folder. Nothing in History was changed, and nothing is repaired automatically.",
            Entries = dates.Take(shown).SelectMany(date => date.Select((finding, index) => Entry(finding, index == 0, now))).ToList(),
            ShowAllText = showAll && (areMostMissing || dates.Count > DatesShown) ? "Show fewer" : dates.Count > shown ? dates.Count > MostDatesShown ? $"Show the latest {MostDatesShown} of {dates.Count} dates" : $"Show all {Dates(dates.Count)}" : null,
            NotListedText = showAll && dates.Count > shown ? $"{Dates(dates.Count - shown)} before these are counted, but not listed here." : null,
        };
    }

    /// <summary>The quiet line in History; null unless a problem is counted.</summary>
    public static string? HistoryLine(HistoryFolderReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.ProblemDateCount == 0 || report.CheckedAtUtc is not { } checkedAt ? null
            : $"Sync folder: {Dates(report.ProblemDateCount)} with a problem" + (report.State == HistoryFolderCheckState.Done ? string.Empty : $" on {Day(checkedAt)}, can't be checked now");
    }

    /// <summary>For the page of a date with a counted problem.</summary>
    public static string? DateNote(HistoryFolderReport report, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(report);
        var counted = report.Findings.Where(finding => finding.Date == date && finding.Status is HistoryFolderFindingStatus.Confirmed or HistoryFolderFindingStatus.ConfirmedNotCheckable).ToList();
        return counted.Count == 0 ? null : string.Join(" ", counted.Select(finding => What(finding)).Distinct()) + " Nothing in History was changed.";
    }

    private static HistoryFolderEntryPresentation Entry(HistoryFolderFinding finding, bool isFirst, DateTimeOffset now)
    {
        var date = finding.Date.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates);
        var file = finding.IsAboutPdf ? "PDF" : "record file";
        var isCounted = finding.Status is HistoryFolderFindingStatus.Confirmed or HistoryFolderFindingStatus.ConfirmedNotCheckable;
        var (tag, text) = finding.Status switch
        {
            HistoryFolderFindingStatus.Unavailable => (
                "Can't be checked right now",
                (finding.Reason == HistoryFileUnchecked.TooSlow ? $"Reading the {file} took too long" : $"The {file} couldn't be opened")
                    + $", since {EasternTimestampFormat.DateAndTime(finding.SinceUtc)}. That doesn't mean it is damaged."
                    + (finding.Reason == HistoryFileUnchecked.Unavailable && now - finding.SinceUtc > TimeSpan.FromDays(1) ? " Is OneDrive running and signed in?" : string.Empty)),
            HistoryFolderFindingStatus.Waiting => ("Being checked again", What(finding) + " Seen once so far."),
            HistoryFolderFindingStatus.ConfirmedNotCheckable when finding.Reason is not null => (Tag(finding), $"{What(finding)} First seen {Day(finding.SinceUtc)}; it can't be checked right now."),
            _ => (Tag(finding), $"{What(finding)} First seen {Day(finding.SinceUtc)}."),
        };
        return new HistoryFolderEntryPresentation(isFirst ? date : null, tag, text, isCounted, $"{date}, {tag}. {text}");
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
            HistoryFolderProblem.RecordMissing => "The record file was in the sync folder and isn't there any more." + (finding.IsPdfHere ? " This computer has the record." : string.Empty),
            HistoryFolderProblem.PdfMissing => "The PDF isn't in the sync folder.",
            HistoryFolderProblem.RecordUnusable => "The record file in the sync folder can be read, but its content isn't valid.",
            HistoryFolderProblem.PdfIncomplete => "Only the first part of the PDF is in the sync folder.",
            HistoryFolderProblem.PdfOfOtherVersion => $"The file in the sync folder is the PDF of {owners}.",
            HistoryFolderProblem.PdfUnknown => "The PDF in the sync folder isn't the one this record was finalized with."
                + (finding.IsOwnerChecked ? " It belongs to no version known here." : " Whose it is wasn't checked yet.") + (finding.LooksComplete ? string.Empty : " It doesn't look complete."),
            HistoryFolderProblem.EmptyFile => $"The {(finding.IsAboutPdf ? "PDF" : "record file")} in the sync folder is empty. OneDrive may still be filling it.",
            HistoryFolderProblem.PdfWithoutRecord => "A PDF is in the sync folder, its record file isn't."
                + (owners is not null ? $" It is the PDF of {owners}." : finding.IsOwnerChecked ? " Whose it is isn't known." : " Whose it is wasn't checked."),
            _ => "The file in the sync folder holds another version of this computer's record. That version isn't kept here.",
        };
        var isPdfWrong = finding.IsAboutPdf && finding.Problem is not HistoryFolderProblem.PdfWithoutRecord;
        return (finding.Computer is { } from ? $"From computer {Short(from)}: " : string.Empty) + text
            + (!isPdfWrong ? string.Empty : finding.IsPdfHere ? " This computer has the original PDF." : " The right PDF is not on this computer.");
    }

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
