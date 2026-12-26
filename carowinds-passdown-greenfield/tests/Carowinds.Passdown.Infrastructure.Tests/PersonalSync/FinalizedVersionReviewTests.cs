using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// Counting, comparing and marking kept finalized versions (docs/finalized-history-preservation.md), over a real database, the real sync and
/// local folders. Every record is made up.
/// </summary>
public sealed class FinalizedVersionReviewTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 9, 9);
    private static readonly Guid Other = Guid.Parse("7c41e0b2-0000-4000-8000-000000000001");

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"passdown-review-{Guid.NewGuid():N}");
    private readonly SqliteConnectionFactory _db;
    private readonly SqliteFinalizedPassdownRepository _history;
    private readonly SqliteFinalizedPassdownVersionRepository _versions;

    public FinalizedVersionReviewTests()
    {
        Directory.CreateDirectory(_root);
        _db = new SqliteConnectionFactory(Path.Combine(_root, "computer.db"));
        new MigrationRunner(_db, FinalizedVersionPreservationTests.AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        _history = new SqliteFinalizedPassdownRepository(_db);
        _versions = new SqliteFinalizedPassdownVersionRepository(_db);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    // ------------------------------------------------------------------ comparing

    [Fact]
    public async Task OnlyAnotherCreationTime_IsTheSameContent_AndNotCounted()
    {
        await _history.AddAsync(Record(Text()));
        await KeepAsync(Record(Text() with { GeneratedAtText = "Sep 10 • 9:14 AM" }) with { FinalizedAtUtc = Now.AddHours(3), Origin = FinalizationOrigin.Recovery });
        var overview = await Reviews().GetOverviewAsync();
        var version = Assert.Single(overview.Versions);
        Assert.Equal((FinalizedVersionRelation.SameContent, true, 0), (version.Difference.Relation, version.Difference.IsComparable, version.Difference.Sections.Count));
        Assert.Equal((0, 0, false, false), (overview.ToReviewCount, overview.DatesToReviewCount, version.IsToReview, version.IsReviewed));
    }

    public static TheoryData<string, FinalizedPassdownSection> Differences => new()
    {
        { "hours", FinalizedPassdownSection.ParkHours }, { "gate", FinalizedPassdownSection.ParkHours }, { "attendance", FinalizedPassdownSection.Attendance },
        { "presolds", FinalizedPassdownSection.Attendance }, { "ert", FinalizedPassdownSection.EarlyRideTime }, { "feature", FinalizedPassdownSection.DailyFeature },
        { "price", FinalizedPassdownSection.Products }, { "priceNote", FinalizedPassdownSection.PriceNote }, { "shows", FinalizedPassdownSection.Shows },
        { "notes", FinalizedPassdownSection.OperationalNotes }, { "noteSpace", FinalizedPassdownSection.OperationalNotes }, { "dateText", FinalizedPassdownSection.Other },
    };

    [Theory]
    [MemberData(nameof(Differences))]
    public async Task EveryOtherDifference_Counts_AndNamesItsSection(string change, FinalizedPassdownSection section)
    {
        var own = Text();
        await _history.AddAsync(Record(own));
        await KeepAsync(Record(change switch
        {
            "hours" => own with { ParkHours = own.ParkHours with { HeadlineText = "10:00 AM - 8:00 PM" } },
            "gate" => own with { ParkHours = own.ParkHours with { NorthGateText = null } },
            "attendance" => own with { Attendance = own.Attendance with { ProjectedAttendance = 12001 } },
            "presolds" => own with { Attendance = own.Attendance with { PreSolds = null } },
            "ert" => own with { EarlyRideTime = own.EarlyRideTime with { Note = "Synthetic" } },
            "feature" => own with { DailyFeature = own.DailyFeature with { Text = "Synthetic feature." } },
            "price" => own with { ProductCategories = [own.ProductCategories[0] with { Products = [own.ProductCategories[0].Products[0] with { EffectivePriceText = "$50.00" }] }] },
            "priceNote" => own with { HasUnverifiedProductPricing = true },
            "shows" => own with { Shows = [new FinalizedShowSnapshot("Synthetic show", null, "1:00 PM")] },
            "notes" => own with { OperationalNotes = [] },
            "noteSpace" => own with { OperationalNotes = ["Synthetic note "] },
            _ => own with { OperatingDateText = "Another synthetic day" },
        }));
        var version = Assert.Single((await Reviews().GetOverviewAsync()).Versions);
        Assert.Equal((FinalizedVersionRelation.Different, true, true), (version.Difference.Relation, version.Difference.IsComparable, version.IsToReview));
        Assert.Equal([section], version.Difference.Sections);
    }

    [Theory]
    [InlineData("part that this version of the app doesn't know")]
    [InlineData("part inside a part")]
    public async Task SomethingThisAppDoesNotUnderstand_IsNotTakenForTheSame(string where)
    {
        var own = Record(Text());
        await _history.AddAsync(own);
        var json = JsonNode.Parse(own.SnapshotJson)!;
        (where.Contains("inside", StringComparison.Ordinal) ? json["Attendance"]! : json)["FromLater"] = "synthetic";
        await KeepAsync(WithText(own, json.ToJsonString()) with { Id = Guid.NewGuid() });
        var overview = await Reviews().GetOverviewAsync();
        Assert.Equal(1, overview.ToReviewCount);
        Assert.Single(overview.Versions[0].Difference.Sections);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("twice the same part")]
    [InlineData("newer format")]
    [InlineData("format said and format written differ")]
    [InlineData("stored text isn't the declared one")]
    [InlineData("own text can't be read")]
    public async Task WhatCannotBeCompared_Counts_AndDoesNotStopTheOthers(string what)
    {
        var own = Record(Text());
        var bad = own with { Id = Guid.NewGuid() };
        bad = what switch
        {
            "not json" => WithText(bad, "not json"),
            "twice the same part" => WithText(bad, bad.SnapshotJson.Replace("{\"SchemaVersion\"", "{\"Attendance\":{\"ProjectedAttendance\":1,\"PreSolds\":1},\"SchemaVersion\"", StringComparison.Ordinal)),
            "newer format" => bad with { SnapshotSchemaVersion = FinalizedPassdownSnapshot.CurrentSchemaVersion + 1 },
            "format said and format written differ" => bad with { SnapshotSchemaVersion = 1 },
            _ => bad,
        };
        await _history.AddAsync(own);
        await _history.AddAsync(Record(Text(1), 1));
        await KeepAsync(bad);
        await KeepAsync(Record(Text(1), 1));
        if (what == "stored text isn't the declared one")
        {
            Sql("UPDATE finalized_passdown_versions SET payload_json = replace(payload_json, '12000', '12001') WHERE passdown_date = '2026-09-09';");
        }
        else if (what == "own text can't be read")
        {
            Sql("UPDATE finalized_passdowns SET snapshot_json = '{' WHERE passdown_date = '2026-09-09';");
        }

        var overview = await Reviews().GetOverviewAsync();
        Assert.Equal((1, 2), (overview.ToReviewCount, overview.Versions.Count));
        Assert.False(Assert.Single(overview.Versions, version => version.PassdownDate == Day).Difference.IsComparable);
        Assert.Equal(FinalizedVersionRelation.SameContent, Assert.Single(overview.Versions, version => version.PassdownDate != Day).Difference.Relation);
    }

    [Fact]
    public async Task OneRecordNumberWithOtherData_CountsEvenWithTheSameText()
    {
        var own = Record(Text());
        await _history.AddAsync(own);
        await KeepAsync(WithPdf(own, "another PDF"));
        var version = Assert.Single((await Reviews().GetOverviewAsync()).Versions);
        Assert.True(version.IsToReview);
        Assert.Empty(version.Difference.Sections);
    }

    [Fact]
    public async Task AnotherPdfStyleAlone_DoesNotCount()
    {
        await _history.AddAsync(Record(Text()));
        await KeepAsync(WithPdf(Record(Text()), "the same content in another style"));
        Assert.Equal(FinalizedVersionRelation.SameContent, Assert.Single((await Reviews().GetOverviewAsync()).Versions).Difference.Relation);
    }

    // ------------------------------------------------------------------ counting

    [Fact]
    public async Task EveryKeptVersionIsListed_AndOnlyUnreviewedDifferencesCount()
    {
        for (var day = 0; day < 4; day++)
        {
            await _history.AddAsync(Record(Text(day), day));
        }

        var twice = await KeepAsync(Record(Text() with { OperationalNotes = ["One"] }));
        await KeepAsync(Record(Text() with { OperationalNotes = ["Two"] }), FinalizedVersionPdfState.Unverified);
        await KeepAsync(Record(Text(1) with { OperationalNotes = [] }, 1), FinalizedVersionPdfState.Missing);
        var reviewed = await KeepAsync(Record(Text(2) with { OperationalNotes = [] }, 2));
        await KeepAsync(Record(Text(3), 3));
        await KeepAsync(Record(Text(4), 4), FinalizedVersionPdfState.Missing);
        await _versions.KeepAsync(ToKeep((await _history.GetByDateAsync(Day))!, FinalizedVersionPdfState.Missing)); // the own record isn't another version
        var reviews = Reviews();
        await reviews.SetReviewedAsync(reviewed, true);

        var overview = await reviews.GetOverviewAsync();
        Assert.Equal((3, 2, 6), (overview.ToReviewCount, overview.DatesToReviewCount, overview.Versions.Count));
        Assert.Equal((1, 1), (overview.Versions.Count(version => version.IsReviewed), overview.Versions.Count(version => version.IsWaiting)));
        await KeepAsync(Record(Text() with { OperationalNotes = ["One"] }, id: (await _versions.GetAsync(twice))!.Summary.Identity.RecordId)); // delivered again
        Assert.Equal(3, (await reviews.GetOverviewAsync()).ToReviewCount);
        await AssertSameAsync(overview, Reviews()); // another start of the app
    }

    [Fact]
    public async Task ADateWithoutAnOwnRecord_Waits_AndIsComparedOnceThereIsOne()
    {
        await KeepAsync(Record(Text() with { OperationalNotes = [] }), FinalizedVersionPdfState.Missing);
        var reviews = Reviews();
        var waiting = await reviews.GetOverviewAsync();
        Assert.Equal((0, true), (waiting.ToReviewCount, Assert.Single(waiting.Versions).IsWaiting));

        await _history.AddAsync(Record(Text()));
        var compared = await reviews.GetOverviewAsync();
        Assert.Equal((1, false), (compared.ToReviewCount, Assert.Single(compared.Versions).IsWaiting));
    }

    [Fact]
    public async Task AWaitingVersionThatBecomesTheRecord_IsNoOtherVersionAnyMore()
    {
        var record = Record(Text());
        await KeepAsync(record, FinalizedVersionPdfState.Missing);
        await _history.AddAsync(record);
        Assert.Empty((await Reviews().GetOverviewAsync()).Versions);
    }

    [Fact]
    public async Task ADatabaseThatCannotBeRead_IsAnError_NotZero()
    {
        await _history.AddAsync(Record(Text()));
        await KeepAsync(Record(Text() with { OperationalNotes = [] }));
        var reviews = Reviews();
        Assert.Equal(1, (await reviews.GetOverviewAsync()).ToReviewCount);
        Sql("ALTER TABLE finalized_passdown_versions RENAME TO moved;");
        await Assert.ThrowsAsync<SqliteException>(() => reviews.GetOverviewAsync());
        Sql("ALTER TABLE moved RENAME TO finalized_passdown_versions;");
        Assert.Equal(1, (await reviews.GetOverviewAsync()).ToReviewCount);
    }

    [Fact]
    public async Task ComparedTexts_AreReadOnce()
    {
        await _history.AddAsync(Record(Text()));
        await KeepAsync(Record(Text() with { OperationalNotes = [] }));
        var counting = new CountsReads(_versions);
        var reviews = new FinalizedVersionReviewService(counting, _versions, new FakeClock(Now));
        await reviews.GetOverviewAsync();
        await reviews.GetOverviewAsync();
        Assert.Equal([1], counting.Read);
        await KeepAsync(Record(Text() with { OperationalNotes = ["New"] }));
        Assert.Equal(2, (await reviews.GetOverviewAsync()).ToReviewCount);
        Assert.Equal([1, 1], counting.Read);
    }

    // ------------------------------------------------------------------ the mark

    [Fact]
    public async Task AMark_ChangesOneCellOfOneRow_AndCanBeTakenBack()
    {
        await _history.AddAsync(Record(Text()));
        var one = await KeepAsync(Record(Text() with { OperationalNotes = ["One"] }));
        await KeepAsync(Record(Text() with { OperationalNotes = ["Two"] }));
        Sql("INSERT INTO sync_entity_state (entity_type, entity_id, revision, local_content_hash, last_synced_content_hash, dirty, tombstoned, conflict_state) VALUES ('FinalizedPassdown', 'x', 1, 'h', 'h', 0, 0, 'None');", ignoreFailure: true);
        var before = Dump();

        await Reviews().SetReviewedAsync(one, true);
        var marked = Dump();
        var changed = Assert.Single(before.Zip(marked), pair => pair.First != pair.Second);
        Assert.StartsWith($"finalized_passdown_versions|{one}|reviewed_at_utc=", changed.First, StringComparison.Ordinal);
        Assert.Equal(before.Count, marked.Count);
        var version = Assert.Single((await Reviews().GetOverviewAsync()).Versions, version => version.IsReviewed); // a new start of the app
        Assert.Equal((one, Now), (version.VersionId, version.Row.ReviewedAtUtc));

        await Reviews().SetReviewedAsync(one, false);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public async Task ADeliveryAfterTheMark_KeepsIt_AndAPdfThatArrivesIsShown()
    {
        await _history.AddAsync(Record(Text()));
        var record = Record(Text() with { OperationalNotes = [] });
        var id = await KeepAsync(record, FinalizedVersionPdfState.Missing);
        var reviews = Reviews();
        await reviews.SetReviewedAsync(id, true);
        await KeepAsync(record, FinalizedVersionPdfState.Unverified);
        await _versions.KeepAsync(ToKeep(record, FinalizedVersionPdfState.Kept) with { SeenAtUtc = Now.AddDays(1) });
        await KeepAsync(record, FinalizedVersionPdfState.Missing);

        var overview = await reviews.GetOverviewAsync();
        var version = Assert.Single(overview.Versions);
        Assert.Equal((0, true, FinalizedVersionPdfState.Kept, Now.AddDays(1)), (overview.ToReviewCount, version.IsReviewed, version.Row.Summary.PdfState, version.Row.PdfKeptAtUtc));
        Assert.Equal(record.PdfBytes, (await reviews.GetPdfAsync(id))!.PdfBytes);
    }

    [Fact]
    public async Task ANewVersion_IsNeverMarkedByAnEarlierOne()
    {
        await _history.AddAsync(Record(Text()));
        var record = Record(Text() with { OperationalNotes = [] });
        var reviews = Reviews();
        await reviews.SetReviewedAsync(await KeepAsync(record), true);
        await KeepAsync(record with { Id = Guid.NewGuid() });
        await KeepAsync(WithPdf(record, "another PDF"));
        Assert.Equal(2, (await reviews.GetOverviewAsync()).ToReviewCount);
    }

    [Fact]
    public async Task AMarkThatCannotBeStored_Fails_AndIsNotThere()
    {
        await _history.AddAsync(Record(Text()));
        var id = await KeepAsync(Record(Text() with { OperationalNotes = [] }));
        var reviews = Reviews();
        Sql("CREATE TRIGGER refuse BEFORE UPDATE ON finalized_passdown_versions BEGIN SELECT RAISE(ABORT, 'synthetic failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => reviews.SetReviewedAsync(id, true));
        Assert.Equal(1, (await reviews.GetOverviewAsync()).ToReviewCount);
        Sql("DROP TRIGGER refuse;");
        await reviews.SetReviewedAsync(id, true);
        Assert.Equal(0, (await reviews.GetOverviewAsync()).ToReviewCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reviews.SetReviewedAsync(id + 100, true));
    }

    // ------------------------------------------------------------------ text and PDF of one version

    [Fact]
    public async Task TextAndPdf_AreThoseOfTheVersionAskedFor()
    {
        var own = Record(Text());
        await _history.AddAsync(own);
        var records = Enumerable.Range(1, 3).Select(number => Record(Text() with { OperationalNotes = [$"Note {number}"] })).ToList();
        var reviews = Reviews();
        var names = new HashSet<string> { (await new FinalizedPassdownPdfRetrievalService(_history).GetPdfAsync(Day))!.SuggestedFileName };
        foreach (var record in records)
        {
            var id = await KeepAsync(record);
            Assert.Equal(record.SnapshotJson, FinalizedPassdownSnapshotSerializer.Serialize((await reviews.GetAsync(id))!.Snapshot!));
            var pdf = (await reviews.GetPdfAsync(id))!;
            Assert.Equal((Convert.ToHexString(record.PdfBytes!), record.PdfSha256), (Convert.ToHexString(pdf.PdfBytes), pdf.PdfSha256));
            Assert.True(names.Add(pdf.SuggestedFileName));
        }

        Assert.Equal(own.PdfBytes, (await new FinalizedPassdownPdfRetrievalService(_history).GetPdfAsync(Day))!.PdfBytes);
    }

    [Theory]
    [InlineData(FinalizedVersionPdfState.Missing, false)]
    [InlineData(FinalizedVersionPdfState.Unverified, false)]
    [InlineData(FinalizedVersionPdfState.Kept, true)]
    public async Task WithoutTheDeclaredPdf_ThereIsNone(FinalizedVersionPdfState state, bool damaged)
    {
        await _history.AddAsync(Record(Text()));
        var id = await KeepAsync(Record(Text() with { OperationalNotes = [] }), state);
        if (damaged)
        {
            Sql("UPDATE finalized_passdown_versions SET pdf_bytes = zeroblob(pdf_size_bytes);");
        }

        Assert.Null(await Reviews().GetPdfAsync(id));
        var detail = (await Reviews().GetAsync(id))!;
        Assert.False(detail.Summary.HasFrozenPdf);
        Assert.NotNull(detail.Snapshot);
        Assert.Null(await Reviews().GetPdfAsync(id + 100));
        Assert.Null(await Reviews().GetAsync(id + 100));
    }

    [Theory]
    [InlineData("not json", 2, "could not be read")]
    [InlineData(null, 3, "newer version of the app")]
    public async Task AnUnreadableText_SaysSo_AndItsPdfStays(string? text, int schemaVersion, string reason)
    {
        await _history.AddAsync(Record(Text()));
        var record = Record(Text()) with { SnapshotSchemaVersion = schemaVersion };
        var id = await KeepAsync(text is null ? record : WithText(record, text));
        var detail = (await Reviews().GetAsync(id))!;
        Assert.Null(detail.Snapshot);
        Assert.Contains(reason, detail.UnavailableReason, StringComparison.Ordinal);
        Assert.True(detail.Summary.HasFrozenPdf);
        Assert.NotNull(await Reviews().GetPdfAsync(id));
    }

    // ------------------------------------------------------------------ with the real sync

    [Fact]
    public async Task TheCount_StaysThroughPassesRestartFolderChangeAndSyncOff()
    {
        var a = Computer("a", Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), "one");
        var b = Computer("b", Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001"), "one");
        await a.History.AddAsync(Record(Text()));
        await b.History.AddAsync(Record(Text() with { OperationalNotes = ["Other"] }));
        await a.PassAsync();
        await b.PassAsync();
        Assert.Equal(1, await b.CountAsync());

        await b.PassAsync();
        Assert.Equal(1, await b.CountAsync());

        // In another folder the pass finds nothing, but the version still waits. The number of the pass was all that was shown before.
        await b.Config.SaveAsync(new SyncConfiguration(true, Folder("two")));
        Assert.Equal(0, (await b.PassAsync()).HistoryConflictCount);
        Assert.Equal(1, await b.CountAsync());
        await b.Config.SaveAsync(new SyncConfiguration(false, Folder("two")));
        Assert.Equal(PersonalSyncOutcome.Disabled, (await b.Sync.RunAsync()).Outcome);
        Assert.Equal(1, await b.CountAsync());

        var id = Assert.Single(await b.Versions.ListAsync()).VersionId;
        await b.Reviews().SetReviewedAsync(id, true);
        await b.Config.SaveAsync(new SyncConfiguration(true, Folder("one")));
        await b.PassAsync();
        await b.PassAsync();
        Assert.Equal(0, await b.CountAsync());
        Assert.True(Assert.Single((await b.Reviews().GetOverviewAsync()).Versions).IsReviewed);
        Assert.Equal(1, await a.PassAsync().ContinueWith(_ => a.CountAsync()).Unwrap()); // a's own mark isn't set by b's
    }

    [Fact]
    public async Task AMark_SendsNothing()
    {
        var a = Computer("a", Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), "one");
        var b = Computer("b", Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001"), "one");
        await a.History.AddAsync(Record(Text()));
        await b.History.AddAsync(Record(Text() with { OperationalNotes = ["Other"] }));
        await a.PassAsync();
        await b.PassAsync();
        await b.PassAsync();
        var before = Files("one");
        await b.Reviews().SetReviewedAsync(Assert.Single(await b.Versions.ListAsync()).VersionId, true);
        await b.PassAsync();
        Assert.Equal(before, Files("one"));
    }

    // ------------------------------------------------------------------ record numbers, Scheduled and Recovery

    private static readonly Guid Shared = Guid.Parse("cccccccc-0000-4000-8000-000000000001");

    /// <summary>Another computer sends a record of the next day whose number is that of this computer's record of <see cref="Day"/>.</summary>
    [Theory]
    [InlineData("no record of its date", false)]
    [InlineData("a record of its date with the same text", false)]
    [InlineData("a record of its date with other text", false)]
    [InlineData("no record of its date", true)]
    [InlineData("a record of its date with the same text", true)]
    public async Task ANumberThatAnotherDateHas_IsToReview_WhateverItsOwnDateHas(string here, bool recovery)
    {
        var a = Computer("a", Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), "one");
        var b = Computer("b", Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001"), "one");
        var sent = Record(Text(1), 1, Shared) with { Origin = recovery ? FinalizationOrigin.Recovery : FinalizationOrigin.Scheduled };
        List<FinalizedPassdown> own = [Record(Text(), 0, Shared)];
        if (here != "no record of its date")
        {
            own.Add(Record(here.EndsWith("same text", StringComparison.Ordinal) ? Text(1) : Text(1) with { OperationalNotes = ["Own"] }, 1));
        }

        await a.History.AddAsync(sent);
        foreach (var record in own)
        {
            await b.History.AddAsync(record);
        }

        await a.PassAsync();
        Assert.Equal(1, (await b.PassAsync()).HistoryConflictCount);

        var overview = await b.Reviews().GetOverviewAsync();
        var version = Assert.Single(overview.Versions);
        Assert.Equal((1, 1, true, false, sent.PassdownDate), (overview.ToReviewCount, overview.DatesToReviewCount, version.IsToReview, version.IsWaiting, version.PassdownDate));
        Assert.Equal(here.EndsWith("other text", StringComparison.Ordinal) ? [FinalizedPassdownSection.OperationalNotes] : [], version.Difference.Sections);
        Assert.Equal(sent.Origin, version.Row.Summary.Identity.Origin);

        // The mark, a restart, the same delivery again, and taking the mark back.
        await b.Reviews().SetReviewedAsync(version.VersionId, true);
        await b.PassAsync();
        await b.PassAsync();
        overview = await b.Reviews().GetOverviewAsync();
        Assert.Equal((0, 0, true), (overview.ToReviewCount, overview.DatesToReviewCount, Assert.Single(overview.Versions).IsReviewed));
        await b.Reviews().SetReviewedAsync(version.VersionId, false);
        Assert.Equal(1, await b.CountAsync());

        // Its own text and PDF, and nothing of this computer changed.
        Assert.Equal(sent.SnapshotJson, FinalizedPassdownSnapshotSerializer.Serialize((await b.Reviews().GetAsync(version.VersionId))!.Snapshot!));
        Assert.Equal(sent.PdfBytes, (await b.Reviews().GetPdfAsync(version.VersionId))!.PdfBytes);
        Assert.Equal(own.Count, (await b.History.ListAsync()).Count);
        foreach (var record in own)
        {
            var now = (await b.History.GetByDateAsync(record.PassdownDate))!;
            Assert.Equal(record with { PdfBytes = null }, now with { PdfBytes = null });
            Assert.Equal(record.PdfBytes, now.PdfBytes);
        }
    }

    [Fact]
    public async Task TakenNumbers_CountByTheirOwnDates_BesideRealWaitingOnes()
    {
        await _history.AddAsync(Record(Text(), 0, Shared));
        await _history.AddAsync(Record(Text(1), 1));
        await KeepAsync(Record(Text(1), 1, Shared)); // equal to the record of its date, but for the number
        await KeepAsync(Record(Text(2), 2, Shared), FinalizedVersionPdfState.Missing);
        await KeepAsync(Record(Text(2) with { OperationalNotes = ["Two"] }, 2, Shared), FinalizedVersionPdfState.Unverified);
        await KeepAsync(Record(Text(2), 2), FinalizedVersionPdfState.Missing); // a free number: it still waits
        await KeepAsync(Record(Text(3), 3), FinalizedVersionPdfState.Missing);
        var overview = await Reviews().GetOverviewAsync();
        Assert.Equal((3, 2, 2, 5), (overview.ToReviewCount, overview.DatesToReviewCount, overview.Versions.Count(version => version.IsWaiting), overview.Versions.Count));
        Assert.Equal([Day.AddDays(1), Day.AddDays(2), Day.AddDays(2)], overview.Versions.Where(version => version.IsToReview).Select(version => version.PassdownDate).Order());
    }

    [Fact]
    public async Task AWaitingVersion_IsToReview_OnceAnotherDateTakesItsNumber()
    {
        await KeepAsync(Record(Text(1), 1, Shared), FinalizedVersionPdfState.Missing);
        var reviews = Reviews();
        Assert.Equal((0, true), ((await reviews.GetOverviewAsync()).ToReviewCount, Assert.Single((await reviews.GetOverviewAsync()).Versions).IsWaiting));
        await _history.AddAsync(Record(Text(), 0, Shared));
        Assert.Equal((1, false), ((await reviews.GetOverviewAsync()).ToReviewCount, Assert.Single((await reviews.GetOverviewAsync()).Versions).IsWaiting));
    }

    [Theory]
    [InlineData(true, FinalizationOrigin.Recovery)]
    [InlineData(true, FinalizationOrigin.Manual)]
    [InlineData(false, FinalizationOrigin.Recovery)]
    [InlineData(false, FinalizationOrigin.Manual)]
    public async Task ScheduledOrRecoveryAlone_NeverCounts_AndHidesNothingElse(bool sameNumber, FinalizationOrigin origin)
    {
        var own = Record(Text());
        await _history.AddAsync(own);
        var other = own with { Origin = origin, Id = sameNumber ? own.Id : Guid.NewGuid() };
        await KeepAsync(other);
        var version = Assert.Single((await Reviews().GetOverviewAsync()).Versions); // still listed, with its origin
        Assert.Equal((FinalizedVersionRelation.SameContent, origin), (version.Difference.Relation, version.Row.Summary.Identity.Origin));

        await KeepAsync(Record(Text() with { OperationalNotes = ["Other"] }, 0, other.Id) with { Origin = origin });
        Assert.Equal(1, (await Reviews().GetOverviewAsync()).ToReviewCount);
        await KeepAsync(WithText(other, own.SnapshotJson.Insert(1, "\"Unknown\":1,")));
        Assert.Equal(2, (await Reviews().GetOverviewAsync()).ToReviewCount);
        await KeepAsync(WithPdf(other, "another PDF")); // a matter of style, unless one number then stands for two PDFs
        Assert.Equal(sameNumber ? 3 : 2, (await Reviews().GetOverviewAsync()).ToReviewCount);
        await KeepAsync(other with { FinalizedAtUtc = Now.AddHours(1) });
        Assert.Equal(sameNumber ? 4 : 2, (await Reviews().GetOverviewAsync()).ToReviewCount);
    }

    [Fact]
    public async Task ScheduledOrRecoveryAlone_WithATextThatCannotBeCompared_Counts()
    {
        var own = Record(Text());
        await _history.AddAsync(own);
        await KeepAsync(own with { Origin = FinalizationOrigin.Recovery });
        Assert.Equal(0, (await Reviews().GetOverviewAsync()).ToReviewCount);
        Sql("UPDATE finalized_passdown_versions SET payload_json = 'not json';");
        Assert.Equal(1, (await Reviews().GetOverviewAsync()).ToReviewCount);
    }

    [Fact]
    public async Task OneRecordAsScheduledAndAsRecovery_IsNoConflictAfterASync()
    {
        var a = Computer("a", Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), "one");
        var b = Computer("b", Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001"), "one");
        var own = Record(Text(), 0, Shared);
        await a.History.AddAsync(own with { Origin = FinalizationOrigin.Recovery });
        await b.History.AddAsync(own);
        await a.PassAsync();
        await b.PassAsync();
        Assert.Equal(0, (await b.PassAsync()).HistoryConflictCount);
        var overview = await b.Reviews().GetOverviewAsync();
        Assert.Equal((0, FinalizationOrigin.Recovery), (overview.ToReviewCount, Assert.Single(overview.Versions).Row.Summary.Identity.Origin));
        Assert.Equal(FinalizationOrigin.Scheduled, (await b.History.GetByIdAsync(Shared))!.Origin);
    }

    // ------------------------------------------------------------------ set-up

    private sealed record SimulatedComputer(
        SqliteFinalizedPassdownRepository History, SqliteFinalizedPassdownVersionRepository Versions, ISyncConfigurationStore Config, PersonalSyncService Sync)
    {
        public FinalizedVersionReviewService Reviews() => new(Versions, Versions, new FakeClock(Now));

        public async Task<int> CountAsync() => (await Reviews().GetOverviewAsync()).ToReviewCount;

        public async Task<PersonalSyncResult> PassAsync()
        {
            var result = await Sync.RunAsync();
            Assert.Equal(PersonalSyncOutcome.Completed, result.Outcome);
            return result;
        }
    }

    private SimulatedComputer Computer(string name, Guid device, string folder)
    {
        var db = new SqliteConnectionFactory(Path.Combine(_root, $"{name}.db"));
        new MigrationRunner(db, FinalizedVersionPreservationTests.AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        var config = new FileSyncConfigurationStore(Path.Combine(_root, $"{name}.json"));
        config.SaveAsync(new SyncConfiguration(true, Folder(folder))).Wait();
        var ids = new FixedDeviceId(device);
        var history = new SqliteFinalizedPassdownRepository(db);
        var versions = new SqliteFinalizedPassdownVersionRepository(db);
        return new SimulatedComputer(history, versions, config, new PersonalSyncService(
            new PersonalSyncSettingsService(config, new SyncFolderValidator(), new NoSuggestions(), ids, new FakeClock(Now)), config, ids, new SqliteAssociateDraftRepository(db),
            new SqliteOperationalNoteRepository(db), history, new SqliteSyncEntityStateRepository(db), new SqliteSyncConflictRepository(db), new FakeClock(Now),
            new SqliteMonthlyErtRepository(db), new SqliteErtDateOverrideRepository(db), new SqliteUnitOfWorkFactory(db), finalizedVersionRepository: versions));
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private List<string> Files(string folder) => Directory.EnumerateFiles(Folder(folder), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => $"{path}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}|{File.GetLastWriteTimeUtc(path):O}").ToList();

    private FinalizedVersionReviewService Reviews() => new(_versions, _versions, new FakeClock(Now));

    private static async Task AssertSameAsync(FinalizedVersionOverview expected, FinalizedVersionReviewService reviews)
    {
        var actual = await reviews.GetOverviewAsync();
        Assert.Equal(expected.Versions.Select(version => (version.Row, version.Difference.Relation)), actual.Versions.Select(version => (version.Row, version.Difference.Relation)));
        Assert.Equal((expected.ToReviewCount, expected.DatesToReviewCount), (actual.ToReviewCount, actual.DatesToReviewCount));
    }

    internal static FinalizedPassdownSnapshot Text(int day = 0) => new(
        FinalizedPassdownSnapshot.CurrentSchemaVersion, Day.AddDays(day), "Synthetic day",
        new FinalizedParkHoursSnapshot(FinalizedParkHoursStatus.Open, "10:00 AM - 9:00 PM", "Open", "10:00 AM", "10:15 AM", null, null),
        new FinalizedAttendanceSnapshot(12000, 500), new FinalizedEarlyRideTimeSnapshot(false, null, []), new FinalizedDailyFeatureSnapshot("Feature", "Synthetic"),
        ["Synthetic note"],
        [new FinalizedProductCategorySnapshot("Daily Admission", FinalizedProductSectionTier.KeySelling, [new FinalizedProductRowSnapshot("Park Ticket", "$49.99", null, null, null)])],
        false, "Sep 10 • 6:02 AM");

    internal static FinalizedPassdown Record(FinalizedPassdownSnapshot text, int day = 0, Guid? id = null)
    {
        var record = new FinalizedPassdown(id ?? Guid.NewGuid(), Day.AddDays(day), Now, text.SchemaVersion, "", "", FinalizationOrigin.Scheduled, null, null, null);
        return WithText(WithPdf(record, $"{day} {string.Join('|', text.OperationalNotes)} {text.GeneratedAtText}"), FinalizedPassdownSnapshotSerializer.Serialize(text));
    }

    private static FinalizedPassdown WithText(FinalizedPassdown record, string json) => record with { SnapshotJson = json, ContentHash = FinalizedPassdownSnapshotSerializer.ComputeContentHash(json) };

    private static FinalizedPassdown WithPdf(FinalizedPassdown record, string content)
    {
        var pdf = Encoding.UTF8.GetBytes($"%PDF-1.4 synthetic {content}");
        return record with { PdfBytes = pdf, PdfSha256 = Convert.ToHexStringLower(SHA256.HashData(pdf)), PdfSizeBytes = pdf.LongLength };
    }

    private static FinalizedVersionToKeep ToKeep(FinalizedPassdown record, FinalizedVersionPdfState state)
    {
        var payload = FinalizedPassdownSyncPayload.FromDomain(record);
        return new FinalizedVersionToKeep(
            payload.ToIdentity(), FinalizedPassdownSyncPayload.CurrentSchemaVersion, FinalizedPassdownSyncPayloadSerializer.Serialize(payload), Other, Now, state,
            state == FinalizedVersionPdfState.Kept ? record.PdfBytes : null);
    }

    private async Task<long> KeepAsync(FinalizedPassdown record, FinalizedVersionPdfState state = FinalizedVersionPdfState.Kept)
    {
        var keep = ToKeep(record, state);
        await _versions.KeepAsync(keep);
        return Assert.Single(await _versions.ListAsync(), version => version.Identity == keep.Identity).VersionId;
    }

    private void Sql(string sql, bool ignoreFailure = false)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException) when (ignoreFailure)
        {
        }
    }

    /// <summary>Every cell of every table, so that nothing can change unseen.</summary>
    private List<string> Dump()
    {
        using var connection = _db.OpenConnection();
        var cells = new List<string>();
        foreach (var table in Strings(connection, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT rowid, * FROM \"{table}\" ORDER BY 1;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                for (var column = 1; column < reader.FieldCount; column++)
                {
                    var value = reader.GetValue(column);
                    cells.Add($"{table}|{reader.GetValue(0)}|{reader.GetName(column)}={(value is byte[] bytes ? Convert.ToHexString(bytes) : value)}");
                }
            }
        }

        return cells;
    }

    private static List<string> Strings(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private sealed class CountsReads(IFinalizedVersionReviewRepository inner) : IFinalizedVersionReviewRepository
    {
        public List<int> Read { get; } = [];

        public Task<IReadOnlyList<FinalizedVersionReviewRow>> ListForReviewAsync(CancellationToken cancellationToken = default) => inner.ListForReviewAsync(cancellationToken);

        public Task<IReadOnlyList<FinalizedVersionTexts>> ReadTextsAsync(IReadOnlyCollection<long> versionIds, CancellationToken cancellationToken = default)
        {
            Read.Add(versionIds.Count);
            return inner.ReadTextsAsync(versionIds, cancellationToken);
        }

        public Task<bool> SetReviewedAsync(long versionId, DateTimeOffset? reviewedAtUtc, CancellationToken cancellationToken = default) => inner.SetReviewedAsync(versionId, reviewedAtUtc, cancellationToken);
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
