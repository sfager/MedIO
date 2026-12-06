using MedIO.Mllp.Stores.Sql;
using Microsoft.Extensions.Logging.Abstractions;

namespace MedIO.Mllp.Tests.Storage;

[TestFixture]
public class SqlMessageStoreUnitTests
{
    private static SqlMessageStore Create(Action<MllpSqlStoreOptions>? configure = null)
    {
        var options = new MllpSqlStoreOptions { ConnectionString = "Server=unused;Database=unused" };
        configure?.Invoke(options);
        return new SqlMessageStore(options, NullLogger<SqlMessageStore>.Instance);
    }

    [Test]
    public void Defaults_MatchTheDesign()
    {
        var options = new MllpSqlStoreOptions();

        Assert.Multiple(() =>
        {
            Assert.That(options.Retention, Is.EqualTo(TimeSpan.FromDays(7)));
            Assert.That(options.PurgeInterval, Is.EqualTo(TimeSpan.FromHours(1)));
            Assert.That(options.AutoMigrate, Is.True);
            Assert.That(options.Schema, Is.EqualTo("dbo"));
        });
    }

    [Test]
    public void Constructor_NoConnectionString_Throws()
    {
        Assert.Throws<ArgumentException>(() => new SqlMessageStore(new MllpSqlStoreOptions(), NullLogger<SqlMessageStore>.Instance));
    }

    [TestCase("Messages; DROP TABLE x")]
    [TestCase("a]b")]
    [TestCase("1table")]
    [TestCase("")]
    [TestCase("has space")]
    public void Constructor_UnsafeTableName_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => Create(o => o.TableName = name));
    }

    [Test]
    public void Constructor_UnsafeSchemaName_Throws()
    {
        Assert.Throws<ArgumentException>(() => Create(o => o.Schema = "dbo]; --"));
    }

    [Test]
    public void Constructor_NonPositiveSettings_Throw()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => Create(o => o.Retention = TimeSpan.Zero));
            Assert.Throws<ArgumentException>(() => Create(o => o.PurgeBatchSize = 0));
            Assert.Throws<ArgumentException>(() => Create(o => o.PurgeInterval = TimeSpan.Zero));
        });
    }

    [Test]
    public void MigrationScript_CreatesTheTableWithADedupeIndexAndAReceivedAtIndex()
    {
        var script = Create(o => o.TableName = "Msgs").MigrationScript;

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("IF OBJECT_ID(N'[dbo].[Msgs]'"));
            Assert.That(script, Does.Contain("CREATE UNIQUE NONCLUSTERED INDEX [UX_Msgs_Sender_ControlId]"));
            Assert.That(script, Does.Contain("(Partner, SenderApplication, SenderFacility, ControlId)"));
            Assert.That(script, Does.Contain("CREATE NONCLUSTERED INDEX [IX_Msgs_ReceivedAt]"));
            Assert.That(script, Does.Contain("PRIMARY KEY CLUSTERED (Id)"));
        });
    }

    [Test]
    public void SaveAsync_FieldLongerThanItsColumn_ThrowsBeforeTouchingTheDatabase()
    {
        var store = Create();
        var message = new MedIO.Mllp.Storage.StoredMessage
        {
            Partner = "P",
            Feed = "F",
            SenderApplication = "A",
            SenderFacility = "B",
            MessageType = "ORU^R01",
            ControlId = new string('x', 500),
            Text = "MSH|",
            ReceivedAt = DateTimeOffset.UtcNow,
        };

        var ex = Assert.ThrowsAsync<ArgumentException>(async () => await store.SaveAsync(message, CancellationToken.None).AsTask());

        Assert.That(ex!.Message, Does.Contain("ControlId").And.Not.Contain("xxxx"));
    }
}
