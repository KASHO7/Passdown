using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Microsoft.Data.Sqlite;
using static Carowinds.Passdown.Infrastructure.Tests.PersonalSync.FinalizedVersionReviewTests;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>Stage 3B: sending finalized records again. Nothing that may exist only once is replaced before it was made safe.</summary>
public sealed partial class HistoryFolderCheckTests
{
    private const string Unknown = "%PDF-1.4 nobody knows this one %%EOF";

    [Theory]
    [InlineData("pdf missing", "pdf Add", 0)]
    [InlineData("record missing", "json Add", 0)]
    [InlineData("both missing", "pdf Add, json Add", 0)]
    [InlineData("pdf empty", "pdf Replace", 0)]
    [InlineData("record empty", "json Replace", 0)]
    [InlineData("pdf cut off", "pdf Replace", 0)]
    [InlineData("pdf of another date", "pdf KeepThenReplace", 0)] // safe with its owner
    [InlineData("pdf unknown", "pdf KeepThenReplace", 1)]
    [InlineData("pdf longer", "pdf KeepThenReplace", 1)]
    [InlineData("record damaged", "json KeepThenReplace", 1)]
    [InlineData("record missing, pdf unknown", "pdf KeepThenReplace, json Add", 1)]
    [InlineData("both damaged", "pdf KeepThenReplace, json KeepThenReplace", 2)]
    public async Task AConfirmedProblem_IsRepairedFromTheOriginal_AndWhatWasThereIsSafe(string damage, string expected, int kept)
    {
        var pc = await SentAsync(days: 3);
        var right = Contents(pc);
        await CheckAsync(pc);
        var original = File.ReadAllBytes(Pdf(pc, 0));
        var (json, pdf) = (Json(pc, 0), Pdf(pc, 0));
        switch (damage)
        {
            case "pdf missing": File.Delete(pdf); break;
            case "record missing": File.Delete(json); break;
            case "both missing": Remove(pc, 0, record: true, pdf: true); break;
            case "pdf empty": File.WriteAllBytes(pdf, []); break;
            case "record empty": File.WriteAllBytes(json, []); break;
            case "pdf cut off": File.WriteAllBytes(pdf, original[..^5]); break;
            case "pdf of another date": File.WriteAllBytes(pdf, File.ReadAllBytes(Pdf(pc, 1))); break;
            case "pdf unknown": File.WriteAllText(pdf, Unknown); break;
            case "pdf longer": File.WriteAllBytes(pdf, [.. original, 1]); break;
            case "record damaged": File.WriteAllText(json, "{ damaged, but perhaps not worthless"); break;
            case "record missing, pdf unknown": File.Delete(json); File.WriteAllText(pdf, Unknown); break;
            default: File.WriteAllText(json, "{ damaged"); File.WriteAllText(pdf, Unknown); break;
        }

        var damaged = Contents(pc);
        await ConfirmAsync(pc);
        var database = Dump(pc);
        var repair = Repair(pc);

        var plan = await repair.PreviewAsync(null);
        var item = Assert.Single(plan.Items);
        Assert.Equal((null, null, Day), (plan.Reason, item.Reason, item.Date));
        Assert.Equal(expected, string.Join(", ", item.Files.Select(file => $"{Path.GetExtension(file.Name)[1..]} {file.Action}")));
        Assert.Equal(damaged, Contents(pc)); // a preview changes nothing
        Assert.Empty(KeptIn(pc));

        var result = Assert.Single(await repair.RepairAsync(plan));

        Assert.Equal((HistoryRepairOutcome.Repaired, null, kept), (result.Outcome, result.Reason, result.KeptCount));
        Assert.Equal(item.Files.Select(file => file.Name), result.Written);
        Assert.Equal(right, Contents(pc)); // byte for byte, and nothing else in the folder
        Assert.Equal(database, Dump(pc));
        Assert.Equal(kept, KeptIn(pc).Count);
        foreach (var file in item.Files.Where(file => file.Action == HistoryRepairAction.KeepThenReplace && kept > 0))
        {
            Assert.Contains(KeptIn(pc), copy => copy.Hash == file.Sha256 && copy.Name.StartsWith(Path.GetFileNameWithoutExtension(file.Name), StringComparison.Ordinal));
        }

        Assert.True((await CheckAsync(pc)).IsComplete);
        var sync = await pc.Sync.RunAsync();
        Assert.Equal((PersonalSyncOutcome.Completed, 0), (sync.Outcome, sync.ExportedCount));
        Assert.Empty((await repair.PreviewAsync(null)).Items);
    }

    [Fact]
    public async Task SwappedPdfs_GoBackToTheirOwnRecords_AndNoneIsMixedUp()
    {
        var pc = await SentAsync(days: 2);
        var right = Contents(pc);
        var (first, second) = (File.ReadAllBytes(Pdf(pc, 0)), File.ReadAllBytes(Pdf(pc, 1)));
        await CheckAsync(pc);
        File.WriteAllBytes(Pdf(pc, 0), second);
        File.WriteAllBytes(Pdf(pc, 1), first);
        await ConfirmAsync(pc, dates: 2);

        var one = await Repair(pc).PreviewAsync(Day);
        Assert.Equal(Day, Assert.Single(one.Items).Date);
        Assert.All(await RepairAllAsync(pc), result => Assert.Equal(HistoryRepairOutcome.Repaired, result.Outcome));

        Assert.Equal(right, Contents(pc));
        Assert.Empty(KeptIn(pc));
    }

    [Fact]
    public async Task ThePdfOfAKeptVersionThatWasMissingHere_CompletesThatVersion_AndOnlyByItsChecksum()
    {
        var pc = await SentAsync(days: 1);
        var other = Record(Text(4) with { OperationalNotes = ["from another computer"] }, 4);
        await pc.Versions.KeepAsync(new FinalizedVersionToKeep(
            FinalizedPassdownSyncPayload.FromDomain(other).ToIdentity(), FinalizedPassdownSyncPayload.CurrentSchemaVersion,
            FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(other)), B, pc.Clock.UtcNow, FinalizedVersionPdfState.Missing, null));
        await CheckAsync(pc);
        File.WriteAllBytes(Pdf(pc, 0), other.PdfBytes!);
        await ConfirmAsync(pc);

        Assert.Equal(HistoryRepairOutcome.Repaired, Assert.Single(await RepairAllAsync(pc)).Outcome);

        var version = Assert.Single(await pc.Versions.ListAsync());
        Assert.Equal(FinalizedVersionPdfState.Kept, version.PdfState);
        Assert.Equal(other.PdfBytes, (await pc.Versions.GetAsync(version.VersionId))!.PdfBytes);
        Assert.Empty(KeptIn(pc));
    }

    [Fact]
    public async Task AnOwnerWhoseStoredPdfIsDamaged_IsNoSafePlace()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        var others = File.ReadAllBytes(Pdf(pc, 1));
        File.WriteAllBytes(Pdf(pc, 0), others);
        await ConfirmAsync(pc);
        DamageStoredPdf(pc, day: 1);

        Assert.Equal((HistoryRepairOutcome.Repaired, 1), Assert.Single(await RepairAllAsync(pc)) is var result ? (result.Outcome, result.KeptCount) : default);

        Assert.Equal(others, File.ReadAllBytes(Assert.Single(KeptIn(pc)).Path));
    }

    [Theory]
    [InlineData("only seen once")]
    [InlineData("other version", HistoryRepairReason.OtherVersion)]
    [InlineData("other computer", HistoryRepairReason.OtherComputer)]
    [InlineData("newer format", HistoryRepairReason.NewerFormat)]
    [InlineData("cloud-only", HistoryRepairReason.CloudOnly)]
    [InlineData("unreadable", HistoryRepairReason.Unreadable)]
    [InlineData("original damaged", HistoryRepairReason.OriginalDamaged)]
    [InlineData("changed since the check", HistoryRepairReason.Changed)]
    [InlineData("just arrived", HistoryRepairReason.Changed)]
    [InlineData("in order again", HistoryRepairReason.AlreadyRight)]
    [InlineData("still changing", HistoryRepairReason.Changed)]
    [InlineData("too large", HistoryRepairReason.TooLarge)]
    public async Task WhatIsNotCertain_IsRefusedWithItsReason_AndStaysAsItIs(string how, HistoryRepairReason? expected = null)
    {
        var pc = await SentAsync(days: 2);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        await CheckAsync(pc);
        if (how == "other version")
        {
            WriteOtherVersion(pc, A);
        }
        else if (how == "just arrived")
        {
            File.Delete(Pdf(pc, 0));
        }
        else
        {
            File.WriteAllText(Pdf(pc, 0), Unknown);
        }

        await CheckAsync(pc);
        if (how != "only seen once")
        {
            Assert.Equal((1, 0), Counts(await LaterAsync(pc)));
        }

        var name = Path.GetFileName(Pdf(pc, 0));
        switch (how)
        {
            case "other computer": Sql(pc, $"UPDATE sync_entity_state SET last_remote_device_id = '{B}'"); break;
            case "newer format": File.WriteAllText(Json(pc, 0), File.ReadAllText(Json(pc, 0)).Replace("\"SyncSchemaVersion\": 1", "\"SyncSchemaVersion\": 99", StringComparison.Ordinal)); break;
            case "cloud-only": pc.Reader.CloudOnly.Add(name); break;
            case "unreadable": pc.Reader.Unreadable.Add(name); break;
            case "original damaged": DamageStoredPdf(pc, day: 0); break;
            case "changed since the check": File.WriteAllText(Pdf(pc, 0), Unknown + " and changed"); break;
            case "just arrived": File.WriteAllText(Pdf(pc, 0), Unknown); break;
            case "in order again": File.WriteAllBytes(Pdf(pc, 0), right); break;
            case "still changing": pc.Reader.WhileReading = file => File.AppendAllText(Path.Combine(SyncPathService.GetHistoryDirectoryPath(pc.Folder), file), "."); break;
        }

        var repair = Repair(pc, limit: how == "too large" ? 10 : KeptHistoryFiles.DefaultLimitBytes);
        var before = how == "still changing" ? null : Contents(pc);
        var plan = await repair.PreviewAsync(null);

        Assert.Equal(expected is null ? [] : [expected], plan.Items.Select(item => item.Reason));
        Assert.All(plan.Items, item => Assert.Empty(item.Files));
        Assert.Equal(how == "other computer" ? B : null, plan.Items.FirstOrDefault()?.Computer);
        Assert.Empty(await repair.RepairAsync(plan));
        Assert.Equal(before ?? Contents(pc), Contents(pc));
        Assert.Empty(KeptIn(pc));
    }

    /// <summary>The page showed one thing, the folder now holds another. Every way of that ends with the folder as it is.</summary>
    [Theory]
    [InlineData("other content", HistoryRepairReason.Changed)]
    [InlineData("gone", HistoryRepairReason.Changed)]
    [InlineData("in order", HistoryRepairReason.AlreadyRight)]
    [InlineData("other version", HistoryRepairReason.OtherVersion)]
    [InlineData("other identity", HistoryRepairReason.FolderNotUsable)]
    [InlineData("no manifest", HistoryRepairReason.FolderNotUsable)]
    [InlineData("sync off", HistoryRepairReason.FolderNotUsable)]
    [InlineData("other folder", HistoryRepairReason.FolderNotUsable)]
    [InlineData("checked elsewhere", HistoryRepairReason.Busy)]
    public async Task AnOutdatedPage_IsNeverActedOn(string change, HistoryRepairReason expected)
    {
        var pc = await SentAsync(days: 1);
        var right = File.ReadAllBytes(Pdf(pc, 0));
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), Unknown);
        await ConfirmAsync(pc);
        var repair = Repair(pc);
        var plan = await repair.PreviewAsync(null);
        Assert.True(Assert.Single(plan.Items).IsPossible);
        var manifest = SyncPathService.GetManifestFilePath(pc.Folder);
        IDisposable? other = null;
        switch (change)
        {
            case "other content": File.WriteAllText(Pdf(pc, 0), Unknown.Replace("one", "two", StringComparison.Ordinal)); break;
            case "gone": File.Delete(Pdf(pc, 0)); break;
            case "in order": File.WriteAllBytes(Pdf(pc, 0), right); break;
            case "other version": WriteOtherVersion(pc, B); break;
            case "other identity":
                var json = JsonNode.Parse(File.ReadAllText(manifest))!;
                json["SyncSpaceId"] = Guid.NewGuid().ToString();
                File.WriteAllText(manifest, json.ToJsonString());
                break;
            case "no manifest": File.Delete(manifest); break;
            case "sync off": await pc.Config.UpdateAsync(now => now with { PersonalSyncEnabled = false }); break;
            case "other folder": await pc.Config.UpdateAsync(now => now with { SyncRootPath = _root }); break;
            default: other = new HistoryFolderCheckStore(pc.MemoryFile).TryLock(out _); break;
        }

        using (other)
        {
            var before = Contents(pc);
            var result = Assert.Single(await repair.RepairAsync(plan));
            Assert.Equal((HistoryRepairOutcome.Refused, expected, 0), (result.Outcome, result.Reason, result.Written.Count));
            Assert.Equal(before, Contents(pc));
        }

        Assert.Empty(KeptIn(pc));
    }

    /// <summary>The last look comes after the keeping and before the writing.</summary>
    [Theory]
    [InlineData("changes")]
    [InlineData("goes")]
    [InlineData("arrives")]
    [InlineData("other folder")]
    public async Task AFileThatChangesDuringTheRepair_IsNotReplaced(string how)
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        var pdf = Pdf(pc, 0);
        if (how == "arrives")
        {
            File.Delete(pdf);
        }
        else
        {
            File.WriteAllText(pdf, Unknown);
        }

        await ConfirmAsync(pc);
        List<string> after = [];
        var repair = Repair(pc, before: step =>
        {
            if (!step.StartsWith("write", StringComparison.Ordinal))
            {
                return;
            }

            if (how == "goes")
            {
                File.Delete(pdf);
            }
            else if (how == "other folder")
            {
                File.Delete(SyncPathService.GetManifestFilePath(pc.Folder));
            }
            else
            {
                File.WriteAllText(pdf, "%PDF-1.4 something newer");
            }

            after = Contents(pc);
        });

        var result = Assert.Single(await repair.RepairAsync(await repair.PreviewAsync(null)));

        Assert.Equal((HistoryRepairOutcome.Refused, how == "other folder" ? HistoryRepairReason.FolderNotUsable : HistoryRepairReason.Changed), (result.Outcome, result.Reason!.Value));
        Assert.Equal(after, Contents(pc));
        Assert.Equal(how == "arrives" ? 0 : 1, KeptIn(pc).Count); // what was kept stays kept
    }

    [Theory]
    [InlineData("full")]
    [InlineData("can't be written")]
    [InlineData("interrupted")]
    [InlineData("an error")]
    public async Task WithoutASafeCopy_NothingIsReplaced(string why)
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), Unknown);
        File.WriteAllText(Json(pc, 0), "{ damaged");
        await ConfirmAsync(pc);
        var before = Contents(pc);
        var plan = await Repair(pc).PreviewAsync(null);
        if (why == "can't be written")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KeptFolder(pc))!);
            File.WriteAllText(KeptFolder(pc), "a file where the folder should be");
        }

        var repair = why switch
        {
            "full" => Repair(pc, limit: Unknown.Length + 3), // room for the PDF, not for both
            "interrupted" => Repair(pc, faults: new StopBeforeNaming()),
            "an error" => Repair(pc, before: step => throw new SqliteException("disk full", 13)),
            _ => Repair(pc),
        };
        if (why == "full")
        {
            Assert.Equal(HistoryRepairReason.NoRoom, Assert.Single((await repair.PreviewAsync(null)).Items).Reason);
        }

        var result = Assert.Single(await repair.RepairAsync(plan));

        Assert.Equal((HistoryRepairOutcome.Refused, why == "full" ? HistoryRepairReason.NoRoom : HistoryRepairReason.CouldNotKeep), (result.Outcome, result.Reason!.Value));
        Assert.Equal(before, Contents(pc));
    }

    /// <summary>The app ends, or something fails, at any step: the old content is safe, the new one is whole or not there, and doing it again finishes it.</summary>
    [Theory]
    [InlineData("keep", 0, 0)]
    [InlineData("write pdf", 2, 0)]
    [InlineData("verify pdf", 2, 0)]
    [InlineData("write json", 2, 1)]
    [InlineData("verify json", 2, 1)]
    public async Task AnInterruptedRepair_LosesNothing_AndCanBeRepeated(string at, int kept, int written)
    {
        var pc = await SentAsync(days: 1);
        var right = Contents(pc);
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), Unknown);
        File.WriteAllText(Json(pc, 0), "{ damaged");
        await ConfirmAsync(pc);
        var damaged = Contents(pc);
        var interrupted = Repair(pc, before: step =>
        {
            if (at.Split(' ') is var words && step.StartsWith(words[0], StringComparison.Ordinal) && (words.Length == 1 || step.EndsWith(words[1], StringComparison.Ordinal)))
            {
                throw new IOException("interrupted");
            }
        });

        var result = Assert.Single(await interrupted.RepairAsync(await interrupted.PreviewAsync(null)));

        Assert.Equal((at is "keep" or "write pdf" ? HistoryRepairOutcome.Refused : HistoryRepairOutcome.Failed, written), (result.Outcome, result.Written.Count));
        Assert.Equal(kept, KeptIn(pc).Count);
        if (result.Outcome == HistoryRepairOutcome.Refused)
        {
            Assert.Equal(damaged, Contents(pc));
        }

        if (at != "verify json")
        {
            Assert.Equal(HistoryRepairOutcome.Repaired, Assert.Single(await RepairAllAsync(pc)).Outcome);
        }

        Assert.Equal(right, Contents(pc));
        Assert.Equal(2, KeptIn(pc).Count); // the same content isn't kept twice
    }

    [Fact]
    public async Task ABatch_SaysOfEveryRecordWhatHappened()
    {
        var pc = await SentAsync(days: 5);
        await CheckAsync(pc);
        for (var day = 0; day < 5; day++)
        {
            File.WriteAllText(Pdf(pc, day), $"{Unknown} {day}");
        }

        await ConfirmAsync(pc, dates: 5);
        pc.Reader.CloudOnly.Add(Path.GetFileName(Pdf(pc, 4))); // refused before the confirmation
        var (stops, changes) = (Path.GetFileName(Pdf(pc, 3)), Pdf(pc, 1));
        var repair = Repair(pc, before: step =>
        {
            if (step == $"verify {stops}")
            {
                throw new IOException("the drive is gone");
            }
        });
        var plan = await repair.PreviewAsync(null);
        Assert.Equal([HistoryRepairReason.CloudOnly, null, null, null, null], plan.Items.Select(item => item.Reason)); // the latest date first
        File.WriteAllText(changes, "changed after the page");

        var results = await repair.RepairAsync(plan);

        Assert.Equal(
            [(3, HistoryRepairOutcome.Failed, 1), (2, HistoryRepairOutcome.Repaired, 1), (1, HistoryRepairOutcome.Refused, 0), (0, HistoryRepairOutcome.Repaired, 1)],
            results.Select(result => (result.Item.Date.DayNumber - Day.DayNumber, result.Outcome, result.KeptCount)));
        Assert.Equal(3, KeptIn(pc).Count);
        Assert.Equal("changed after the page", File.ReadAllText(changes));
    }

    [Fact]
    public async Task WhereRoomIsShort_ThePageSaysWhichRecordsStillFit()
    {
        var pc = await SentAsync(days: 3);
        await CheckAsync(pc);
        for (var day = 0; day < 3; day++)
        {
            File.WriteAllText(Pdf(pc, day), day == 1 ? Unknown + "0" : $"{Unknown}{day}"); // two of them have the same content
        }

        await ConfirmAsync(pc, dates: 3);
        var repair = Repair(pc, limit: 2 * (Unknown.Length + 1));

        Assert.All((await repair.PreviewAsync(null)).Items, item => Assert.True(item.IsPossible));
        Assert.Equal([null, HistoryRepairReason.NoRoom, HistoryRepairReason.NoRoom], (await Repair(pc, limit: Unknown.Length + 1).PreviewAsync(null)).Items.Select(item => item.Reason));
        await repair.RepairAsync(await repair.PreviewAsync(null));
        Assert.Equal(2, KeptIn(pc).Count);
        Assert.Equal((2, 2L * (Unknown.Length + 1)), await repair.GetKeptFilesAsync() is var info ? (info.FileCount!.Value, info.Bytes) : default);
    }

    [Fact]
    public async Task ADamagedKeptCopy_IsNotTrusted_AndNotReplaced()
    {
        var pc = await SentAsync(days: 1);
        var kept = new KeptHistoryFiles(KeptFolder(pc));
        var content = Encoding.UTF8.GetBytes(Unknown);
        var name = Path.GetFileName(Pdf(pc, 0));
        Assert.Null(await kept.KeepAsync(name, content, CancellationToken.None));
        Assert.Null(await kept.KeepAsync("another-name.pdf", content, CancellationToken.None));
        File.WriteAllText(Assert.Single(KeptIn(pc)).Path, "damaged");

        Assert.Null(await kept.KeepAsync(name, content, CancellationToken.None));

        var files = KeptIn(pc);
        Assert.Equal(2, files.Count);
        Assert.Contains(files, file => File.ReadAllText(file.Path) == "damaged");
        Assert.Contains(files, file => File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(content));
    }

    [Fact]
    public async Task WithoutAStoredCheckOfThisFolder_NothingIsOffered()
    {
        var pc = await SentAsync(days: 1);
        File.Delete(Pdf(pc, 0));
        Assert.Equal((HistoryRepairReason.NotChecked, 0), await Repair(pc).PreviewAsync(null) is var plan ? (plan.Reason!.Value, plan.Items.Count) : default);
    }

    // ----- Setup -----

    private HistoryFolderRepairService Repair(Computer pc, long limit = KeptHistoryFiles.DefaultLimitBytes, Action<string>? before = null, IAtomicWriteFaults? faults = null) => new(
        pc.Config, pc.Gate, new FixedDeviceId(pc.Device), pc.Records, pc.Versions, new SqliteSyncEntityStateRepository(new SqliteConnectionFactory(pc.Database)), pc.Clock,
        new HistoryFolderCheckStore(pc.MemoryFile), new KeptHistoryFiles(KeptFolder(pc), limit) { Faults = faults }, null, pc.Reader) { Before = before };

    private async Task<IReadOnlyList<HistoryRepairResult>> RepairAllAsync(Computer pc)
    {
        var repair = Repair(pc);
        return await repair.RepairAsync(await repair.PreviewAsync(null));
    }

    private async Task ConfirmAsync(Computer pc, int dates = 1)
    {
        await CheckAsync(pc);
        Assert.Equal((dates, 0), Counts(await LaterAsync(pc)));
    }

    private string KeptFolder(Computer pc) => Path.Combine(_root, "local", $"{pc.Name}-kept");

    private List<(string Name, string Path, string Hash)> KeptIn(Computer pc) => !Directory.Exists(KeptFolder(pc)) ? []
        : Directory.GetFiles(KeptFolder(pc)).Select(path => (Path.GetFileName(path), path, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))))).ToList();

    /// <summary>Names and contents below the folder, without times.</summary>
    private static List<string> Contents(Computer pc) => Directory.EnumerateFiles(pc.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => $"{Path.GetRelativePath(pc.Folder, path)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}").ToList();

    /// <summary>A valid record file with this record's number and another text.</summary>
    /// <summary>What was in this place decides, also when only the check still knows it.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnotherValidVersion_IsNotReplaced_AfterItsRecordFileWentAway(bool isOwnNumber, bool pdfStays)
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        WriteOtherVersion(pc, isOwnNumber ? A : B);
        await CheckAsync(pc);
        await LaterAsync(pc);
        var pdf = Pdf(pc, 0);
        File.Delete(Json(pc, 0));
        if (!pdfStays)
        {
            File.Delete(pdf);
        }

        await CheckAsync(pc);
        await LaterAsync(pc);
        var before = Contents(pc);

        var plan = await Repair(pc).PreviewAsync(null);

        Assert.Equal(HistoryRepairReason.OtherVersion, Assert.Single(plan.Items).Reason);
        Assert.Empty(await Repair(pc).RepairAsync(plan));
        Assert.Equal(before, Contents(pc));
    }

    [Fact]
    public async Task APdfThatIsSafeWithItsOwner_NeedsNoRoom()
    {
        var pc = await SentAsync(days: 2);
        await CheckAsync(pc);
        File.WriteAllBytes(Pdf(pc, 0), File.ReadAllBytes(Pdf(pc, 1)));
        await ConfirmAsync(pc);
        var repair = Repair(pc, limit: new FileInfo(Pdf(pc, 0)).Length);
        Directory.CreateDirectory(KeptFolder(pc));
        File.WriteAllBytes(Path.Combine(KeptFolder(pc), "earlier.pdf"), [1, 2, 3]);

        var result = Assert.Single(await repair.RepairAsync(await repair.PreviewAsync(null)));

        Assert.Equal((HistoryRepairOutcome.Repaired, 0), (result.Outcome, result.KeptCount));
    }

    [Fact]
    public async Task AVersionThatCannotBeCompleted_IsNoSafePlace()
    {
        var pc = await SentAsync(days: 1);
        var other = Record(Text(4) with { OperationalNotes = ["from another computer"] }, 4);
        await pc.Versions.KeepAsync(new FinalizedVersionToKeep(
            FinalizedPassdownSyncPayload.FromDomain(other).ToIdentity(), FinalizedPassdownSyncPayload.CurrentSchemaVersion,
            FinalizedPassdownSyncPayloadSerializer.Serialize(FinalizedPassdownSyncPayload.FromDomain(other)), B, pc.Clock.UtcNow, FinalizedVersionPdfState.Missing, null));
        await CheckAsync(pc);
        File.WriteAllBytes(Pdf(pc, 0), other.PdfBytes!);
        await ConfirmAsync(pc);
        var before = Contents(pc);
        using (var connection = new SqliteConnection($"Data Source={pc.Database}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = string.Concat(new[] { "INSERT", "UPDATE" }.Select(what => $"CREATE TRIGGER refuse_{what} BEFORE {what} ON finalized_passdown_versions BEGIN SELECT RAISE(ABORT, 'synthetic'); END;"));
            command.ExecuteNonQuery();
        }

        var result = Assert.Single(await RepairAllAsync(pc));

        Assert.Equal((HistoryRepairOutcome.Refused, HistoryRepairReason.CouldNotKeep), (result.Outcome, result.Reason!.Value));
        Assert.Equal(before, Contents(pc));
    }

    /// <summary>A check asked for during the repair waits for it and then only shows the old result. The one after the repair must still look.</summary>
    [Fact]
    public async Task TheCheckAfterARepair_LooksAlsoWhenAnotherOneWaits()
    {
        var pc = await SentAsync(days: 1);
        await CheckAsync(pc);
        File.WriteAllText(Pdf(pc, 0), Unknown);
        await ConfirmAsync(pc);
        Task? during = null;
        using var isWaiting = new ManualResetEventSlim();
        pc.Service.Changed += (_, _) => isWaiting.Set();
        var repair = Repair(pc, before: _ =>
        {
            if (during is null)
            {
                isWaiting.Reset();
                during = pc.Service.CheckNowAsync();
                Assert.True(isWaiting.Wait(TimeSpan.FromSeconds(20)));
            }
        });
        Assert.Equal(HistoryRepairOutcome.Repaired, Assert.Single(await repair.RepairAsync(await repair.PreviewAsync(null))).Outcome);

        await pc.Service.CheckAfterRepairAsync().WaitAsync(TimeSpan.FromSeconds(20));

        await during!;
        Assert.Equal(0, (await pc.Service.GetReportAsync()).ProblemDateCount);
    }

    private static void WriteOtherVersion(Computer pc, Guid device)
    {
        SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(Json(pc, 0)), out _, out var id);
        var other = Record(Text() with { OperationalNotes = ["another version"] }, id: id);
        File.WriteAllText(Json(pc, 0), SyncEnvelopeSerializer.Serialize(HistoryFileProtection.CreateEnvelope(other, FinalizedPassdownSyncPayload.FromDomain(other), device)));
        File.WriteAllBytes(Pdf(pc, 0), other.PdfBytes!);
    }

    private static void DamageStoredPdf(Computer pc, int day) => Sql(pc, $"UPDATE finalized_passdowns SET pdf_bytes = x'00' WHERE passdown_date = '{Day.AddDays(day):yyyy-MM-dd}'");

    private static void Sql(Computer pc, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={pc.Database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.True(command.ExecuteNonQuery() > 0);
    }

    private sealed class StopBeforeNaming : IAtomicWriteFaults
    {
        public void At(AtomicWriteStage stage, string tempPath)
        {
            if (stage == AtomicWriteStage.BeforeReplace)
            {
                throw new IOException("interrupted");
            }
        }
    }
}
