using Microsoft.Data.SqlClient;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>
/// The SQL Server the SQL tests run against. A connection string set in user secrets or <c>MEDIO_TEST_SQL_CONNECTION</c>
/// (Azure SQL, a network or remote SQL Server, a container) wins and is used as given; the tests only create and drop their
/// own uniquely named table in it. Otherwise the tests use SQL Server LocalDB, in a throwaway database created for the run and
/// dropped afterwards. If neither is available the tests are skipped, with instructions.
/// A connection string that is set but cannot be used is never replaced by LocalDB: that would hide a typo or a firewall rule.
/// </summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private const string LocalDbServer = @"(localdb)\MSSQLLocalDB";

    private readonly string? _masterConnectionString;
    private readonly string? _databaseName;

    private TestDatabase(string connectionString, string? masterConnectionString, string? databaseName, string description)
    {
        ConnectionString = connectionString;
        _masterConnectionString = masterConnectionString;
        _databaseName = databaseName;
        Description = description;
    }

    /// <summary>The connection string the tests should use.</summary>
    public string ConnectionString { get; }

    /// <summary>Where the tests are running, without credentials, for messages.</summary>
    public string Description { get; }

    /// <summary>Resolves the database, or skips the calling test fixture when none is available.</summary>
    public static async Task<TestDatabase> AcquireAsync()
    {
        if (TestSecrets.SqlConnectionString is { Length: > 0 } configured)
        {
            return new TestDatabase(configured, null, null, "the configured SQL Server");
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore(SkipMessage("LocalDB is only available on Windows"));
        }

        var master = $"Server={LocalDbServer};Integrated Security=true;Initial Catalog=master;Connect Timeout=15";
        var name = "MedIOMllpTest_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{name}];";
            await create.ExecuteNonQueryAsync();
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or TimeoutException)
        {
            Assert.Ignore(SkipMessage($"LocalDB is not usable here ({ex.GetType().Name})"));
        }

        return new TestDatabase($"Server={LocalDbServer};Integrated Security=true;Initial Catalog={name};Connect Timeout=30", master, name, "LocalDB");
    }

    public async ValueTask DisposeAsync()
    {
        if (_databaseName is null || _masterConnectionString is null)
        {
            return; // an explicit server: the fixture drops its own table
        }

        try
        {
            await using var connection = new SqlConnection(_masterConnectionString);
            await connection.OpenAsync();
            await using var drop = connection.CreateCommand();
            drop.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}];";
            await drop.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best effort: a leftover throwaway LocalDB database is harmless.
        }
    }

    private static string SkipMessage(string reason) =>
        $"{reason}. Set MedIO:Test:SqlConnectionString (dotnet user-secrets, --id medio-mllp-integration-tests) or the MEDIO_TEST_SQL_CONNECTION " +
        "environment variable to run the SQL store tests against any SQL Server or Azure SQL database.";
}
