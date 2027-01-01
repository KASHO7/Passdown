using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.Tests.Storage.Repositories;

/// <summary>RC.19 Stage 5 (spec §9.4): the original hours and their replacement are saved in one transaction, once, and only from official answers.</summary>
public sealed class ParkHoursHistoryStorageTests : IDisposable
{
    private const string Noon8 = """{"OpeningTime":"12:00:00","ClosingTime":"20:00:00","WaterparkOpeningTime":null,"WaterparkClosingTime":null}""";
    private const string Noon2 = """{"OpeningTime":"12:00:00","ClosingTime":"14:00:00","WaterparkOpeningTime":null,"WaterparkClosingTime":null}""";

    private static readonly DateOnly Day = new(2027, 4, 10);
    private static readonly DateTimeOffset T0 = new(2027, 4, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteRepositoryTestFixture _fixture = new();
    private readonly SqliteDatedResultRepository _results;
    private readonly SqliteParkHoursHistoryRepository _history;

    public ParkHoursHistoryStorageTests()
    {
        _results = new(_fixture.ConnectionFactory);
        _history = new(_fixture.ConnectionFactory);
    }

    public void Dispose() => _fixture.Dispose();

    private static DatedResultKey Key(SourceCategory category = SourceCategory.ParkHours) => new(category, Day);

    private static SourceEvidence Evidence(RetrievalStatus status, DateTimeOffset at) => new(
        "Park hours", new Uri("https://www.sixflags.com/carowinds/park-hours"), at, status, "Synthetic.", RetrievalStrategy.Html, Day, Day, null);

    private Task Save(string? payload, DateTimeOffset at, RetrievalStatus status = RetrievalStatus.Verified) => _results.RecordSuccessAsync(Key(), Evidence(status, at), payload);

    private async Task<ParkHoursRecord?> Record() => (await _history.GetRangeAsync(Day, Day)).SingleOrDefault()?.Record;

    private int Execute(string sql)
    {
        using var connection = _fixture.ConnectionFactory.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    [Fact]
    public async Task AChange_KeepsTheFirstHours_WithTheTimesTheyWereSeen()
    {
        await Save(Noon8, T0);
        await Save(Noon8, T0.AddDays(5));
        await Save(Noon2, T0.AddDays(9));

        var record = await Record();
        Assert.Equal(2, record!.Seen.Count);
        Assert.Equal(new ParkHoursSeen(new(new(12, 0), new(20, 0)), T0, T0.AddDays(5)), record.Seen[0]);
        Assert.Equal(new(new(12, 0), new(14, 0)), record.Seen[1].Hours);
        Assert.Equal(T0.AddDays(9), record.Seen[1].FirstSeenAt);
        Assert.Contains("14:00", (await _results.GetAsync(Key()))!.SuccessPayloadJson);
    }

    [Fact]
    public async Task TheSameAnswerAgain_AddsNothing()
    {
        await Save(Noon8, T0);
        await Save(Noon2, T0.AddDays(1));
        await Save(Noon2, T0.AddDays(2));
        await Save(Noon2, T0.AddDays(2));

        Assert.Equal(2, (await Record())!.Seen.Count);
    }

    [Fact]
    public async Task AClosureAndAChangeBack_AreEachRecorded()
    {
        await Save(Noon8, T0);
        await Save(null, T0.AddDays(1), RetrievalStatus.Closed);
        await Save(Noon8, T0.AddDays(2));

        Assert.Equal([false, true, false], (await Record())!.Seen.Select(s => s.Hours.IsClosed));
    }

    [Fact]
    public async Task HoursSavedByAnEarlierVersion_BecomeTheFirstOnes()
    {
        await Save(Noon8, T0);
        Execute("DELETE FROM official_reference_documents;"); // as an earlier application version leaves it

        await Save(Noon2, T0.AddDays(9));

        var record = await Record();
        Assert.Equal(T0, record!.Seen[0].FirstSeenAt);
        Assert.Equal(new TimeOnly(20, 0), record.Seen[0].Hours.Closes);
        Assert.Equal(T0.AddDays(9), record.RecordingSince);
    }

    [Fact]
    public async Task HoursAnEarlierVersionReplacedInBetween_AreTakenInFirst()
    {
        await Save(Noon8, T0);
        Execute($"UPDATE dated_results SET success_payload_json = '{Noon2.Replace("14:", "18:")}', success_checked_at_utc = '{T0.AddDays(3):O}';");

        await Save(Noon2, T0.AddDays(9));

        Assert.Equal([20, 18, 14], (await Record())!.Seen.Select(s => s.Hours.Closes!.Value.Hour));
    }

    [Fact]
    public async Task FailedChecks_BlankAnswers_AndOtherSources_RecordNothing()
    {
        await Save(Noon8, T0);
        await _results.RecordFailedAttemptAsync(Key(), Evidence(RetrievalStatus.Error, T0.AddDays(1)));
        await _results.RecordNoOfferAttemptRetainingVerifiedAsync(Key(), Evidence(RetrievalStatus.NotPublished, T0.AddDays(2)));
        await _results.RecordSuccessAsync(Key(SourceCategory.DatedFastLane), Evidence(RetrievalStatus.Verified, T0.AddDays(3)), Noon2);
        await Save(null, T0.AddDays(4), RetrievalStatus.NotPublished);
        await Save("{ damaged", T0.AddDays(5));

        Assert.Single((await Record())!.Seen);
    }

    [Theory]
    [InlineData("INSERT ON dated_results")]
    [InlineData("UPDATE ON dated_results")]
    [InlineData("INSERT ON official_reference_documents")]
    [InlineData("UPDATE ON official_reference_documents")]
    public async Task WhenEitherWriteFails_NeitherIsKept_AndTheNextCheckCompletesBoth(string failing)
    {
        await Save(Noon8, T0);
        Execute($"CREATE TRIGGER fail BEFORE {failing} BEGIN SELECT RAISE(ABORT, 'synthetic failure'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => Save(Noon2, T0.AddDays(9)));

        Assert.Single((await Record())!.Seen);
        Assert.Contains("20:00", (await _results.GetAsync(Key()))!.SuccessPayloadJson);

        Execute("DROP TRIGGER fail;");
        await Save(Noon2, T0.AddDays(9).AddMinutes(10));

        var record = await Record();
        Assert.Equal(2, record!.Seen.Count);
        Assert.Equal(T0.AddDays(9).AddMinutes(10), record.Seen[1].FirstSeenAt);
        Assert.Contains("14:00", (await _results.GetAsync(Key()))!.SuccessPayloadJson);
    }

    [Fact]
    public async Task AWriteCutOffBeforeItsCommit_LeavesTheOriginalHours()
    {
        await Save(Noon8, T0);
        await using (var connection = await _fixture.ConnectionFactory.OpenConnectionAsync())
        await using (var transaction = (SqliteTransaction)await connection.BeginTransactionAsync())
        {
            await SqliteParkHoursHistoryRepository.ObserveAsync(connection, transaction, Day, null, null, PublishedHours.Closed, Evidence(RetrievalStatus.Closed, T0.AddDays(1)), default);
        } // never committed, as when the application ends here

        Assert.Single((await Record())!.Seen);
    }

    [Fact]
    public async Task TwoWritersAtOnce_LoseNoVersion()
    {
        await Save(Noon8, T0);
        await Task.WhenAll(Enumerable.Range(1, 6).Select(i => Task.Run(() => Save(Noon2.Replace("14:", $"{12 + i}:"), T0.AddDays(i)))));

        var seen = (await Record())!.Seen;
        Assert.Equal(20, seen[0].Hours.Closes!.Value.Hour);
        Assert.Equal(Enumerable.Range(13, 6), seen.Skip(1).Select(s => s.Hours.Closes!.Value.Hour).Order());
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("""{"Date":"2027-04-10","RecordingSince":"2027-04-01T12:00:00+00:00","Seen":[],"Version":99}""")]
    public async Task ARecordThatCannotBeRead_IsKeptAside_AndNewHoursAreStillSaved(string damaged)
    {
        await Save(Noon8, T0);
        Execute($"UPDATE official_reference_documents SET success_payload_json = '{damaged}';");
        Assert.Null((await _history.GetRangeAsync(Day, Day)).Single().Record);

        await Save(Noon2, T0.AddDays(9));

        var record = await Record();
        Assert.True(record!.HasUnreadablePast);
        Assert.Equal(2, record.Seen.Count); // the hours stored in the row were still known
        using var connection = _fixture.ConnectionFactory.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT success_payload_json FROM official_reference_documents WHERE source_id LIKE 'park-hours.seen/2027-04-10/unreadable/%';";
        Assert.Equal(damaged, command.ExecuteScalar());
    }
}
