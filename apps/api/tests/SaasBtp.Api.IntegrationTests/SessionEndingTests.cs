using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using SaasBtp.Testing;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// The lost phone, across the two hosts: the identity host, its own process on the same database, ends every
/// other session, and the API refuses the lost phone from its next request. The API validates the tokens with
/// the keys that host publishes.
/// </summary>
/// <remarks>
/// The tokens are signed with the key the host was started with, as its token endpoint signs them; that
/// endpoint's own tokens are proven by the identity host's tests.
/// </remarks>
[Collection(SharedSessions.Name)]
public sealed class SessionEndingTests(FoundingDatabase database)
{
    [Fact]
    public async Task BP002_AC_36_BP002_AC_61_AfterEveryOtherSessionIsEndedTheLostPhonesNextRequestIsAnswered401()
    {
        await using var identity = await IdentityHostProcess.StartAsync(database.Identity);
        using var logs = new CapturedLogs();
        await using var api = new Api(new ApiFactory(database.Api, logs)
        {
            JwksHandler = identity.CreateJwksHandler,
            Settings = new Dictionary<string, string>
            {
                ["AccessToken:Issuer"] = IdentityHostProcess.Issuer,
                ["AccessToken:JwksUri"] = IdentityHostProcess.JwksUri,
            },
        });
        var email = $"awa.{Guid.NewGuid():N}@example.ci";
        var account = await IdentityAccounts.SeedAsync(
            database.Superuser, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()));
        var (lost, kept) = (Guid.NewGuid(), Guid.NewGuid());
        Sessions.Open(database.Superuser, lost, account.ToString("D"));
        Sessions.Open(database.Superuser, kept, account.ToString("D"));
        var lostToken = identity.Token(account, lost, TestTokens.Audience);

        using (var before = await Foundings.PostAsync(api, lostToken))
        {
            Assert.Equal(HttpStatusCode.Created, before.StatusCode);
        }

        await identity.EndOtherSessionsAsync(identity.Token(account, kept, TestTokens.IdentityAudience));

        var rows = await database.AccessRowsAsync();
        logs.Clear();
        using (var refused = await Foundings.PostAsync(api, lostToken))
        {
            Refusal.AssertBare401(refused);
            Assert.Empty(await refused.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        Refusal.AssertLogged(logs, "session not active", lostToken);
        Assert.Equal(rows, await database.AccessRowsAsync());
        using var accepted = await Foundings.PostAsync(api, identity.Token(account, kept, TestTokens.Audience));
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }
}

/// <summary>The identity host, as its own process on a migrated database, with a signing key the test holds.</summary>
internal sealed class IdentityHostProcess : IAsyncDisposable
{
    /// <summary>The issuer it states: its origin, trailing slash included.</summary>
    public const string Issuer = "https://id.saasbtp.ci/";

    /// <summary>The <c>jwks_uri</c> of its discovery document.</summary>
    public const string JwksUri = "https://id.saasbtp.ci/.well-known/jwks";

    private const string ListeningPrefix = "Now listening on: ";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly Process _process;
    private readonly Task _output;
    private readonly ECDsa _key;
    private readonly string _keyId;
    private readonly HttpClient _client;

    private IdentityHostProcess(Process process, Task output, ECDsa key, string keyId, Uri address)
    {
        _process = process;
        _output = output;
        _key = key;
        _keyId = keyId;
        _client = new HttpClient { BaseAddress = address };
    }

    public static async Task<IdentityHostProcess> StartAsync(string connectionString)
    {
        var path = typeof(IdentityHostProcess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "IdentityHostPath").Value!;
        var (key, keyId, signing) = SigningCertificate();
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!,
        };
        startInfo.ArgumentList.Add(Path.GetFullPath(path));
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add("http://127.0.0.1:0");
        // Without its providers' settings, the ones of this process included, the host sends nothing.
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("Delivery__", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ConnectionStrings__SaasBtp"] = connectionString;
        startInfo.Environment["Identity__SigningCertificates__0"] = signing;
        startInfo.Environment["Identity__EncryptionCertificates__0"] = EncryptionCertificate();
        startInfo.Environment["Contacts__Destinations__0"] = "+225";
        startInfo.Environment["Messages__PlatformName"] = "SaaS BTP";
        startInfo.Environment["Messages__OperatorPhone"] = "+2252722204000";
        startInfo.Environment["Messages__OperatorEmail"] = "operateur@saasbtp.ci";
        startInfo.Environment["Messages__IdentityOrigin"] = Issuer.TrimEnd('/');

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The identity host did not start.");
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            patience.CancelAfter(Patience);
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(patience.Token)
                    ?? throw new InvalidOperationException("The identity host ended before it listened.");
                if (Address(line) is { } address)
                {
                    // Read to its end, so that the host never waits on a full pipe.
                    return new IdentityHostProcess(process, process.StandardOutput.ReadToEndAsync(CancellationToken.None), key, keyId, address);
                }
            }
        }
        catch
        {
            Stop(process);
            key.Dispose();
            throw;
        }
    }

    /// <summary>An access token of <paramref name="session"/>, as the host's token endpoint signs one.</summary>
    public string Token(Guid account, Guid session, string audience)
    {
        var claims = TestTokens.Claims();
        claims["iss"] = Issuer;
        claims["aud"] = audience;
        claims["sub"] = account.ToString("D");
        claims["sid"] = session.ToString("D");
        claims["contact_confirmed"] = true;
        return TestTokens.Sign(
            claims, new SigningCredentials(new ECDsaSecurityKey(_key) { KeyId = _keyId }, SecurityAlgorithms.EcdsaSha256));
    }

    /// <summary>Ends every session of the account but the token's (contract.md §3.2).</summary>
    public async Task EndOtherSessionsAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri("/api/v1/me/sessions/others", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Carries the API's fetch of <see cref="JwksUri"/> to the process, as the proxy in front of the host does.</summary>
    public HttpMessageHandler CreateJwksHandler() => new ToTheProcess(_client.BaseAddress!);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        Stop(_process);
        await _output;
        _process.Dispose();
        _key.Dispose();
    }

    private static Uri? Address(string line)
    {
        using var entry = JsonDocument.Parse(line);
        return entry.RootElement.GetProperty("Message").GetString() is { } message
            && message.StartsWith(ListeningPrefix, StringComparison.Ordinal)
                ? new Uri(message[ListeningPrefix.Length..])
                : null;
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process had already exited.
        }

        process.WaitForExit(Patience);
    }

    private static (ECDsa Key, string KeyId, string Bundle) SigningCertificate()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=SaasBtp API Test Signing", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        // The identifier the host gives its signing key: the certificate's thumbprint (ADR-ARCH-060).
        return (key, certificate.Thumbprint, certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem());
    }

    private static string EncryptionCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=SaasBtp API Test Encryption", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem();
    }

    private sealed class ToTheProcess(Uri address) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(JwksUri, request.RequestUri?.AbsoluteUri);
            request.RequestUri = new Uri(address, request.RequestUri!.AbsolutePath);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
