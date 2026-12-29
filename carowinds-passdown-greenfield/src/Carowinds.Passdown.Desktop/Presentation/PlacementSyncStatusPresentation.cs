using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// Phase 43D4: what Settings → Placement Sync says about <see cref="PlacementSyncOverview"/>. It speaks only of this computer and the
/// folder on it: the app can't see whether a cloud service sent the files, or whether another computer has them.
/// </summary>
/// <param name="Detail">One or two plain sentences, or null.</param>
public sealed record PlacementSyncStatusPresentation(string Text, string? Detail, bool IsProblem, bool NeedsAttention, string? LastText)
{
    private const string CloudNote = "OneDrive or your cloud service sends the files to your other computers; this app can't see whether that happened.";

    public static PlacementSyncStatusPresentation Build(PlacementSyncOverview overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var last = overview.LastCompletedUtc is { } at
            ? $"Last local synchronization: {EasternTimeZone.ConvertFromUtc(at).ToString("MMM d, h:mm tt 'ET'", PresentationCulture.UnitedStates)}"
            : null;
        var (text, detail, isProblem, needsAttention) = overview.Activity switch
        {
            PlacementSyncActivity.Disabled when overview.IsSettingUnreadable =>
                ("Disabled", "The saved choice on this computer couldn't be read, so Placement Sync stays off until you turn it on again. No placement data was changed.", false, true),
            PlacementSyncActivity.Disabled => ("Disabled", overview.Conflicts > 0
                ? $"{PlacementSyncPresentation.Count(overview.Conflicts.Value, "conflict")} {(overview.Conflicts == 1 ? "is" : "are")} kept. Turn Placement Sync on to review {(overview.Conflicts == 1 ? "it" : "them")}."
                : null, false, false),
            PlacementSyncActivity.TurningOff when overview.IsOffSaved =>
                ("Turning off", "The choice is saved. A file that was already being written is finishing; nothing new is synchronized.", false, false),
            PlacementSyncActivity.TurningOff => ("Turning off", "Nothing new is synchronized. The choice is being saved.", false, false),
            PlacementSyncActivity.SetupRequired => ("Setup required", "Choose a folder, then compare and confirm.", false, true),
            PlacementSyncActivity.Ready => ("Ready", "Synchronizes by itself while the app is open.", false, false),
            PlacementSyncActivity.Synchronizing => ("Synchronizing", null, false, false),
            PlacementSyncActivity.LocalComplete => ("Local synchronization complete", $"This computer and the sync folder on it agree. {CloudNote}", false, false),
            PlacementSyncActivity.ChangesWaiting => ("Changes waiting to synchronize", "They are saved on this computer and go to the sync folder shortly.", false, false),
            PlacementSyncActivity.DestinationUnavailable when overview.LastStatus == PlacementSyncStatus.FolderUnreadable =>
                ("Destination unavailable", "The file that identifies the sync folder (manifest.json) is missing or damaged. Placement keeps working and nothing is shared until the file is back; it is tried again by itself.", true, false),
            PlacementSyncActivity.DestinationUnavailable => ("Destination unavailable", "The sync folder can't be used right now. Placement keeps working, nothing is lost, and it is tried again by itself.", true, false),
            PlacementSyncActivity.ConfirmationRequired when overview.ManyDatesToken is not null =>
                ("Confirmation required", "Synchronizing would replace names on more than 20 dates. Nothing was changed yet.", false, true),
            PlacementSyncActivity.ConfirmationRequired => ("Confirmation required", "The sync folder isn't as it was when you confirmed it. Nothing is shared until you compare and confirm again.", false, true),
            PlacementSyncActivity.ConflictsNeedReview => ("Conflicts need review",
                $"{ConflictsText(overview)} Until then each computer keeps its own value; everything else is synchronized.", false, true),
            PlacementSyncActivity.RecoveryRequired => ("Recovery required", "A backup is only partly restored on this computer. Finish restoring it first; nothing is compared or shared until then.", true, false),
            PlacementSyncActivity.Interrupted => ("Synchronization interrupted", "A file was in use or couldn't be written. Nothing is lost; it continues by itself.", true, false),
            _ => ("Synchronization failed", overview.LastStatus is { } status ? $"{PlacementSyncPresentation.Problem(status).Title}. {PlacementSyncPresentation.Problem(status).Text}" : null, true, false),
        };
        if (overview is { SkippedFiles: > 0, Activity: PlacementSyncActivity.LocalComplete or PlacementSyncActivity.ChangesWaiting or PlacementSyncActivity.ConflictsNeedReview })
        {
            // Another computer's changes may be in them, so nothing may read as if everything were here.
            var files = $"{PlacementSyncPresentation.Count(overview.SkippedFiles, "file")} in the sync folder couldn't be used, so changes from another computer may be missing here. "
                + (overview.IsUpdateNeeded ? "Another computer uses a newer version of the app: update this one."
                    : "It is tried again by itself. If this stays, open the app on your other computers.");
            (text, detail) = overview.Activity switch
            {
                PlacementSyncActivity.LocalComplete => (overview.IsUpdateNeeded ? "Update needed" : "Some files couldn't be used", files),
                PlacementSyncActivity.ConflictsNeedReview => (text, $"{ConflictsText(overview)} Until then each computer keeps its own value. {files}"),
                _ => (text, $"{detail} {files}"),
            };
            needsAttention |= overview.IsUpdateNeeded;
        }

        if (overview.IsSettingUnsaved)
        {
            detail = overview.IsEnabled || overview.Activity is not (PlacementSyncActivity.Disabled or PlacementSyncActivity.TurningOff)
                ? $"{detail} The choice couldn't be saved on this computer.".TrimStart()
                : "It stays off until you close the app, but the choice couldn't be saved on this computer, so it may be on again after a restart. Saving is tried again; make sure this computer has free space.";
            needsAttention = true;
        }

        return new PlacementSyncStatusPresentation(text, detail, isProblem, needsAttention && !isProblem, last);
    }

    private static string ConflictsText(PlacementSyncOverview overview) =>
        $"{PlacementSyncPresentation.Count(overview.Conflicts ?? 1, "synchronization conflict")} {(overview.Conflicts is null or 1 ? "needs" : "need")} review.";
}
