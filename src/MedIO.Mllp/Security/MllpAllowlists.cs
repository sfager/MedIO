using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Security;

/// <summary>Network allowlist: which remote addresses may connect to a listener. A second layer behind NSGs and firewall rules.</summary>
internal sealed class MllpIpAllowlist
{
    private readonly IPNetwork[] _networks;

    private MllpIpAllowlist(IPNetwork[] networks) => _networks = networks;

    /// <summary>Parses CIDR ranges (<c>10.1.0.0/16</c>) and single addresses (<c>10.1.2.3</c>). Returns <see langword="null"/> for an empty list, meaning any address.</summary>
    /// <returns><see langword="false"/> and the offending entry if one cannot be parsed.</returns>
    public static bool TryCreate(IEnumerable<string> entries, out MllpIpAllowlist? allowlist, out string? badEntry)
    {
        var networks = new List<IPNetwork>();
        foreach (var entry in entries)
        {
            if (!TryParse(entry, out var network))
            {
                (allowlist, badEntry) = (null, entry);
                return false;
            }

            networks.Add(network);
        }

        (allowlist, badEntry) = (networks.Count == 0 ? null : new MllpIpAllowlist([.. networks]), null);
        return true;
    }

    public bool Allows(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        foreach (var network in _networks)
        {
            if (network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParse(string entry, out IPNetwork network)
    {
        network = default;
        var text = entry?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (!text.Contains('/', StringComparison.Ordinal))
        {
            if (!IPAddress.TryParse(text, out var single))
            {
                return false;
            }

            text += single.AddressFamily == AddressFamily.InterNetworkV6 ? "/128" : "/32";
        }

        return IPNetwork.TryParse(text, out network);
    }
}

/// <summary>Client-certificate allowlist: matches the certificate's subject and issuer, not its thumbprint, so a renewed partner certificate keeps working.</summary>
internal static class MllpCertificateAllowlist
{
    /// <summary>Whether the certificate's subject and issuer both equal those of one rule (distinguished names compared in canonical form, ignoring case).</summary>
    public static bool Matches(X509Certificate2 certificate, IReadOnlyList<MllpCertificateRule> rules)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var subject = certificate.SubjectName.Name;
        var issuer = certificate.IssuerName.Name;
        foreach (var rule in rules)
        {
            if (TryNormalize(rule.Subject, out var ruleSubject)
                && TryNormalize(rule.Issuer, out var ruleIssuer)
                && string.Equals(subject, ruleSubject, StringComparison.OrdinalIgnoreCase)
                && string.Equals(issuer, ruleIssuer, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="distinguishedName"/> is a valid X.500 name; <paramref name="normalized"/> is its canonical form.</summary>
    public static bool TryNormalize(string? distinguishedName, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(distinguishedName))
        {
            return false;
        }

        try
        {
            // Name keeps the input's spacing and key case; decoding the DER bytes gives the canonical form.
            normalized = new X500DistinguishedName(new X500DistinguishedName(distinguishedName).RawData).Name;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
