using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MedIO.Mllp.Security;

/// <summary>Which side of a TLS connection is judging the other's certificate.</summary>
public enum MllpTlsRole
{
    /// <summary>The client is validating the server's certificate.</summary>
    Client,

    /// <summary>The server is validating a client certificate (mutual TLS).</summary>
    Server,
}

/// <summary>
/// Supplies the certificates the library presents. Phase 3 provides a Key Vault implementation that refreshes in the
/// background; hosts and tests can supply their own. Implementations return a certificate with its private key.
/// </summary>
public interface IMllpCertificateProvider
{
    /// <summary>Gets the certificate named by a feed's <c>CertificateRef</c>.</summary>
    ValueTask<X509Certificate2> GetCertificateAsync(string certificateRef, CancellationToken cancellationToken);
}

/// <summary>Decides whether to trust the certificate the other side presented.</summary>
public interface IMllpCertificateValidator
{
    /// <summary>Returns <see langword="true"/> to accept the remote certificate.</summary>
    bool Validate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors, MllpTlsRole role);
}

/// <summary>The default validator: accepts only a certificate with a valid chain and matching name, with no policy errors.</summary>
internal sealed class DefaultMllpCertificateValidator : IMllpCertificateValidator
{
    public bool Validate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors, MllpTlsRole role) =>
        errors == SslPolicyErrors.None;
}
