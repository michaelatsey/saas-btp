using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// The session check of each request (ADR-ARCH-043 decision 2, ADR-ARCH-053 decision 5), on the founding, the
/// API connected as <c>saasbtp_api</c>: only a token of an active session of its own subject is accepted, a
/// session that ended is refused from the next request, and a session that cannot be read refuses nothing and
/// accepts nothing.
/// </summary>
[Collection(SharedSessions.Name)]
public sealed class SessionCheckTests(FoundingDatabase database) : IDisposable
{
    /// <summary>The activity source of the PostgreSQL driver.</summary>
    private const string DriverSource = "Npgsql";

    private static readonly AsyncLocal<Guid> Flow = new();

    private readonly TestKey _key = new("published");

    private readonly CapturedLogs _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_043_Decision2_ATokenOfAnActiveSessionIsAccepted()
    {
        await using var api = Start();

        using var response = await Foundings.PostAsync(api, database.Sign(Claims(), _key));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("absent")]
    [InlineData("another account's")]
    public async Task ADR_ARCH_043_Decision2_ATokenWhoseSessionIsNotActiveIsAnswered401AndNothingIsWritten(string session)
    {
        var claims = Claims();
        var sid = Guid.Parse((string)claims["sid"]);
        switch (session)
        {
            case "revoked":
                Sessions.Open(database.Superuser, claims);
                await Sessions.EndAsync(database.Superuser, sid);
                break;
            case "another account's":
                Sessions.Open(database.Superuser, sid, Guid.NewGuid().ToString("D"));
                break;
        }

        await using var api = Start();
        var token = TestTokens.Sign(claims, _key);
        var before = await database.AccessRowsAsync();

        using var response = await Foundings.PostAsync(api, token);

        Refusal.AssertBare401(response);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(before, await database.AccessRowsAsync());
        Refusal.AssertLogged(_logs, "session not active", token);
    }

    /// <summary>No answer is kept from one request to the next: the same token is refused as soon as its session has ended.</summary>
    [Fact]
    public async Task ADR_ARCH_043_Decision2_AnEndedSessionIsRefusedFromItsNextRequest()
    {
        await using var api = Start();
        var claims = Claims();
        var token = database.Sign(claims, _key);
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(TestEndpoints.Protected, token));

        await Sessions.EndAsync(database.Superuser, Guid.Parse((string)claims["sid"]));

        using var response = await api.GetAsync(TestEndpoints.Protected, token);
        Refusal.AssertBare401(response);
    }

    /// <summary>
    /// The session cannot be read: 500 with no challenge, nothing written, and no entry quotes the connection
    /// string. On Kestrel and in Production, as a deployment answers it.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_043_Decision2_ASessionThatCannotBeReadIsAnswered500AndNothingIsWritten()
    {
        var factory = new ApiFactory(database.Api, _logs) { Jwks = new TestJwks(_key), Environment = "Production" };
        factory.UseKestrel(0);
        factory.StartServer();
        await using var api = new Api(factory);
        var token = database.Sign(Claims(), _key);
        var before = await database.AccessRowsAsync();

        await Sessions.ExecuteAsync(
            database.Superuser, "revoke execute on function identity.session_is_active(uuid) from saasbtp_api");
        try
        {
            using var response = await Foundings.PostAsync(api, token);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Empty(response.Headers.WwwAuthenticate);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        }
        finally
        {
            await Sessions.ExecuteAsync(
                database.Superuser, "grant execute on function identity.session_is_active(uuid) to saasbtp_api");
        }

        Assert.Equal(before, await database.AccessRowsAsync());
        Assert.Contains(_logs.Entries, entry => entry.Contains("The session could not be read: PostgresException 42501.", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Contains("Password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Contains(token, StringComparison.Ordinal));
        using var afterwards = await Foundings.PostAsync(api, token);
        Assert.Equal(HttpStatusCode.Created, afterwards.StatusCode);
    }

    /// <summary>With no database configured, no session can be read either: never an acceptance, nor a refusal.</summary>
    [Fact]
    public async Task ADR_ARCH_043_Decision2_WithoutADatabaseATokenIsAnswered500()
    {
        var factory = new ApiFactory(databaseConnectionString: "", _logs) { Jwks = new TestJwks(_key), Environment = "Production" };
        factory.UseKestrel(0);
        factory.StartServer();
        await using var api = new Api(factory);

        Assert.Equal(HttpStatusCode.InternalServerError, await api.StatusAsync(TestEndpoints.Protected, TestTokens.Sign(_key)));
    }

    /// <summary>
    /// An anonymous endpoint reads no token, so a caller that sends one there depends neither on the keys nor on
    /// the database: liveness and the ping are answered without either.
    /// </summary>
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/api/v1/ping")]
    public async Task ADR_ARCH_043_Decision2_AnAnonymousEndpointReadsNoSession(string endpoint)
    {
        var jwks = new TestJwks(_key);
        await using var api = new Api(new ApiFactory(databaseConnectionString: "", _logs) { Jwks = jwks });

        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(endpoint, TestTokens.Sign(_key)));
        Assert.Equal(0, jwks.Fetches);
    }

    /// <summary>
    /// One check for each request, where the host authenticates it and its recent-token policy asks again; and
    /// in the order of ADR-ARCH-053 decision 5: a read-only transaction whose first statement sets the subject,
    /// sent in one round trip.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_053_Decision5_TheSessionIsReadOnceForARequestTheSubjectSetFirst()
    {
        var statements = new ConcurrentQueue<string>();
        var marker = Guid.NewGuid();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == DriverSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                Flow.Value == marker ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (Flow.Value == marker
                    && (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) is string statement)
                {
                    statements.Enqueue(statement);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        // Set before the client is created, which reads it once.
        var factory = new ApiFactory(database.Api, _logs) { Jwks = new TestJwks(_key) };
        factory.Server.PreserveExecutionContext = true;
        await using var api = new Api(factory);
        var token = database.Sign(Claims(), _key);

        Flow.Value = marker;
        var status = await api.StatusAsync(TestEndpoints.Recent, token);
        Flow.Value = Guid.Empty;

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            """
            begin transaction read only;
            select set_config('app.user_id', @subject, true);
            select identity.session_is_active(@session);
            commit
            """,
            Assert.Single(statements).ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// The deadline of a session, 30 days after its sign-in, at the API: its last access token expires with it
    /// (ADR-ARCH-089), so the token is accepted until then, and refused once the 30 s skew has passed too,
    /// while the session's row still reads as active.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_089_ATokenIsRefusedOnceItsSessionsThirtyDaysHavePassed()
    {
        await using var api = Start();
        var now = DateTimeOffset.UtcNow;

        var (before, _, _) = TokenOfASessionEndingAt(now.AddMinutes(2));
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(TestEndpoints.Protected, before));

        var (after, session, subject) = TokenOfASessionEndingAt(now.AddSeconds(-31));
        var rows = await database.AccessRowsAsync();
        using var response = await Foundings.PostAsync(api, after);

        Refusal.AssertBare401(response);
        Refusal.AssertLogged(_logs, "SecurityTokenExpiredException", after);
        Assert.Equal(rows, await database.AccessRowsAsync());
        Assert.Equal(true, await Sessions.ScalarAsync(
            database.Superuser,
            """
            with subject as materialized (select set_config('app.user_id', @subject, true))
            select identity.session_is_active(@session) from subject
            """,
            ("subject", subject),
            ("session", session)));

        (string Token, Guid Session, string Subject) TokenOfASessionEndingAt(DateTimeOffset deadline)
        {
            var claims = Claims();
            claims["exp"] = TestTokens.Floor(deadline);
            claims["iat"] = (long)claims["exp"] - 240;
            var sid = Guid.Parse((string)claims["sid"]);
            Sessions.Open(database.Superuser, sid, (string)claims["sub"], deadline - TimeSpan.FromDays(30));
            return (TestTokens.Sign(claims, _key), sid, (string)claims["sub"]);
        }
    }

    public void Dispose()
    {
        _key.Dispose();
        _logs.Dispose();
    }

    private static Dictionary<string, object> Claims()
    {
        var claims = TestTokens.Claims();
        claims["contact_confirmed"] = true;
        return claims;
    }

    private Api Start() => new(new ApiFactory(database.Api, _logs) { Jwks = new TestJwks(_key) });
}

/// <summary>A founding request with a valid body, of a new organization.</summary>
internal static class Foundings
{
    public static Task<HttpResponseMessage> PostAsync(Api api, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/organizations", UriKind.Relative))
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["organizationId"] = Guid.CreateVersion7(),
                    ["organizationName"] = "Kouassi BTP",
                    ["workspaceName"] = "Siège",
                }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return api.SendAsync(request);
    }
}
