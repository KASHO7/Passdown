using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>Display text for one <see cref="PersonalSyncResult"/> (Phase 16C §26, Phase 16E §26/§30) — a simple counts line, plus conflict callouts when present. No resolution controls for History conflicts; those require manual/admin review (spec §13/§30).</summary>
public static class PersonalSyncResultPresentation
{
    public static string Format(PersonalSyncResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        switch (result.Outcome)
        {
            case PersonalSyncOutcome.AlreadyRunning:
                return "A sync pass is already running.";
            case PersonalSyncOutcome.Disabled:
                return "Personal Sync is off.";
            case PersonalSyncOutcome.NotConfigured:
                return "Choose a folder before syncing.";
            case PersonalSyncOutcome.FolderUnavailable:
                return result.Message is { Length: > 0 } unavailableDetail ? $"Sync folder unavailable: {unavailableDetail}" : "Sync folder unavailable.";
            case PersonalSyncOutcome.Paused:
                return "Sync is paused. Nothing was sent or received.";
            case PersonalSyncOutcome.ConfigurationError:
                return result.Message is { Length: > 0 } configDetail ? $"Sync configuration error: {configDetail}" : "Sync configuration error.";
            case PersonalSyncOutcome.Completed:
                var summary = $"Synced: {result.ImportedCount} imported, {result.ExportedCount} exported, {result.UnchangedCount} unchanged.";
                // Finalized items are part of ConflictCount, but nothing to resolve: see below.
                var conflicts = result.ConflictCount - result.HistoryConflictCount;
                if (conflicts > 0)
                {
                    summary += $" {conflicts} conflict{(conflicts == 1 ? "" : "s")} detected — not resolved automatically.";
                }
                if (result.MalformedCount > 0)
                {
                    summary += $" {result.MalformedCount} file{(result.MalformedCount == 1 ? "" : "s")} could not be read.";
                }
                if (result.IoFailureCount > 0)
                {
                    summary += $" {result.IoFailureCount} write{(result.IoFailureCount == 1 ? "" : "s")} failed and will retry next time.";
                }
                if (result.HeldBackCount > 0)
                {
                    summary += $" {result.HeldBackText}";
                }
                var historySynced = result.HistoryImportedCount + result.HistoryExportedCount;
                if (historySynced > 0)
                {
                    summary += $" {historySynced} history item{(historySynced == 1 ? "" : "s")} synced.";
                }
                if (result.HistoryRecoveredCount > 0)
                {
                    summary += $" {result.HistoryRecoveredCount} finalized record{(result.HistoryRecoveredCount == 1 ? "" : "s")} of this computer taken back from the sync folder.";
                }
                // What this pass found in the folder: versions with other or the same content, reviewed or not, and PDFs that aren't the declared
                // ones, also of this computer's own records. What waits for a review is counted from the database (Settings, "Finalized History").
                if (result.HistoryConflictCount > 0)
                {
                    summary += $" {result.HistoryConflictCount} finalized item{(result.HistoryConflictCount == 1 ? "" : "s")} in the folder not the same as on this computer.";
                }
                if (result.HistoryIncompleteCount > 0)
                {
                    summary += $" {result.HistoryIncompleteCount} history item{(result.HistoryIncompleteCount == 1 ? "" : "s")} waiting for their PDF.";
                }
                // Phase 26: observations, never "price changes" — one new observation can confirm a known price.
                if (result.PriceObservationsMergedCount > 0)
                {
                    summary += $" {OfficialPriceHistorySummary.MergedText(result.PriceObservationsMergedCount)}";
                }
                if (result.PriceObservationsSkippedCount > 0)
                {
                    summary += $" {OfficialPriceHistorySummary.SkippedText(result.PriceObservationsSkippedCount)}";
                }
                return summary;
            default:
                throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, null);
        }
    }
}
