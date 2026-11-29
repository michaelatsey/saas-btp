namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The identity host's settings as environment variables, the way a deployment gives them from the
/// <c>saas-btp-identity</c> Doppler project (#271).
/// </summary>
internal static class HostSettings
{
    public const string ConnectionString = "ConnectionStrings__SaasBtp";

    public const string RedirectUri = "Identity__FieldClient__RedirectUri";

    /// <summary>A redirect URI on a hostname other than the identity host's (ADR-ARCH-059 decision 5).</summary>
    public const string FieldRedirectUri = "https://field.example.test/sign-in/callback";

    public static string SigningCertificate(int index) => $"Identity__SigningCertificates__{index}";

    public static string EncryptionCertificate(int index) => $"Identity__EncryptionCertificates__{index}";

    /// <summary>The log message the host writes once the field client is in the store.</summary>
    public const string FieldClientRegistered = "The field client saasbtp-field is registered.";

    /// <summary>
    /// A redirect URI, one valid signing certificate and one valid encryption certificate: every
    /// setting the host requires in Production but the connection string.
    /// </summary>
    public static Dictionary<string, string> Valid() => new()
    {
        [RedirectUri] = FieldRedirectUri,
        [SigningCertificate(0)] = TestCertificates.Signing().Bundle,
        [EncryptionCertificate(0)] = TestCertificates.Encryption().Bundle,
    };
}
