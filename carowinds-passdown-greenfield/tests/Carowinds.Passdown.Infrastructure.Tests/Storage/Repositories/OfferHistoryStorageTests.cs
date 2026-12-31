using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;

namespace Carowinds.Passdown.Infrastructure.Tests.Storage.Repositories;

/// <summary>RC.19 Stage 6 (spec §9.3): a history document is read, merged and written in one step, or not at all.</summary>
public sealed class OfferHistoryStorageTests : IDisposable
{
    private const string Id = "deals.official";
    private static readonly DateTimeOffset T0 = new(2027, 4, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteRepositoryTestFixture _fixture = new();

    private SqliteOfficialReferenceDocumentRepository Repository => new(_fixture.ConnectionFactory);

    public void Dispose() => _fixture.Dispose();

    private static SourceEvidence Evidence(DateTimeOffset at) =>
        new("Deals", new Uri("https://www.sixflags.com/carowinds/special-offers"), at, RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, null, null, null);

    private object? Scalar(string sql)
    {
        using var connection = _fixture.ConnectionFactory.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public async Task WritersAtOnce_LoseNothing()
    {
        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() =>
            Repository.MergeSuccessAsync(Id, Evidence(T0.AddMinutes(i)), (json, _) => new($"{json}[{i}]")))));

        var stored = (await Repository.GetAsync(Id))!.SuccessPayloadJson!;
        Assert.All(Enumerable.Range(1, 8), i => Assert.Contains($"[{i}]", stored));
    }

    [Fact]
    public async Task AFailureWhileMergingOrWriting_LeavesTheStoredHistory_AndARetryWorks()
    {
        await Repository.MergeSuccessAsync(Id, Evidence(T0), (_, _) => new("first"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MergeSuccessAsync(Id, Evidence(T0.AddDays(1)), (_, _) => throw new InvalidOperationException()));
        Scalar("CREATE TRIGGER refuse BEFORE INSERT ON official_reference_documents BEGIN SELECT RAISE(ABORT, 'synthetic'); END;");
        await Assert.ThrowsAnyAsync<Exception>(() => Repository.MergeSuccessAsync(Id, Evidence(T0.AddDays(1)), (_, _) => new("second", PreviousIsUnreadable: true)));
        Assert.Equal(("first", T0), ((await Repository.GetAsync(Id))!.SuccessPayloadJson, (await Repository.GetAsync(Id))!.SuccessCheckedAt!.Value)); // moved aside and back
        Scalar("DROP TRIGGER refuse;");

        await Repository.MergeSuccessAsync(Id, Evidence(T0.AddDays(1)), (json, at) => new($"{json}, {at:yyyy-MM-dd}, second"));
        Assert.Equal("first, 2027-04-01, second", (await Repository.GetAsync(Id))!.SuccessPayloadJson);
    }

    [Fact]
    public async Task AnUnreadableDocument_IsKeptAside()
    {
        await Repository.MergeSuccessAsync(Id, Evidence(T0), (_, _) => new("{ damaged"));

        await Repository.MergeSuccessAsync(Id, Evidence(T0.AddDays(1)), (_, _) => new("new", PreviousIsUnreadable: true));

        Assert.Equal("new", (await Repository.GetAsync(Id))!.SuccessPayloadJson);
        Assert.Equal("{ damaged", Scalar("SELECT success_payload_json FROM official_reference_documents WHERE source_id LIKE 'deals.official/unreadable/%';"));
    }
}
