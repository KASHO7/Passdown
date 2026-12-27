using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Services;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>Answers of "Send Again", without a folder.</summary>
internal sealed class FakeHistoryFolderRepairService(HistoryRepairPlan plan) : IHistoryFolderRepairService, ILocalFolderLauncher
{
    public List<DateOnly?> Asked { get; } = [];

    public List<HistoryRepairPlan> Confirmed { get; } = [];

    public Func<HistoryRepairItem, HistoryRepairResult> Answer { get; set; } = item => new HistoryRepairResult(item, HistoryRepairOutcome.Repaired, null, item.Files.Select(file => file.Name).ToList(), 0);

    public Exception? Exception { get; set; }

    public KeptHistoryFilesInfo Kept { get; set; } = new("/kept", 0, 0, 50L * 1024 * 1024);

    public bool CanOpen { get; set; } = true;

    public List<string> Opened { get; } = [];

    public static HistoryRepairItem Item(int daysBefore, params (string Ending, HistoryRepairAction Action)[] files) => new(
        $"{daysBefore}", new DateOnly(2026, 10, 16).AddDays(-daysBefore), files.Select(file => new HistoryRepairFile($"{daysBefore}.{file.Ending}", file.Action, file.Action == HistoryRepairAction.Add ? null : "00", 1)).ToList());

    public static HistoryRepairItem Refused(int daysBefore, HistoryRepairReason reason, Guid? computer = null) => new($"{daysBefore}", new DateOnly(2026, 10, 16).AddDays(-daysBefore), [], reason, computer);

    public static HistoryRepairPlan Plan(params HistoryRepairItem[] items) => new("/sync", Guid.NewGuid(), items);

    public Task<HistoryRepairPlan> PreviewAsync(DateOnly? date, CancellationToken cancellationToken = default)
    {
        Asked.Add(date);
        return Task.FromResult(plan);
    }

    public Task<IReadOnlyList<HistoryRepairResult>> RepairAsync(HistoryRepairPlan confirmed, CancellationToken cancellationToken = default)
    {
        Confirmed.Add(confirmed);
        return Exception is { } failure ? Task.FromException<IReadOnlyList<HistoryRepairResult>>(failure)
            : Task.FromResult<IReadOnlyList<HistoryRepairResult>>(confirmed.Items.Where(item => item.IsPossible).Select(Answer).ToList());
    }

    public Task<KeptHistoryFilesInfo> GetKeptFilesAsync(CancellationToken cancellationToken = default) => Task.FromResult(Kept);

    public Task<bool> OpenAsync(string folder)
    {
        Opened.Add(folder);
        return Task.FromResult(CanOpen);
    }
}
