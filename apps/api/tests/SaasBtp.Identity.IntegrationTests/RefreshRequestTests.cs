using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Server.OpenIddictServerHandlers;
using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The refresh on the identity host's real pipeline and its real <c>POST /connect/token</c> (#273): the
/// audience each scope gives, the scopes kept, the 30 days of the session, what ends it, and what the host
/// logs (ADR-ARCH-044 decisions 3 and 4, ADR-ARCH-057 decision 2, ADR-ARCH-059 decisions 9 and 14). Each
/// session is obtained through the code exchange, on the test's clock.
/// </summary>
public sealed class RefreshRequestTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string SyncAudience = "https://sync.example.test";

    private const string AllScopes = "offline_access api identity sync";

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    private static readonly string[] GrantedScopes = ["api", "identity", "offline_access", "sync"];

    private readonly SignInCodeRequestTests.SettableClock _clock = new(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));

    private string Identity => database.Migrated.Database.IdentityConnectionString;

    [Theory]
    [InlineData(null, "saasbtp-api")]
    [InlineData("identity", "saasbtp-identity")]
    [InlineData("sync", SyncAudience)]
    [InlineData("api", "saasbtp-api")]
    [InlineData("identity api", "saasbtp-api")]
    [InlineData("identity sync", "saasbtp-api")]
    [InlineData(AllScopes, "saasbtp-api")]
    public async Task ADR_ARCH_057_Decision2_ADR_ARCH_059_Decision9_TheScopeSelectsTheOneAudience(string? scope, string audience)
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (account, tokens) = await SignInAsync(client);
        var session = AccessToken(tokens).GetClaim("sid").Value;
        _clock.Advance(TimeSpan.FromMinutes(20));

        var answer = await AcceptedAsync(client, tokens, scope);

        Assert.Equal("Bearer", answer.GetProperty("token_type").GetString());
        Assert.Equal(600, answer.GetProperty("expires_in").GetInt32());
        var token = AccessToken(answer);
        Assert.Equal([audience], token.Audiences);
        Assert.Equal("at+jwt", token.Typ);
        Assert.Equal(SecurityAlgorithms.EcdsaSha256, token.Alg);
        Assert.Equal((account.ToString(), session), (token.Subject, token.GetClaim("sid").Value));
        Assert.True(token.TryGetPayloadValue<bool>("contact_confirmed", out var confirmed) && confirmed);
        Assert.Equal((_clock.Now.UtcDateTime, TimeSpan.FromMinutes(10)), (token.IssuedAt, token.ValidTo - token.IssuedAt));
    }

    /// <summary>
    /// Each refresh takes the refresh token the one before returned, so an audience or a scope that one
    /// refresh left in the chain would show in the next.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision14_EveryRefreshTokenKeepsTheScopesOfTheExchange()
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (_, tokens) = await SignInAsync(client);

        (string? Scope, string Audience)[] chain =
        [
            ("identity", "saasbtp-identity"), ("sync", SyncAudience), (null, "saasbtp-api"), ("identity", "saasbtp-identity"),
            (null, "saasbtp-api"), ("sync", SyncAudience), ("sync", SyncAudience), (null, "saasbtp-api"),
        ];
        foreach (var (scope, audience) in chain)
        {
            tokens = await AcceptedAsync(client, tokens, scope);
            var token = AccessToken(tokens);
            Assert.Equal([audience], token.Audiences);
            // With no scope asked, the access token states the refresh token's own.
            Assert.Equal(
                scope is null ? GrantedScopes : [scope],
                token.GetClaim("scope").Value.Split(' ').Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("sync")]
    [InlineData("api identity")]
    public async Task AScopeNotGrantedIsRefusedAndTheRefreshTokenStaysUsable(string scope)
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (_, tokens) = await SignInAsync(client, "offline_access api");

        await RefusedAsync(client, tokens, "invalid_grant", scope);

        Assert.Equal(["saasbtp-api"], AccessToken(await AcceptedAsync(client, tokens)).Audiences);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task WithNoSyncAudienceConfiguredOnlyARefreshForItIsRefused(string? configured)
    {
        await using var host = Host(syncAudience: configured);
        using var client = await host.StartAsync();
        var (account, tokens) = await SignInAsync(client);
        var before = await TokensAsync(account);

        await RefusedAsync(client, tokens, "invalid_scope", "sync");

        Assert.Equal(before, await TokensAsync(account));
        tokens = await AcceptedAsync(client, tokens, "identity");
        Assert.Equal(["saasbtp-identity"], AccessToken(tokens).Audiences);
        tokens = await AcceptedAsync(client, tokens);
        Assert.Equal(["saasbtp-api"], AccessToken(tokens).Audiences);
        Assert.Equal(GrantedScopes, AccessToken(tokens).GetClaim("scope").Value.Split(' ').Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("ended session")]
    [InlineData("expired session")]
    [InlineData("deleted account")]
    public async Task BP002_AC_62_ARefreshIsRefusedOnceTheSessionIsOver(string cause)
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (account, tokens) = await SignInAsync(client);
        tokens = await AcceptedAsync(client, tokens);
        switch (cause)
        {
            case "ended session":
                await ReadAsync("update identity.authorizations set status = 'revoked' where subject = @subject returning id::text", ("subject", account.ToString()));
                break;
            case "expired session":
                _clock.Advance(SessionLifetime + TimeSpan.FromSeconds(1));
                break;
            case "deleted account":
                await ReadAsync("delete from identity.accounts where id = @id returning id::text", ("id", account));
                break;
        }

        var before = await TokensAsync(account);

        await RefusedAsync(client, tokens, "invalid_grant");

        // Nothing issued, and the refused token not redeemed.
        Assert.Equal(before, await TokensAsync(account));
    }

    /// <summary>
    /// ADR-ARCH-043 decision 1.5: each refresh states the claim as of its own issuance. The code exchange
    /// keeps the sign-in's, as before the refresh existed. It stays true there because an account never
    /// loses its last contact (BP002-R4): no operation of the product removes it between the sign-in and the
    /// exchange, as this test does in the database. The value is not what the decision gives an account
    /// without a contact.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADR_ARCH_043_Decision1_ContactConfirmedIsReadAtEachRefresh(bool removedBeforeTheExchange)
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var authorization = await AuthorizeAsync(client, account, contact);
        if (removedBeforeTheExchange)
            await RemoveContactsAsync();
        var (_, exchanged) = await ExchangeAsync(client, authorization);
        Assert.True(Confirmed(exchanged!.Value));
        if (!removedBeforeTheExchange)
            await RemoveContactsAsync();

        var withoutContact = await AcceptedAsync(client, exchanged.Value, "identity");
        Assert.False(Confirmed(withoutContact));

        await ReadAsync(
            """
            insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at)
            values (gen_random_uuid(), @account, 'email', @value, upper(@value), now()) returning id::text
            """,
            ("account", account), ("value", contact));
        Assert.True(Confirmed(await AcceptedAsync(client, withoutContact)));

        Task<List<string>> RemoveContactsAsync() =>
            ReadAsync("delete from identity.contacts where account_id = @account returning id::text", ("account", account));

        static bool Confirmed(JsonElement answer) =>
            AccessToken(answer).TryGetPayloadValue<bool>("contact_confirmed", out var confirmed)
                ? confirmed
                : throw new InvalidOperationException("The access token states no contact_confirmed.");
    }

    /// <summary>
    /// The deadline is the sign-in's, the creation of the session's authorization, and nothing that passes
    /// after it moves it: the clock advances between the authorization and its code, before the exchange,
    /// and, during the exchange, after the endpoint, on both sides of the moment OpenIddict gives the
    /// refresh token an expiry of its own. The sign-in falls within a second: a token states whole seconds,
    /// so its expiry is the deadline's, never later.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_044_Decision4_EveryRefreshTokenExpiresThirtyDaysAfterTheSignIn()
    {
        var signIn = new DateTimeOffset(2050, 7, 1, 8, 0, 0, TimeSpan.Zero).AddMilliseconds(730);
        _clock.Now = signIn;
        await using var host = Host(configure: builder => builder.ConfigureTestServices(services => services.AddOpenIddict().AddServer(options =>
        {
            foreach (var order in new[] { PrepareRefreshTokenPrincipal.Descriptor.Order - 1, PrepareRefreshTokenPrincipal.Descriptor.Order + 1 })
            {
                options.AddEventHandler<ProcessSignInContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        if (context.Request!.IsAuthorizationCodeGrantType())
                            _clock.Advance(TimeSpan.FromSeconds(90));
                        return ValueTask.CompletedTask;
                    })
                    .SetOrder(order));
            }
        })));
        using var client = await host.StartAsync();
        host.SessionCreated = () =>
        {
            _clock.Advance(TimeSpan.FromSeconds(40));
            return Task.CompletedTask;
        };
        var (account, contact) = await SeedAsync();
        var authorization = await AuthorizeAsync(client, account, contact);
        _clock.Advance(TimeSpan.FromMinutes(4));

        var (status, exchanged) = await ExchangeAsync(client, authorization);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(signIn + TimeSpan.FromSeconds(40 + 240 + 180), _clock.Now);
        var tokens = exchanged!.Value;
        foreach (var days in new[] { 1, 13, 15 })
        {
            _clock.Advance(TimeSpan.FromDays(days));
            tokens = await AcceptedAsync(client, tokens);
        }

        var deadline = signIn.AddMilliseconds(-730) + SessionLifetime;
        Assert.Equal(
            [signIn.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)],
            await ReadAsync(
                "select (extract(epoch from creation_date) * 1000)::bigint::text from identity.authorizations where subject = @subject",
                ("subject", account.ToString())));
        var expiries = await ReadAsync(
            "select (extract(epoch from expiration_date) * 1000)::bigint::text from identity.tokens where subject = @subject and type like '%refresh_token'",
            ("subject", account.ToString()));
        Assert.Equal(Enumerable.Repeat(deadline.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), 4), expiries);

        _clock.Now = deadline;
        tokens = await AcceptedAsync(client, tokens);
        _clock.Now = deadline + TimeSpan.FromMilliseconds(1);
        await RefusedAsync(client, tokens, "invalid_grant");
    }

    /// <summary>
    /// No access token outlives its session, whatever its audience: one issued with less of the 30 days left
    /// than its own lifetime expires with the session, and <c>expires_in</c> says so; one issued just before
    /// that keeps its whole lifetime. The sign-in falls within a second: the token's whole seconds are the
    /// deadline's, never later.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("identity")]
    [InlineData("sync")]
    public async Task ADR_ARCH_089_AnAccessTokenNeverOutlivesItsSession(string? scope)
    {
        var signIn = new DateTimeOffset(2051, 7, 1, 8, 0, 0, TimeSpan.Zero);
        _clock.Now = signIn.AddMilliseconds(730);
        await using var host = Host();
        using var client = await host.StartAsync();
        var (_, tokens) = await SignInAsync(client);
        var deadline = signIn + SessionLifetime;

        _clock.Now = deadline - TimeSpan.FromMinutes(10);
        tokens = await AcceptedAsync(client, tokens, scope);
        Assert.Equal((deadline.UtcDateTime, 600), (AccessToken(tokens).ValidTo, tokens.GetProperty("expires_in").GetInt32()));

        _clock.Now = deadline - TimeSpan.FromMinutes(4);
        tokens = await AcceptedAsync(client, tokens, scope);
        Assert.Equal((deadline.UtcDateTime, 240), (AccessToken(tokens).ValidTo, tokens.GetProperty("expires_in").GetInt32()));

        _clock.Now = deadline - TimeSpan.FromSeconds(1);
        tokens = await AcceptedAsync(client, tokens, scope);
        Assert.Equal((deadline.UtcDateTime, 1), (AccessToken(tokens).ValidTo, tokens.GetProperty("expires_in").GetInt32()));
    }

    /// <summary>
    /// The session's end only shortens: an access token given a lifetime of its own, as ADR-ARCH-083 section 4
    /// decides for the sync audience, keeps it while it ends before the session does.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_089_AShorterLifetimeIsNotLengthenedToTheSessionsEnd()
    {
        var signIn = new DateTimeOffset(2052, 7, 1, 8, 0, 0, TimeSpan.Zero);
        _clock.Now = signIn;
        await using var host = Host(configure: builder => builder.ConfigureTestServices(services => services.AddOpenIddict().AddServer(options =>
            options.AddEventHandler<ProcessSignInContext>(handler => handler
                .UseInlineHandler(context =>
                {
                    context.Principal!.SetAccessTokenLifetime(TimeSpan.FromMinutes(3));
                    return ValueTask.CompletedTask;
                })
                .SetOrder(PrepareAccessTokenPrincipal.Descriptor.Order - 1)))));
        using var client = await host.StartAsync();
        var (_, tokens) = await SignInAsync(client);
        var deadline = signIn + SessionLifetime;

        _clock.Now = deadline - TimeSpan.FromMinutes(5);
        tokens = await AcceptedAsync(client, tokens);
        Assert.Equal((_clock.Now + TimeSpan.FromMinutes(3)).UtcDateTime, AccessToken(tokens).ValidTo);

        _clock.Now = deadline - TimeSpan.FromMinutes(2);
        Assert.Equal(deadline.UtcDateTime, AccessToken(await AcceptedAsync(client, tokens)).ValidTo);
    }

    /// <summary>
    /// ADR-ARCH-044 decision 3: within 30 seconds of its redemption, a refresh token is answered again, for a
    /// client whose answer was lost; from then on it ends its session, the newest refresh token included.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_044_Decision3_ARefreshTokenReusedBeyondTheLeewayEndsItsSession()
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (account, first) = await SignInAsync(client);
        var session = Guid.Parse(AccessToken(first).GetClaim("sid").Value);
        var newest = await AcceptedAsync(client, first);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await AcceptedAsync(client, first);
        Assert.True(await SessionIsActiveAsync(account, session));
        _clock.Advance(TimeSpan.FromSeconds(1));

        await RefusedAsync(client, first, "invalid_grant");

        Assert.False(await SessionIsActiveAsync(account, session));
        Assert.Equal(["revoked"], await ReadAsync("select status from identity.authorizations where id = @id", ("id", session)));
        Assert.All(await TokensAsync(account), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
        await RefusedAsync(client, newest, "invalid_grant");
        Assert.All(await TokensAsync(account), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
    }

    /// <summary>
    /// ADR-ARCH-061 decision 8: the statement that revokes the tokens fails in PostgreSQL, here on a row
    /// another transaction holds past <c>lock_timeout</c>, and OpenIddict catches that failure. The request
    /// is answered 500, sends nothing more on the aborted transaction and commits nothing; a unit of work of
    /// its own ends the session. The refresh token stays redeemed, and presented again it is refused.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision8_AReuseWhoseRevocationFailsAnswers500AndStillEndsTheSession()
    {
        var impatient = new NpgsqlConnectionStringBuilder(Identity) { Options = "-c lock_timeout=500" }.ConnectionString;
        await using var host = Host(connectionString: impatient);
        using var client = await host.StartAsync();
        var (account, first) = await SignInAsync(client);
        var session = Guid.Parse(AccessToken(first).GetClaim("sid").Value);
        await AcceptedAsync(client, first);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var before = await TokensAsync(account);
        Assert.Single(before, "urn:ietf:params:oauth:token-type:refresh_token|redeemed");

        await using (var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using (var hold = new NpgsqlCommand(
                "select id from identity.tokens where subject = @subject order by id for update", connection, transaction))
            {
                hold.Parameters.AddWithValue("subject", account.ToString());
                await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            var (status, body) = await RefreshAsync(client, first, scope: null);
            Assert.Equal((HttpStatusCode.InternalServerError, false), (status, body.HasValue));
        }

        // The tokens' statement failed on the lock (55P03), and none followed it in that transaction (25P02).
        var failures = host.Logs.Entries.SelectMany(entry => entry.Texts).ToList();
        Assert.Contains(failures, text => text.Contains("55P03", StringComparison.Ordinal));
        Assert.DoesNotContain(failures, text => text.Contains("25P02", StringComparison.Ordinal));
        Assert.Equal(before, await TokensAsync(account));
        Assert.False(await SessionIsActiveAsync(account, session));

        await RefusedAsync(client, first, "invalid_grant");

        Assert.False(await SessionIsActiveAsync(account, session));
        Assert.All(await TokensAsync(account), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
    }

    /// <summary>Only the session of the reused token ends: the account's other session goes on.</summary>
    [Fact]
    public async Task AReuseLeavesTheAccountsOtherSessionActive()
    {
        await using var host = Host();
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var reused = (await ExchangeAsync(client, await AuthorizeAsync(client, account, contact))).Body!.Value;
        var other = (await ExchangeAsync(client, await AuthorizeAsync(client, account, contact))).Body!.Value;
        await AcceptedAsync(client, reused);
        _clock.Advance(TimeSpan.FromSeconds(30));

        await RefusedAsync(client, reused, "invalid_grant");

        await AcceptedAsync(client, other);
        Assert.True(await SessionIsActiveAsync(account, Guid.Parse(AccessToken(other).GetClaim("sid").Value)));
    }

    /// <summary>contract.md §6, with every category at <c>Trace</c>: no token of any refresh, accepted or refused.</summary>
    [Fact]
    public async Task ContractSection6_NoTokenOfARefreshIsLoggedWithDiagnosticLoggingOn()
    {
        await using var host = Host(configure: builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:OpenIddict.Server", "Trace");
            builder.ConfigureLogging(logging => logging.AddFilter<CapturedEvents>("OpenIddict.Server.OpenIddictServerDispatcher", LogLevel.Trace));
        });
        using var client = await host.StartAsync();
        var (_, first) = await SignInAsync(client);
        var (account, gone) = await SignInAsync(client);

        var answers = new List<JsonElement> { first, gone };
        foreach (var scope in new[] { null, "identity", "sync" })
            answers.Add(await AcceptedAsync(client, answers[^1].Equals(gone) ? first : answers[^1], scope));
        await RefusedAsync(client, answers[^1], "invalid_scope", "unknown");
        await ReadAsync("delete from identity.accounts where id = @id returning id::text", ("id", account));
        await RefusedAsync(client, gone, "invalid_grant");
        _clock.Advance(TimeSpan.FromSeconds(30));
        await RefusedAsync(client, first, "invalid_grant");
        await RefusedAsync(client, answers[^1], "invalid_grant");
        _clock.Advance(SessionLifetime);
        await RefusedAsync(client, answers[^1], "invalid_grant");

        var secrets = answers
            .SelectMany(answer => new[] { answer.GetProperty("access_token").GetString()!, answer.GetProperty("refresh_token").GetString()! })
            .ToList();
        Assert.Equal(10, secrets.Distinct(StringComparer.Ordinal).Count());
        var events = host.Logs.Entries;
        Assert.Contains(events, entry => entry.Level == LogLevel.Trace);
        Assert.Contains(events, entry => entry.Level == LogLevel.Debug && entry.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal));
        foreach (var text in events.SelectMany(entry => entry.Texts))
            Assert.DoesNotContain(secrets, secret => text.Contains(secret, StringComparison.Ordinal));
    }

    private SignInStandInHost Host(
        string? syncAudience = SyncAudience, Action<IWebHostBuilder>? configure = null, string? connectionString = null) =>
        new(connectionString ?? Identity, _clock, builder =>
        {
            if (syncAudience is not null)
                builder.UseSetting("Identity:SyncAudience", syncAudience);
            configure?.Invoke(builder);
        });

    private async Task<(Guid Account, JsonElement Tokens)> SignInAsync(HttpClient client, string scope = AllScopes)
    {
        var (account, contact) = await SeedAsync();
        var (status, body) = await ExchangeAsync(client, await AuthorizeAsync(client, account, contact, scope));
        Assert.Equal(HttpStatusCode.OK, status);
        return (account, body!.Value);
    }

    private static Task<(HttpStatusCode Status, JsonElement? Body)> RefreshAsync(HttpClient client, JsonElement tokens, string? scope)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!,
        };
        if (scope is not null)
            form["scope"] = scope;
        return TokenAsync(client, form);
    }

    private static async Task<JsonElement> AcceptedAsync(HttpClient client, JsonElement tokens, string? scope = null)
    {
        var (status, body) = await RefreshAsync(client, tokens, scope);
        Assert.Equal(HttpStatusCode.OK, status);
        return body!.Value;
    }

    private static async Task RefusedAsync(HttpClient client, JsonElement tokens, string error, string? scope = null)
    {
        var (status, body) = await RefreshAsync(client, tokens, scope);
        Assert.Equal((HttpStatusCode.BadRequest, error), (status, body?.GetProperty("error").GetString()));
        Assert.False(body!.Value.TryGetProperty("access_token", out _));
        Assert.False(body.Value.TryGetProperty("refresh_token", out _));
    }

    private static JsonWebToken AccessToken(JsonElement answer) => new(answer.GetProperty("access_token").GetString());

    private async Task<(Guid Account, string Contact)> SeedAsync()
    {
        var email = $"awa.{Guid.NewGuid():N}@example.ci";
        return (await IdentityAccounts.SeedAsync(Identity, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant())), email);
    }

    private Task<List<string>> TokensAsync(Guid account) =>
        ReadAsync("select type || '|' || status from identity.tokens where subject = @subject order by 1", ("subject", account.ToString()));

    /// <summary><c>identity.session_is_active</c> as the API reads it: as <c>saasbtp_api</c>, the subject set first.</summary>
    private async Task<bool> SessionIsActiveAsync(Guid account, Guid session)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Migrated.Database.ApiConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var subject = new NpgsqlCommand("select set_config('app.user_id', @subject, true)", connection, transaction))
        {
            subject.Parameters.AddWithValue("subject", account.ToString());
            await subject.ExecuteScalarAsync(cancellationToken);
        }

        await using var command = new NpgsqlCommand("select identity.session_is_active(@session)", connection, transaction);
        command.Parameters.AddWithValue("session", session);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task<List<string>> ReadAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            rows.Add(reader.GetString(0));
        return rows;
    }
}
