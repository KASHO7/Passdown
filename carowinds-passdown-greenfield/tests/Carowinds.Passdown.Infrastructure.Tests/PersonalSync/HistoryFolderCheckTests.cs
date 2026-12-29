using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using static Carowinds.Passdown.Infrastructure.Tests.PersonalSync.FinalizedVersionReviewTests;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// Stage 3A (docs/finalized-history-preservation.md): the check of the finalized files in the sync folder, with real syncs, databases and
/// folders and made-up records. Every test ends by proving that no check changed anything in the folder.
/// </summary>
public sealed partial class HistoryFolderCheckTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 9, 9);
    private static readonly Guid A = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid B = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001");

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"passdown-folder-check-{Guid.NewGuid():N}");
    private bool _checkChangedTheFolder;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
        Assert.False(_checkChangedTheFolder, "A check changed the sync folder.");
    }

    // ----- What is told apart -----

    [Fact]
    public async Task EverythingInOrder_IsSaidOnlyAfterEveryFileWasRead()
    {
        var pc = await SentAsync(days: 3);
        Assert.Equal(HistoryFolderCheckState.NotCheckedYet, (await pc.Service.GetReportAsync()).State);

        var report = await CheckAsync(pc);

        Assert.True(report.IsComplete);
        Assert.Equal((6, 6, 0), (report.FileCount, report.CheckedFileCount, report.Findings.Count));
    }

    [Theory]
    [InlineData("record", HistoryFolderProblem.RecordMissing)]
    [InlineData("pdf", HistoryFolderProblem.PdfMissing)]
    [InlineData("both", HistoryFolderProblem.RecordMissing)]
    [InlineData("history folder", HistoryFolderProblem.RecordMissing)]
    public async Task AFileThatWasThere_AndIsNot_CountsAfterASecondLook(string what, HistoryFolderProblem expected)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        if (what == "history folder")
        {
            Directory.Move(SyncPathService.GetHistoryDirectoryPath(pc.Folder), Path.Combine(_root, "moved away"));
        }
        else
        {
            Remove(pc, 0, record: what != "pdf", pdf: what != "record");
        }

        await AssertCountsAfterASecondLookAsync(pc, expected, dates: what == "history folder" ? 2 : 1);
        Assert.Equal(what == "history folder", (await pc.Service.GetReportAsync()).AreMostMissing);
    }

    [Theory]
    [InlineData("cut off", HistoryFolderProblem.PdfIncomplete)]
    [InlineData("changed", HistoryFolderProblem.PdfUnknown)]
    [InlineData("empty", HistoryFolderProblem.EmptyFile)]
    [InlineData("of another date", HistoryFolderProblem.PdfOfOtherVersion)]
    [InlineData("zero bytes", HistoryFolderProblem.PdfUnknown)]
    public async Task AWrongPdf_IsNamedByWhatIsProven(string how, HistoryFolderProblem expected)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        File.WriteAllBytes(Pdf(pc, 0), how switch
        {
            "cut off" => right[..^5],
            "changed" => [.. right[..^1], (byte)'?'],
            "empty" => [],
            "of another date" => File.ReadAllBytes(Pdf(pc, 1)),
            _ => new byte[right.Length],
        });

        var finding = await AssertCountsAfterASecondLookAsync(pc, expected);

        Assert.True(finding is { IsAboutPdf: true, IsPdfHere: true, IsOwnerChecked: true, Computer: null });
        Assert.Equal(expected == HistoryFolderProblem.PdfOfOtherVersion ? [new HistoryPdfOwner(Day.AddDays(1), null)] : Array.Empty<HistoryPdfOwner>(), finding.Owners ?? []);
    }

    [Theory]
    [InlineData("not json", HistoryFolderProblem.RecordUnusable)]
    [InlineData("empty", HistoryFolderProblem.EmptyFile)]
    [InlineData("other text, old checksum", HistoryFolderProblem.RecordUnusable)]
    [InlineData("another record's file", HistoryFolderProblem.RecordUnusable)]
    [InlineData("null", HistoryFolderProblem.RecordUnusable)]
    public async Task AWrongRecordFile_IsReported(string how, HistoryFolderProblem expected)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        File.WriteAllText(Json(pc, 0), how switch
        {
            "not json" => "{ this is not",
            "empty" => "",
            "null" => "null",
            "another record's file" => File.ReadAllText(Json(pc, 1)),
            _ => File.ReadAllText(Json(pc, 0)).Replace("Synthetic day", "Changed day", StringComparison.Ordinal),
        });

        Assert.False((await AssertCountsAfterASecondLookAsync(pc, expected)).IsAboutPdf);
    }

    [Theory]
    [InlineData("SyncSchemaVersion")]
    [InlineData("PayloadSchemaVersion")]
    [InlineData("SnapshotSchemaVersion")]
    public async Task ANewerFormat_IsNoDamage_AndNotInOrderEither(string number)
    {
        var pc = await SentAsync(days: 1);
        var json = JsonNode.Parse(File.ReadAllText(Json(pc, 0)))!;
        (number == "SnapshotSchemaVersion" ? json["Payload"]! : json)[number] = 99;
        json["Payload"]!["ContentHash"] = null; // whatever else a newer app does differently
        File.WriteAllText(Json(pc, 0), json.ToJsonString());

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal((0, 1, false), (report.Findings.Count, report.NewerVersionCount, report.IsComplete));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APdfWithoutItsRecord_NamesAnOwnerOnlyByItsChecksum(bool isOwnerKnown)
    {
        var pc = await SentAsync(days: 1);
        // The name speaks of a record that this computer has never heard of.
        var stray = SyncPathService.GetHistoryPdfFilePath(pc.Folder, Day.AddDays(7), Guid.NewGuid());
        File.WriteAllBytes(stray, isOwnerKnown ? File.ReadAllBytes(Pdf(pc, 0)) : Encoding.ASCII.GetBytes("%PDF-1.4 nobody knows this %%EOF"));

        await CheckAsync(pc);
        var finding = Assert.Single((await LaterAsync(pc)).Findings);

        Assert.Equal((HistoryFolderProblem.PdfWithoutRecord, HistoryFolderFindingStatus.Confirmed, Day.AddDays(7), true), (finding.Problem, finding.Status, finding.Date, finding.IsOwnerChecked));
        Assert.Equal(isOwnerKnown ? [new HistoryPdfOwner(Day, null)] : Array.Empty<HistoryPdfOwner>(), finding.Owners ?? []);
        File.Delete(stray); // a counted problem doesn't end because its file goes away (owner decision of 2026-12-26)
        Assert.Equal(1, (await LaterAsync(pc)).ProblemDateCount);
        Assert.True(Assert.Single((await LaterAsync(pc)).Findings) is { Problem: HistoryFolderProblem.PdfWithoutRecord, IsPdfGone: true, Status: HistoryFolderFindingStatus.Confirmed });
    }

    [Fact]
    public async Task ThePdfOfAKeptVersion_IsNamedWithItsComputer()
    {
        var (a, b) = (Start("a", A), Start("b", B));
        await a.Records.AddAsync(Record(Text() with { OperationalNotes = ["from A"] }));
        await b.Records.AddAsync(Record(Text() with { OperationalNotes = ["from B"] }));
        await SyncAsync(a);
        await SyncAsync(b); // B keeps A's version
        var version = Assert.Single(await b.Versions.ListAsync()).Identity;
        await CheckAsync(b);
        File.WriteAllBytes(SyncPathService.GetHistoryPdfFilePath(b.Folder, Day, version.RecordId), "%PDF-1.4 other"u8.ToArray());

        var finding = await AssertCountsAfterASecondLookAsync(b, HistoryFolderProblem.PdfUnknown);

        Assert.Equal((A, true), (finding.Computer, finding.IsPdfHere));
    }

    [Fact]
    public async Task OwnFilesWithoutTheirRecordHere_AreALineOfTheirOwn_NeverAProblem()
    {
        var pc = await SentAsync(days: 2);
        var again = WithoutDatabase(pc); // checked before the next sync takes them back

        await CheckAsync(again);
        var report = await LaterAsync(again);

        Assert.Equal((2, 0, 0), (report.DatesNotHereCount, report.ProblemDateCount, report.Findings.Count));
        Assert.Empty(await again.Records.ListAsync()); // nothing was taken back

        await SyncAsync(again);
        report = await LaterAsync(again);
        Assert.Equal((0, 2, true), (report.DatesNotHereCount, report.RecoveredCount, report.IsComplete));
    }

    [Fact]
    public async Task RecordsNeverSeenInThisFolder_AreNotCalledMissing()
    {
        // As after lost settings: the database says "sent", but it was to another folder.
        var pc = await SentAsync(days: 2);
        Directory.Move(pc.Folder, Path.Combine(_root, "the earlier folder"));
        Directory.CreateDirectory(pc.Folder);
        await pc.Config.SaveAsync(new SyncConfiguration(true, pc.Folder));
        await SyncAsync(pc);

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal((0, 2, false), (report.ProblemDateCount, report.DatesNeverSeenCount, report.IsComplete));
    }

    // ----- Second look -----

    [Fact]
    public async Task ManyLooksInAShortTime_AreNotASecondLook()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        for (var look = 0; look < 10; look++)
        {
            Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
            Pass(pc, TimeSpan.FromMinutes(1));
        }

        Pass(pc, TimeSpan.FromMinutes(5));
        Assert.Equal((1, 0), Counts(await CheckAsync(pc)));
    }

    [Fact]
    public async Task TheClock_ProvesNothing()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);

        pc.Clock.UtcNow += TimeSpan.FromDays(2);
        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
        pc.Clock.UtcNow -= TimeSpan.FromDays(5);
        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
        pc.Uptime[0] += (long)TimeSpan.FromMinutes(15).TotalMilliseconds;
        Assert.Equal((1, 0), Counts(await CheckAsync(pc)));
    }

    [Theory]
    [InlineData(3, 0)]
    [InlineData(16, 1)]
    public async Task ARestartOfTheComputer_CountsItsOwnTimeOnly(int minutesSinceStart, int counted)
    {
        var pc = await SentAsync(days: 1);
        pc.Uptime[0] = (long)TimeSpan.FromHours(5).TotalMilliseconds;
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);

        var restarted = Restart(pc);
        restarted.Uptime[0] = (long)TimeSpan.FromMinutes(minutesSinceStart).TotalMilliseconds;

        Assert.Equal(counted, (await CheckAsync(restarted)).ProblemDateCount);
    }

    [Fact]
    public async Task OtherWrongContent_StartsTheWaitAgain()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), "wrong in another way");

        Assert.Equal((0, 1), Counts(await LaterAsync(pc)));
        Assert.Equal((1, 0), Counts(await LaterAsync(pc)));
        File.WriteAllText(Pdf(pc, 0), "and once more");
        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
    }

    [Fact]
    public async Task ACountedProblem_StaysAcrossARestart_AndOneGoodLookEndsIt()
    {
        var pc = await SentAsync(days: 2);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);

        var restarted = Restart(pc);
        Assert.Equal(1, (await restarted.Service.GetReportAsync()).ProblemDateCount); // before any check
        File.WriteAllBytes(Pdf(pc, 0), right);

        var report = await CheckAsync(restarted);
        Assert.True(report.IsComplete);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task ARecordFileThatChanges_MakesThePdfBesideItBeJudgedAgain()
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        var record = Assert.Single(await pc.Records.ListForSyncAsync());
        var other = Record(Text() with { OperationalNotes = ["another version"] }, id: record.Id);
        var json = JsonNode.Parse(File.ReadAllText(Json(pc, 0)))!;
        json["DeviceId"] = B.ToString();
        json["ContentHash"] = other.ContentHash;
        json["Payload"] = JsonNode.Parse(FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(other)));
        File.WriteAllText(Json(pc, 0), json.ToJsonString());

        await CheckAsync(pc);
        var finding = Assert.Single((await LaterAsync(pc)).Findings);

        // The PDF itself didn't change; it is still this computer's, but no longer the one its record file declares.
        Assert.Equal((HistoryFolderProblem.PdfOfOtherVersion, HistoryFolderFindingStatus.Confirmed, B), (finding.Problem, finding.Status, finding.Computer));
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("newer")]
    public async Task ARecordThatWentWrong_AndThenDisappeared_IsMissing_NotInOrder(string how)
    {
        var pc = await SentAsync(days: 3);
        await CheckAsync(pc);
        File.WriteAllText(Json(pc, 0), how == "damaged" ? "{ damaged" : File.ReadAllText(Json(pc, 0)).Replace("\"SyncSchemaVersion\": 1", "\"SyncSchemaVersion\": 99", StringComparison.Ordinal));
        await CheckAsync(pc);
        var before = await LaterAsync(pc);
        Assert.Equal(how == "damaged" ? (1, 0) : (0, 1), (before.ProblemDateCount, before.NewerVersionCount));
        Remove(pc, 0, record: true, pdf: true);

        Assert.False((await CheckAsync(pc)).IsComplete);
        var finding = Assert.Single((await LaterAsync(pc)).Findings);
        Assert.Equal((HistoryFolderProblem.RecordMissing, HistoryFolderFindingStatus.Confirmed, Day, (Guid?)null), (finding.Problem, finding.Status, finding.Date, finding.Computer));
    }

    [Fact]
    public async Task MostMissing_IsSaidOnlyOfWhatCounts()
    {
        var pc = await SentAsync(days: 4);
        File.WriteAllText(Pdf(pc, 3), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        for (var day = 0; day < 3; day++)
        {
            Remove(pc, day, record: true, pdf: true);
        }

        var first = await CheckAsync(pc);
        Assert.Equal((1, 3, 0, false), (first.ProblemDateCount, first.WaitingDateCount, first.MissingRecordCount, first.AreMostMissing));
        var second = await LaterAsync(pc);
        Assert.Equal((4, 0, 3, true), (second.ProblemDateCount, second.WaitingDateCount, second.MissingRecordCount, second.AreMostMissing));
    }

    [Theory]
    [InlineData("pdf missing", "record gone")]
    [InlineData("pdf wrong", "record gone")]
    [InlineData("pdf missing", "record damaged")]
    [InlineData("pdf missing", "record newer")]
    [InlineData("pdf wrong", "record in the cloud")]
    public async Task ACountedProblem_StaysCounted_WhenAnotherJoinsIt(string first, string then)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var (json, record) = (Json(pc, 0), File.ReadAllText(Json(pc, 0)));
        var time = File.GetLastWriteTimeUtc(json);
        if (first == "pdf missing")
        {
            File.Delete(Pdf(pc, 0));
        }
        else
        {
            File.WriteAllText(Pdf(pc, 0), "wrong");
        }

        await CheckAsync(pc);
        Assert.Equal(1, (await LaterAsync(pc)).ProblemDateCount);
        switch (then)
        {
            case "record gone":
                File.Delete(json);
                break;
            case "record in the cloud":
                pc.Reader.CloudOnly.Add(Path.GetFileName(json));
                break;
            default:
                File.WriteAllText(json, then == "record damaged" ? "{ damaged" : record.Replace("\"SyncSchemaVersion\": 1", "\"SyncSchemaVersion\": 99", StringComparison.Ordinal));
                break;
        }

        var joined = await CheckAsync(pc);
        Assert.Equal(1, joined.ProblemDateCount);
        if (then is "record newer" or "record in the cloud")
        {
            Assert.NotNull(Assert.Single(joined.Findings).Reason); // the screen then says that it can't be checked right now
        }

        pc = Restart(pc); // also what was stored says so
        if (then == "record in the cloud")
        {
            pc.Reader.CloudOnly.Add(Path.GetFileName(json));
        }

        Assert.Equal(1, (await pc.Service.GetReportAsync()).ProblemDateCount);
        Assert.Equal(1, (await LaterAsync(pc)).ProblemDateCount);

        // With the record back, the first problem is still there and counted at once; without it, the date is in order.
        File.WriteAllText(json, record);
        File.SetLastWriteTimeUtc(json, time);
        pc.Reader.CloudOnly.Clear();
        var finding = Assert.Single((await CheckAsync(pc)).Findings);
        Assert.Equal((first == "pdf missing" ? HistoryFolderProblem.PdfMissing : HistoryFolderProblem.PdfUnknown, HistoryFolderFindingStatus.Confirmed), (finding.Problem, finding.Status));
        pc.Reader.Unreadable.Clear();
    }

    [Fact]
    public async Task AJoinedProblemThatWasRefutedMeanwhile_NeedsTwoLooksAgain()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var (json, pdf, record, right) = (Json(pc, 0), Pdf(pc, 0), File.ReadAllText(Json(pc, 0)), File.ReadAllBytes(Pdf(pc, 0)));
        File.Delete(pdf);
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.WriteAllText(json, "{ damaged");
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.WriteAllBytes(pdf, right); // back, while the record file can't be looked at
        pc.Reader.CloudOnly.Add(Path.GetFileName(json));
        await LaterAsync(pc);
        File.Delete(pdf);
        File.WriteAllText(json, record);
        pc.Reader.CloudOnly.Clear();

        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
        Assert.Equal((1, 0), Counts(await LaterAsync(pc)));
    }

    [Theory]
    [InlineData("pdf in the cloud")]
    [InlineData("record newer")]
    public async Task ASecondLookThatCannotCome_IsNotPromised(string why)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var (json, record, time) = (Json(pc, 0), File.ReadAllText(Json(pc, 0)), File.GetLastWriteTimeUtc(Json(pc, 0)));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
        if (why == "record newer")
        {
            File.WriteAllText(json, record.Replace("\"SyncSchemaVersion\": 1", "\"SyncSchemaVersion\": 99", StringComparison.Ordinal));
        }
        else
        {
            pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 0)));
        }

        var report = await LaterAsync(pc);
        Assert.Equal((0, 0, false), (report.ProblemDateCount, report.WaitingDateCount, report.IsComplete));
        var lists = pc.Reader.Lists;
        Pass(pc, TimeSpan.FromMinutes(20));
        pc.Service.SyncStarting();
        pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
        await pc.Service.Running;
        Assert.Equal(lists, pc.Reader.Lists); // the hour isn't over, and there is nothing to look at again

        pc.Reader.CloudOnly.Clear();
        File.WriteAllText(json, record);
        File.SetLastWriteTimeUtc(json, time);
        Assert.Equal((1, 0), Counts(await CheckAsync(pc))); // the same wrong file, seen and read a second time
    }

    [Fact]
    public async Task AnUncheckedOwner_StaysUnchecked_AcrossARestart()
    {
        var pc = await SentAsync(days: 2);
        pc.Reader.Unreadable.Add(Path.GetFileName(Json(pc, 1))); // so not every record file has been read
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);

        var finding = (await Restart(pc).Service.GetReportAsync()).Findings.Single(some => some.Date == Day);

        Assert.Equal((HistoryFolderProblem.PdfUnknown, false), (finding.Problem, finding.IsOwnerChecked));
    }

    // ----- What can't be looked at -----

    [Fact]
    public async Task AnUnreadableFile_IsNeverCalledDamaged_HoweverLong()
    {
        var pc = await SentAsync(days: 2);
        pc.Reader.Unreadable.Add(Path.GetFileName(Pdf(pc, 0)));
        for (var look = 0; look < 10; look++)
        {
            var report = await LaterAsync(pc);
            Assert.Equal((0, 1, false), (report.ProblemDateCount, report.UnavailableDateCount, report.IsComplete));
            pc.Clock.UtcNow += TimeSpan.FromDays(1);
        }

        pc.Reader.Unreadable.Clear();
        Assert.True((await CheckAsync(pc)).IsComplete);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("whole folder")]
    public async Task ACountedProblem_StaysCounted_WhenItCannotBeChecked(string how)
    {
        var pc = await SentAsync(days: 2);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        pc.Reader.Unreadable.Add(Path.GetFileName(Pdf(pc, 0)));
        pc.Reader.IsFolderUnreadable = how == "whole folder";

        var report = await LaterAsync(pc);

        Assert.Equal((1, false), (report.ProblemDateCount, report.IsComplete));
        if (how == "whole folder")
        {
            Assert.Equal(HistoryFolderCheckState.FolderUnavailable, report.State);
        }
        else
        {
            Assert.Equal((HistoryFolderFindingStatus.ConfirmedNotCheckable, HistoryFolderProblem.PdfUnknown), (Assert.Single(report.Findings).Status, report.Findings[0].Problem));
        }

        pc.Reader.IsFolderUnreadable = false;
        pc.Reader.Unreadable.Clear();
        Assert.Equal(HistoryFolderFindingStatus.Confirmed, Assert.Single((await CheckAsync(pc)).Findings).Status); // at once
    }

    [Fact]
    public async Task AMissingFileThatIsBack_ButUnreadable_IsNoLongerMissing_AndNotInOrder()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        File.Delete(Pdf(pc, 0));
        await CheckAsync(pc);
        Assert.Equal(1, (await LaterAsync(pc)).ProblemDateCount);
        File.WriteAllBytes(Pdf(pc, 0), right);
        pc.Reader.Unreadable.Add(Path.GetFileName(Pdf(pc, 0)));

        var report = await CheckAsync(pc);

        Assert.Equal((0, 1, false), (report.ProblemDateCount, report.UnavailableDateCount, report.IsComplete));
    }

    [Fact]
    public async Task AFileOnlyInTheCloud_IsNeverOpened_AndNeverMissing()
    {
        var pc = await SentAsync(days: 2);
        pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 0)));

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.DoesNotContain(Path.GetFileName(Pdf(pc, 0)), pc.Reader.Opened);
        Assert.Equal((0, 1, false, 3), (report.Findings.Count, report.CloudOnlyCount, report.IsComplete, report.CheckedFileCount));
    }

    [Fact]
    public async Task AFileReadBefore_ThatIsNowOnlyInTheCloud_IsNotCalledChecked()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 0)));
        pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 1)));

        var report = await LaterAsync(pc);

        Assert.Equal((1, 2, 2, false), (report.ProblemDateCount, report.CloudOnlyCount, report.CheckedFileCount, report.IsComplete));
        Assert.Equal(HistoryFolderFindingStatus.ConfirmedNotCheckable, Assert.Single(report.Findings).Status);
        pc.Reader.CloudOnly.Clear();
        Assert.Equal(4, (await CheckAsync(pc)).CheckedFileCount);
    }

    [Fact]
    public async Task AFileThatGoesToTheCloudAfterTheListing_IsNotOpened()
    {
        var pc = await SentAsync(days: 1);
        pc.Reader.WhileReading = _ => pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 0))); // the record file is read first

        var report = await CheckAsync(pc);

        Assert.DoesNotContain(Path.GetFileName(Pdf(pc, 0)), pc.Reader.Opened);
        Assert.Equal((0, 1, false), (report.Findings.Count, report.CloudOnlyCount, report.IsComplete));
    }

    [Fact]
    public async Task ASecondLookThatTheLimitDidNotAllow_IsNone()
    {
        var pc = await SentAsync(days: 2);
        var size = Encoding.ASCII.GetBytes(new string('x', 1000));
        File.WriteAllBytes(Pdf(pc, 0), size);
        File.WriteAllBytes(Pdf(pc, 1), size);
        await CheckAsync(pc);
        var small = Start("a", A, new HistoryFolderCheckLimits { BytesPerCheck = 1500 }); // room for one of the two
        (small.Clock.UtcNow, small.Uptime[0]) = (pc.Clock.UtcNow, pc.Uptime[0]);

        Assert.Equal((1, 1), Counts(await LaterAsync(small)));
        Assert.Equal((2, 0), Counts(await CheckAsync(small)));
    }

    [Fact]
    public async Task AFileThatChangesWhileItIsRead_SaysNothing()
    {
        var pc = await SentAsync(days: 1);
        var path = Pdf(pc, 0);
        pc.Reader.WhileReading = name =>
        {
            if (name == Path.GetFileName(path))
            {
                File.AppendAllText(path, "more");
            }
        };

        var report = await CheckAsync(pc, changesTheFolder: true);

        Assert.Equal((0, false), (report.Findings.Count, report.IsComplete));
        pc.Reader.WhileReading = null;
        Assert.Equal((0, 1), Counts(await LaterAsync(pc))); // the first look at what it is now
    }

    [Fact]
    public async Task AFileDeletedAfterTheListing_IsFirstMissingWhenItIsListedAsMissing()
    {
        var pc = await SentAsync(days: 1);
        pc.Reader.WhileReading = name =>
        {
            if (name.EndsWith(".json", StringComparison.Ordinal))
            {
                File.Delete(Pdf(pc, 0));
            }
        };

        Assert.Equal((0, 1), Counts(await CheckAsync(pc, changesTheFolder: true)));
        pc.Reader.WhileReading = null;
        Assert.Equal((1, 0), Counts(await LaterAsync(pc)));
    }

    // ----- The folder -----

    [Theory]
    [InlineData("manifest missing")]
    [InlineData("manifest damaged")]
    [InlineData("manifest without identity")]
    [InlineData("manifest of another folder")]
    [InlineData("folder gone")]
    public async Task WithoutTheFolderTheSyncKnows_NothingIsJudged_AndNoManifestIsMade(string what)
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var manifest = SyncPathService.GetManifestFilePath(pc.Folder);
        switch (what)
        {
            case "folder gone":
                Directory.Move(pc.Folder, Path.Combine(_root, "gone"));
                break;
            case "manifest missing":
                File.Move(manifest, Path.Combine(_root, "kept"));
                break;
            default:
                File.WriteAllText(manifest, what == "manifest damaged" ? "{" : SyncManifestSerializer.Serialize(new SyncManifest(1, SyncManifest.ProductName, pc.Clock.UtcNow, what == "manifest without identity" ? Guid.Empty : Guid.NewGuid())));
                break;
        }

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.Equal((HistoryFolderCheckState.FolderUnavailable, 0, false), (report.State, report.Findings.Count, report.IsComplete));
        Assert.Equal(what is not ("manifest missing" or "folder gone"), File.Exists(manifest));
        Assert.Equal(what != "folder gone", Directory.Exists(pc.Folder));
    }

    [Fact]
    public async Task AFolderSetUpAnew_SaysSo_AndTakesNoProblemOver()
    {
        var pc = await SentAsync(days: 2);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        File.Move(SyncPathService.GetManifestFilePath(pc.Folder), Path.Combine(_root, "kept"));
        // Another computer (RC.17) made a new manifest, and the user says that it is another folder: the records are sent again.
        var other = Guid.NewGuid();
        File.WriteAllText(SyncPathService.GetManifestFilePath(pc.Folder), SyncManifestSerializer.Serialize(new SyncManifest(1, SyncManifest.ProductName, pc.Clock.UtcNow, other)));
        await pc.Config.UpdateAsync(current => current with { LastKnownSyncRootPath = SyncConfiguration.AnotherFolder });
        await SyncAsync(pc);
        Assert.Equal((HistoryFolderCheckState.NotCheckedYet, 0), ((await pc.Service.GetReportAsync()).State, (await pc.Service.GetReportAsync()).ProblemDateCount));

        var report = await CheckAsync(pc);

        Assert.Equal((0, pc.Clock.UtcNow), (report.ProblemDateCount, report.SetUpAnewAtUtc));
        pc.Clock.UtcNow += TimeSpan.FromDays(31);
        Assert.Null((await CheckAsync(pc)).SetUpAnewAtUtc);
    }

    [Fact]
    public async Task AnotherFolderOrNone_HidesTheResultAtOnce()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        var chosen = await pc.Config.LoadAsync();

        await pc.Config.SaveAsync(chosen with { PersonalSyncEnabled = false });
        Assert.Equal((HistoryFolderCheckState.Off, 0), ((await CheckAsync(pc)).State, (await pc.Service.GetReportAsync()).ProblemDateCount));
        await pc.Config.SaveAsync(chosen with { SyncRootPath = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName });
        Assert.Equal((HistoryFolderCheckState.NotCheckedYet, 0), ((await pc.Service.GetReportAsync()).State, (await pc.Service.GetReportAsync()).ProblemDateCount));
        await pc.Config.SaveAsync(chosen);
        Assert.Equal(1, (await pc.Service.GetReportAsync()).ProblemDateCount); // the same folder again, and nothing else was checked meanwhile
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChoiceDuringACheck_StopsItBeforeTheNextFile(bool otherFolder)
    {
        var pc = await SentAsync(days: 3);
        var chosen = await pc.Config.LoadAsync();
        pc.Reader.WhileReading = _ =>
        {
            pc.Reader.WhileReading = null;
            pc.Config.SaveAsync(otherFolder ? chosen with { SyncRootPath = Path.Combine(_root, "other") } : chosen with { PersonalSyncEnabled = false }).Wait();
        };

        await CheckAsync(pc);

        Assert.Single(pc.Reader.Opened);
        Assert.Equal(otherFolder ? HistoryFolderCheckState.NotCheckedYet : HistoryFolderCheckState.Off, (await pc.Service.GetReportAsync()).State);
        Assert.False(File.Exists(pc.MemoryFile));
    }

    // ----- What is remembered -----

    [Theory]
    [InlineData("missing", HistoryFolderMemoryProblem.None)]
    [InlineData("{ damaged", HistoryFolderMemoryProblem.NotReadable)]
    [InlineData("", HistoryFolderMemoryProblem.NotReadable)]
    [InlineData("{\"Version\":1}", HistoryFolderMemoryProblem.NotReadable)]
    [InlineData("{\"Version\":2}", HistoryFolderMemoryProblem.NotReadable)]
    public async Task WithoutAUsableMemory_CheckingBeginsAgain_AndSaysWhy(string content, HistoryFolderMemoryProblem problem)
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        await LaterAsync(pc);
        var database = Dump(pc);
        if (content == "missing")
        {
            File.Delete(pc.MemoryFile);
        }
        else
        {
            File.WriteAllText(pc.MemoryFile, content);
        }

        var restarted = Restart(pc);
        var before = await restarted.Service.GetReportAsync();
        Assert.Equal((HistoryFolderCheckState.NotCheckedYet, problem, false), (before.State, before.MemoryProblem, before.IsComplete));

        Assert.Equal((0, 1), Counts(await CheckAsync(restarted))); // the wait begins again
        Assert.Equal((1, 0), Counts(await LaterAsync(restarted)));
        var isNewer = content.Contains('2', StringComparison.Ordinal);
        Assert.Equal(isNewer ? HistoryFolderMemoryProblem.NotSaved : HistoryFolderMemoryProblem.None, (await restarted.Service.GetReportAsync()).MemoryProblem);
        Assert.Equal(isNewer, File.ReadAllText(pc.MemoryFile) == content); // a newer app's file is left alone
        Assert.Equal(database, Dump(pc));
    }

    [Theory]
    [InlineData("Record")]
    [InlineData("Identity")]
    [InlineData("Findings")]
    [InlineData("FolderPath")]
    public async Task AMemoryWithAGap_DoesNotStopTheChecks(string gap)
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        var json = JsonNode.Parse(File.ReadAllText(pc.MemoryFile))!;
        var file = json["Files"]![Path.GetFileName(Json(pc, 0))]!;
        (gap switch { "Record" => file, "Identity" => file["Record"]!, "Findings" => json["Report"]!, _ => json })[gap] = null;
        File.WriteAllText(pc.MemoryFile, json.ToJsonString());

        var restarted = Restart(pc);
        Assert.NotEqual(HistoryFolderCheckState.Failed, (await restarted.Service.GetReportAsync()).State);
        Assert.Equal((HistoryFolderCheckState.Done, 2), ((await CheckAsync(restarted)).State, (await restarted.Service.GetReportAsync()).CheckedFileCount));
    }

    [Fact]
    public async Task AMemoryThatCannotBeSaved_IsSaid_AndTheEarlierFileStays()
    {
        var pc = await SentAsync(days: 1);
        Directory.CreateDirectory(pc.MemoryFile); // nothing can be written under this name

        var report = await CheckAsync(pc);

        Assert.Equal((HistoryFolderMemoryProblem.NotSaved, HistoryFolderCheckState.Done, 0), (report.MemoryProblem, report.State, report.Findings.Count));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);
        Assert.Equal(1, (await LaterAsync(pc)).ProblemDateCount); // while the app is open it remembers
    }

    [Fact]
    public async Task TheMemory_HoldsNoTextAndNoPdf()
    {
        var pc = await SentAsync(days: 1);
        File.WriteAllText(Pdf(pc, 0), "wrong");
        await CheckAsync(pc);

        var text = File.ReadAllText(pc.MemoryFile);

        Assert.DoesNotContain("Synthetic", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("49.99", text, StringComparison.Ordinal);
        Assert.DoesNotContain("%PDF", text, StringComparison.Ordinal);
        Assert.False(pc.MemoryFile.StartsWith(pc.Folder, StringComparison.Ordinal));
    }

    // ----- Limits -----

    [Fact]
    public async Task TheBytesPerCheck_AreAHardLimit_AndEverythingHasItsTurn()
    {
        var pc = await SentAsync(days: 12, limits: size => new HistoryFolderCheckLimits { BytesPerCheck = 3 * size });
        var checks = 0;
        HistoryFolderReport report;
        do
        {
            report = await CheckAsync(pc);
            Assert.InRange(pc.Service.LastRead.Bytes, 1, pc.Limits.BytesPerCheck);
            Assert.Equal(0, report.ProblemDateCount);
            Assert.True(++checks < 20);
        }
        while (!report.IsComplete);

        Assert.InRange(checks, 3, 12);
        await CheckAsync(pc);
        Assert.Equal((0, 0L), pc.Service.LastRead); // nothing changed: nothing is read
    }

    [Fact]
    public async Task FilesThatKeepChanging_DoNotKeepTheOthersFromTheirTurn()
    {
        var pc = await SentAsync(days: 8, limits: size => new HistoryFolderCheckLimits { BytesPerCheck = 3 * size });
        var busy = Enumerable.Range(4, 4).Select(day => Json(pc, day)).ToList();
        for (var check = 0; check < 14; check++)
        {
            foreach (var file in busy)
            {
                File.AppendAllText(file, " ");
            }

            await LaterAsync(pc);
        }

        Assert.All(Enumerable.Range(0, 4), day => Assert.Superset(new HashSet<string> { Path.GetFileName(Json(pc, day)), Path.GetFileName(Pdf(pc, day)) }, pc.Reader.Opened.ToHashSet()));
    }

    [Fact]
    public async Task AFileLargerThanACheckMayRead_IsSaid_NotRead()
    {
        var pc = await SentAsync(days: 1, limits: size => new HistoryFolderCheckLimits { BytesPerCheck = size + 100 });
        File.WriteAllBytes(Pdf(pc, 0), new byte[pc.Limits.BytesPerCheck + 1]);

        await CheckAsync(pc);
        var report = await LaterAsync(pc);

        Assert.DoesNotContain(Path.GetFileName(Pdf(pc, 0)), pc.Reader.Opened);
        Assert.Equal((0, 1, false), (report.Findings.Count, report.TooLargeCount, report.IsComplete));
    }

    [Fact]
    public async Task AReadThatNeverReturns_EndsTheReading_AndKeepsNobodyWaiting()
    {
        var pc = await SentAsync(days: 3, limits: _ => new HistoryFolderCheckLimits { PerFile = TimeSpan.FromMilliseconds(50) });
        using var never = new ManualResetEventSlim();
        pc.Reader.WhileReading = _ => never.Wait();
        try
        {
            var report = await CheckAsync(pc);

            Assert.Single(pc.Reader.Opened);
            Assert.Equal((0, HistoryFileUnchecked.TooSlow, false), (report.ProblemDateCount, Assert.Single(report.Findings).Reason, report.IsComplete));
            using (await pc.Gate.TryEnterAsync(pc.Folder, CancellationToken.None))
            {
                // the turn was given back
            }

            await CheckAsync(pc);
            Assert.Single(pc.Reader.Opened); // no other read while that one hangs
        }
        finally
        {
            pc.Reader.WhileReading = null;
            never.Set();
        }
    }

    [Fact]
    public async Task AfterNinetyDays_AFileIsReadAgain_AndAHiddenChangeIsFound()
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        var (bytes, time) = (File.ReadAllBytes(Pdf(pc, 0)), File.GetLastWriteTimeUtc(Pdf(pc, 0)));
        bytes[^1] ^= 1;
        File.WriteAllBytes(Pdf(pc, 0), bytes);
        File.SetLastWriteTimeUtc(Pdf(pc, 0), time); // same size, same time

        Assert.True((await LaterAsync(pc)).IsComplete); // the known limit
        pc.Clock.UtcNow += TimeSpan.FromDays(90);
        Assert.Equal((0, 1), Counts(await CheckAsync(pc)));
    }

    // ----- Beside the sync -----

    [Fact]
    public async Task AfterASync_ACheckComesAtMostOnceAnHour_AndASecondLookBetween()
    {
        var pc = await SentAsync(days: 1);
        Assert.Equal(1, await ListedAfterSyncAsync(PersonalSyncOutcome.Completed));
        Assert.Equal(0, await ListedAfterSyncAsync(PersonalSyncOutcome.Completed));
        File.WriteAllText(Pdf(pc, 0), "wrong");
        Pass(pc, TimeSpan.FromMinutes(59));
        Assert.Equal(0, await ListedAfterSyncAsync(PersonalSyncOutcome.Completed));
        Pass(pc, TimeSpan.FromMinutes(1));
        Assert.Equal(1, await ListedAfterSyncAsync(PersonalSyncOutcome.Completed));
        Assert.Equal(0, (await pc.Service.GetReportAsync()).ProblemDateCount);
        Pass(pc, TimeSpan.FromMinutes(15));
        Assert.Equal(1, await ListedAfterSyncAsync(PersonalSyncOutcome.Completed)); // only what looked wrong
        Assert.Equal(1, (await pc.Service.GetReportAsync()).ProblemDateCount);
        foreach (var outcome in new PersonalSyncOutcome?[] { null, PersonalSyncOutcome.AlreadyRunning, PersonalSyncOutcome.Disabled })
        {
            Pass(pc, TimeSpan.FromHours(2));
            Assert.Equal(0, await ListedAfterSyncAsync(outcome));
        }

        Assert.Equal(0, await ListedAfterSyncAsync(PersonalSyncOutcome.FolderUnavailable));
        Assert.Equal((HistoryFolderCheckState.FolderUnavailable, 1), ((await pc.Service.GetReportAsync()).State, (await pc.Service.GetReportAsync()).ProblemDateCount));

        async Task<int> ListedAfterSyncAsync(PersonalSyncOutcome? outcome)
        {
            var before = pc.Reader.Lists;
            pc.Service.SyncStarting();
            pc.Service.SyncEnded(outcome);
            await pc.Service.Running;
            return (pc.Reader.Lists - before) / 2; // a check lists twice
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFolderThatCannotBeRead_IsNotTriedAfterEverySync(bool isNoticedByTheSync)
    {
        var pc = await SentAsync(days: 1);
        pc.Reader.IsFolderUnreadable = true;
        await EndSyncAsync(isNoticedByTheSync ? PersonalSyncOutcome.FolderUnavailable : PersonalSyncOutcome.Completed);
        Assert.Equal(HistoryFolderCheckState.FolderUnavailable, (await pc.Service.GetReportAsync()).State);
        Assert.Equal(isNoticedByTheSync ? 0 : 1, pc.Reader.Lists);

        pc.Reader.IsFolderUnreadable = false;
        Pass(pc, TimeSpan.FromMinutes(5));
        await EndSyncAsync(PersonalSyncOutcome.Completed);
        Assert.Equal(isNoticedByTheSync, (await pc.Service.GetReportAsync()).IsComplete); // the sync works again: at once; otherwise after the hour
        Pass(pc, TimeSpan.FromHours(1));
        await EndSyncAsync(PersonalSyncOutcome.Completed);
        Assert.True((await pc.Service.GetReportAsync()).IsComplete);

        Task EndSyncAsync(PersonalSyncOutcome outcome)
        {
            pc.Service.SyncStarting();
            pc.Service.SyncEnded(outcome);
            return pc.Service.Running;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEarlierFailure_DoesNotHoldUpTheFirstCheckOfAUsableFolder(bool isOtherFolder)
    {
        var pc = Start("a", A);
        await pc.Records.AddAsync(Record(Text()));
        if (isOtherFolder)
        {
            await SyncAsync(pc);
            pc.Reader.IsFolderUnreadable = true;
            pc.Service.SyncStarting();
            pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
            await pc.Service.Running;
            pc.Reader.IsFolderUnreadable = false;
            await pc.Config.SaveAsync(new SyncConfiguration(true, Directory.CreateDirectory(Path.Combine(_root, "other")).FullName));
        }
        else
        {
            await CheckAsync(pc); // "Check Again" before the first sync: the folder has no identity yet
        }

        await SyncAsync(pc);
        pc.Service.SyncStarting();
        pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
        await pc.Service.Running;

        Assert.Equal(HistoryFolderCheckState.Done, (await pc.Service.GetReportAsync()).State);
    }

    [Fact]
    public async Task ASyncThatBeginsBeforeTheLastOnesEndIsTold_IsWaitedForToo()
    {
        var pc = await SentAsync(days: 1);
        pc.Service.SyncStarting();
        pc.Service.SyncStarting();
        pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
        var check = pc.Service.Running;
        await Task.Delay(250);
        Assert.Equal(0, pc.Reader.Lists);
        pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
        await check.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True((await pc.Service.GetReportAsync()).IsComplete);
    }

    [Fact]
    public async Task WhileASyncRuns_TheCheckWaits_AndClosingEndsIt()
    {
        var pc = await SentAsync(days: 1);
        pc.Service.SyncStarting();
        var check = pc.Service.CheckNowAsync();
        await Task.Delay(250);
        Assert.Equal(0, pc.Reader.Lists);
        Assert.True((await pc.Service.GetReportAsync()).IsRunning);

        pc.Service.Stop();
        await check.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, pc.Reader.Lists);

        // The app stayed open after all: the next sync leads to a check again.
        pc.Service.SyncEnded(null);
        pc.Service.Start();
        pc.Service.SyncStarting();
        pc.Service.SyncEnded(PersonalSyncOutcome.Completed);
        await pc.Service.Running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True((await pc.Service.GetReportAsync()).IsComplete);
    }

    [Fact]
    public async Task ACheck_ChangesNothingInTheDatabase_NorWhatIsCountedForReview()
    {
        var (a, b) = (Start("a", A), Start("b", B));
        await a.Records.AddAsync(Record(Text() with { OperationalNotes = ["from A"] }));
        await b.Records.AddAsync(Record(Text() with { OperationalNotes = ["from B"] }));
        await SyncAsync(a);
        await SyncAsync(b);
        var database = Dump(b);
        File.WriteAllText(Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(b.Folder), "*.pdf")[0], "wrong");

        await CheckAsync(b);
        await LaterAsync(b);

        Assert.Equal(database, Dump(b));
        Assert.Equal(1, (await new FinalizedVersionReviewService(b.Versions, b.Versions, b.Clock).GetOverviewAsync()).ToReviewCount);
        var result = await b.Sync.RunAsync();
        Assert.Equal((PersonalSyncOutcome.Completed, 0), (result.Outcome, result.ExportedCount));
    }

    // ----- Setup -----

    private sealed record Computer(
        string Name, Guid Device, string Folder, string Database, string MemoryFile, FileSyncConfigurationStore Config, SyncTransferGate Gate, SqliteFinalizedPassdownRepository Records,
        SqliteFinalizedPassdownVersionRepository Versions, PersonalSyncService Sync, HistoryFolderCheckService Service, ImitatedReader Reader, HistoryFolderCheckLimits Limits, FakeClock Clock, long[] Uptime);

    private Computer Start(string name, Guid device, HistoryFolderCheckLimits? limits = null)
    {
        limits = (limits ?? new HistoryFolderCheckLimits()) with { WhileCheckedElsewhere = (TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(3)) };
        var folder = Directory.CreateDirectory(Path.Combine(_root, "shared")).FullName;
        var database = Path.Combine(_root, $"{name}.db");
        var db = new SqliteConnectionFactory(database);
        new MigrationRunner(db, FinalizedVersionPreservationTests.AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        var config = new FileSyncConfigurationStore(Path.Combine(_root, $"{name}.json"));
        if (!File.Exists(config.ConfigFilePath))
        {
            config.SaveAsync(new SyncConfiguration(true, folder)).Wait();
        }

        var (clock, uptime, reader) = (new FakeClock(new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero)), new long[] { 1_000_000 }, new ImitatedReader());
        var (ids, gate) = (new FixedDeviceId(device), new SyncTransferGate(config));
        var (records, versions, states) = (new SqliteFinalizedPassdownRepository(db), new SqliteFinalizedPassdownVersionRepository(db), new SqliteSyncEntityStateRepository(db));
        var memoryFile = Path.Combine(_root, "local", $"{name}-check.json");
        var sync = new PersonalSyncService(
            new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), ids, clock, transferGate: gate), config, ids, new SqliteAssociateDraftRepository(db), new SqliteOperationalNoteRepository(db),
            records, states, new SqliteSyncConflictRepository(db), clock, new SqliteMonthlyErtRepository(db), new SqliteErtDateOverrideRepository(db), new SqliteUnitOfWorkFactory(db), transferGate: gate, finalizedVersionRepository: versions, folderCheckStore: new HistoryFolderCheckStore(memoryFile));
        var service = new HistoryFolderCheckService(config, gate, ids, records, versions, states, clock, new HistoryFolderCheckStore(memoryFile), null, reader, limits, () => uptime[0]);
        return new Computer(name, device, folder, database, memoryFile, config, gate, records, versions, sync, service, reader, limits, clock, uptime);
    }

    /// <summary>The app is started again: what it knew is what it had stored.</summary>
    private Computer Restart(Computer pc)
    {
        var restarted = Start(pc.Name, pc.Device, pc.Limits);
        (restarted.Clock.UtcNow, restarted.Uptime[0]) = (pc.Clock.UtcNow, pc.Uptime[0]);
        return restarted;
    }

    private async Task<Computer> SentAsync(int days, Func<long, HistoryFolderCheckLimits>? limits = null)
    {
        var pc = Start("a", A);
        for (var day = 0; day < days; day++)
        {
            await pc.Records.AddAsync(Record(Text(day), day));
        }

        await SyncAsync(pc);
        if (limits is not null)
        {
            pc = Start("a", A, limits(Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder)).Max(file => new FileInfo(file).Length)));
        }

        return pc;
    }

    private static async Task SyncAsync(Computer pc) => Assert.Equal(PersonalSyncOutcome.Completed, (await pc.Sync.RunAsync()).Outcome);

    private async Task<HistoryFolderReport> CheckAsync(Computer pc, bool changesTheFolder = false)
    {
        var before = Files(pc.Folder);
        await pc.Service.CheckNowAsync();
        _checkChangedTheFolder |= !changesTheFolder && !before.SequenceEqual(Files(pc.Folder));
        return await pc.Service.GetReportAsync();
    }

    private Task<HistoryFolderReport> LaterAsync(Computer pc)
    {
        Pass(pc, TimeSpan.FromMinutes(15));
        return CheckAsync(pc);
    }

    private static void Pass(Computer pc, TimeSpan time)
    {
        pc.Clock.UtcNow += time;
        pc.Uptime[0] += (long)time.TotalMilliseconds;
    }

    private async Task<HistoryFolderFinding> AssertCountsAfterASecondLookAsync(Computer pc, HistoryFolderProblem problem, int dates = 1)
    {
        var first = await CheckAsync(pc);
        Assert.Equal((0, dates, false), (first.ProblemDateCount, first.WaitingDateCount, first.IsComplete));
        var second = await LaterAsync(pc);
        Assert.Equal((dates, 0), Counts(second));
        Assert.All(second.Findings, finding => Assert.Equal((problem, HistoryFolderFindingStatus.Confirmed), (finding.Problem, finding.Status)));
        return second.Findings[0];
    }

    private static (int Counted, int Waiting) Counts(HistoryFolderReport report) => (report.ProblemDateCount, report.WaitingDateCount);

    private static string Json(Computer pc, int day) => Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder), $"{Day.AddDays(day):yyyy-MM-dd}-*.json").Single();

    private static string Pdf(Computer pc, int day) => Path.ChangeExtension(Directory.GetFiles(SyncPathService.GetHistoryDirectoryPath(pc.Folder), $"{Day.AddDays(day):yyyy-MM-dd}-*").First(), ".pdf");

    private static void Remove(Computer pc, int day, bool record, bool pdf)
    {
        var (json, other) = (Json(pc, day), Pdf(pc, day));
        if (record)
        {
            File.Delete(json);
        }

        if (pdf)
        {
            File.Delete(other);
        }
    }

    /// <summary>Every name, content and time below the folder, folders included.</summary>
    private static List<string> Files(string folder) => !Directory.Exists(folder) ? [] : Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => $"{path}|{File.GetLastWriteTimeUtc(path):O}|{(File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "folder")}").ToList();

    private static List<string> Dump(Computer pc)
    {
        using var connection = new SqliteConnection($"Data Source={pc.Database}");
        connection.Open();
        var rows = new List<string>();
        foreach (var table in new[] { "finalized_passdowns", "finalized_passdown_versions", "sync_entity_state", "sync_conflicts" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY 1, 2;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(table + string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(column => reader.GetValue(column) is byte[] bytes ? Convert.ToHexString(bytes) : $"{reader.GetValue(column)}")));
            }
        }

        return rows;
    }

    /// <summary>The real reader, with what only Windows, OneDrive or bad luck can bring about.</summary>
    private sealed class ImitatedReader : HistoryFolderReader, IHistoryFolderReader
    {
        public HashSet<string> Unreadable { get; } = [];

        public HashSet<string> CloudOnly { get; } = [];

        public List<string> Opened { get; } = [];

        public bool IsFolderUnreadable { get; set; }

        public Action<string>? WhileReading { get; set; }

        public int Lists { get; private set; }

        HistoryFolderListing IHistoryFolderReader.List(string root)
        {
            Lists++;
            return IsFolderUnreadable ? throw new UnauthorizedAccessException() : List(root);
        }

        protected override bool IsCloudOnly(FileInfo file) => CloudOnly.Contains(file.Name) || base.IsCloudOnly(file);

        protected override Stream Open(string path)
        {
            var name = Path.GetFileName(path);
            if (name == "manifest.json")
            {
                return base.Open(path);
            }

            if (Unreadable.Contains(name))
            {
                throw new IOException("locked");
            }

            Opened.Add(name);
            var stream = base.Open(path);
            WhileReading?.Invoke(name);
            return stream;
        }
    }

    private sealed class FixedDeviceId(Guid id) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => id;
    }

    private sealed class NoSuggestions : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }
}
