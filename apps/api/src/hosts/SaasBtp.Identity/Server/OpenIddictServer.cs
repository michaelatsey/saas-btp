namespace SaasBtp.Identity.Server;

/// <summary>
/// OpenIddict's server on the identity host (ADR-ARCH-058 decision 2, #271), on the stores the
/// Identity module registers (ADR-ARCH-053 decision 2).
/// </summary>
internal static class OpenIddictServer
{
    /// <summary>The authorization endpoint, in pass-through (ADR-ARCH-059 decision 4).</summary>
    public const string AuthorizationPath = "/connect/authorize";

    /// <summary>The token endpoint, in pass-through (ADR-ARCH-042 decision 2).</summary>
    public const string TokenPath = "/connect/token";

    /// <summary>
    /// True when the host runs to generate its OpenAPI document at build time, i.e. when the entry
    /// assembly is <c>GetDocument.Insider</c>: the registrations that need a secret or the database are
    /// then skipped (ADR-ARCH-057 decision 9, ADR-ARCH-018 decision 5).
    /// </summary>
    /// <remarks>
    /// The entry assembly's name is read through <see cref="AppDomain.FriendlyName"/>, which returns
    /// it on .NET (<c>System.Private.CoreLib</c>, <c>AppDomain.cs</c>: <c>Assembly.GetEntryAssembly()</c>'s
    /// name), so that the host depends on no <c>System.Reflection.Assembly</c> type
    /// (ADR-ARCH-034 decision 7, <c>NoMediatorNorAssemblyScanning</c>).
    /// </remarks>
    public static bool IsDocumentGeneration => AppDomain.CurrentDomain.FriendlyName == "GetDocument.Insider";

    /// <summary>Registers the server, its credentials and the settings of its two clients.</summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Endpoints: authorization and token, both in pass-through; discovery and the JWKS at
    /// OpenIddict's defaults (<c>.well-known/openid-configuration</c>, <c>.well-known/jwks</c>); no
    /// other.</item>
    /// <item>Issuer: the host's own, one value whatever address a request names (<see cref="ServerIssuer"/>).</item>
    /// <item>Flows: the authorization code and the refresh token only; no custom grant, no token
    /// exchange (ADR-ARCH-059 decision 4, ADR-ARCH-057 decision 2).</item>
    /// <item>Clients: the field client (<see cref="FieldClient"/>) and the web client (<see cref="WebClient"/>),
    /// whose assertions (<c>private_key_jwt</c>) OpenIddict accepts with no option of its own. In Production a
    /// missing or invalid setting of either refuses the start; elsewhere the host starts, and that client's
    /// registration logs the refusal and writes nothing. The web client's settings are all or nothing: with
    /// neither, it is not configured, and the host starts and is ready without it.</item>
    /// <item>PKCE: required per client (<see cref="FieldClient"/>, <see cref="WebClient"/>), with S256 only.
    /// <c>OpenIddictServerOptions.CodeChallengeMethods</c> holds <c>plain</c> and <c>S256</c> by
    /// default (OpenIddict 7.9.0, <c>OpenIddictServerOptions.cs</c>), and no builder method removes
    /// one; <c>ValidateCodeChallengeParameters</c> rejects a method outside that set (ID2032), so
    /// <c>plain</c> is removed from it here.</item>
    /// <item>Scopes: <c>offline_access</c>, <c>api</c>, <c>identity</c> and <c>sync</c>; OpenIddict's
    /// default <c>openid</c> is removed. Audiences: <c>saasbtp-api</c>, <c>saasbtp-identity</c>
    /// and, when it is configured, the sync audience (<see cref="SyncAudience"/>).</item>
    /// <item>Access tokens signed and not encrypted, valid for 10 minutes (ADR-ARCH-044). An authorization
    /// code keeps OpenIddict's default, 5 minutes (ADR-ARCH-059 decision 4).</item>
    /// <item>Refresh tokens rolling, OpenIddict's default; a redeemed one accepted again for 30 seconds
    /// (ADR-ARCH-044 decision 3); valid until 30 days after the sign-in, a date the Identity module's
    /// handler sets at the code exchange from this lifetime, and no refresh extends (decision 4).</item>
    /// <item>Signing: the configured certificates, through <see cref="SigningKeys"/> (ADR-ARCH-060).
    /// Encryption: the configured RSA certificates, through OpenIddict's <c>AddEncryptionCertificate</c>,
    /// which orders them and refuses the start when none is valid (ID0087). Outside Production, a kind
    /// with no certificate configured gets OpenIddict's ephemeral key, ES256 for signing and RSA-OAEP
    /// for encryption; configured certificates and ephemeral keys are never mixed. In Production
    /// nothing takes their place, so OpenIddict refuses the start (ID0085, ID0086).</item>
    /// <item>OpenIddict checks its credentials in <c>OpenIddictServerConfiguration.PostConfigure</c>,
    /// when its options are first created; <c>ValidateOnStart</c> creates them when the host starts,
    /// so a refusal stops the start instead of failing a first request (Microsoft Learn, "Options
    /// pattern in ASP.NET Core", ValidateOnStart).</item>
    /// <item>HTTPS is required except in Development, where the host is run over http on the
    /// loopback.</item>
    /// </list>
    /// </remarks>
    public static void AddOpenIddictServer(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var certificates = ServerCertificates.Read(configuration, environment.IsProduction());
        var ephemeralSigning = certificates.Signing.Count == 0 && !environment.IsProduction();
        var ephemeralEncryption = certificates.Encryption.Count == 0 && !environment.IsProduction();
        services.AddSingleton(new ServerKeys(ephemeralSigning || ephemeralEncryption));

        var syncAudience = SyncAudience.Read(configuration);
        services.AddSingleton(syncAudience);

        services.AddOpenIddict()
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris(AuthorizationPath.TrimStart('/'))
                    .SetTokenEndpointUris(TokenPath.TrimStart('/'));

                options.SetIssuer(ServerIssuer.Read(configuration));

                options.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow();

                options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));

                // OpenIddictServerOptions.Scopes holds openid by default (OpenIddict 7.9.0,
                // OpenIddictServerOptions.cs), and openid needs no permission; the identity service grants
                // only the four scopes below (#271 Scope, ADR-ARCH-059 decisions 4 and 5), so it is removed.
                options.Configure(server => server.Scopes.Remove(Scopes.OpenId));
                options.RegisterScopes(Scopes.OfflineAccess, IdentityScopes.Api, IdentityScopes.Identity, IdentityScopes.Sync);
                options.RegisterAudiences(IdentityAudiences.Api, IdentityAudiences.Identity);
                if (syncAudience.Value is { } audience)
                {
                    options.RegisterAudiences(audience);
                }

                options.DisableAccessTokenEncryption()
                    .SetAccessTokenLifetime(TimeSpan.FromMinutes(10));

                options.SetRefreshTokenLifetime(TimeSpan.FromDays(30))
                    .DisableSlidingRefreshTokenExpiration()
                    .SetRefreshTokenReuseLeeway(TimeSpan.FromSeconds(30));

                foreach (var configured in certificates.Encryption)
                {
                    options.AddEncryptionCertificate(configured.Certificate);
                }

                if (ephemeralSigning)
                {
                    options.AddEphemeralSigningKey(SecurityAlgorithms.EcdsaSha256);
                }

                if (ephemeralEncryption)
                {
                    options.AddEphemeralEncryptionKey();
                }

                var aspNetCore = options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();
                if (environment.IsDevelopment())
                {
                    aspNetCore.DisableTransportSecurityRequirement();
                }
            });

        var serverOptions = services.AddOptions<OpenIddictServerOptions>();
        if (certificates.Signing.Count > 0)
        {
            var order = new SigningKeyOrder();
            serverOptions.Configure<IServiceProvider>((options, provider) => SigningKeys.Add(options, certificates.Signing, order, provider));

            // Registered after AddServer, so that it runs after OpenIddict's own post-configuration.
            services.AddSingleton<IPostConfigureOptions<OpenIddictServerOptions>>(new SigningKeyOrderRestorer(order));
        }

        serverOptions.ValidateOnStart();

        var fieldClient = services.AddOptions<FieldClientOptions>().Bind(configuration.GetSection(FieldClient.Section));
        var webClient = services.AddOptions<WebClientOptions>().Bind(configuration.GetSection(WebClient.Section));
        if (environment.IsProduction())
        {
            fieldClient.Validate(options => FieldClient.TryReadRedirectUri(options, out _), FieldClient.RedirectUriRule)
                .ValidateOnStart();
            // The web client is all or nothing: with neither setting the host starts without it.
            webClient.Validate(options => !WebClient.IsConfigured(options) || WebClient.TryReadRedirectUri(options, out _), WebClient.RedirectUriRule)
                .Validate(options => !WebClient.IsConfigured(options) || WebClient.TryReadPublicKey(options, out _), WebClient.PublicKeyRule)
                .ValidateOnStart();
        }
    }
}
