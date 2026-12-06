using MedIO.Mllp.Security;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Configuration;

/// <summary>Validates <see cref="MllpOptions"/> at startup and reports every problem at once, each naming its partner and feed.</summary>
internal sealed class MllpOptionsValidator : IValidateOptions<MllpOptions>
{
    private const string Root = MllpOptions.SectionName;

    public ValidateOptionsResult Validate(string? name, MllpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.MaxConnections <= 0)
        {
            failures.Add($"{Root}:MaxConnections must be greater than 0.");
        }

        Positive(failures, Root, nameof(options.ShutdownGracePeriod), options.ShutdownGracePeriod);
        Positive(failures, Root, nameof(options.CertificateRefreshInterval), options.CertificateRefreshInterval);
        if (options.RedactedDebug.Enabled && (options.RedactedDebug.Duration <= TimeSpan.Zero || options.RedactedDebug.Duration > MllpRedactedDebugOptions.MaxDuration))
        {
            failures.Add($"{Root}:RedactedDebug:Duration must be between zero and {MllpRedactedDebugOptions.MaxDuration} (was {options.RedactedDebug.Duration}); the mode is deliberately time-limited.");
        }
        Positive(failures, Root, nameof(options.DedupeWindow), options.DedupeWindow);
        Positive(failures, Root, nameof(options.RetryBaseDelay), options.RetryBaseDelay);
        Positive(failures, Root, nameof(options.RetryMaxDelay), options.RetryMaxDelay);
        if (options.RetryBaseDelay > options.RetryMaxDelay)
        {
            failures.Add($"{Root}:RetryBaseDelay cannot be longer than RetryMaxDelay.");
        }

        var validPresets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (presetName, preset) in options.Presets)
        {
            var path = $"{Root}:Presets:{presetName}";
            var before = failures.Count;
            if (MllpPresets.BuiltIn.ContainsKey(presetName))
            {
                failures.Add($"{path}: '{presetName}' is the name of a built-in preset; choose another name.");
            }

            ValidateLayer(failures, path, preset);
            if (failures.Count == before)
            {
                validPresets.Add(presetName);
            }
        }

        foreach (var (partnerName, partner) in options.Partners)
        {
            var partnerPath = $"{Root}:Partners:{partnerName}";
            var partnerBefore = failures.Count;
            if (string.IsNullOrWhiteSpace(partnerName))
            {
                failures.Add($"{Root}:Partners: a partner name is blank.");
            }

            ValidateLayer(failures, partnerPath, partner);
            var partnerValid = failures.Count == partnerBefore;

            foreach (var (feedName, feed) in partner.Feeds)
            {
                var path = $"{partnerPath}:Feeds:{feedName}";
                var before = failures.Count;
                if (string.IsNullOrWhiteSpace(feedName))
                {
                    failures.Add($"{partnerPath}:Feeds: a feed name is blank.");
                }

                ValidateLayer(failures, path, feed);

                var presetName = string.IsNullOrWhiteSpace(feed.Preset) ? MllpPresets.Custom : feed.Preset;
                var presetFound = MllpSettingsResolver.TryFindPreset(options, presetName, out var canonical, out _);
                if (!presetFound)
                {
                    failures.Add($"{path}:Preset names an unknown preset '{presetName}'.");
                }

                var presetValid = presetFound && (MllpPresets.BuiltIn.ContainsKey(canonical) || validPresets.Contains(canonical));
                if (partnerValid && presetValid && failures.Count == before)
                {
                    ValidateResolved(failures, path, MllpSettingsResolver.Resolve(options, partnerName, feedName));
                }
            }
        }

        if (failures.Count == 0)
        {
            ValidateSharedListeners(failures, MllpSettingsResolver.ResolveAll(options));
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Feeds on one listener are secured before any message names its feed, so they must agree on how.</summary>
    private static void ValidateSharedListeners(List<string> failures, IReadOnlyList<MllpFeedSettings> feeds)
    {
        foreach (var group in feeds.Where(f => f.Listen is not null).GroupBy(f => f.Listen!.Value.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            foreach (var other in group.Skip(1))
            {
                Mismatch(nameof(first.Transport), first.Transport, other.Transport);
                Mismatch(nameof(first.AllowPlainTcp), first.AllowPlainTcp, other.AllowPlainTcp);
                Mismatch(nameof(first.CertificateRef), first.CertificateRef, other.CertificateRef);
                Mismatch(nameof(first.RequireClientCertificate), first.RequireClientCertificate, other.RequireClientCertificate);
                Mismatch(nameof(first.AllowedClientCertificates), Fingerprint(first.AllowedClientCertificates), Fingerprint(other.AllowedClientCertificates));
                Mismatch(nameof(first.AllowedRemoteNetworks), string.Join(';', first.AllowedRemoteNetworks.Order(StringComparer.OrdinalIgnoreCase)), string.Join(';', other.AllowedRemoteNetworks.Order(StringComparer.OrdinalIgnoreCase)));

                void Mismatch<T>(string property, T a, T b)
                {
                    if (!EqualityComparer<T>.Default.Equals(a, b))
                    {
                        failures.Add($"{Root}:Partners: feeds {first.PartnerName}/{first.FeedName} and {other.PartnerName}/{other.FeedName} share Listen {group.Key} but differ in {property}; feeds on one listener must agree.");
                    }
                }
            }
        }
    }

    private static string Fingerprint(IReadOnlyList<MllpCertificateRule> rules) =>
        string.Join(';', rules.Select(r => $"{r.Subject}|{r.Issuer}").Order(StringComparer.OrdinalIgnoreCase));

    /// <summary>Checks each value that is set in one layer, on its own.</summary>
    private static void ValidateLayer(List<string> failures, string path, MllpSettings s)
    {
        if (s.Endpoint is not null && !MllpEndpoint.TryParse(s.Endpoint, out _))
        {
            failures.Add($"{path}:Endpoint '{s.Endpoint}' is not a valid host or host:port (port 1-65535).");
        }

        if (s.Listen is not null && !MllpEndpoint.TryParse(s.Listen, allowEphemeralPort: true, out _))
        {
            failures.Add($"{path}:Listen '{s.Listen}' is not a valid host or host:port (port 1-65535).");
        }

        if (s.AllowedRemoteNetworks is { } networks && !MllpIpAllowlist.TryCreate(networks, out _, out var badNetwork))
        {
            failures.Add($"{path}:AllowedRemoteNetworks entry '{badNetwork}' is not an IP address or CIDR range such as 10.1.0.0/16.");
        }

        for (var i = 0; i < (s.AllowedClientCertificates?.Count ?? 0); i++)
        {
            var rule = s.AllowedClientCertificates![i];
            if (rule is null || !MllpCertificateAllowlist.TryNormalize(rule.Subject, out _) || !MllpCertificateAllowlist.TryNormalize(rule.Issuer, out _))
            {
                failures.Add($"{path}:AllowedClientCertificates[{i}] needs a valid X.500 Subject and Issuer (for example 'CN=partner, O=Example').");
            }
        }

        Positive(failures, path, nameof(s.SendTimeout), s.SendTimeout);
        Defined(failures, path, nameof(s.Transport), s.Transport);
        Defined(failures, path, nameof(s.AckMode), s.AckMode);
        Defined(failures, path, nameof(s.Encoding), s.Encoding);
        Defined(failures, path, nameof(s.PartitionKey), s.PartitionKey);

        if (s.Connections is < 1 or > 3)
        {
            failures.Add($"{path}:Connections must be between 1 and 3 (was {s.Connections}).");
        }

        if (s.MaxMessageBytes is <= 0)
        {
            failures.Add($"{path}:MaxMessageBytes must be greater than 0 (was {s.MaxMessageBytes}).");
        }

        if (s.MaxRetries is < 0)
        {
            failures.Add($"{path}:MaxRetries cannot be negative (was {s.MaxRetries}).");
        }

        Positive(failures, path, nameof(s.HandlerTimeout), s.HandlerTimeout);
        Positive(failures, path, nameof(s.IdleReadTimeout), s.IdleReadTimeout);
        Positive(failures, path, nameof(s.ConnectTimeout), s.ConnectTimeout);
        Positive(failures, path, nameof(s.AckTimeout), s.AckTimeout);

        if (s.Parser is { } parser && string.IsNullOrWhiteSpace(parser))
        {
            failures.Add($"{path}:Parser cannot be blank.");
        }

        if (s.Store is { } store && string.IsNullOrWhiteSpace(store))
        {
            failures.Add($"{path}:Store cannot be blank; use 'None' for no store.");
        }
    }

    /// <summary>Checks the combinations that only make sense once all layers are merged.</summary>
    private static void ValidateResolved(List<string> failures, string path, MllpFeedSettings s)
    {
        if (s.Transport == MllpTransport.PlainTcp && !s.AllowPlainTcp)
        {
            failures.Add($"{path}:Transport is PlainTcp, which also needs AllowPlainTcp: true.");
        }

        if (s.Transport == MllpTransport.MutualTls && string.IsNullOrWhiteSpace(s.CertificateRef))
        {
            failures.Add($"{path}:Transport is MutualTls, which needs a CertificateRef.");
        }

        if (s.AllowedClientCertificates.Count > 0 && s.Transport != MllpTransport.MutualTls && !s.RequireClientCertificate)
        {
            failures.Add($"{path}:AllowedClientCertificates is set, so the feed needs Transport MutualTls or RequireClientCertificate: true; otherwise no client certificate is ever checked.");
        }

        if (s.Connections > 1 && s.PartitionKey == PartitionKeyField.None)
        {
            failures.Add($"{path}:PartitionKey is None, so Connections must be 1 (was {s.Connections}); several connections need a key to keep related messages in order.");
        }
    }

    private static void Positive(List<string> failures, string path, string property, TimeSpan? value)
    {
        if (value is { } v && v <= TimeSpan.Zero)
        {
            failures.Add($"{path}:{property} must be greater than zero (was {v}).");
        }
    }

    private static void Defined<TEnum>(List<string> failures, string path, string property, TEnum? value)
        where TEnum : struct, Enum
    {
        if (value is { } v && !Enum.IsDefined(v))
        {
            failures.Add($"{path}:{property} has an undefined value.");
        }
    }
}
