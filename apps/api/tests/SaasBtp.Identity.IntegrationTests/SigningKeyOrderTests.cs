namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The order of the signing credentials the host gives OpenIddict (ADR-ARCH-060), read in process
/// from the server's options once OpenIddict's own configuration, its sort included, has run.
/// OpenIddict signs every token with <c>SigningCredentials.First()</c>
/// (<c>OpenIddictServerHandlers.Protection.cs</c>, OpenIddict 7.9.0), so a token is signed here the
/// same way, through the server's own <c>JsonWebTokenHandler</c>, and its header read.
/// </summary>
public sealed class SigningKeyOrderTests
{
    [Fact]
    public void WithTwoValidCertificatesTheTokenIsSignedByTheOneThatExpiresLast()
    {
        var sooner = TestCertificates.Signing(notAfter: DateTimeOffset.UtcNow.AddMonths(6));
        var later = TestCertificates.Signing(notAfter: DateTimeOffset.UtcNow.AddMonths(12));

        using var server = InProcessServer.Start(sooner, later);
        var options = server.Options;

        Assert.Equal(later.Thumbprint, SignedKeyId(options));
        Assert.Equal([later.Thumbprint, sooner.Thumbprint], options.SigningCredentials.Select(credentials => credentials.Key.KeyId));
    }

    /// <summary>The next certificate of a rotation expires last but is not valid yet: registered, never first.</summary>
    [Fact]
    public void ACertificateNotValidYetIsRegisteredButDoesNotSign()
    {
        var next = TestCertificates.Signing(notBefore: DateTimeOffset.UtcNow.AddDays(1), notAfter: DateTimeOffset.UtcNow.AddYears(2));
        var current = TestCertificates.Signing();

        using var server = InProcessServer.Start(next, current);
        var options = server.Options;

        Assert.Equal(current.Thumbprint, SignedKeyId(options));
        Assert.Equal([current.Thumbprint, next.Thumbprint], options.SigningCredentials.Select(credentials => credentials.Key.KeyId));
    }

    [Fact]
    public void AnExpiredCertificateIsNotRegistered()
    {
        var expired = TestCertificates.Signing(notBefore: DateTimeOffset.UtcNow.AddYears(-2), notAfter: DateTimeOffset.UtcNow.AddDays(-1));
        var current = TestCertificates.Signing();

        using var server = InProcessServer.Start(expired, current);
        var options = server.Options;

        Assert.Equal([current.Thumbprint], options.SigningCredentials.Select(credentials => credentials.Key.KeyId));
    }

    /// <summary>
    /// More credentials than <c>List&lt;T&gt;.Sort</c> handles by insertion (16, <c>Array.IntrosortSizeThreshold</c>):
    /// OpenIddict's sort compares two raw keys as equal and may reorder them, so the host applies its
    /// order again after OpenIddict's post-configuration (ADR-ARCH-060). The certificates are given in
    /// an order unrelated to their expiry.
    /// </summary>
    [Fact]
    public void WithMoreThanSixteenValidCertificatesTheOneThatExpiresLastStillSigns()
    {
        var certificates = Enumerable.Range(1, 24)
            .Select(months => TestCertificates.Signing(notAfter: DateTimeOffset.UtcNow.AddMonths(months)))
            .ToList();
        var given = certificates.Select((certificate, index) => (certificate, index)).OrderBy(item => (item.index * 7) % 24).Select(item => item.certificate).ToArray();

        using var server = InProcessServer.Start(given);
        var options = server.Options;

        Assert.Equal(certificates[^1].Thumbprint, SignedKeyId(options));
        Assert.Equal(
            certificates.AsEnumerable().Reverse().Select(certificate => certificate.Thumbprint),
            options.SigningCredentials.Select(credentials => credentials.Key.KeyId));
        Assert.Equal(
            options.SigningCredentials.Select(credentials => credentials.Key),
            options.TokenValidationParameters.IssuerSigningKeys);
    }

    [Fact]
    public void EverySigningKeySignsEs256()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing(), TestCertificates.Signing());
        var options = server.Options;

        Assert.All(options.SigningCredentials, credentials =>
        {
            Assert.IsType<ECDsaSecurityKey>(credentials.Key);
            Assert.Equal(SecurityAlgorithms.EcdsaSha256, credentials.Algorithm);
        });
    }

    private static string SignedKeyId(OpenIddictServerOptions options)
    {
        var token = options.JsonWebTokenHandler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", Guid.NewGuid().ToString())]),
            SigningCredentials = options.SigningCredentials.First(),
        });

        return new JsonWebToken(token).Kid;
    }
}
