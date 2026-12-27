using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;

namespace Carowinds.Passdown.Ui.Tests.PersonalSync;

/// <summary>Phase 16E §26/§30: the Sync Now status line distinguishes History imported/exported/conflicts/incomplete from drafts/notes, without any new UI surface.</summary>
public class PersonalSyncResultPresentationTests
{
    [Fact]
    public void Format_HistoryItemsSynced_AppendsCombinedImportedAndExportedCount()
    {
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null,
            HistoryImportedCount: 2, HistoryExportedCount: 1);

        Assert.Contains("3 history items synced.", PersonalSyncResultPresentation.Format(result));
    }

    [Fact]
    public void Format_RecordsTakenBack_AreNamed() => Assert.Contains(
        "2 finalized records of this computer taken back from the sync folder.",
        PersonalSyncResultPresentation.Format(new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null, HistoryImportedCount: 2) { HistoryRecoveredCount = 2 }));

    /// <summary>After a lost database the other version isn't another device's.</summary>
    [Theory]
    [InlineData(true, "Changed on this computer on", "this computer sent earlier and no longer knows")]
    [InlineData(false, "Changed on another device on", "changed on another device at the same time")]
    public void AConflict_SaysWhoseVersionWaits(bool isOwn, string activity, string explanation)
    {
        var (id, at) = (Guid.NewGuid(), new DateTimeOffset(2026, 9, 9, 12, 0, 0, TimeSpan.Zero));
        var shown = ConflictDetailPresentation.ForNote(
            new SyncConflictSummary(SyncEntityType.OperationalNote, "note", "Synthetic", false, false, id, 1, at, at, false) { IsFromThisComputer = isOwn },
            new NoteConflictDetail(Guid.NewGuid(), null, null, false, false, id, at, false));
        Assert.StartsWith(activity, shown.RemoteActivityLabel, StringComparison.Ordinal);
        Assert.Contains(explanation, shown.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_OneHistoryItemSynced_UsesSingularWording()
    {
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null,
            HistoryImportedCount: 1);

        Assert.Contains("1 history item synced.", PersonalSyncResultPresentation.Format(result));
    }

    [Fact]
    public void Format_HistoryConflictsOfOnePass_AreNotReportedAsTheCount()
    {
        // A pass counts finalized items among its conflicts. What waits for a review is counted from the stored versions (FinalizedVersionReviewViewTests).
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, ConflictCount: 1, 0, 0, null, HistoryConflictCount: 1);
        var text = PersonalSyncResultPresentation.Format(result);
        Assert.DoesNotContain("conflict", text);
        Assert.Contains("1 finalized item in the folder not the same as on this computer.", text);

        text = PersonalSyncResultPresentation.Format(result with { ConflictCount = 3, HistoryConflictCount = 2 });
        Assert.Contains("1 conflict detected — not resolved automatically.", text);
        Assert.Contains("2 finalized items", text);
    }

    [Fact]
    public void Format_ChangesHeldBack_NamesTheFilesAndWhatToDo()
    {
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 1, 0, 1, 0, null) { HeldBackFiles = ["drafts/2026-09-09.json"] };

        var text = PersonalSyncResultPresentation.Format(result);

        Assert.Contains("Waiting to be sent: drafts/2026-09-09.json.", text);
        Assert.Contains("restore an earlier version", text);
    }

    [Fact]
    public void Format_HistoryIncomplete_AppendsWaitingForPdfCallout()
    {
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 0, 0, 0, 0, 0, 0, null,
            HistoryIncompleteCount: 2);

        Assert.Contains("2 history items waiting for their PDF.", PersonalSyncResultPresentation.Format(result));
    }

    [Fact]
    public void Format_NoHistoryActivity_OmitsEveryHistoryClause()
    {
        var result = new PersonalSyncResult(PersonalSyncOutcome.Completed, 1, 1, 1, 0, 0, 0, null);

        var text = PersonalSyncResultPresentation.Format(result);

        Assert.DoesNotContain("history", text);
    }
}
