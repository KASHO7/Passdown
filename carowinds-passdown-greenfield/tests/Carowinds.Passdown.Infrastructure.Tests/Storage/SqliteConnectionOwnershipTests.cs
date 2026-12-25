using System.Reflection;
using Carowinds.Passdown.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.Tests.Storage;

/// <summary>
/// Two operations never share one database connection. Microsoft.Data.Sqlite before 10.0.13 could hand the same pooled
/// connection to two callers that opened at the same moment (dotnet/efcore issue 39008); the second then failed with
/// "cannot start a transaction within a transaction". It is a race, so <see cref="SimultaneousOpens_NeverShareAConnection"/> can pass
/// with a defective library; <see cref="TheLibrary_HasTheOwnershipCorrection"/> is the certain guard against going back.
/// </summary>
public sealed class SqliteConnectionOwnershipTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"carowinds-passdown-ownership-tests-{Guid.NewGuid():N}.db");

    [Fact]
    public void TheLibrary_HasTheOwnershipCorrection()
    {
        var text = typeof(SqliteConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.True(Version.Parse(text.Split('+', '-')[0]) >= new Version(10, 0, 13), $"Microsoft.Data.Sqlite {text} can lend one connection twice.");
    }

    [Fact]
    public void SimultaneousOpens_NeverShareAConnection()
    {
        const int Openers = 16;
        const int Waves = 500;
        var factory = new SqliteConnectionFactory(_databasePath);
        var owners = new SqliteConnection?[Openers];
        var failures = new Exception?[Openers];
        var shared = 0;
        using var barrier = new Barrier(Openers + 1);

        // Every wave starts with an empty pool, all owners stay open until the handles are compared.
        var threads = Enumerable.Range(0, Openers).Select(i => new Thread(() =>
        {
            for (var wave = 0; wave < Waves; wave++)
            {
                barrier.SignalAndWait();
                try
                {
                    owners[i] = factory.OpenConnection();
                }
                catch (Exception ex)
                {
                    failures[i] ??= ex;
                }

                barrier.SignalAndWait();
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(thread => thread.Start());

        for (var wave = 0; wave < Waves; wave++)
        {
            using (var connection = factory.OpenConnection())
            {
                SqliteConnection.ClearPool(connection);
            }

            barrier.SignalAndWait();
            barrier.SignalAndWait();
            var open = owners.OfType<SqliteConnection>().ToList();
            shared += open.Count - open.Select(owner => owner.Handle!.DangerousGetHandle()).Distinct().Count();
            open.ForEach(owner => owner.Dispose());
            Array.Clear(owners);
        }

        threads.ForEach(thread => thread.Join());
        Assert.All(failures, Assert.Null);
        Assert.Equal(0, shared);
    }

    public void Dispose()
    {
        using (var connection = new SqliteConnectionFactory(_databasePath).OpenConnection())
        {
            SqliteConnection.ClearPool(connection);
        }

        File.Delete(_databasePath);
    }
}
