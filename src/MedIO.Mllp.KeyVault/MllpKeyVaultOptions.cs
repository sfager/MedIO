using Azure.Core;

namespace MedIO.Mllp.KeyVault;

/// <summary>How to reach Key Vault.</summary>
public sealed class MllpKeyVaultOptions
{
    /// <summary>The vault, for example <c>https://my-vault.vault.azure.net/</c>. Required.</summary>
    public Uri? VaultUri { get; set; }

    /// <summary>
    /// The client ID of a user-assigned managed identity. Leave unset to use the system-assigned identity, or the developer's
    /// own sign-in when running locally (both through <c>DefaultAzureCredential</c>).
    /// </summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Replaces the default credential, for hosts that manage their own.</summary>
    public TokenCredential? Credential { get; set; }
}
