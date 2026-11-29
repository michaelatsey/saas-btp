namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Self-signed certificates made for a test, written as the identity host reads them from its
/// settings: a PEM bundle, the certificate then its unencrypted PKCS#8 private key (#271).
/// </summary>
internal static class TestCertificates
{
    /// <summary>The subject OpenIddict gives its development signing certificate.</summary>
    public const string DevelopmentSigningSubject = "CN=OpenIddict Server Signing Certificate";

    /// <summary>The subject OpenIddict gives its development encryption certificate.</summary>
    public const string DevelopmentEncryptionSubject = "CN=OpenIddict Server Encryption Certificate";

    /// <summary>An ECDSA certificate with the key usage OpenIddict requires of a signing certificate.</summary>
    public static TestCertificate Signing(
        string subject = "CN=SaasBtp Identity Test Signing",
        ECCurve? curve = null,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null,
        X509KeyUsageFlags keyUsage = X509KeyUsageFlags.DigitalSignature)
    {
        using var key = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, critical: true));

        using var certificate = request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(1));
        var parameters = key.ExportParameters(includePrivateParameters: false);

        return new TestCertificate(
            certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem(),
            certificate.Thumbprint,
            Base64Url(parameters.Q.X!),
            Base64Url(parameters.Q.Y!));
    }

    /// <summary>An RSA certificate with the key usage OpenIddict requires of an encryption certificate.</summary>
    public static TestCertificate Encryption(
        string subject = "CN=SaasBtp Identity Test Encryption", DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));

        using var certificate = request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(1));

        return new TestCertificate(certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem(), certificate.Thumbprint, null, null);
    }

    /// <summary>
    /// An ECDSA P-256 certificate with the encryption key usage OpenIddict requires, so that its key
    /// type is the only thing wrong with it.
    /// </summary>
    public static TestCertificate EcdsaEncryption()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=SaasBtp Identity Test EC Encryption", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        return new TestCertificate(certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem(), certificate.Thumbprint, null, null);
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>A test certificate: its PEM bundle, its thumbprint and, for an EC key, the coordinates a JWK carries.</summary>
/// <param name="Bundle">The certificate then its private key, in PEM.</param>
/// <param name="Thumbprint">The certificate's SHA-1 thumbprint, the key identifier the host gives a signing key (ADR-ARCH-060).</param>
/// <param name="X">The base64url x coordinate of an EC public key.</param>
/// <param name="Y">The base64url y coordinate of an EC public key.</param>
internal sealed record TestCertificate(string Bundle, string Thumbprint, string? X, string? Y);
