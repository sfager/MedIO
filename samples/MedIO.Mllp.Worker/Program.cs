using Azure.Monitor.OpenTelemetry.Exporter;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Dedupe.Redis;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.KeyVault;
using MedIO.Mllp.Parsers.NHapi;
using MedIO.Mllp.Stores.ServiceBus;
using MedIO.Mllp.Stores.Sql;
using MedIO.Mllp.Worker;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

// One worker, one image, three targets. AKS and Container Apps run it as a container; on a VM it runs as a
// Windows Service or a systemd unit. Everything that differs between environments comes from configuration
// (appsettings, MEDIO__ environment variables, user secrets), never from code and never from the repo.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "MedIO.Mllp");
builder.Services.AddSystemd();

var config = builder.Configuration;
var mllp = builder.Services.AddMllp(config);
builder.Services.Configure<SampleHandlerOptions>(config.GetSection("MedIO:Sample"));
mllp.AddMllpServer<AcceptingHandler>();

// Optional pieces switch on when their settings are present, so the same image runs a store-less feed or a store-backed one.
var vaultUri = config["MedIO:KeyVault:VaultUri"];
if (!string.IsNullOrWhiteSpace(vaultUri))
{
    mllp.AddMllpKeyVaultCertificates(o =>
    {
        o.VaultUri = new Uri(vaultUri);
        o.ManagedIdentityClientId = config["MedIO:KeyVault:ManagedIdentityClientId"];
    });
}

if (config.GetSection("MedIO:Sql").Exists())
{
    mllp.AddMllpSqlStore(o => config.GetSection("MedIO:Sql").Bind(o));
}

if (config.GetSection("MedIO:ServiceBus").Exists())
{
    mllp.AddMllpServiceBusStore(o => config.GetSection("MedIO:ServiceBus").Bind(o));
}

if (!string.IsNullOrWhiteSpace(config["MedIO:Redis:Configuration"]))
{
    mllp.AddMllpRedisDedupeCache(o => o.Configuration = config["MedIO:Redis:Configuration"]);
}

mllp.AddMllpNHapiParser();

// Give a replica the drain window the design promises (30 s by default) plus headroom before the host gives up.
var grace = config.GetValue("MedIO:Mllp:ShutdownGracePeriod", TimeSpan.FromSeconds(30));
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = grace + TimeSpan.FromSeconds(10));

// Export the MedIO.Mllp meter and spans to Application Insights, where the SLO alerts and the dashboard read them.
// The exporter reads APPLICATIONINSIGHTS_CONNECTION_STRING; without it the worker still runs and just does not export.
var appInsights = config["APPLICATIONINSIGHTS_CONNECTION_STRING"];
var telemetry = builder.Services.AddOpenTelemetry();
if (!string.IsNullOrWhiteSpace(appInsights))
{
    telemetry
        .WithMetrics(m => m.AddMeter(MllpTelemetry.Name).AddAzureMonitorMetricExporter(o => o.ConnectionString = appInsights))
        .WithTracing(t => t.AddSource(MllpTelemetry.Name).AddAzureMonitorTraceExporter(o => o.ConnectionString = appInsights));
}

using var host = builder.Build();
await host.RunAsync();
