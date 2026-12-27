using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

public sealed record HistoryRepairEntryPresentation(string DateText, string TagText, string Text, bool NeedsAttention)
{
    public string AccessibleSummary => $"{DateText}, {TagText}. {Text}";
}

/// <summary>"Send Again" in Settings: first what would happen to every file, then what did.</summary>
/// <param name="ConfirmText">Null when there is nothing to confirm: a result, or nothing that could be sent.</param>
public sealed record HistoryRepairPresentation(string Title, string Text, IReadOnlyList<HistoryRepairEntryPresentation> Entries, string? ConfirmText = null)
{
    /// <summary>The list isn't virtualized. What doesn't fit has its turn the next time.</summary>
    public const int RecordsAtOnce = 100;

    public string CloseText => ConfirmText is null ? "Close" : "Cancel";

    /// <summary>What a confirmation is about: at most <see cref="RecordsAtOnce"/> records that can be sent, then those that can't.</summary>
    public static HistoryRepairPlan Limit(HistoryRepairPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan with { Items = [.. plan.Items.Where(item => item.IsPossible).Take(RecordsAtOnce), .. plan.Items.Where(item => !item.IsPossible)] };
    }

    /// <param name="plan">Already limited.</param>
    /// <param name="possibleInAll">How many could be sent without the limit.</param>
    public static HistoryRepairPresentation Preview(HistoryRepairPlan plan, int possibleInAll)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Reason is { } nothing)
        {
            return new HistoryRepairPresentation("Can't send again right now", Why(nothing, null), []);
        }

        var possible = plan.Items.Count(item => item.IsPossible);
        var refused = plan.Items.Count - possible;
        if (plan.Items.Count == 0)
        {
            return new HistoryRepairPresentation("Nothing to send again", "The last check counted no problem here. A problem counts after a second look.", []);
        }

        var keeps = plan.Items.SelectMany(item => item.Files).Any(file => file.Action == HistoryRepairAction.KeepThenReplace);
        var text = string.Join(" ", new[]
        {
            possible == 0 ? "Nothing is changed." : "The files named here are written to the sync folder from the originals on this computer. Nothing in History changes.",
            possible < possibleInAll ? $"These are the first {possible} of {possibleInAll}; the others can be sent afterwards." : null,
            possible > 0 && refused > 0 ? $"{Records(refused)} can't be sent and {(refused == 1 ? "stays" : "stay")} as {(refused == 1 ? "it is" : "they are")}." : null,
            keeps ? "Kept files are only on this computer. The app never removes them." : null,
        }.OfType<string>());
        return new HistoryRepairPresentation(
            possible == 0 ? "Can't be sent again" : $"Send {Records(possible)} again?", text, Shown(plan.Items.Select(Entry).ToList()), possible == 0 ? null : $"Send {Records(possible)}");
    }

    public static HistoryRepairPresentation Working(int records) => new($"Sending {Records(records)} again…", "Please leave the app open.", []);

    public static HistoryRepairPresentation Result(IReadOnlyList<HistoryRepairResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var sent = results.Count(result => result.Outcome == HistoryRepairOutcome.Repaired);
        var failed = results.Count(result => result.Outcome == HistoryRepairOutcome.Failed);
        var refused = results.Count - sent - failed;
        var kept = results.Sum(result => result.KeptCount);
        var text = string.Join(" ", new[]
        {
            sent > 0 ? $"{Records(sent)} written and read back." : null,
            refused > 0 ? $"{Records(refused)} not sent; {(refused == 1 ? "its files are" : "their files are")} as they were." : null,
            failed > 0 ? $"{Records(failed)} not finished; send {(failed == 1 ? "it" : "them")} again after the next check." : null,
            kept > 0 ? $"{(kept == 1 ? "1 file was" : $"{kept} files were")} kept on this computer first." : null,
        }.OfType<string>());
        return new HistoryRepairPresentation(
            sent == results.Count ? $"{Records(sent)} sent again" : $"{sent} of {Records(results.Count)} sent again", text,
            results.OrderBy(result => result.Outcome == HistoryRepairOutcome.Repaired).Select(Entry).ToList());
    }

    /// <summary>The line about the folder for kept files; null while there is nothing in it.</summary>
    public static string? KeptFiles(KeptHistoryFilesInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var limit = Megabytes(info.LimitBytes);
        return info.FileCount switch
        {
            null => "The folder with files kept before they were replaced can't be read right now.",
            0 => null,
            { } count => $"{(count == 1 ? "1 file" : $"{count} files")} kept before being replaced, {Megabytes(info.Bytes)} of {limit} MB. They are only on this computer, and the app never removes them. "
                + "When the space is used up, records that need it aren't sent again until you move files somewhere else.",
        };

        static string Megabytes(long bytes) => bytes is > 0 and < 104858 ? "less than 0.1" : (bytes / 1048576d).ToString("0.#", PresentationCulture.UnitedStates);
    }

    /// <summary>What can be sent comes first and is always complete; of a long list of others the rest is only counted.</summary>
    private static List<HistoryRepairEntryPresentation> Shown(List<HistoryRepairEntryPresentation> entries) => entries.Count <= 2 * RecordsAtOnce ? entries
        : [.. entries.Take(2 * RecordsAtOnce), new HistoryRepairEntryPresentation($"{entries.Count - (2 * RecordsAtOnce)} more", "Can't be sent", "Their files stay as they are.", true)];

    private static HistoryRepairEntryPresentation Entry(HistoryRepairItem item) => item.Reason is { } reason
        ? new HistoryRepairEntryPresentation(Date(item), "Can't be sent", Why(reason, item.Computer), true)
        : new HistoryRepairEntryPresentation(
            Date(item), item.Files.All(file => file.Action == HistoryRepairAction.Add) ? "Will be added" : "Will be replaced", string.Join(" ", item.Files.Select(file => (IsPdf(file.Name), file.Action) switch
            {
                (true, HistoryRepairAction.Add) => "The PDF is added.",
                (true, HistoryRepairAction.Replace) => "The PDF there is empty or cut off. It is replaced, and nothing is lost.",
                (true, _) => "The PDF there is made safe on this computer first, then replaced.",
                (_, HistoryRepairAction.Add) => "The record file is added.",
                (_, HistoryRepairAction.Replace) => "The record file there is empty. It is replaced, and nothing is lost.",
                _ => "The record file there is made safe on this computer first, then replaced.",
            })), false);

    private static HistoryRepairEntryPresentation Entry(HistoryRepairResult result)
    {
        var kept = result.KeptCount == 0 ? string.Empty : result.KeptCount == 1 ? " What was there is kept on this computer." : " Both files that were there are kept on this computer.";
        return result.Outcome switch
        {
            HistoryRepairOutcome.Repaired => new HistoryRepairEntryPresentation(
                Date(result.Item), "Sent again", (result.Written.Count == 2 ? "The PDF and the record file are right." : IsPdf(result.Written[0]) ? "The PDF is right." : "The record file is right.") + kept, false),
            HistoryRepairOutcome.Refused => new HistoryRepairEntryPresentation(Date(result.Item), "Not sent", Why(result.Reason!.Value, result.Item.Computer) + kept, true),
            _ => new HistoryRepairEntryPresentation(
                Date(result.Item), "Not finished", (result.Written.Count > 0 ? "The PDF was written, the record file wasn't finished. " : string.Empty) + Why(result.Reason!.Value, null) + kept, true),
        };
    }

    private static string Why(HistoryRepairReason reason, Guid? computer) => reason switch
    {
        HistoryRepairReason.FolderNotUsable => "The sync folder can't be used, or it isn't the folder that was checked. The folder status in Settings says why.",
        HistoryRepairReason.Busy => "The files are being checked at the moment. Try again when that is done.",
        HistoryRepairReason.NotChecked => "There is no stored result of a check of this folder. Use Check Again first.",
        HistoryRepairReason.OtherComputer => computer is { } from ? $"The record is from computer {from.ToString()[..8]}. Only that computer can send it again." : "The record is from another computer. Only that computer can send it again.",
        HistoryRepairReason.OtherVersion => "Another valid version of this record belongs or belonged in this place. It is never replaced.",
        HistoryRepairReason.NewerFormat => "The file was written by a newer version of the app. Update this computer first.",
        HistoryRepairReason.OriginalNotHere => "This computer doesn't have the original.",
        HistoryRepairReason.OriginalDamaged => "The original on this computer doesn't match its own checksum, so it isn't sent.",
        HistoryRepairReason.NotSentYet => "This record hasn't been sent yet. The next sync does that.",
        HistoryRepairReason.CloudOnly => "The file is only in OneDrive. Choose \"Always keep on this device\" for it in OneDrive, then use Check Again.",
        HistoryRepairReason.Unreadable => "A file couldn't be read, so it isn't known what would be replaced.",
        HistoryRepairReason.TooLarge => "The file there is too large to be kept, so it isn't replaced.",
        HistoryRepairReason.Changed => "A file has changed since it was checked. Use Check Again.",
        HistoryRepairReason.AlreadyRight => "The files are right by now.",
        HistoryRepairReason.NoRoom => "There is no room left for the file that would have to be kept. Move kept files somewhere else first.",
        HistoryRepairReason.CouldNotKeep => "The file there couldn't be kept on this computer, so it wasn't replaced.",
        HistoryRepairReason.CouldNotWrite => "Writing to the sync folder didn't work.",
        _ => "What was written couldn't be read back as the original.",
    };

    private static bool IsPdf(string name) => name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    private static string Date(HistoryRepairItem item) => item.Date.ToString("dddd, MMMM d, yyyy", PresentationCulture.UnitedStates);

    private static string Records(int count) => count == 1 ? "1 record" : $"{count} records";
}
