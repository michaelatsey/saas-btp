using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The code exchange on the identity host's real pipeline and its real <c>POST /connect/token</c> (#272,
/// ADR-ARCH-059 decision 4): what the access token holds, its lifetime and its one audience, the order in
/// which the exchange takes its rows, the one transaction of each request, and what the host logs of them.
/// </summary>
public sealed class CodeExchangeRequestTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string CodeType = "urn:openiddict:params:oauth:token-type:authorization_code";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>INV-ACCESS-11, level 1: the access token names the API as its only audience.</summary>
    [Fact]
    public async Task INV_ACCESS_11_BP002_AC_09_TheExchangeGivesTheSessionsTokensForTheApiOnly()
    {
        var clock = new SignInCodeRequestTests.SettableClock(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        await using var host = new SignInStandInHost(Identity, clock);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();

        var (status, body) = await ExchangeAsync(client, await AuthorizeAsync(client, account, contact));

        Assert.Equal(HttpStatusCode.OK, status);
        var answer = body!.Value;
        Assert.Equal("Bearer", answer.GetProperty("token_type").GetString());
        Assert.Equal(600, answer.GetProperty("expires_in").GetInt32());
        Assert.Equal(
            ["api", "identity", "offline_access", "sync"],
            answer.GetProperty("scope").GetString()!.Split(' ').Order(StringComparer.Ordinal));
        Assert.NotEmpty(answer.GetProperty("refresh_token").GetString()!);
        var keys = new JsonWebKeySet(await client.GetStringAsync(new Uri("/.well-known/jwks", UriKind.Relative), TestContext.Current.CancellationToken));
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(
            answer.GetProperty("access_token").GetString(),
            new TokenValidationParameters
            {
                IssuerSigningKeys = keys.GetSigningKeys(),
                ValidIssuer = "http://localhost/",
                ValidAudience = "saasbtp-api",
                ValidTypes = ["at+jwt"],
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                // The host's clock is the test's.
                ValidateLifetime = false,
            });
        Assert.True(validated.IsValid, validated.Exception?.Message);
        var token = (JsonWebToken)validated.SecurityToken;
        Assert.Equal(["saasbtp-api"], token.Audiences);
        Assert.Equal(account.ToString(), token.Subject);
        Assert.Equal(await SessionsAsync(account), [token.GetClaim("sid").Value]);
        Assert.True(token.TryGetPayloadValue<bool>("contact_confirmed", out var confirmed) && confirmed);
        Assert.Equal(TimeSpan.FromMinutes(10), token.ValidTo - token.IssuedAt);
        Assert.Equal(clock.Now.UtcDateTime, token.IssuedAt);
        Assert.Equal(["api", "identity", "offline_access", "sync"], token.GetClaim("scope").Value.Split(' ').Order(StringComparer.Ordinal));
        Assert.Equal(
            ["00:05:00"],
            await ReadAsync(
                "select (t.expiration_date - t.creation_date)::text from identity.tokens t where t.subject = @subject and t.type = @type",
                ("subject", account.ToString()), ("type", CodeType)));
    }

    /// <summary>The refresh is #273's: the host still answers it as it did, with no tokens.</summary>
    [Fact]
    public async Task ARefreshIsNotAnsweredYet()
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var (_, tokens) = await ExchangeAsync(client, await AuthorizeAsync(client, account, contact));
        var before = await TokensAsync(account);

        var (status, _) = await TokenAsync(client, Refresh(tokens!.Value));

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(before, await TokensAsync(account));
    }

    /// <summary>
    /// The authorization and OpenIddict's code are written, the answer too, and nothing is committed: no
    /// other connection reads either row, then both appear.
    /// </summary>
    [Fact]
    public async Task TheSessionAndItsCodeBecomeVisibleTogetherAtTheRequestsCommit()
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.CodeWritten = async () =>
        {
            written.SetResult();
            await release.Task;
        };

        var request = AuthorizeAsync(client, account, contact);
        await written.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.Empty(await SessionsAsync(account));
        Assert.Empty(await TokensAsync(account));
        Assert.False(request.IsCompleted);
        release.SetResult();

        Assert.NotNull((await request).Code);
        Assert.Single(await SessionsAsync(account));
        Assert.Equal([$"{CodeType}|valid"], await TokensAsync(account));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAuthorizationRequestThatFailsLeavesNeitherTheSessionNorItsCode(bool onceTheCodeIsWritten)
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var reached = 0;
        Func<Task> fail = () =>
        {
            reached++;
            throw new InvalidOperationException("The request fails.");
        };
        if (onceTheCodeIsWritten)
            host.CodeWritten = fail;
        else
            host.SessionCreated = fail;

        var failed = await AuthorizeAsync(client, account, contact);

        Assert.Equal((HttpStatusCode.InternalServerError, null, 1), (failed.Status, failed.Code, reached));
        Assert.Empty(await SessionsAsync(account));
        Assert.Empty(await TokensAsync(account));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 5 on the real token endpoint: the exchange has redeemed its code (f) in the
    /// very transaction that waits for the session's authorization (g), held by another connection. That
    /// connection leaves the session valid, and the exchange answers its tokens; or revokes it, as the
    /// scheduler's job does, and the module's own check refuses the exchange.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADR_ARCH_057_Decision5_TheExchangeRedeemsItsCodeThenWaitsForTheSession(bool revoked)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = $"exchange-{Guid.NewGuid():N}";
        var named = new NpgsqlConnectionStringBuilder(Identity) { ApplicationName = name }.ConnectionString;
        await using var host = new SignInStandInHost(named);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var authorization = await AuthorizeAsync(client, account, contact);
        var session = Guid.Parse(Assert.Single(await SessionsAsync(account)));
        await using var other = new NpgsqlConnection(Identity);
        await other.OpenAsync(cancellationToken);
        await using var transaction = await other.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(other, "select id from identity.authorizations where id = @id for update", session);

        var exchange = ExchangeAsync(client, authorization);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        List<string> waiting;
        while ((waiting = await ReadAsync(
                   """
                   select exists (select 1 from pg_locks l where l.pid = a.pid and l.granted
                     and l.relation = 'identity.tokens'::regclass and l.mode = 'RowExclusiveLock')::text
                   from pg_stat_activity a where a.application_name = @name and a.wait_event_type = 'Lock'
                   """,
                   ("name", name))).Count == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }

        // The one session that waits has already written to the tokens, in the transaction that waits.
        Assert.Equal(["true"], waiting);
        if (revoked)
            await ExecuteAsync(other, "update identity.authorizations set status = 'revoked' where id = @id", session);
        await transaction.CommitAsync(cancellationToken);

        var (status, body) = await exchange.WaitAsync(Patience, cancellationToken);
        var issued = (await TokensAsync(account)).Count(token => !token.StartsWith(CodeType, StringComparison.Ordinal));
        if (revoked)
        {
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("invalid_grant", body!.Value.GetProperty("error").GetString());
            Assert.Equal("The session of the authorization code is no longer active.", body.Value.GetProperty("error_description").GetString());
            Assert.Equal(0, issued);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(2, issued);
        }
    }

    /// <summary>
    /// contract.md §6 with diagnostic logging on, down to <c>Trace</c> for every category, by the rules an
    /// operator would set: the default, OpenIddict's own, and one naming the provider, the most specific
    /// there is. OpenIddict writes raw tokens at <c>Trace</c> only; the host keeps it at <c>Debug</c>.
    /// </summary>
    [Fact]
    public async Task ContractSection6_NoTokenCodeOrContactIsLoggedWithDiagnosticLoggingOn()
    {
        await using var host = new SignInStandInHost(Identity, configure: builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:OpenIddict", "Trace");
            builder.UseSetting("Logging:LogLevel:OpenIddict.Server", "Trace");
            builder.ConfigureLogging(logging => logging
                .AddFilter<CapturedEvents>("OpenIddict.Server", LogLevel.Trace)
                .AddFilter<CapturedEvents>("OpenIddict.Server.OpenIddictServerDispatcher", LogLevel.Trace));
        });
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();

        var authorization = await AuthorizeAsync(client, account, contact);
        var wrongVerifier = await ExchangeAsync(client, authorization with { Verifier = new string('a', 43) });
        var (status, body) = await ExchangeAsync(client, authorization);
        var replayed = await ExchangeAsync(client, authorization);
        await TokenAsync(client, Refresh(body!.Value));
        var ended = await AuthorizeAsync(client, account, contact);
        await ReadAsync("update identity.authorizations set status = 'revoked' where subject = @subject returning id::text", ("subject", account.ToString()));
        var refused = await ExchangeAsync(client, ended);
        host.CodeWritten = () => throw new InvalidOperationException("The request fails.");
        await AuthorizeAsync(client, account, contact);

        Assert.Equal(
            (HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (wrongVerifier.Status, status, replayed.Status, refused.Status));
        string[] secrets =
        [
            authorization.Code!, ended.Code!, contact, contact.ToUpperInvariant(),
            body.Value.GetProperty("access_token").GetString()!, body.Value.GetProperty("refresh_token").GetString()!,
        ];
        var events = host.Logs.Entries;
        Assert.Contains(events, entry => entry.Level == LogLevel.Trace);
        Assert.Contains(events, entry => entry.Level == LogLevel.Debug && entry.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal));
        Assert.DoesNotContain(events, entry => entry.Level == LogLevel.Trace && entry.Category.StartsWith("OpenIddict", StringComparison.Ordinal));
        foreach (var text in events.SelectMany(entry => entry.Texts))
            Assert.DoesNotContain(secrets, secret => text.Contains(secret, StringComparison.Ordinal));
    }

    private string Identity => database.Migrated.Database.IdentityConnectionString;

    private static Dictionary<string, string> Refresh(JsonElement tokens) => new()
    {
        ["grant_type"] = "refresh_token",
        ["client_id"] = ClientId,
        ["refresh_token"] = tokens.GetProperty("refresh_token").GetString()!,
    };

    private async Task<(Guid Account, string Contact)> SeedAsync()
    {
        var email = $"awa.{Guid.NewGuid():N}@example.ci";
        return (await IdentityAccounts.SeedAsync(Identity, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant())), email);
    }

    private Task<List<string>> SessionsAsync(Guid account) =>
        ReadAsync("select id::text from identity.authorizations where subject = @subject", ("subject", account.ToString()));

    private Task<List<string>> TokensAsync(Guid account) =>
        ReadAsync("select type || '|' || status from identity.tokens where subject = @subject order by 1", ("subject", account.ToString()));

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

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
