extern alias ApiHost;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The end of a session across the two hosts (ADR-ARCH-089), on one database and one clock: the API host
/// accepts the access token the identity host gave at the session's last refresh until the session's 30 days,
/// and refuses that same token once the 30 seconds of skew have passed too.
/// </summary>
public sealed class SessionEndAtTheApiTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private readonly SignInCodeRequestTests.SettableClock _clock = new(new DateTimeOffset(2053, 7, 1, 8, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_089_TheTokenOfASessionsLastRefreshIsRefusedByTheApiOnceTheSessionIsOver()
    {
        var deadline = _clock.Now.AddDays(30);
        await using var identity = new SignInStandInHost(database.Migrated.Database.IdentityConnectionString, _clock);
        using var client = await identity.StartAsync();
        var contact = $"awa.{Guid.NewGuid():N}@example.ci";
        var account = await IdentityAccounts.SeedAsync(
            database.Migrated.Database.SuperuserConnectionString, _clock.Now, new SeededContact("email", contact, contact.ToUpperInvariant()));
        var (exchanged, tokens) = await ExchangeAsync(client, await AuthorizeAsync(client, account, contact));
        Assert.Equal(HttpStatusCode.OK, exchanged);

        _clock.Now = deadline.AddSeconds(-20);
        var (refreshed, last) = await TokenAsync(client, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = tokens!.Value.GetProperty("refresh_token").GetString()!,
        });
        Assert.Equal(HttpStatusCode.OK, refreshed);
        Assert.Equal(20, last!.Value.GetProperty("expires_in").GetInt32());
        var accessToken = last.Value.GetProperty("access_token").GetString()!;
        var read = new JsonWebToken(accessToken);
        Assert.Equal(deadline.UtcDateTime, read.ValidTo);

        using var logs = new CapturedEvents();
        await using var api = new ApiAt(database.Migrated.Database.ApiConnectionString, _clock, read.Issuer, identity.Server.CreateHandler, logs);
        using var caller = api.CreateClient();
        _clock.Now = deadline.AddSeconds(-1);
        Assert.Equal(HttpStatusCode.Created, await FoundAsync(caller, accessToken));
        Assert.Equal(1L, await OrganizationsAsync());

        _clock.Now = deadline.AddSeconds(31);
        Assert.Equal(HttpStatusCode.Unauthorized, await FoundAsync(caller, accessToken));

        Assert.Contains(logs.Entries, entry => entry.Message.Contains("SecurityTokenExpiredException", StringComparison.Ordinal));
        Assert.Equal(1L, await OrganizationsAsync());
        Assert.True(await IsActiveAsync(account, Guid.Parse(read.GetClaim("sid").Value)));
    }

    private static async Task<HttpStatusCode> FoundAsync(HttpClient api, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/organizations", UriKind.Relative))
        {
            Content = JsonContent.Create(new { organizationId = Guid.CreateVersion7(), organizationName = "Kouassi BTP", workspaceName = "Siège" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await api.SendAsync(request, Token);
        return response.StatusCode;
    }

    private async Task<long> OrganizationsAsync()
    {
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand("select count(*) from access.organizations", connection);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>What <c>identity.session_is_active</c> answers the API about the session.</summary>
    private async Task<bool> IsActiveAsync(Guid account, Guid session)
    {
        await using var connection = new NpgsqlConnection(database.Migrated.Database.ApiConnectionString);
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var subject = new NpgsqlCommand("select set_config('app.user_id', @subject, true)", connection, transaction))
        {
            subject.Parameters.AddWithValue("subject", account.ToString("D"));
            await subject.ExecuteNonQueryAsync(Token);
        }

        await using var command = new NpgsqlCommand("select identity.session_is_active(@session)", connection, transaction);
        command.Parameters.AddWithValue("session", session);
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>
    /// The API host in process, its keys fetched from the identity host's own JWKS, on the test's clock.
    /// IdentityModel compares an expiry with the machine's clock and takes no other: the token's dates are moved
    /// by the distance between the two clocks, then handed to its own validator, with the host's own skew.
    /// </summary>
    private sealed class ApiAt(
        string connectionString, SignInCodeRequestTests.SettableClock clock, string issuer, Func<HttpMessageHandler> identity, ILoggerProvider logs)
        : WebApplicationFactory<ApiHost::Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:SaasBtp", connectionString);
            builder.UseSetting("AccessToken:Issuer", issuer);
            builder.UseSetting("AccessToken:Audience", "saasbtp-api");
            builder.UseSetting("AccessToken:JwksUri", new Uri(new Uri(issuer), "/.well-known/jwks").AbsoluteUri);
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddHttpClient("Jwks").ConfigurePrimaryHttpMessageHandler(identity);
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, bearer =>
                    bearer.TokenValidationParameters.LifetimeValidator = (notBefore, expires, token, parameters) =>
                    {
                        var distance = DateTime.UtcNow - clock.Now.UtcDateTime;
                        var own = parameters.Clone();
                        own.LifetimeValidator = null;
                        Validators.ValidateLifetime(notBefore + distance, expires + distance, token, own);
                        return true;
                    });
            });
        }
    }
}
