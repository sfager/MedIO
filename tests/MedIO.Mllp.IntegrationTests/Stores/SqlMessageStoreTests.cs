using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Storage;
using MedIO.Mllp.Stores.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MedIO.Mllp.IntegrationTests.Stores;

/// <summary>
/// Runs against a real SQL Server: LocalDB by default (in a throwaway database), or any SQL Server or Azure SQL database whose connection
/// string is configured (see <see cref="TestDatabase"/>). Skipped when neither is available.
/// Each run creates its own uniquely named table and drops it afterwards; only synthetic data is written.
/// </summary>
[TestFixture]
public class SqlMessageStoreTests
{
    private string _connectionString = null!;
    private string _table = null!;
    private TestDatabase? _database;

    [OneTimeSetUp]
    public async Task CreateTable()
    {
        _database = await TestDatabase.AcquireAsync();
        _connectionString = _database.ConnectionString;

        _table = "MllpTest_" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            await using var store = NewStoreDisposable();
            await store.Store.EnsureSchemaAsync(CancellationToken.None);
        }
        catch (SqlException ex)
        {
            Assert.Fail($"The SQL connection for {_database.Description} could not be used (for a configured server, check its firewall rule for this machine and the credentials): {ex.Message}");
        }
    }

    [OneTimeTearDown]
    public async Task DropTable()
    {
        if (_database is null)
        {
            return;
        }

        try
        {
            if (_table is not null)
            {
                await using var connection = new SqlConnection(_connectionString);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"IF OBJECT_ID(N'[dbo].[{_table}]', N'U') IS NOT NULL DROP TABLE [dbo].[{_table}];";
                await command.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            await _database.DisposeAsync(); // drops the LocalDB database; does nothing for a configured server
        }
    }

    [SetUp]
    public async Task EmptyTable() => await Execute($"DELETE FROM [dbo].[{_table}];");

    private sealed class StoreHandle(SqlMessageStore store) : IAsyncDisposable
    {
        public SqlMessageStore Store { get; } = store;

        public ValueTask DisposeAsync()
        {
            Store.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private StoreHandle NewStoreDisposable(Action<MllpSqlStoreOptions>? configure = null)
    {
        var options = new MllpSqlStoreOptions { ConnectionString = _connectionString, TableName = _table };
        configure?.Invoke(options);
        return new StoreHandle(new SqlMessageStore(options, new SinkLogger<SqlMessageStore>(new LogSink())));
    }

    private static StoredMessage Message(string id, string app = "LABAPP", DateTimeOffset? receivedAt = null, string text = "MSH|^~\\&|LABAPP|MAIN\rPID|1||PAT-1\r") => new()
    {
        Partner = "P",
        Feed = "Results",
        SenderApplication = app,
        SenderFacility = "MAIN",
        MessageType = "ORU^R01",
        ControlId = id,
        PartitionKey = "PAT-1",
        Text = text,
        ReceivedAt = receivedAt ?? DateTimeOffset.UtcNow,
    };

    private async Task Execute(string sql)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<T> Scalar<T>(string sql)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private Task<int> Count(string where = "1=1") => Scalar<int>($"SELECT COUNT(*) FROM [dbo].[{_table}] WHERE {where};");

    [Test]
    public async Task SaveAsync_NewMessage_ReturnsTrueAndStoresEveryField()
    {
        await using var h = NewStoreDisposable();
        var message = Message("SQL-1");

        var saved = await h.Store.SaveAsync(message, CancellationToken.None);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Partner, Feed, SenderApplication, SenderFacility, MessageType, ControlId, PartitionKey, Body, ReceivedAt FROM [dbo].[{_table}];";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.That(await reader.ReadAsync(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.True);
            Assert.That(reader.GetString(0), Is.EqualTo("P"));
            Assert.That(reader.GetString(1), Is.EqualTo("Results"));
            Assert.That(reader.GetString(2), Is.EqualTo("LABAPP"));
            Assert.That(reader.GetString(3), Is.EqualTo("MAIN"));
            Assert.That(reader.GetString(4), Is.EqualTo("ORU^R01"));
            Assert.That(reader.GetString(5), Is.EqualTo("SQL-1"));
            Assert.That(reader.GetString(6), Is.EqualTo("PAT-1"));
            Assert.That(reader.GetString(7), Is.EqualTo(message.Text), "body round-trips exactly, including carriage returns");
            Assert.That(reader.GetDateTime(8), Is.EqualTo(message.ReceivedAt.UtcDateTime).Within(TimeSpan.FromMilliseconds(5)));
        });
    }

    [Test]
    public async Task SaveAsync_NonAsciiBody_RoundTrips()
    {
        await using var h = NewStoreDisposable();
        var text = "MSH|^~\\&|LABAPP|MAIN\rNTE|1||Zoë café 中文\r";

        await h.Store.SaveAsync(Message("SQL-2", text: text), CancellationToken.None);

        Assert.That(await Scalar<string>($"SELECT Body FROM [dbo].[{_table}];"), Is.EqualTo(text));
    }

    [Test]
    public async Task SaveAsync_SameMessageAgain_ReturnsFalseAndKeepsOneRow()
    {
        await using var h = NewStoreDisposable();

        var first = await h.Store.SaveAsync(Message("SQL-3"), CancellationToken.None);
        var retry = await h.Store.SaveAsync(Message("SQL-3"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(retry, Is.False);
        });
        Assert.That(await Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task SaveAsync_SameControlIdFromAnotherSender_IsStoredToo()
    {
        await using var h = NewStoreDisposable();

        await h.Store.SaveAsync(Message("SQL-4", app: "A"), CancellationToken.None);
        var other = await h.Store.SaveAsync(Message("SQL-4", app: "B"), CancellationToken.None);

        Assert.That(other, Is.True);
        Assert.That(await Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task SaveAsync_TwoStoresRacingOnTheSameMessage_ExactlyOneWins()
    {
        await using var a = NewStoreDisposable();
        await using var b = NewStoreDisposable();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
            (i % 2 == 0 ? a : b).Store.SaveAsync(Message("SQL-5"), CancellationToken.None).AsTask().GetAwaiter().GetResult())));

        Assert.That(results.Count(r => r), Is.EqualTo(1));
        Assert.That(await Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task SaveAsync_ManyMessages_KeepInsertOrderInTheKey()
    {
        await using var h = NewStoreDisposable();
        for (var i = 0; i < 10; i++)
        {
            await h.Store.SaveAsync(Message($"ORD-{i:D2}"), CancellationToken.None);
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT ControlId FROM [dbo].[{_table}] ORDER BY Id;";
        var ids = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                ids.Add(reader.GetString(0));
            }
        }

        Assert.That(ids, Is.EqualTo(Enumerable.Range(0, 10).Select(i => $"ORD-{i:D2}")));
    }

    [Test]
    public async Task EnsureSchema_RunTwice_IsHarmlessAndTheIndexesExist()
    {
        await using var a = NewStoreDisposable();
        await using var b = NewStoreDisposable();

        await a.Store.EnsureSchemaAsync(CancellationToken.None);
        await b.Store.EnsureSchemaAsync(CancellationToken.None);

        var indexes = await Scalar<int>(
            $"SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(N'[dbo].[{_table}]') AND name IN (N'UX_{_table}_Sender_ControlId', N'IX_{_table}_ReceivedAt');");
        Assert.That(indexes, Is.EqualTo(2));
    }

    [Test]
    public async Task SaveAsync_AutoMigrateOffAndNoTable_Fails()
    {
        await using var h = NewStoreDisposable(o => { o.TableName = "MllpTest_missing_" + Guid.NewGuid().ToString("N")[..6]; o.AutoMigrate = false; });

        Assert.ThrowsAsync<SqlException>(async () => await h.Store.SaveAsync(Message("SQL-6"), CancellationToken.None).AsTask());
    }

    [Test]
    public async Task PurgeAsync_DeletesOnlyMessagesOlderThanTheDefaultSevenDays()
    {
        await using var h = NewStoreDisposable();
        var now = DateTimeOffset.UtcNow;
        await h.Store.SaveAsync(Message("OLD-1", receivedAt: now.AddDays(-8)), CancellationToken.None);
        await h.Store.SaveAsync(Message("OLD-2", receivedAt: now.AddDays(-30)), CancellationToken.None);
        await h.Store.SaveAsync(Message("NEW-1", receivedAt: now.AddDays(-6)), CancellationToken.None);
        await h.Store.SaveAsync(Message("NEW-2", receivedAt: now), CancellationToken.None);
        using var metrics = new MetricsCollector();

        var purged = await h.Store.PurgeAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(purged, Is.EqualTo(2));
            Assert.That(metrics.Get("mllp.store.purged", "mllp.kind=message", "mllp.store=sql"), Is.EqualTo(2));
        });
        Assert.That(await Count("ControlId LIKE 'OLD-%'"), Is.Zero);
        Assert.That(await Count("ControlId LIKE 'NEW-%'"), Is.EqualTo(2));
    }

    [Test]
    public async Task PurgeAsync_ManyOldRows_AreDeletedInBatches()
    {
        await using var h = NewStoreDisposable(o => o.PurgeBatchSize = 3);
        for (var i = 0; i < 10; i++)
        {
            await h.Store.SaveAsync(Message($"OLD-{i}", receivedAt: DateTimeOffset.UtcNow.AddDays(-9)), CancellationToken.None);
        }

        var purged = await h.Store.PurgeAsync(CancellationToken.None);

        Assert.That(purged, Is.EqualTo(10));
        Assert.That(await Count(), Is.Zero);
    }

    [Test]
    public async Task PurgeAsync_ShorterRetention_IsHonoured()
    {
        await using var h = NewStoreDisposable(o => o.Retention = TimeSpan.FromHours(1));
        await h.Store.SaveAsync(Message("A", receivedAt: DateTimeOffset.UtcNow.AddHours(-2)), CancellationToken.None);
        await h.Store.SaveAsync(Message("B", receivedAt: DateTimeOffset.UtcNow.AddMinutes(-30)), CancellationToken.None);

        await h.Store.PurgeAsync(CancellationToken.None);

        Assert.That(await Scalar<string>($"SELECT ControlId FROM [dbo].[{_table}];"), Is.EqualTo("B"));
    }

    [Test]
    public async Task PurgeAsync_NothingExpired_DeletesNothing()
    {
        await using var h = NewStoreDisposable();
        await h.Store.SaveAsync(Message("KEEP"), CancellationToken.None);

        Assert.That(await h.Store.PurgeAsync(CancellationToken.None), Is.Zero);
    }

    [Test]
    public async Task PurgeService_RunningInTheBackground_RemovesExpiredMessagesOnItsInterval()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(SinkLogger<>));
        services.AddSingleton(new LogSink());
        services.AddMllp().AddMllpSqlStore(o =>
        {
            o.ConnectionString = _connectionString;
            o.TableName = _table;
            o.PurgeInterval = TimeSpan.FromMilliseconds(200);
        });
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<SqlMessageStore>().SaveAsync(Message("BG-1", receivedAt: DateTimeOffset.UtcNow.AddDays(-10)), CancellationToken.None);
        var purge = provider.GetServices<IHostedService>().Single(s => s.GetType().Name == "SqlPurgeService");

        await purge.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (await Count() > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        await purge.StopAsync(CancellationToken.None);
        Assert.That(await Count(), Is.Zero);
    }

    [Test]
    public async Task Server_SqlFeed_StoresARetriedMessageOnceAcrossReplicasAndHandlesItOnce()
    {
        void Extend(IServiceCollection services, IMllpBuilder builder) =>
            builder.AddMllpSqlStore(o => { o.ConnectionString = _connectionString; o.TableName = _table; });
        await using var a = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "Sql"), extend: Extend);
        await using var b = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "Sql"), extend: Extend);
        await using var c = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "Sql"), extend: Extend);

        var codes = new List<AckCode?>();
        foreach (var server in new[] { a, b, c })
        {
            await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
            await client.SendAsync(Hl7Samples.Message(controlId: "E2E-1", patientId: "PAT-E2E"));
            codes.Add((await client.ReadAckAsync())?.Code);
        }

        Assert.Multiple(() =>
        {
            Assert.That(codes, Has.All.EqualTo(AckCode.AA));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(1));
        });
        Assert.That(await Count("ControlId = 'E2E-1'"), Is.EqualTo(1));
    }

    [Test]
    public async Task Server_SqlUnreachable_AnswersArSoTheSenderRetries()
    {
        void Extend(IServiceCollection services, IMllpBuilder builder) =>
            builder.AddMllpSqlStore(o =>
            {
                o.ConnectionString = "Server=tcp:127.0.0.1,1;Database=nothing;User Id=x;Password=x;Encrypt=False;Connect Timeout=2";
                o.AutoMigrate = false;
                o.CommandTimeout = TimeSpan.FromSeconds(2);
            });
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "Sql"), extend: Extend);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "E2E-2"));
        var ack = await client.ReadAckAsync(TimeSpan.FromSeconds(20));

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(string.Join("\n", server.Logs.Lines), Does.Not.Contain("Password=").And.Not.Contain("User Id="));
        });
    }
}
