namespace MedIO.Mllp.Configuration;

/// <summary>Layers library defaults → preset → partner → feed into <see cref="MllpFeedSettings"/>.</summary>
internal static class MllpSettingsResolver
{
    public static MllpFeedSettings Resolve(MllpOptions options, string partnerName, string feedName)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Partners.TryGetValue(partnerName, out var partner))
        {
            throw new KeyNotFoundException($"No MLLP partner named '{partnerName}' is configured.");
        }

        if (!partner.Feeds.TryGetValue(feedName, out var feed))
        {
            throw new KeyNotFoundException($"Partner '{partnerName}' has no feed named '{feedName}'.");
        }

        return Resolve(options, partnerName, partner, feedName, feed);
    }

    public static IReadOnlyList<MllpFeedSettings> ResolveAll(MllpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            .. from partner in options.Partners
               from feed in partner.Value.Feeds
               select Resolve(options, partner.Key, partner.Value, feed.Key, feed.Value),
        ];
    }

    /// <summary>Finds a built-in or customer preset by name, ignoring case.</summary>
    public static bool TryFindPreset(MllpOptions options, string name, out string canonicalName, out MllpPresetOptions preset)
    {
        foreach (var (key, value) in MllpPresets.BuiltIn)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                (canonicalName, preset) = (key, value);
                return true;
            }
        }

        foreach (var (key, value) in options.Presets)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                (canonicalName, preset) = (key, value);
                return true;
            }
        }

        (canonicalName, preset) = (name, new MllpPresetOptions());
        return false;
    }

    private static MllpFeedSettings Resolve(MllpOptions options, string partnerName, MllpPartnerOptions partner, string feedName, MllpFeedOptions feed)
    {
        var presetName = string.IsNullOrWhiteSpace(feed.Preset) ? MllpPresets.Custom : feed.Preset;
        if (!TryFindPreset(options, presetName, out var canonicalPreset, out var preset))
        {
            throw new InvalidOperationException($"Feed '{partnerName}/{feedName}' names an unknown preset '{presetName}'.");
        }

        var merged = MllpSettings.LibraryDefaults.Overlay(preset).Overlay(partner).Overlay(feed);

        MllpEndpoint? endpoint = null;
        if (merged.Endpoint is not null)
        {
            endpoint = MllpEndpoint.TryParse(merged.Endpoint, out var parsed)
                ? parsed
                : throw new InvalidOperationException($"Feed '{partnerName}/{feedName}' has an invalid endpoint.");
        }

        MllpEndpoint? listen = null;
        if (merged.Listen is not null)
        {
            listen = MllpEndpoint.TryParse(merged.Listen, allowEphemeralPort: true, out var parsedListen)
                ? parsedListen
                : throw new InvalidOperationException($"Feed '{partnerName}/{feedName}' has an invalid listen endpoint.");
        }

        return new MllpFeedSettings
        {
            PartnerName = partnerName,
            FeedName = feedName,
            PresetName = canonicalPreset,
            MessageTypes = preset.MessageTypes.Count == 0 ? ["*"] : [.. preset.MessageTypes],
            Endpoint = endpoint,
            Listen = listen,
            SendingApplication = merged.SendingApplication,
            SendingFacility = merged.SendingFacility,
            Transport = merged.Transport!.Value,
            AllowPlainTcp = merged.AllowPlainTcp!.Value,
            CertificateRef = merged.CertificateRef,
            RequireClientCertificate = merged.RequireClientCertificate!.Value,
            AllowedClientCertificates = [.. merged.AllowedClientCertificates ?? []],
            AllowedRemoteNetworks = [.. merged.AllowedRemoteNetworks ?? []],
            AckMode = merged.AckMode!.Value,
            MllpRelease2 = merged.MllpRelease2!.Value,
            Parser = merged.Parser!,
            Store = merged.Store!,
            Encoding = merged.Encoding!.Value,
            PartitionKey = merged.PartitionKey!.Value,
            Connections = merged.Connections!.Value,
            MaxMessageBytes = merged.MaxMessageBytes!.Value,
            HandlerTimeout = merged.HandlerTimeout!.Value,
            IdleReadTimeout = merged.IdleReadTimeout!.Value,
            ConnectTimeout = merged.ConnectTimeout!.Value,
            AckTimeout = merged.AckTimeout!.Value,
            SendTimeout = merged.SendTimeout!.Value,
            MaxRetries = merged.MaxRetries!.Value,
        };
    }
}
