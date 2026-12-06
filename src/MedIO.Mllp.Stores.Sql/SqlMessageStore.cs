using System.Data;
using System.Text.RegularExpressions;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Stores.Sql;

/// <summary>Settings for the SQL store. The connection string comes from Key Vault or user secrets, never from the repository.</summary>
public sealed class MllpSqlStoreOptions
{
    /// <summary>The SQL Server or Azure SQL connection string. Prefer Microsoft Entra authentication (<c>Authentication=Active Directory Default</c>) over a password. Required.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>The schema holding the table. Default <c>dbo</c>.</summary>
    public string Schema { get; set; } = "dbo";

    /// <summary>The table that holds messages. Default <c>MllpMessages</c>.</summary>
    public string TableName { get; set; } = "MllpMessages";

    /// <summary>Messages older than this are deleted by the purge job. Default 7 days.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often the purge job runs. Default 1 hour.</summary>
    public TimeSpan PurgeInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Rows deleted per statement, so a purge never holds long locks. Default 1000.</summary>
    public int PurgeBatchSize { get; set; } = 1000;

    /// <summary>Creates or upgrades the table when the store first runs. Turn it off where a DBA owns the schema; <see cref="SqlMessageStore.MigrationScript"/> shows what it runs. Default on.</summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>Time limit for each command. Default 10 seconds, short on purpose: a slow store should answer <c>AR</c> so the sender retries.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Saves each message to a SQL table before it is acknowledged. A unique index on partner, sender and MSH-10 makes the insert
/// the duplicate check, so retries (and replicas) can never store a message twice. Rows keep insert order in the clustered key.
/// </summary>
internal sealed partial class SqlMessageStore : IMllpMessageStore, IDisposable
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;
    private const int MaxPartner = 100;
    private const int MaxSender = 180;
    private const int MaxType = 100;
    private const int MaxControlId = 199;
    private const int MaxPartitionKey = 250;

    private static readonly Regex s_identifier = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly MllpSqlStoreOptions _options;
    private readonly ILogger _logger;
    private readonly string _table;
    private readonly string _schemaName;
    private readonly string _tableName;
    private readonly SemaphoreSlim _migrating = new(1, 1);
    private volatile bool _ready;

    public SqlMessageStore(MllpSqlStoreOptions options, ILogger<SqlMessageStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new ArgumentException("MllpSqlStoreOptions.ConnectionString is required.", nameof(options));
        }

        _schemaName = Identifier(options.Schema, nameof(options.Schema));
        _tableName = Identifier(options.TableName, nameof(options.TableName));
        if (options.Retention <= TimeSpan.Zero || options.PurgeInterval <= TimeSpan.Zero || options.PurgeBatchSize < 1 || options.CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("Retention, PurgeInterval, PurgeBatchSize and CommandTimeout must be positive.", nameof(options));
        }

        _options = options;
        _logger = logger;
        _table = $"[{_schemaName}].[{_tableName}]";
    }

    public void Dispose() => _migrating.Dispose();

    /// <summary>The DDL the store runs, for hosts that apply it themselves (<see cref="MllpSqlStoreOptions.AutoMigrate"/> off).</summary>
    public string MigrationScript => BuildMigration(_schemaName, _tableName);

    public async ValueTask<bool> SaveAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        Fit(message.Partner, MaxPartner, nameof(message.Partner));
        Fit(message.SenderApplication, MaxSender, nameof(message.SenderApplication));
        Fit(message.SenderFacility, MaxSender, nameof(message.SenderFacility));
        Fit(message.MessageType, MaxType, nameof(message.MessageType));
        Fit(message.ControlId, MaxControlId, nameof(message.ControlId));
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = new SqlConnection(_options.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = (int)Math.Ceiling(_options.CommandTimeout.TotalSeconds);
        command.CommandText =
            $"INSERT INTO {_table} (Partner, Feed, SenderApplication, SenderFacility, MessageType, ControlId, PartitionKey, Body, ReceivedAt) " +
            "VALUES (@Partner, @Feed, @SenderApplication, @SenderFacility, @MessageType, @ControlId, @PartitionKey, @Body, @ReceivedAt);";
        command.Parameters.Add("@Partner", SqlDbType.NVarChar, MaxPartner).Value = message.Partner;
        command.Parameters.Add("@Feed", SqlDbType.NVarChar, MaxPartner).Value = Truncate(message.Feed, MaxPartner);
        command.Parameters.Add("@SenderApplication", SqlDbType.NVarChar, MaxSender).Value = message.SenderApplication;
        command.Parameters.Add("@SenderFacility", SqlDbType.NVarChar, MaxSender).Value = message.SenderFacility;
        command.Parameters.Add("@MessageType", SqlDbType.NVarChar, MaxType).Value = message.MessageType;
        command.Parameters.Add("@ControlId", SqlDbType.NVarChar, MaxControlId).Value = message.ControlId;
        command.Parameters.Add("@PartitionKey", SqlDbType.NVarChar, MaxPartitionKey).Value = (object?)Truncate(message.PartitionKey, MaxPartitionKey) ?? DBNull.Value;
        command.Parameters.Add("@Body", SqlDbType.NVarChar, -1).Value = message.Text;
        command.Parameters.Add("@ReceivedAt", SqlDbType.DateTime2).Value = message.ReceivedAt.UtcDateTime;
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException ex) when (ex.Number is UniqueIndexViolation or UniqueConstraintViolation)
        {
            return false; // the same message was stored before: a retry
        }
    }

    /// <summary>Deletes messages older than <see cref="MllpSqlStoreOptions.Retention"/>, in batches. Returns how many were deleted.</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var cutoff = (DateTimeOffset.UtcNow - _options.Retention).UtcDateTime;
        var total = 0;
        int deleted;
        do
        {
            await using var connection = new SqlConnection(_options.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = (int)Math.Ceiling(_options.CommandTimeout.TotalSeconds * 3);
            command.CommandText = $"DELETE TOP (@Batch) FROM {_table} WHERE ReceivedAt < @Cutoff;";
            command.Parameters.Add("@Batch", SqlDbType.Int).Value = _options.PurgeBatchSize;
            command.Parameters.Add("@Cutoff", SqlDbType.DateTime2).Value = cutoff;
            deleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted >= _options.PurgeBatchSize);

        if (total > 0)
        {
            MllpTelemetry.StorePurged.Add(total, new KeyValuePair<string, object?>("mllp.store", "sql"), new KeyValuePair<string, object?>("mllp.kind", "message"));
            Purged(_logger, total, _table);
        }

        return total;
    }

    /// <summary>Creates the table and indexes if they are missing. Runs once per process, on first use, when <see cref="MllpSqlStoreOptions.AutoMigrate"/> is on.</summary>
    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_ready || !_options.AutoMigrate)
        {
            return;
        }

        await _migrating.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ready)
            {
                return;
            }

            await using var connection = new SqlConnection(_options.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = (int)Math.Ceiling(_options.CommandTimeout.TotalSeconds * 3);
            command.CommandText = MigrationScript;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _ready = true;
            Migrated(_logger, _table);
        }
        finally
        {
            _migrating.Release();
        }
    }

    internal static string BuildMigration(string schema, string table) =>
        $"""
        IF OBJECT_ID(N'[{schema}].[{table}]', N'U') IS NULL
        BEGIN
            CREATE TABLE [{schema}].[{table}] (
                Id                BIGINT         IDENTITY(1,1) NOT NULL,
                Partner           NVARCHAR({MaxPartner})  NOT NULL,
                Feed              NVARCHAR({MaxPartner})  NOT NULL,
                SenderApplication NVARCHAR({MaxSender})  NOT NULL,
                SenderFacility    NVARCHAR({MaxSender})  NOT NULL,
                MessageType       NVARCHAR({MaxType})  NOT NULL,
                ControlId         NVARCHAR({MaxControlId})  NOT NULL,
                PartitionKey      NVARCHAR({MaxPartitionKey})  NULL,
                Body              NVARCHAR(MAX)  NOT NULL,
                ReceivedAt        DATETIME2(3)   NOT NULL,
                CONSTRAINT [PK_{table}] PRIMARY KEY CLUSTERED (Id)
            );
            CREATE UNIQUE NONCLUSTERED INDEX [UX_{table}_Sender_ControlId]
                ON [{schema}].[{table}] (Partner, SenderApplication, SenderFacility, ControlId);
            CREATE NONCLUSTERED INDEX [IX_{table}_ReceivedAt]
                ON [{schema}].[{table}] (ReceivedAt);
        END
        """;

    private static string Identifier(string value, string name) =>
        !string.IsNullOrEmpty(value) && s_identifier.IsMatch(value)
            ? value
            : throw new ArgumentException($"{name} must be a plain SQL identifier (letters, digits, underscore; up to 64 characters).", name);

    private static void Fit(string value, int max, string name)
    {
        if (value.Length > max)
        {
            throw new ArgumentException($"{name} is {value.Length} characters; the SQL store holds at most {max}.", name);
        }
    }

    private static string? Truncate(string? value, int max) => value is { } v && v.Length > max ? v[..max] : value;

    [LoggerMessage(Level = LogLevel.Information, Message = "SQL store schema for {Table} is ready")]
    private static partial void Migrated(ILogger logger, string table);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} message(s) older than the retention period from {Table}")]
    private static partial void Purged(ILogger logger, int count, string table);
}
