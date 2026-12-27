using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using static Carowinds.Passdown.Infrastructure.Tests.PersonalSync.FinalizedVersionReviewTests;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>What shows that a file was in this folder, what keeps a counted problem counted, and two instances of the app (corrections of 2026-12-26).</summary>
public sealed partial class HistoryFolderCheckTests
{
    // ----- Was it here? -----

    [Fact]
    public async Task SentAfterTheFirstCheck_AndGoneBeforeTheNext_IsMissing()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        await pc.Records.AddAsync(Record(Text(5), 5));
        await SyncAsync(pc);
        Remove(pc, 5, record: true, pdf: true);

        var finding = await AssertCountsAfterASecondLookAsync(pc, HistoryFolderProblem.RecordMissing);

        Assert.Equal((Day.AddDays(5), true, true, null), (finding.Date, finding.IsPdfGone, finding.IsPdfHere, finding.Computer));
        Assert.Equal((1, 2), ((await pc.Service.GetReportAsync()).ProblemDateCount, (await pc.Service.GetReportAsync()).ProblemFileCount));
    }

    [Fact]
    public async Task SentAfterTheFirstCheck_AndGoneOneByOne_AreTwoFiles()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        await pc.Records.AddAsync(Record(Text(5), 5));
        await SyncAsync(pc);
        Remove(pc, 5, record: false, pdf: true); // before any check has listed it
        await CheckAsync(pc);
        Remove(pc, 5, record: true, pdf: false);
        await LaterAsync(pc);

        var report = await LaterAsync(pc);
        Assert.Equal((1, 2), (report.ProblemDateCount, report.ProblemFileCount));
    }

    [Fact]
    public async Task ARecordNotFoundAtFirst_ThatTurnsUp_SaysNothingAboutItsPdf()
    {
        var pc = await SentAsync(days: 2);
        var (json, record) = (Json(pc, 0), File.ReadAllBytes(Json(pc, 0)));
        Remove(pc, 0, record: true, pdf: true);
        await CheckAsync(pc);
        File.WriteAllBytes(json, record);
        await CheckAsync(pc);
        File.Delete(json);

        Assert.False((await AssertCountsAfterASecondLookAsync(pc, HistoryFolderProblem.RecordMissing)).IsPdfGone);
    }

    [Fact]
    public async Task ReceivedAfterTheFirstCheck_AndGoneBeforeTheNext_IsMissing()
    {
        var (a, b) = (Start("a", A), Start("b", B));
        await b.Records.AddAsync(Record(Text(1), 1));
        await SyncAsync(b);
        await CheckAsync(b);
        await a.Records.AddAsync(Record(Text()));
        await SyncAsync(a);
        await SyncAsync(b); // B takes A's record
        Remove(b, 0, record: true, pdf: true);

        Assert.Equal(A, (await AssertCountsAfterASecondLookAsync(b, HistoryFolderProblem.RecordMissing)).Computer);
    }

    [Theory]
    [InlineData("only in the cloud")]
    [InlineData("not reached")]
    [InlineData("unreadable")]
    public async Task AFileThatWasOnlyListed_IsMissingWhenItGoes(string why)
    {
        var pc = why == "not reached" ? await SentAsync(days: 4, largest => new HistoryFolderCheckLimits { BytesPerCheck = largest }) : await SentAsync(days: 4);
        var names = Enumerable.Range(0, 4).SelectMany(day => new[] { Path.GetFileName(Json(pc, day)), Path.GetFileName(Pdf(pc, day)) });
        if (why != "not reached")
        {
            (why == "unreadable" ? pc.Reader.Unreadable : pc.Reader.CloudOnly).UnionWith(names);
        }

        await CheckAsync(pc);
        var day = Enumerable.Range(0, 4).First(day => !pc.Reader.Opened.Contains(Path.GetFileName(Json(pc, day))));
        Remove(pc, day, record: true, pdf: true);
        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal((1, 2, 0), (report.ProblemDateCount, report.ProblemFileCount, report.DatesNeverSeenCount));
        Assert.Equal((Day.AddDays(day), HistoryFolderProblem.RecordMissing), report.Findings.Where(finding => finding.IsCounted).Select(finding => (finding.Date, finding.Problem!.Value)).Single());
    }

    [Fact]
    public async Task GoneBeforeTheFirstCheck_IsNamedAndNotCounted_UntilItIsSeen()
    {
        var pc = await SentAsync(days: 3);
        var (json, record, pdf) = (Json(pc, 1), File.ReadAllBytes(Json(pc, 1)), File.ReadAllBytes(Pdf(pc, 1)));
        Remove(pc, 1, record: true, pdf: true);
        for (var check = 0; check < 5; check++)
        {
            var report = await LaterAsync(pc);
            Assert.Equal((0, 0, 1, false), (report.ProblemDateCount, report.WaitingDateCount, report.DatesNeverSeenCount, report.IsComplete));
            Assert.Equal((Day.AddDays(1), HistoryFolderFindingStatus.NeverSeen), (Assert.Single(report.Findings).Date, report.Findings[0].Status));
            pc = Restart(pc);
        }

        File.WriteAllBytes(json, record); // it turns up, and from then on it is known to have been here
        File.WriteAllBytes(Path.ChangeExtension(json, ".pdf"), pdf);
        Assert.True((await CheckAsync(pc)).IsComplete);
        Remove(pc, 1, record: true, pdf: true);
        await AssertCountsAfterASecondLookAsync(pc, HistoryFolderProblem.RecordMissing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterLostSettings_TheSameFolder_KeepsWhatIsKnownOfIt(bool isCheckedBefore)
    {
        var pc = await SentAsync(days: 3);
        if (isCheckedBefore)
        {
            await CheckAsync(pc);
        }

        await pc.Config.SaveAsync(new SyncConfiguration(true, pc.Folder)); // the identity of the folder is no longer known
        Remove(pc, 0, record: true, pdf: true);
        pc = Restart(pc);
        await SyncAsync(pc);
        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal(isCheckedBefore ? (1, 0) : (0, 1), (report.ProblemDateCount, report.DatesNeverSeenCount));
    }

    [Fact]
    public async Task ANewFolder_GetsEverything_AndNothingOfTheEarlierOneIsMissedThere()
    {
        var pc = await SentAsync(days: 3);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        var other = Directory.CreateDirectory(Path.Combine(_root, "new")).FullName;
        await pc.Config.UpdateAsync(current => current with { SyncRootPath = other });
        await SyncAsync(pc);

        await pc.Service.CheckNowAsync();
        var report = await pc.Service.GetReportAsync();

        Assert.True(report.IsComplete);
        Assert.Equal((6, 0), (report.FileCount, report.Findings.Count));
    }

    [Fact]
    public async Task AKeptVersionThatIsNotThere_PreventsTheAllClear_ButNotOneFromAnEarlierFolder()
    {
        var (a, b) = (Start("a", A), Start("b", B));
        await a.Records.AddAsync(Record(Text() with { OperationalNotes = ["from A"] }));
        await b.Records.AddAsync(Record(Text() with { OperationalNotes = ["from B"] }));
        await SyncAsync(a);
        await SyncAsync(b);
        var id = Assert.Single(await a.Records.ListForSyncAsync()).Id;
        File.Delete(SyncPathService.GetHistoryJsonFilePath(b.Folder, Day, id));
        File.Delete(SyncPathService.GetHistoryPdfFilePath(b.Folder, Day, id));

        await CheckAsync(b);
        var report = await LaterAsync(b);
        Assert.Equal((0, false, HistoryFolderFindingStatus.NeverSeen, A), (report.ProblemDateCount, report.IsComplete, Assert.Single(report.Findings).Status, report.Findings[0].Computer));

        await b.Config.UpdateAsync(current => current with { SyncRootPath = Directory.CreateDirectory(Path.Combine(_root, "new")).FullName });
        await SyncAsync(b);
        await b.Service.CheckNowAsync();
        Assert.True((await b.Service.GetReportAsync()).IsComplete);
    }

    [Fact]
    public async Task AKeptVersionThatWasThere_AndGoes_IsMissing()
    {
        var (a, b) = (Start("a", A), Start("b", B));
        await b.Records.AddAsync(Record(Text() with { OperationalNotes = ["from B"] }));
        await SyncAsync(b);
        await CheckAsync(b);
        // Finalized on the other computer without having seen B's: its files come later.
        await a.Config.SaveAsync(new SyncConfiguration(true, Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName));
        await a.Records.AddAsync(Record(Text() with { OperationalNotes = ["from A"] }));
        await SyncAsync(a);
        var id = Assert.Single(await a.Records.ListForSyncAsync()).Id;
        string[] ends = [Path.GetFileName(SyncPathService.GetHistoryPdfFilePath(b.Folder, Day, id)), Path.GetFileName(SyncPathService.GetHistoryJsonFilePath(b.Folder, Day, id))];
        foreach (var name in ends)
        {
            File.Copy(Path.Combine(SyncPathService.GetHistoryDirectoryPath(Path.Combine(_root, "elsewhere")), name), Path.Combine(SyncPathService.GetHistoryDirectoryPath(b.Folder), name));
        }

        await SyncAsync(b);
        Assert.Single(await b.Versions.ListAsync());
        foreach (var name in ends)
        {
            File.Delete(Path.Combine(SyncPathService.GetHistoryDirectoryPath(b.Folder), name));
        }

        Assert.Equal((A, true), await AssertCountsAfterASecondLookAsync(b, HistoryFolderProblem.RecordMissing) is var finding ? (finding.Computer, finding.IsPdfHere) : default);
    }

    [Fact]
    public async Task AVersionKeptAsTextOnly_SaysNothingAboutAnyFolder()
    {
        var b = Start("b", B);
        await b.Records.AddAsync(Record(Text(1), 1));
        await SyncAsync(b);
        await CheckAsync(b);
        var (first, second) = (b.Folder, Directory.CreateDirectory(Path.Combine(_root, "second")).FullName);
        await MoveToAsync(second);
        await ReceiveRecordWithoutPdfAsync(second);
        await SyncAsync(b); // not checked
        Assert.NotEqual(FinalizedVersionPdfState.Kept, Assert.Single(await b.Versions.ListAsync()).PdfState);

        await MoveToAsync(first); // where it never was
        await CheckAsync(b);
        Assert.True((await LaterAsync(b)).IsComplete);

        await MoveToAsync(Directory.CreateDirectory(Path.Combine(_root, "third")).FullName);
        Assert.True((await CheckAsync(b)).IsComplete);

        async Task MoveToAsync(string folder)
        {
            await b.Config.UpdateAsync(current => current with { SyncRootPath = folder });
            await SyncAsync(b);
        }
    }

    [Fact]
    public async Task APdfThatNeverCame_IsNotSaidToHaveGone()
    {
        var b = Start("b", B);
        await b.Records.AddAsync(Record(Text(1), 1));
        await SyncAsync(b);
        await CheckAsync(b);
        var json = await ReceiveRecordWithoutPdfAsync(b.Folder);
        await CheckAsync(b);
        File.Delete(json);

        var finding = await AssertCountsAfterASecondLookAsync(b, HistoryFolderProblem.RecordMissing);
        Assert.False(finding.IsPdfGone);
        Assert.Equal([Path.GetFileName(json)], finding.Files);
    }

    /// <summary>A's record file arrives in the folder without its PDF.</summary>
    private async Task<string> ReceiveRecordWithoutPdfAsync(string folder)
    {
        var a = Start("a", A);
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        await a.Config.SaveAsync(new SyncConfiguration(true, elsewhere));
        await a.Records.AddAsync(Record(Text(7), 7));
        await SyncAsync(a);
        var id = Assert.Single(await a.Records.ListForSyncAsync()).Id;
        var target = SyncPathService.GetHistoryJsonFilePath(folder, Day.AddDays(7), id);
        File.Copy(SyncPathService.GetHistoryJsonFilePath(elsewhere, Day.AddDays(7), id), target);
        return target;
    }

    [Fact]
    public async Task ANameWithoutDate_IsNamed_NeitherCheckedNorCounted()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Path.Combine(SyncPathService.GetHistoryDirectoryPath(pc.Folder), "2026-09-09 copy.pdf"), "%PDF-1.4 synthetic");

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal((2, 2, 0, false), (report.FileCount, report.CheckedFileCount, report.Findings.Count, report.IsComplete));
        Assert.Equal("2026-09-09 copy.pdf", Assert.Single((await Restart(pc).Service.GetReportAsync()).UnknownNames));
        Assert.DoesNotContain("2026-09-09 copy.pdf", pc.Reader.Opened);
    }

    // ----- What is counted stays counted -----

    [Theory]
    [InlineData("wrong pdf", "pdf", 1)]
    [InlineData("wrong pdf", "both", 2)]
    [InlineData("damaged record", "both", 2)]
    [InlineData("pdf missing", "record", 2)]
    [InlineData("record missing", "pdf", 2)]
    public async Task ACountedProblem_DoesNotEndBecauseFilesGo(string problem, string goes, int files)
    {
        var pc = await SentAsync(days: 2);
        // Seen by no check before it went wrong, so nothing but the problem itself is known.
        var (json, pdf) = (Json(pc, 0), Pdf(pc, 0));
        switch (problem)
        {
            case "wrong pdf":
                File.WriteAllText(pdf, "wrong");
                break;
            case "damaged record":
                File.WriteAllText(json, "{ damaged");
                break;
            case "pdf missing":
                File.Delete(pdf);
                break;
            default:
                await CheckAsync(pc);
                File.Delete(json);
                break;
        }

        await CheckAsync(pc);
        Assert.Equal(1, (await LaterAsync(pc)).ProblemFileCount);
        if (goes != "pdf")
        {
            File.Delete(json);
        }

        if (goes != "record")
        {
            File.Delete(pdf);
        }

        for (var check = 0; check < 3; check++)
        {
            var report = await CheckAsync(pc);
            Assert.Equal((1, 1), (report.ProblemDateCount, report.ProblemFileCount)); // what has gone now has its own two looks
            pc = Restart(pc);
        }

        for (var check = 0; check < 3; check++)
        {
            var report = await LaterAsync(pc);
            Assert.Equal((1, files, 0), (report.ProblemDateCount, report.ProblemFileCount, report.WaitingDateCount));
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task OfTwoMissingFiles_TheOneThatIsStillGone_StaysCounted(bool isRecordBack, bool isBackUnreadable)
    {
        var pc = await SentAsync(days: 3);
        await CheckAsync(pc);
        var (json, pdf) = (Json(pc, 0), Pdf(pc, 0));
        var (record, original) = (File.ReadAllBytes(json), File.ReadAllBytes(pdf));
        Remove(pc, 0, record: true, pdf: true);
        await CheckAsync(pc);
        Assert.Equal((1, 2), await FilesAsync());
        if (isBackUnreadable)
        {
            pc.Reader.CloudOnly.Add(Path.GetFileName(json));
        }

        File.WriteAllBytes(isRecordBack ? json : pdf, isRecordBack ? record : original); // OneDrive brings them one by one
        for (var check = 0; check < 3; check++)
        {
            Assert.Equal((1, 1), await FilesAsync());
            var finding = Assert.Single((await pc.Service.GetReportAsync()).Findings);
            Assert.Equal((isRecordBack ? HistoryFolderProblem.PdfMissing : HistoryFolderProblem.RecordMissing, false), (finding.Problem, finding.IsPdfGone));
        }

        pc.Reader.CloudOnly.Clear();
        File.WriteAllBytes(isRecordBack ? pdf : json, isRecordBack ? original : record);
        Assert.True((await CheckAsync(pc)).IsComplete);
        Assert.Empty(Stored(pc).Suspicions);

        async Task<(int, int)> FilesAsync() => await LaterAsync(pc) is var report ? (report.ProblemDateCount, report.ProblemFileCount) : default;
    }

    [Fact]
    public async Task ThePdfGoingAfterItsRecord_HasItsOwnTwoLooks()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        File.Delete(Json(pc, 0));
        await CheckAsync(pc);
        await LaterAsync(pc);
        var kept = File.ReadAllBytes(Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder), $"{Day:yyyy-MM-dd}*.pdf").Single());
        var pdf = Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder), $"{Day:yyyy-MM-dd}*.pdf").Single();
        File.Delete(pdf);
        var report = await CheckAsync(pc);
        Assert.Equal((1, 1), (report.ProblemDateCount, report.ProblemFileCount));

        File.WriteAllBytes(pdf, kept); // back before the second look: only the record is counted, as before
        report = await CheckAsync(pc);
        Assert.Equal((1, 1, 0), (report.ProblemDateCount, report.ProblemFileCount, report.WaitingDateCount));
        File.Delete(pdf);
        await CheckAsync(pc);
        Assert.Equal(2, (await LaterAsync(pc)).ProblemFileCount);
    }

    [Fact]
    public async Task TheSameWrongContentWrittenAgain_StaysCounted()
    {
        var pc = await SentAsync(days: 2);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.SetLastWriteTimeUtc(Pdf(pc, 0), new DateTime(2027, 5, 5, 0, 0, 0, DateTimeKind.Utc));

        var report = await LaterAsync(pc);
        Assert.Equal((1, 0), Counts(report));
        Assert.Equal(HistoryFolderFindingStatus.Confirmed, Assert.Single(report.Findings).Status);
    }

    [Fact]
    public async Task TwoWrongFilesOfOneDate_AreTwoFiles()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var record = File.ReadAllBytes(Json(pc, 0));
        var (json, time, right) = (Json(pc, 0), File.GetLastWriteTimeUtc(Json(pc, 0)), File.ReadAllBytes(Pdf(pc, 0)));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.Delete(json);
        await CheckAsync(pc);

        var report = await LaterAsync(pc);
        Assert.Equal((1, 2, 2), (report.ProblemDateCount, report.ProblemFileCount, report.Findings.Count));

        File.WriteAllBytes(json, record); // one is back in order, the other isn't
        File.SetLastWriteTimeUtc(json, time);
        report = await CheckAsync(pc);
        Assert.Equal((1, 1, HistoryFolderProblem.PdfUnknown), (report.ProblemDateCount, report.ProblemFileCount, Assert.Single(report.Findings).Problem));
        File.WriteAllBytes(Pdf(pc, 0), right);
        Assert.True((await CheckAsync(pc)).IsComplete); // one good look ends it
    }

    [Fact]
    public async Task AChangeNobodyCouldRead_EndsNothing()
    {
        var pc = await SentAsync(days: 2);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.WriteAllBytes(Pdf(pc, 0), right);
        pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 0)));

        var report = await LaterAsync(pc);
        Assert.Equal((1, HistoryFolderFindingStatus.ConfirmedNotCheckable), (report.ProblemDateCount, Assert.Single(report.Findings).Status));

        pc.Reader.CloudOnly.Clear();
        Assert.True((await CheckAsync(pc)).IsComplete);
    }

    [Fact]
    public async Task FilesThatCameBack_EndEverything_AndLeaveNothingBehind()
    {
        var pc = await SentAsync(days: 3);
        await CheckAsync(pc);
        var history = SyncPathService.GetHistoryDirectoryPath(pc.Folder);
        Directory.Move(history, Path.Combine(_root, "away"));
        await CheckAsync(pc);
        var gone = await LaterAsync(pc);
        Assert.Equal((3, 6), (gone.ProblemDateCount, gone.ProblemFileCount));
        Directory.Move(Path.Combine(_root, "away"), history);

        Assert.True((await CheckAsync(pc)).IsComplete);
        Assert.Empty(Stored(pc).Suspicions);
    }

    [Fact]
    public async Task ManyDatesWithoutARecordHere_AreAllReported()
    {
        var pc = await SentAsync(days: 1);
        var history = SyncPathService.GetHistoryDirectoryPath(pc.Folder);
        for (var day = 1; day <= 150; day++)
        {
            File.WriteAllText(SyncPathService.GetHistoryPdfFilePath(pc.Folder, Day.AddDays(-day), Guid.NewGuid()), "%PDF-1.4 of nobody known");
        }

        await CheckAsync(pc);
        var report = await LaterAsync(pc);
        Assert.Equal((150, 150, 150), (report.ProblemDateCount, report.ProblemFileCount, report.Findings.Select(finding => finding.Date).Distinct().Count()));
        Assert.Equal(152, Directory.GetFiles(history).Length);

        pc.Reader.IsFolderUnreadable = true;
        report = await LaterAsync(pc);
        Assert.Equal((HistoryFolderCheckState.FolderUnavailable, 150, 150), (report.State, report.ProblemDateCount, report.Findings.Count));
    }

    // ----- Two instances of the app: the same settings, database and local file, each with its own services -----

    [Fact]
    public async Task WhileOneChecks_TheOtherWaitsForItsResult_AndStoresNothing()
    {
        var one = await SentAsync(days: 3);
        var two = Restart(one);
        await CheckAsync(one);
        File.WriteAllText(Pdf(one, 0), "wrong");
        Task? other = null;
        using var goOn = new ManualResetEventSlim();
        var reached = new TaskCompletionSource();
        one.Reader.WhileReading = _ =>
        {
            one.Reader.WhileReading = null;
            reached.SetResult();
            goOn.Wait(TimeSpan.FromSeconds(1.5)); // a file may take two seconds
        };
        var check = one.Service.CheckNowAsync();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stored = File.ReadAllBytes(one.MemoryFile);

        other = two.Service.CheckNowAsync();
        await Task.Delay(200);
        var meanwhile = await two.Service.GetReportAsync();
        Assert.Equal((true, true, 0), (meanwhile.IsRunning, meanwhile.IsCheckedElsewhere, two.Reader.Lists));
        Assert.Equal(stored, File.ReadAllBytes(one.MemoryFile));
        goOn.Set();
        await Task.WhenAll(check, other).WaitAsync(TimeSpan.FromSeconds(20));

        var shown = await two.Service.GetReportAsync();
        Assert.Equal((false, false, 0, 1), (shown.IsRunning, shown.IsCheckedElsewhere, two.Reader.Lists, shown.WaitingDateCount));
        Assert.Equal((0, 1), Counts(await CheckAsync(two))); // now it is free, and no time was gained
        Assert.Equal((1, 0), Counts(await LaterAsync(two)));
    }

    [Fact]
    public async Task ASyncAndTheOtherInstance_AreNotHeldUp_WhileACheckHasItsLock()
    {
        var one = await SentAsync(days: 1);
        var two = Restart(one);
        using var held = new HistoryFolderCheckStore(one.MemoryFile).TryLock(out var isBusy);
        Assert.False(isBusy);

        await SyncAsync(two); // the sync has its own lock
        await two.Service.CheckNowAsync().WaitAsync(TimeSpan.FromSeconds(20));

        var report = await two.Service.GetReportAsync(); // the wait has an end, and says so
        Assert.Equal((false, true, HistoryFolderCheckState.NotCheckedYet), (report.IsRunning, report.IsCheckedElsewhere, report.State));
        held!.Dispose();
        Assert.True((await CheckAsync(two)).IsComplete); // what an ended process leaves behind is only an empty file
        Assert.False((await two.Service.GetReportAsync()).IsCheckedElsewhere);
    }

    [Fact]
    public async Task TheHourAndTheLastResult_AreThoseOfTheComputer_NotOfTheInstance()
    {
        var one = await SentAsync(days: 2);
        await CheckAsync(one);
        var two = Restart(one);
        await two.Service.GetReportAsync(); // it has read the local file
        Pass(one, TimeSpan.FromMinutes(61));
        await CheckAsync(one);
        Pass(two, TimeSpan.FromMinutes(62));

        two.Service.SyncStarting();
        two.Service.SyncEnded(PersonalSyncOutcome.Completed);
        await two.Service.Running;

        Assert.Equal(0, two.Reader.Lists);
        Assert.Equal((await one.Service.GetReportAsync()).CheckedAtUtc, (await two.Service.GetReportAsync()).CheckedAtUtc);
    }

    [Fact]
    public async Task AResultThatCouldNotBeSaved_IsNotReplacedByTheOlderFile()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        var older = File.ReadAllBytes(pc.MemoryFile);
        await CheckAsync(pc);
        File.WriteAllBytes(pc.MemoryFile, older); // as if it had not been saved

        Assert.Equal((1, 0), Counts(await LaterAsync(pc)));
    }

    [Fact]
    public async Task ManyUnsavedResults_DoNotReplaceANewerOneOfAnotherWindow()
    {
        var one = await SentAsync(days: 2);
        await CheckAsync(one);
        var stored = File.ReadAllBytes(one.MemoryFile);
        for (var check = 0; check < 4; check++)
        {
            await CheckAsync(one);
            File.WriteAllBytes(one.MemoryFile, stored); // as if it had not been saved
        }

        File.WriteAllText(Pdf(one, 0), "wrong");
        var two = Restart(one);
        await CheckAsync(two);
        Assert.Equal((1, 0), Counts(await LaterAsync(two)));

        Pass(one, TimeSpan.FromMinutes(16));
        Assert.Equal((1, 0), Counts(await CheckAsync(one)));
        Assert.Equal((1, 0), Counts(Stored(one).Report!));
    }

    [Fact]
    public async Task AClockThatWasAhead_DoesNotMakeAnOlderResultTheNewerOne()
    {
        var one = await SentAsync(days: 2);
        one.Clock.UtcNow += TimeSpan.FromDays(1);
        await CheckAsync(one);
        one.Clock.UtcNow -= TimeSpan.FromDays(1);
        File.WriteAllText(Pdf(one, 0), "wrong");
        var two = Restart(one);
        two.Clock.UtcNow = one.Clock.UtcNow;
        await CheckAsync(two);
        Assert.Equal((1, 0), Counts(await LaterAsync(two)));

        Pass(one, TimeSpan.FromMinutes(16));
        Assert.Equal((1, 0), Counts(await CheckAsync(one)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]
    public async Task AnInterruptedWrite_LeavesTheEarlierResult(int bytesWritten)
    {
        var pc = await SentAsync(days: 2);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        File.WriteAllBytes(pc.MemoryFile + ".tmp-0123456789abcdef0123456789abcdef", File.ReadAllBytes(pc.MemoryFile)[..bytesWritten]);
        File.WriteAllText(pc.MemoryFile + ".lock", string.Empty); // the process ended in the middle

        var restarted = Restart(pc);
        Assert.Equal((0, 1), Counts(await restarted.Service.GetReportAsync()));
        Assert.Equal((1, 0), Counts(await LaterAsync(restarted)));
    }

    [Fact]
    public async Task ACheckThatWasCutShort_ChangesNothingThatWasKnown()
    {
        var pc = await SentAsync(days: 3);
        await CheckAsync(pc);
        var stored = File.ReadAllBytes(pc.MemoryFile);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        pc.Reader.WhileReading = _ => pc.Service.Stop();
        await pc.Service.CheckNowAsync();

        Assert.Equal(stored, File.ReadAllBytes(pc.MemoryFile));
        Assert.Equal((0, 1), Counts(await CheckAsync(Restart(pc))));
    }

    [Theory]
    [InlineData("NotFoundAtFirst")]
    [InlineData("UnknownNames")]
    public async Task ALocalFileWithANewGap_IsReadAnew(string gap)
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        var json = JsonNode.Parse(File.ReadAllText(pc.MemoryFile))!;
        (gap == "UnknownNames" ? json["Report"]! : json)[gap] = null;
        File.WriteAllText(pc.MemoryFile, json.ToJsonString());

        Assert.True((await CheckAsync(Restart(pc))).IsComplete);
    }

    private static HistoryFolderMemory Stored(Computer pc) => new HistoryFolderCheckStore(pc.MemoryFile).Load(out _)!;
}
