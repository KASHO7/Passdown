using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>A result of the sync folder check, without a folder. It answers on the calling thread.</summary>
internal sealed class FakeHistoryFolderCheckService(HistoryFolderReport report) : IHistoryFolderCheckService
{
    public static readonly DateTimeOffset CheckedAt = new(2026, 10, 17, 14, 50, 0, TimeSpan.Zero);

    public event EventHandler? Changed;

    public int ManualChecks { get; private set; }

    /// <summary>What the next "Check Again" finds.</summary>
    public HistoryFolderReport? Next { get; set; }

    public static HistoryFolderReport Report(params HistoryFolderFinding[] findings) =>
        new(HistoryFolderCheckState.Done) { CheckedAtUtc = CheckedAt, FileCount = 424, CheckedFileCount = 424, KnownRecordCount = 212, Findings = findings };

    public static HistoryFolderFinding Finding(int daysBefore, HistoryFolderProblem? problem, HistoryFolderFindingStatus status = HistoryFolderFindingStatus.Confirmed) =>
        new(new DateOnly(2026, 10, 16).AddDays(-daysBefore), problem, status, CheckedAt.AddDays(-2), IsAboutPdf: problem is not (HistoryFolderProblem.RecordMissing or HistoryFolderProblem.RecordUnusable), IsPdfHere: true,
            Files: [$"{daysBefore}{(problem is HistoryFolderProblem.RecordMissing or HistoryFolderProblem.RecordUnusable ? ".json" : ".pdf")}"]);

    public void Set(HistoryFolderReport next)
    {
        report = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task<HistoryFolderReport> GetReportAsync(CancellationToken cancellationToken = default) => Task.FromResult(report);

    public int ChecksAfterRepair { get; private set; }

    public Task CheckAfterRepairAsync()
    {
        ChecksAfterRepair++;
        Set(Next ?? report);
        return Task.CompletedTask;
    }

    public Task CheckNowAsync()
    {
        ManualChecks++;
        Set(Next ?? report);
        return Task.CompletedTask;
    }

    public void Start()
    {
    }

    public void SyncStarting()
    {
    }

    public void SyncEnded(PersonalSyncOutcome? outcome)
    {
    }

    public void Stop()
    {
    }
}
