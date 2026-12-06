using System.Globalization;

namespace MedIO.Mllp.Configuration;

/// <summary>A host and TCP port. The port defaults to 2575, the IANA HL7 port.</summary>
/// <param name="Host">Host name or IP address (IPv6 without brackets).</param>
/// <param name="Port">Port, 1 to 65535.</param>
public readonly record struct MllpEndpoint(string Host, int Port)
{
    /// <summary>The IANA-registered HL7 port.</summary>
    public const int DefaultPort = 2575;

    /// <summary>Parses <c>host</c>, <c>host:port</c>, <c>[ipv6]</c> or <c>[ipv6]:port</c>.</summary>
    public static bool TryParse(string? text, out MllpEndpoint endpoint) => TryParse(text, allowEphemeralPort: false, out endpoint);

    /// <summary>Parses an endpoint; with <paramref name="allowEphemeralPort"/>, port 0 is accepted and means an OS-assigned port (server listeners, tests).</summary>
    public static bool TryParse(string? text, bool allowEphemeralPort, out MllpEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        string host;
        string? portText;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            host = value[1..close];
            var rest = value[(close + 1)..];
            if (rest.Length == 0)
            {
                portText = null;
            }
            else if (rest[0] == ':')
            {
                portText = rest[1..];
            }
            else
            {
                return false;
            }
        }
        else
        {
            var parts = value.Split(':');
            if (parts.Length > 2)
            {
                return false;
            }

            host = parts[0];
            portText = parts.Length == 2 ? parts[1] : null;
        }

        if (host.Length == 0)
        {
            return false;
        }

        var port = DefaultPort;
        if (portText is not null
            && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < (allowEphemeralPort ? 0 : 1) || port > 65535))
        {
            return false;
        }

        endpoint = new MllpEndpoint(host, port);
        return true;
    }

    /// <summary>Formats as <c>host:port</c>, with brackets around IPv6 addresses.</summary>
    public override string ToString() => Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]:{Port}" : $"{Host}:{Port}";
}
