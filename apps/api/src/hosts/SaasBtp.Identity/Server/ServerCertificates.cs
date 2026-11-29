namespace SaasBtp.Identity.Server;

/// <summary>
/// The signing and encryption certificates of OpenIddict's server, read from the identity host's
/// settings (ADR-ARCH-044 decision 6; the maintainer's decisions in #271).
/// </summary>
/// <remarks>
/// <para>
/// Each certificate is one setting, <c>Identity:SigningCertificates:&lt;n&gt;</c> or
/// <c>Identity:EncryptionCertificates:&lt;n&gt;</c>, a PEM bundle: the certificate, then its
/// unencrypted PKCS#8 private key. It is loaded with <see cref="X509Certificate2.CreateFromPem(ReadOnlySpan{char}, ReadOnlySpan{char})"/>,
/// the bundle given twice: the one-argument overload loads the certificate without its private key
/// (Microsoft Learn, <c>X509Certificate2.CreateFromPem</c>, Remarks). The indexed list carries the
/// two certificates of a rotation.
/// </para>
/// <para>
/// In every environment, a signing certificate must hold an ECDSA key on P-256 and an encryption
/// certificate an RSA key: OpenIddict chooses the algorithm from the key
/// (<c>OpenIddictServerBuilder.AddSigningKey</c>), so a P-384 or RSA signing key would sign ES384 or
/// RS256, where ADR-ARCH-044 decisions 1 and 6 require ES256. In Production, a certificate with the
/// subject of OpenIddict's development certificates (<c>OpenIddictServerBuilder.AddDevelopmentSigningCertificate</c>,
/// <c>AddDevelopmentEncryptionCertificate</c>) is refused. Every refusal names the setting, never
/// its value, and happens when the host registers its services, before it starts.
/// </para>
/// </remarks>
internal sealed class ServerCertificates
{
    /// <summary>The setting that lists the signing certificates.</summary>
    public const string SigningSection = "Identity:SigningCertificates";

    /// <summary>The setting that lists the encryption certificates.</summary>
    public const string EncryptionSection = "Identity:EncryptionCertificates";

    /// <summary>The OID of the NIST P-256 curve (RFC 5480 §2.1.1.1).</summary>
    private const string P256Oid = "1.2.840.10045.3.1.7";

    private static readonly string[] DevelopmentSubjects =
    [
        "CN=OpenIddict Server Signing Certificate",
        "CN=OpenIddict Server Encryption Certificate",
    ];

    private ServerCertificates(IReadOnlyList<ConfiguredCertificate> signing, IReadOnlyList<ConfiguredCertificate> encryption)
    {
        Signing = signing;
        Encryption = encryption;
    }

    /// <summary>The signing certificates, in setting order.</summary>
    public IReadOnlyList<ConfiguredCertificate> Signing { get; }

    /// <summary>The encryption certificates, in setting order.</summary>
    public IReadOnlyList<ConfiguredCertificate> Encryption { get; }

    /// <summary>Reads and checks every certificate of the settings.</summary>
    /// <exception cref="InvalidOperationException">A certificate setting is refused; the message names it.</exception>
    public static ServerCertificates Read(IConfiguration configuration, bool isProduction)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return new ServerCertificates(
            ReadSection(configuration, SigningSection, IsSigningKey, "an ECDSA key on P-256 and, if it states a key usage, digitalSignature", isProduction),
            ReadSection(configuration, EncryptionSection, IsRsa, "an RSA key", isProduction));
    }

    private static List<ConfiguredCertificate> ReadSection(
        IConfiguration configuration, string section, Func<X509Certificate2, bool> hasExpectedKey, string expectedKey, bool isProduction)
    {
        var certificates = new List<ConfiguredCertificate>();
        foreach (var setting in configuration.GetSection(section).GetChildren())
        {
            var name = $"{section}:{setting.Key}";
            var certificate = Load(name, setting.Value);
            if (!hasExpectedKey(certificate))
            {
                certificate.Dispose();
                throw new InvalidOperationException($"{name} must be a certificate with {expectedKey}.");
            }

            if (isProduction && DevelopmentSubjects.Contains(certificate.SubjectName.Name, StringComparer.Ordinal))
            {
                certificate.Dispose();
                throw new InvalidOperationException($"{name} is an OpenIddict development certificate, which Production refuses.");
            }

            certificates.Add(new ConfiguredCertificate(name, certificate));
        }

        return certificates;
    }

    private static X509Certificate2 Load(string name, string? bundle)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(bundle))
            {
                throw new ArgumentException("The setting is empty.", nameof(bundle));
            }

            return X509Certificate2.CreateFromPem(bundle, bundle);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            // The exception is not chained: a message about the bundle must never carry its key.
            throw new InvalidOperationException(
                $"{name} must be a PEM certificate followed by its unencrypted PKCS#8 private key.");
        }
    }

    /// <summary>
    /// An ECDSA key on P-256, and the key usage OpenIddict's <c>AddSigningCertificate</c> requires
    /// (ID0070): the host registers signing keys itself (ADR-ARCH-060), so it checks it here.
    /// </summary>
    private static bool IsSigningKey(X509Certificate2 certificate)
    {
        var usages = certificate.Extensions.OfType<X509KeyUsageExtension>().ToList();

        return IsP256Ecdsa(certificate)
            && (usages.Count == 0 || usages.Exists(usage => usage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)));
    }

    private static bool IsP256Ecdsa(X509Certificate2 certificate)
    {
        using var key = certificate.GetECDsaPublicKey();
        return key?.ExportParameters(includePrivateParameters: false).Curve.Oid.Value == P256Oid;
    }

    private static bool IsRsa(X509Certificate2 certificate)
    {
        using var key = certificate.GetRSAPublicKey();
        return key is not null;
    }
}
