namespace SaasBtp.Identity.Server;

/// <summary>
/// The signing credentials made from the configured signing certificates (ADR-ARCH-060).
/// </summary>
/// <remarks>
/// <para>
/// OpenIddict 7.9.0's <c>AddSigningCertificate</c> registers <c>new X509SecurityKey(certificate)</c>,
/// and Microsoft.IdentityModel.Tokens 8.23.0 supports no algorithm for an <c>X509SecurityKey</c> whose
/// public key is neither RSA nor ML-DSA (<c>SupportedAlgorithms.IsSupportedAlgorithm</c>), so an ES256
/// certificate cannot be registered that way. Each certificate is registered instead as an
/// <see cref="ECDsaSecurityKey"/> from its private key, its key identifier the certificate's
/// thumbprint, signing ES256.
/// </para>
/// <para>
/// OpenIddict orders certificates by their validity dates but not raw keys, so the host orders them
/// once, when the server options are created at start, as OpenIddict documents it for certificates
/// ("Encryption and signing credentials"): the currently valid certificates, the furthest
/// <c>NotAfter</c> first, the first one signing (<c>SigningCredentials.First()</c>,
/// <c>OpenIddictServerHandlers.Protection.cs</c>); then the certificates not yet valid, published in
/// the JWKS and never first; an expired certificate is not registered, and is logged. When
/// certificates are configured and none is valid now, the host refuses to start, naming the setting,
/// in every environment.
/// </para>
/// <para>
/// OpenIddict's post-configuration sorts the credentials with <c>List&lt;T&gt;.Sort</c>, an unstable
/// sort under which two raw keys compare as equal, so it may reorder them. The host records its order
/// in <see cref="SigningKeyOrder"/> and applies it again afterwards (<see cref="SigningKeyOrderRestorer"/>).
/// </para>
/// </remarks>
internal static partial class SigningKeys
{
    /// <summary>
    /// Adds the signing credentials of <paramref name="certificates"/> to <paramref name="options"/>, in
    /// the order above, the time read from the registered <see cref="TimeProvider"/>, or the system's.
    /// </summary>
    /// <exception cref="InvalidOperationException">No certificate is valid now; the message names the setting.</exception>
    public static void Add(
        OpenIddictServerOptions options, IReadOnlyList<ConfiguredCertificate> certificates, SigningKeyOrder order, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificates);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(services);

        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SigningKeys));

        foreach (var expired in certificates.Where(configured => NotAfter(configured) < now))
        {
            LogExpired(logger, expired.Setting);
        }

        var valid = certificates
            .Where(configured => NotBefore(configured) <= now && now <= NotAfter(configured))
            .OrderByDescending(NotAfter)
            .ToList();
        if (valid.Count == 0)
        {
            throw new InvalidOperationException(
                $"{ServerCertificates.SigningSection} holds no certificate valid now: at least one must be valid to sign.");
        }

        var notYetValid = certificates.Where(configured => NotBefore(configured) > now).OrderBy(NotBefore);

        var registered = valid.Concat(notYetValid).ToList();
        foreach (var configured in registered)
        {
            var key = new ECDsaSecurityKey(configured.Certificate.GetECDsaPrivateKey())
            {
                KeyId = configured.Certificate.Thumbprint,
            };
            options.SigningCredentials.Add(new SigningCredentials(key, SecurityAlgorithms.EcdsaSha256));
        }

        order.Set(registered.Select(configured => configured.Certificate.Thumbprint));
    }

    private static DateTimeOffset NotBefore(ConfiguredCertificate configured) => new(configured.Certificate.NotBefore);

    private static DateTimeOffset NotAfter(ConfiguredCertificate configured) => new(configured.Certificate.NotAfter);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The signing certificate {Setting} has expired and is not registered.")]
    private static partial void LogExpired(ILogger logger, string setting);
}
