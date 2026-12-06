using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.KeyVault;

/// <summary>Reads a certificate and its private key from a vault (the real one is Azure Key Vault; tests use a fake).</summary>
internal interface IKeyVaultCertificateSource
{
    /// <summary>Downloads the current version of the named certificate, with its private key.</summary>
    ValueTask<X509Certificate2> DownloadAsync(string name, CancellationToken cancellationToken);
}

/// <summary>
/// Serves certificates to the server and client, and keeps them fresh. Loads each certificate named by a feed's
/// <c>CertificateRef</c> at startup, then re-reads them every <see cref="MllpOptions.CertificateRefreshInterval"/>.
/// A new certificate replaces the old one atomically, so connections opened afterwards present it; connections already
/// open keep the certificate they started with. If a refresh fails, or the vault returns a certificate that is
/// expired or has no private key, the last good certificate stays in use and the failure is logged and counted.
/// </summary>
internal sealed partial class KeyVaultCertificateProvider : BackgroundService, IMllpCertificateProvider
{
    private readonly IKeyVaultCertificateSource _source;
    private readonly IMllpFeedCatalog _catalog;
    private readonly TimeSpan _interval;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, X509Certificate2> _current = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _loading = new(1, 1);

    public KeyVaultCertificateProvider(
        IKeyVaultCertificateSource source,
        IMllpFeedCatalog catalog,
        IOptions<MllpOptions> options,
        ILogger<KeyVaultCertificateProvider> logger,
        TimeProvider? time = null)
    {
        _source = source;
        _catalog = catalog;
        _interval = options.Value.CertificateRefreshInterval;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The refs this provider keeps fresh: every distinct <c>CertificateRef</c> of a feed that uses TLS.</summary>
    private IEnumerable<string> References =>
        _catalog.Feeds
            .Where(f => f.Transport != MllpTransport.PlainTcp && !string.IsNullOrWhiteSpace(f.CertificateRef))
            .Select(f => f.CertificateRef!)
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Loads every certificate before the host finishes starting. Key Vault is a startup dependency: if a certificate
    /// cannot be loaded or is not usable, starting fails rather than serving without TLS.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var reference in References)
        {
            await GetCertificateAsync(reference, cancellationToken);
        }

        await base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<X509Certificate2> GetCertificateAsync(string certificateRef, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateRef);
        if (_current.TryGetValue(certificateRef, out var current))
        {
            return current;
        }

        await _loading.WaitAsync(cancellationToken);
        try
        {
            if (_current.TryGetValue(certificateRef, out current))
            {
                return current;
            }

            var loaded = await DownloadUsableAsync(certificateRef, cancellationToken);
            _current[certificateRef] = loaded;
            var expires = loaded.NotAfter.ToUniversalTime();
            Loaded(_logger, certificateRef, expires);
            return loaded;
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>Re-reads every loaded certificate once. A failure for one certificate does not stop the others.</summary>
    internal async Task RefreshAllAsync(CancellationToken cancellationToken)
    {
        foreach (var reference in _current.Keys)
        {
            try
            {
                var fresh = await DownloadUsableAsync(reference, cancellationToken);
                var previous = _current[reference];
                if (string.Equals(previous.Thumbprint, fresh.Thumbprint, StringComparison.OrdinalIgnoreCase))
                {
                    fresh.Dispose();
                }
                else
                {
                    // The previous certificate is not disposed: handshakes in progress may still hold it. The GC releases it.
                    _current[reference] = fresh;
                    var expires = fresh.NotAfter.ToUniversalTime();
                    Rotated(_logger, reference, expires);
                }

                MllpTelemetry.CertificateRefreshes.Add(1, Tags(reference, "success"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                MllpTelemetry.CertificateRefreshes.Add(1, Tags(reference, "failure"));
                var inUse = _current[reference];
                var inUseExpires = inUse.NotAfter.ToUniversalTime();
                RefreshFailed(_logger, ex, reference, inUseExpires);
                if (inUse.NotAfter <= _time.GetUtcNow())
                {
                    ServingExpired(_logger, reference, inUseExpires);
                }
            }
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RefreshAllAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task<X509Certificate2> DownloadUsableAsync(string reference, CancellationToken cancellationToken)
    {
        var certificate = await _source.DownloadAsync(reference, cancellationToken);
        try
        {
            var now = _time.GetUtcNow();
            if (!certificate.HasPrivateKey)
            {
                throw new InvalidOperationException($"Certificate '{reference}' came back without a private key; mark its Key Vault key as exportable.");
            }

            if (certificate.NotAfter <= now)
            {
                throw new InvalidOperationException($"Certificate '{reference}' expired at {certificate.NotAfter.ToUniversalTime():u}.");
            }

            if (certificate.NotBefore > now.AddMinutes(5))
            {
                throw new InvalidOperationException($"Certificate '{reference}' is not valid until {certificate.NotBefore.ToUniversalTime():u}.");
            }

            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    private static TagList Tags(string reference, string result) => new()
    {
        { "mllp.certificate", reference },
        { "mllp.result", result },
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded certificate '{Reference}' from Key Vault (expires {NotAfter:u})")]
    private static partial void Loaded(ILogger logger, string reference, DateTimeOffset notAfter);

    [LoggerMessage(Level = LogLevel.Information, Message = "Certificate '{Reference}' rotated; new connections now use the certificate expiring {NotAfter:u}")]
    private static partial void Rotated(ILogger logger, string reference, DateTimeOffset notAfter);

    [LoggerMessage(Level = LogLevel.Error, Message = "Refreshing certificate '{Reference}' from Key Vault failed; still using the last good certificate, which expires {NotAfter:u}")]
    private static partial void RefreshFailed(ILogger logger, Exception exception, string reference, DateTimeOffset notAfter);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Certificate '{Reference}' in use expired at {NotAfter:u} and Key Vault has no replacement; TLS connections will be refused by partners")]
    private static partial void ServingExpired(ILogger logger, string reference, DateTimeOffset notAfter);
}
