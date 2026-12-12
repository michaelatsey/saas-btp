namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The host's OpenIddict server registered in process, as <c>AddOpenIddictServer</c> registers it, with
/// the certificate settings a test gives: its options are read once OpenIddict's own configuration,
/// its post-configuration included, has run.
/// </summary>
internal sealed class InProcessServer : IDisposable
{
    private readonly ServiceProvider provider;

    private InProcessServer(ServiceProvider provider) => this.provider = provider;

    /// <summary>The server's options.</summary>
    public OpenIddictServerOptions Options => provider.GetRequiredService<IOptions<OpenIddictServerOptions>>().Value;

    /// <summary>The options of OpenIddict's ASP.NET Core host.</summary>
    public OpenIddictServerAspNetCoreOptions AspNetCoreOptions =>
        provider.GetRequiredService<IOptions<OpenIddictServerAspNetCoreOptions>>().Value;

    /// <summary>Registers the server in Development with these signing certificates and one valid encryption certificate.</summary>
    public static InProcessServer Start(params TestCertificate[] signing) => Start(syncAudience: null, signing);

    /// <summary>The same server, with <paramref name="syncAudience"/> as its sync audience setting.</summary>
    public static InProcessServer Start(string? syncAudience, params TestCertificate[] signing)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Identity:EncryptionCertificates:0"] = TestCertificates.Encryption().Bundle,
            ["Identity:SyncAudience"] = syncAudience,
        };
        for (var index = 0; index < signing.Length; index++)
        {
            settings[$"Identity:SigningCertificates:{index}"] = signing[index].Bundle;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpenIddictServer(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            new HostingEnvironment { EnvironmentName = "Development" });

        return new InProcessServer(services.BuildServiceProvider());
    }

    public void Dispose() => provider.Dispose();
}
