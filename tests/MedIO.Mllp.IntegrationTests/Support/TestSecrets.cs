using Microsoft.Extensions.Configuration;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>
/// Connection details for the opt-in tests against real services. They come from user secrets or environment variables, never the repository.
/// Set them with, for example:
/// <c>dotnet user-secrets set "MedIO:Test:SqlConnectionString" "..." --id medio-mllp-integration-tests</c>
/// or the environment variable <c>MEDIO_TEST_SQL_CONNECTION</c>. For SQL, an unset value means "use LocalDB" (see <see cref="TestDatabase"/>); other opt-in tests are skipped when their value is missing.
/// </summary>
internal static class TestSecrets
{
    private static readonly IConfigurationRoot s_configuration = new ConfigurationBuilder()
        .AddUserSecrets("medio-mllp-integration-tests")
        .Build();

    /// <summary>A SQL Server or Azure SQL connection string for a database the tests may create tables in.</summary>
    public static string? SqlConnectionString =>
        Environment.GetEnvironmentVariable("MEDIO_TEST_SQL_CONNECTION") is { Length: > 0 } fromEnv
            ? fromEnv
            : s_configuration["MedIO:Test:SqlConnectionString"];
}
