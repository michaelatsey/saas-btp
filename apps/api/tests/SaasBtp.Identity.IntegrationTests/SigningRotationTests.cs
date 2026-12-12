using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The rotation sequence of the signing certificate across restarts of the host (#274, ADR-ARCH-044 decision
/// 6 and Consequences, ADR-ARCH-060), on tokens the host issues and its own person endpoint reads.
/// </summary>
public sealed class SigningRotationTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly DateTimeOffset Start = new(2050, 6, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Past = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ADR_ARCH_044_Decision6_TheNextCertificateIsPublishedThenSignsAndTheFormerStaysAcceptedUntilRemoved()
    {
        var clock = new SignInCodeRequestTests.SettableClock(Start);
        var encryption = TestCertificates.Encryption(notBefore: Past, notAfter: Start.AddYears(5));
        var former = TestCertificates.Signing(notBefore: Past, notAfter: Start.AddMonths(2));
        var next = TestCertificates.Signing(notBefore: Start.AddMinutes(5), notAfter: Start.AddYears(2));
        PersonSession signedByFormer;

        // The next certificate is not valid yet: published, and the former signs.
        await using (var person = await StartAsync([next, former]))
        {
            signedByFormer = await person.SignInAsync();
            Assert.Equal([former.Thumbprint, next.Thumbprint], await PublishedAsync(person));
            Assert.Equal(former.Thumbprint, new JsonWebToken(signedByFormer.IdentityToken).Kid);
            Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(signedByFormer.IdentityToken)).Status);
        }

        clock.Advance(TimeSpan.FromMinutes(6));
        string access;
        string signedByNext;

        // Restarted once it is valid: it signs, and the former's access and refresh tokens are accepted.
        await using (var person = await StartAsync([next, former]))
        {
            Assert.Equal([next.Thumbprint, former.Thumbprint], await PublishedAsync(person));
            Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(signedByFormer.IdentityToken)).Status);
            var (status, body) = await person.RefreshAsync(signedByFormer.RefreshToken, "identity");
            Assert.Equal(HttpStatusCode.OK, status);
            signedByNext = body!.Value.GetProperty("access_token").GetString()!;
            access = signedByFormer.IdentityToken;
            Assert.Equal(next.Thumbprint, new JsonWebToken(signedByNext).Kid);
            Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(signedByNext)).Status);
        }

        // The former removed: its token, which has not expired, is refused; the session goes on.
        await using (var person = await StartAsync([next]))
        {
            Assert.Equal([next.Thumbprint], await PublishedAsync(person));
            (await person.MeansAsync(access)).AssertBare401();
            Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(signedByNext)).Status);
        }

        Task<PersonRequests> StartAsync(TestCertificate[] signing) => PersonRequests.StartAsync(
            database,
            builder =>
            {
                builder.UseSetting("Identity:EncryptionCertificates:0", encryption.Bundle);
                for (var index = 0; index < signing.Length; index++)
                    builder.UseSetting($"Identity:SigningCertificates:{index}", signing[index].Bundle);
            },
            clock: clock);
    }

    /// <summary>
    /// The issuer became one fixed value (#274); before, OpenIddict stated the address of each request. On a
    /// host reached at its own origin the two are the same: a code and a refresh token issued before the change
    /// are accepted after it.
    /// </summary>
    [Fact]
    public async Task ACodeAndARefreshTokenIssuedBeforeTheIssuerWasFixedAreAcceptedAfterIt()
    {
        var (exchanged, refreshed) = await AcrossTheIssuerChangeAsync(new Uri(PersonRequests.Issuer));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (exchanged.Status, refreshed.Status));
        var token = refreshed.Body!.Value.GetProperty("access_token").GetString();
        Assert.Equal(PersonRequests.Issuer, new JsonWebToken(token).Issuer);
    }

    /// <summary>
    /// Issued at another address than the host's origin, they name another issuer, and are refused in OAuth
    /// 2.0's format: the person signs in again. It was so before the change too, between two addresses.
    /// </summary>
    [Fact]
    public async Task ACodeAndARefreshTokenOfAnotherIssuerAreRefusedInvalidGrant()
    {
        var (exchanged, refreshed) = await AcrossTheIssuerChangeAsync(new Uri("https://elsewhere.example.test/"));

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (exchanged.Status, exchanged.Body?.GetProperty("error").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (refreshed.Status, refreshed.Body?.GetProperty("error").GetString()));
    }

    /// <summary>
    /// A code and a refresh token issued at <paramref name="address"/> by the host as it was, with no issuer
    /// of its own and no person scheme, then presented to the host as it is, on the same database and keys.
    /// </summary>
    private async Task<((HttpStatusCode Status, JsonElement? Body) Exchanged, (HttpStatusCode Status, JsonElement? Body) Refreshed)>
        AcrossTheIssuerChangeAsync(Uri address)
    {
        var clock = new SignInCodeRequestTests.SettableClock(Start);
        var encryption = TestCertificates.Encryption(notBefore: Past, notAfter: Start.AddYears(5));
        var signing = TestCertificates.Signing(notBefore: Past, notAfter: Start.AddYears(2));
        string refreshToken;
        StandInAuthorization pending;
        await using (var former = await StartAsync(services =>
                     {
                         services.PostConfigure<OpenIddictServerOptions>(server => server.Issuer = null);
                         services.RemoveAll<IConfigureOptions<JwtBearerOptions>>();
                     }))
        {
            former.Client.BaseAddress = address;
            var (account, contact) = await former.SeedAsync();
            var (status, body) = await SignInStandInHost.ExchangeAsync(
                former.Client, await SignInStandInHost.AuthorizeAsync(former.Client, account, contact));
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(address.AbsoluteUri, new JsonWebToken(body!.Value.GetProperty("access_token").GetString()).Issuer);
            refreshToken = body.Value.GetProperty("refresh_token").GetString()!;
            pending = await SignInStandInHost.AuthorizeAsync(former.Client, account, contact);
        }

        await using var current = await StartAsync(_ => { });
        return (await SignInStandInHost.ExchangeAsync(current.Client, pending), await current.RefreshAsync(refreshToken, "identity"));

        Task<PersonRequests> StartAsync(Action<IServiceCollection> services) => PersonRequests.StartAsync(
            database,
            builder =>
            {
                builder.UseSetting("Identity:EncryptionCertificates:0", encryption.Bundle);
                builder.UseSetting("Identity:SigningCertificates:0", signing.Bundle);
                builder.ConfigureTestServices(services);
            },
            clock: clock);
    }

    private static async Task<IEnumerable<string>> PublishedAsync(PersonRequests person) =>
        new JsonWebKeySet(await person.Client.GetStringAsync(new Uri("/.well-known/jwks", UriKind.Relative), TestContext.Current.CancellationToken))
            .Keys.Select(key => key.Kid);
}
