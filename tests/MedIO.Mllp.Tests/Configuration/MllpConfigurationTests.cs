using System.Text;
using MedIO.Mllp.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpConfigurationTests
{
    // The sample from docs/design.md, extended with a few typed values.
    private const string DesignSampleJson = """
        {
          "MedIO": {
            "Mllp": {
              "MaxConnections": 50,
              "ShutdownGracePeriod": "00:00:45",
              "Partners": {
                "LabCorp": {
                  "Endpoint": "mllp.labcorp.example:2575",
                  "Transport": "MutualTls",
                  "CertificateRef": "labcorp-cert",
                  "AckTimeout": "00:00:20",
                  "Feeds": {
                    "Results": { "Preset": "Results", "Store": "Sql", "Connections": 3 },
                    "Orders":  { "Preset": "Orders" }
                  }
                }
              }
            }
          }
        }
        """;

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private static IConfiguration ConfigFrom(string json) =>
        new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    private static ServiceProvider Provide(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        configure(services);
        return services.BuildServiceProvider();
    }

    [Test]
    public void AddMllp_DesignSampleJson_BindsTypedValues()
    {
        using var provider = Provide(s => s.AddMllp(ConfigFrom(DesignSampleJson)));

        var options = provider.GetRequiredService<IOptions<MllpOptions>>().Value;
        var labCorp = options.Partners["LabCorp"];

        Assert.Multiple(() =>
        {
            Assert.That(options.MaxConnections, Is.EqualTo(50));
            Assert.That(options.ShutdownGracePeriod, Is.EqualTo(TimeSpan.FromSeconds(45)));
            Assert.That(labCorp.Transport, Is.EqualTo(MllpTransport.MutualTls));
            Assert.That(labCorp.AckTimeout, Is.EqualTo(TimeSpan.FromSeconds(20)));
            Assert.That(labCorp.Feeds["Results"].Connections, Is.EqualTo(3));
            Assert.That(labCorp.Feeds["Results"].Store, Is.EqualTo("Sql"));
            Assert.That(labCorp.Feeds["Orders"].Preset, Is.EqualTo("Orders"));
        });
    }

    [Test]
    public void AddMllp_NoSettings_UsesDesignDefaults()
    {
        using var provider = Provide(s => s.AddMllp());

        var options = provider.GetRequiredService<IOptions<MllpOptions>>().Value;

        Assert.Multiple(() =>
        {
            Assert.That(options.MaxConnections, Is.EqualTo(100));
            Assert.That(options.ShutdownGracePeriod, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(options.CertificateRefreshInterval, Is.EqualTo(TimeSpan.FromHours(1)));
            Assert.That(options.DedupeWindow, Is.EqualTo(TimeSpan.FromMinutes(10)));
        });
    }

    [Test]
    public void AddMllp_InvalidConfiguration_FailsWhenOptionsAreRead()
    {
        const string json = """{ "MedIO": { "Mllp": { "Partners": { "P": { "Feeds": { "F": { "Preset": "Adt", "Connections": 9 } } } } } } }""";
        using var provider = Provide(s => s.AddMllp(ConfigFrom(json)));

        var ex = Assert.Throws<OptionsValidationException>(() => _ = provider.GetRequiredService<IOptions<MllpOptions>>().Value);

        Assert.That(ex!.Message, Does.Contain("Connections"));
    }

    [Test]
    public void StartupValidation_InvalidConfiguration_ThrowsBeforeTheHostStarts()
    {
        using var provider = Provide(s => s.AddMllp(o => o.MaxConnections = 0));

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.That(ex!.Message, Does.Contain("MaxConnections"));
    }

    [Test]
    public void StartupValidation_ValidConfiguration_Passes()
    {
        using var provider = Provide(s => s.AddMllp(ConfigFrom(DesignSampleJson)));

        Assert.DoesNotThrow(() => provider.GetRequiredService<IStartupValidator>().Validate());
    }

    [Test]
    public void AddMllp_Called_ExposesFeedCatalogWithResolvedSettings()
    {
        using var provider = Provide(s => s.AddMllp(ConfigFrom(DesignSampleJson)));

        var catalog = provider.GetRequiredService<IMllpFeedCatalog>();
        var results = catalog.GetFeed("LabCorp", "Results");

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Feeds, Has.Count.EqualTo(2));
            Assert.That(results.Connections, Is.EqualTo(3));
            Assert.That(results.Store, Is.EqualTo("Sql"));
            Assert.That(results.Transport, Is.EqualTo(MllpTransport.MutualTls));
            Assert.That(results.AckTimeout, Is.EqualTo(TimeSpan.FromSeconds(20)));
            Assert.That(catalog.GetFeed("LabCorp", "Orders").Connections, Is.EqualTo(2));
        });
    }

    [Test]
    public void AddMllpFeedPreset_CustomPreset_IsAvailableToFeeds()
    {
        using var provider = Provide(s =>
        {
            s.AddMllp(ConfigFrom("""{ "MedIO": { "Mllp": { "Partners": { "P": { "Feeds": { "F": { "Preset": "MyPreset" } } } } } } }"""))
                .AddMllpFeedPreset("MyPreset", p => { p.Connections = 3; p.PartitionKey = PartitionKeyField.Pv119; });
        });

        var settings = provider.GetRequiredService<IMllpFeedCatalog>().GetFeed("P", "F");

        Assert.Multiple(() =>
        {
            Assert.That(settings.PresetName, Is.EqualTo("MyPreset"));
            Assert.That(settings.Connections, Is.EqualTo(3));
            Assert.That(settings.PartitionKey, Is.EqualTo(PartitionKeyField.Pv119));
        });
    }

    [Test]
    public async Task StartAsync_ResolvedSettingsLogger_LogsOneLinePerFeed()
    {
        var logger = new ListLogger<MllpFeedSettingsLogger>();
        var options = Options.Create(new MllpOptions
        {
            Partners =
            {
                ["LabCorp"] = new MllpPartnerOptions
                {
                    Feeds =
                    {
                        ["Results"] = new MllpFeedOptions { Preset = "Results", Connections = 3 },
                        ["Orders"] = new MllpFeedOptions { Preset = "Orders" },
                    },
                },
            },
        });
        var hosted = new MllpFeedSettingsLogger(new MllpFeedCatalog(options), logger);

        await hosted.StartAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Messages, Has.Count.EqualTo(2));
            Assert.That(logger.Messages, Has.One.Contains("LabCorp/Results").And.Contains("Connections=3").And.Contains("Preset=Results"));
            Assert.That(logger.Messages, Has.One.Contains("LabCorp/Orders").And.Contains("Connections=2"));
        });
    }
}
