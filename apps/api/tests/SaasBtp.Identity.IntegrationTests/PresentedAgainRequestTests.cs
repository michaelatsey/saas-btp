using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Server.OpenIddictServerHandlers;
using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// A redeemed refresh token or authorization code presented again ends its session, whatever happens to the
/// revocation (ADR-ARCH-061 decisions 7, 8 and 10 B, #357), on the identity host's real pipeline and its real
/// <c>POST /connect/token</c>.
/// </summary>
/// <remarks>
/// A failure is PostgreSQL's own: a trigger on the rows of the test's account raises an error
/// (<see cref="FailAsync"/>). It counts its calls in a sequence, which a rollback does not undo, so that
/// exactly the first ones fail. A deferred constraint trigger raises at the <c>COMMIT</c>.
/// </remarks>
public sealed class PresentedAgainRequestTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string InjectedFailure = "Injected by the test.";

    private const string EndingCategory = "SaasBtp.Identity.Adapters.SignIn.SessionEndingAfterFailure";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly SignInCodeRequestTests.SettableClock _clock = new(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));

    private string Identity => database.Migrated.Database.IdentityConnectionString;

    /// <summary>How a redeemed token or code is presented again (ADR-ARCH-061 decision 7).</summary>
    public enum Presented
    {
        /// <summary>A refresh token, beyond the leeway.</summary>
        ReusedRefreshToken,

        /// <summary>A code, once its exchange is committed.</summary>
        ReplayedCode,

        /// <summary>A code, by a second exchange that read it before the first redeemed it.</summary>
        RacingExchange,
    }

    /// <summary>What fails in the request's unit of work.</summary>
    public enum Failing
    {
        /// <summary>The statement that revokes the tokens, whose failure OpenIddict catches (event 6229).</summary>
        Tokens,

        /// <summary>The statement that revokes the authorization.</summary>
        Authorization,

        /// <summary>The <c>COMMIT</c>.</summary>
        Commit,
    }

    /// <summary>Where the client disconnects.</summary>
    public enum Disconnecting
    {
        /// <summary>Once the request is recorded as a reuse or a replay, before the authorization is revoked.</summary>
        BeforeTheAuthorization,

        /// <summary>Once the authorization is revoked, before the <c>COMMIT</c>.</summary>
        BeforeTheCommit,
    }

    [Theory]
    [InlineData(Presented.ReusedRefreshToken)]
    [InlineData(Presented.ReplayedCode)]
    public async Task ADR_ARCH_061_Decision10_TheTokensAndTheSessionAreRevokedInOneCommit(Presented presented)
    {
        await using var bench = await StartAsync();
        var session = await bench.SessionAsync(presented);

        var (status, body) = await bench.PresentAsync(session);

        AssertRefused(status, body);
        Assert.Equal("revoked", await AuthorizationAsync(session));
        Assert.All(await TokensAsync(session), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
        Assert.Single(await ReadAsync(
            """
            select distinct writer from (
                select xmin::text as writer from identity.tokens where subject = @subject
                union all select xmin::text from identity.authorizations where subject = @subject) written
            """,
            ("subject", session.Account.ToString())));
        Assert.False(await IsActiveAsync(session));
        Assert.DoesNotContain(bench.Host.Logs.Entries, entry => entry.Category == EndingCategory);
    }

    /// <summary>Both exchanges pass OpenIddict's validation before either redeems the code.</summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision7_TwoExchangesOfOneCodeAtOnceEndItsSession()
    {
        await using var bench = await StartAsync();
        var session = await bench.SessionAsync(Presented.RacingExchange);

        var answers = await bench.RaceAsync(session);

        var accepted = Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK);
        Assert.NotEmpty(accepted.Body!.Value.GetProperty("access_token").GetString()!);
        var (status, body) = Assert.Single(answers, answer => answer.Status != HttpStatusCode.OK);
        AssertRefused(status, body);
        Assert.Equal("revoked", await AuthorizationAsync(session));
        Assert.False(await IsActiveAsync(session));
    }

    /// <summary>A code whose redemption fails without a conflict (event 6170) was not used: the client exchanges it again.</summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision7_AnExchangeWhoseRedemptionFailsEndsNoSession()
    {
        await using var bench = await StartAsync();
        var session = await bench.SessionAsync(Presented.RacingExchange);
        var before = await TokensAsync(session);
        await FailAsync(session, "tokens", "redeemed", times: 1);

        var (status, body) = await ExchangeAsync(bench.Client, session.Authorization);

        Assert.Equal((HttpStatusCode.InternalServerError, false), (status, body.HasValue));
        Assert.Contains(bench.Host.Logs.Entries, entry => entry.Level == LogLevel.Error && Mentions(entry, InjectedFailure));
        Assert.Equal(before, await TokensAsync(session));
        Assert.Equal("valid", await AuthorizationAsync(session));

        var (again, tokens) = await ExchangeAsync(bench.Client, session.Authorization);
        Assert.Equal((HttpStatusCode.OK, true), (again, tokens.HasValue));
        Assert.True(await IsActiveAsync(session));
        Assert.DoesNotContain(bench.Host.Logs.Entries, entry => entry.Category == EndingCategory);
    }

    /// <summary>
    /// The request commits nothing, and a unit of work of its own ends the session. Presented once more, the
    /// token or the code is still redeemed: its tokens are revoked, and the authorization, already revoked, is
    /// not written again.
    /// </summary>
    [Theory]
    [InlineData(Presented.ReusedRefreshToken, Failing.Tokens)]
    [InlineData(Presented.ReusedRefreshToken, Failing.Authorization)]
    [InlineData(Presented.ReusedRefreshToken, Failing.Commit)]
    [InlineData(Presented.ReplayedCode, Failing.Tokens)]
    [InlineData(Presented.ReplayedCode, Failing.Authorization)]
    [InlineData(Presented.ReplayedCode, Failing.Commit)]
    [InlineData(Presented.RacingExchange, Failing.Authorization)]
    [InlineData(Presented.RacingExchange, Failing.Commit)]
    public async Task ADR_ARCH_061_Decision8_AFailureInTheRequestIsAnswered500AndTheSessionStillEnds(Presented presented, Failing failing)
    {
        await using var bench = await StartAsync();
        var session = await bench.SessionAsync(presented);
        var before = await TokensAsync(session);
        await (failing switch
        {
            Failing.Tokens => FailAsync(session, "tokens", "revoked", times: 1),
            Failing.Authorization => FailAsync(session, "authorizations", "revoked", times: 1),
            _ => FailAsync(session, "authorizations", "revoked", times: 1, atCommit: true),
        });

        var (status, body) = await bench.PresentAsync(session);

        Assert.Equal((HttpStatusCode.InternalServerError, false), (status, body.HasValue));
        Assert.Equal("revoked", await AuthorizationAsync(session));
        Assert.False(await IsActiveAsync(session));
        var ending = Assert.Single(bench.Host.Logs.Entries, entry => entry.Category == EndingCategory);
        Assert.Equal(LogLevel.Error, ending.Level);
        Assert.Contains(session.Id.ToString(), ending.Message, StringComparison.Ordinal);
        Assert.True(Mentions(ending, InjectedFailure));
        if (failing is Failing.Tokens)
            Assert.Contains(bench.Host.Logs.Entries, entry => entry.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal) && entry.Level == LogLevel.Warning && Mentions(entry, InjectedFailure));
        if (presented is Presented.RacingExchange)
            return;

        Assert.Equal(before, await TokensAsync(session));
        var written = await WriterAsync(session);
        (status, body) = await bench.PresentAsync(session);
        AssertRefused(status, body);
        Assert.All(await TokensAsync(session), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
        Assert.Equal(written, await WriterAsync(session));
    }

    [Theory]
    [InlineData(Presented.ReusedRefreshToken)]
    [InlineData(Presented.ReplayedCode)]
    public async Task ADR_ARCH_061_Decision8_AfterADoubleFailureTheNextPresentationEndsTheSession(Presented presented)
    {
        await using var bench = await StartAsync();
        var session = await DoubleFailureAsync(bench, presented);

        _clock.Advance(TimeSpan.FromMinutes(4));
        var (status, body) = await bench.PresentAsync(session);

        AssertRefused(status, body);
        Assert.Equal("revoked", await AuthorizationAsync(session));
        Assert.False(await IsActiveAsync(session));
    }

    /// <summary>The bounded exception of ADR-ARCH-061 decision 7: an expired code is refused before its entry is read.</summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision7_AfterADoubleFailureACodePresentedOnceExpiredEndsNoSession()
    {
        await using var bench = await StartAsync();
        var session = await DoubleFailureAsync(bench, Presented.ReplayedCode);
        var before = await TokensAsync(session);

        _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromMilliseconds(1));
        var (status, body) = await bench.PresentAsync(session);

        AssertRefused(status, body);
        Assert.Equal(before, await TokensAsync(session));
        Assert.True(await IsActiveAsync(session));
    }

    /// <summary>
    /// The request's own token is cancelled, so its unit of work cannot commit: the tokens it revoked are as
    /// before, and the session is ended by the unit of work of its own, which the cancellation does not reach.
    /// </summary>
    [Theory]
    [InlineData(Presented.ReusedRefreshToken, Disconnecting.BeforeTheAuthorization)]
    [InlineData(Presented.ReusedRefreshToken, Disconnecting.BeforeTheCommit)]
    [InlineData(Presented.ReplayedCode, Disconnecting.BeforeTheAuthorization)]
    [InlineData(Presented.ReplayedCode, Disconnecting.BeforeTheCommit)]
    [InlineData(Presented.RacingExchange, Disconnecting.BeforeTheCommit)]
    public async Task ADR_ARCH_061_Decision8_AClientThatDisconnectsStillEndsTheSession(Presented presented, Disconnecting disconnecting)
    {
        await using var bench = await StartAsync();
        var session = await bench.SessionAsync(presented);
        var before = await TokensAsync(session);
        bench.Disconnects = disconnecting;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bench.PresentAsync(session));

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(Patience);
        while (!bench.Host.Logs.Entries.Any(entry => entry.Category == EndingCategory))
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        var ending = Assert.Single(bench.Host.Logs.Entries, entry => entry.Category == EndingCategory);
        Assert.True(Mentions(ending, nameof(OperationCanceledException)) || Mentions(ending, nameof(TaskCanceledException)), ending.Exception);
        if (presented is not Presented.RacingExchange)
            Assert.Equal(before, await TokensAsync(session));
        Assert.Equal("revoked", await AuthorizationAsync(session));
        Assert.False(await IsActiveAsync(session));
    }

    /// <summary>The request's unit of work and the one of its own both fail: nothing is written, and both failures are logged.</summary>
    private async Task<Session> DoubleFailureAsync(Bench bench, Presented presented)
    {
        var session = await bench.SessionAsync(presented);
        var before = await TokensAsync(session);
        await FailAsync(session, "authorizations", "revoked", times: 2);

        var (status, body) = await bench.PresentAsync(session);

        Assert.Equal((HttpStatusCode.InternalServerError, false), (status, body.HasValue));
        var ending = Assert.Single(bench.Host.Logs.Entries, entry => entry.Category == EndingCategory);
        Assert.Equal(LogLevel.Error, ending.Level);
        Assert.Contains(session.Id.ToString(), ending.Message, StringComparison.Ordinal);
        Assert.True(Mentions(ending, $"{InjectedFailure} Call 1."), ending.Exception);
        Assert.True(Mentions(ending, $"{InjectedFailure} Call 2."), ending.Exception);
        Assert.Equal(before, await TokensAsync(session));
        Assert.Contains(before, token => token.EndsWith(
            presented is Presented.ReplayedCode ? "authorization_code|redeemed" : "refresh_token|redeemed", StringComparison.Ordinal));
        Assert.True(await IsActiveAsync(session));
        return session;
    }

    private static bool Mentions(CapturedEvent entry, string text) =>
        entry.Texts.Any(candidate => candidate.Contains(text, StringComparison.Ordinal));

    private static void AssertRefused(HttpStatusCode status, JsonElement? body)
    {
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (status, body?.GetProperty("error").GetString()));
        Assert.False(body!.Value.TryGetProperty("access_token", out _));
    }

    /// <summary>
    /// Makes the first <paramref name="times"/> updates that give a row of the session's account
    /// <paramref name="status"/> fail, or the <c>COMMIT</c> that follows them.
    /// </summary>
    private async Task FailAsync(Session session, string table, string status, int times, bool atCommit = false)
    {
        var name = $"fault_{Guid.NewGuid():N}";
        var (kind, moment) = atCommit ? ("constraint trigger", "after") : ("trigger", "before");
        var deferred = atCommit ? "deferrable initially deferred" : "";
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"""
            create sequence public.{name};
            create function public.{name}() returns trigger language plpgsql security definer as $fault$
            declare
                call bigint := nextval('public.{name}');
            begin
                if call <= {times} then
                    raise exception '{InjectedFailure} Call %.', call;
                end if;
                return new;
            end $fault$;
            create {kind} {name} {moment} update on identity.{table} {deferred}
                for each row when (new.subject = '{session.Account}' and new.status = '{status}')
                execute function public.{name}();
            """,
            connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> AuthorizationAsync(Session session) =>
        Assert.Single(await ReadAsync("select status from identity.authorizations where id = @id", ("id", session.Id)));

    /// <summary>The transaction that last wrote the session's authorization.</summary>
    private async Task<string> WriterAsync(Session session) =>
        Assert.Single(await ReadAsync("select xmin::text from identity.authorizations where id = @id", ("id", session.Id)));

    private Task<List<string>> TokensAsync(Session session) =>
        ReadAsync("select type || '|' || status from identity.tokens where subject = @subject order by 1", ("subject", session.Account.ToString()));

    /// <summary><c>identity.session_is_active</c> as the API reads it: as <c>saasbtp_api</c>, the subject set first.</summary>
    private async Task<bool> IsActiveAsync(Session session)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Migrated.Database.ApiConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var subject = new NpgsqlCommand("select set_config('app.user_id', @subject, true)", connection, transaction))
        {
            subject.Parameters.AddWithValue("subject", session.Account.ToString());
            await subject.ExecuteScalarAsync(cancellationToken);
        }

        await using var command = new NpgsqlCommand("select identity.session_is_active(@session)", connection, transaction);
        command.Parameters.AddWithValue("session", session.Id);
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

    private async Task<Bench> StartAsync()
    {
        var bench = new Bench(this);
        await bench.StartAsync();
        return bench;
    }

    /// <summary>An account's one session, its authorization request, and its first refresh token once it is reused.</summary>
    private sealed record Session(Guid Account, Guid Id, Presented Presented, StandInAuthorization Authorization, JsonElement? Tokens);

    /// <summary>The host, with a place to hold two exchanges and one to disconnect the client.</summary>
    private sealed class Bench : IAsyncDisposable
    {
        private readonly PresentedAgainRequestTests _tests;

        private readonly CancellationTokenSource _client = new();

        private Rendezvous? _redemptions;

        public Bench(PresentedAgainRequestTests tests)
        {
            _tests = tests;
            Host = new SignInStandInHost(tests.Identity, tests._clock, builder => builder.ConfigureTestServices(services =>
                services.AddOpenIddict().AddServer(options =>
                {
                    // Just before the module's first handler of the redemption: both exchanges have read the code.
                    options.AddEventHandler<ProcessSignInContext>(handler => handler
                        .UseInlineHandler(async context =>
                        {
                            if (context.EndpointType is OpenIddictServerEndpointType.Token && _redemptions is { } redemptions)
                                await redemptions.ArriveAsync();
                        })
                        .SetOrder(RedeemTokenEntry.Descriptor.Order - 750));
                    // The module's handler is ordered at int.MinValue + 50,000.
                    foreach (var (order, moment) in new[]
                             {
                                 (int.MinValue + 10_000, Disconnecting.BeforeTheAuthorization),
                                 (int.MinValue + 60_000, Disconnecting.BeforeTheCommit),
                             })
                    {
                        options.AddEventHandler<ProcessErrorContext>(handler => handler
                            .UseInlineHandler(context => DisconnectAsync(context, moment))
                            .SetOrder(order));
                    }
                })));
        }

        public SignInStandInHost Host { get; }

        public HttpClient Client { get; private set; } = null!;

        /// <summary>Where the client of the next refused token request disconnects.</summary>
        public Disconnecting? Disconnects { get; set; }

        public async Task StartAsync() => Client = await Host.StartAsync();

        /// <summary>A session ready for its token or its code to be presented again, its code not exchanged for a race.</summary>
        public async Task<Session> SessionAsync(Presented presented)
        {
            var email = $"awa.{Guid.NewGuid():N}@example.ci";
            var account = await IdentityAccounts.SeedAsync(
                _tests.Identity, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()));
            var authorization = await AuthorizeAsync(Client, account, email);
            var id = Guid.Parse(Assert.Single(await _tests.ReadAsync(
                "select id::text from identity.authorizations where subject = @subject", ("subject", account.ToString()))));
            if (presented is Presented.RacingExchange)
                return new Session(account, id, presented, authorization, null);

            var (status, tokens) = await ExchangeAsync(Client, authorization);
            Assert.Equal(HttpStatusCode.OK, status);
            var session = new Session(account, id, presented, authorization, tokens);
            if (presented is Presented.ReusedRefreshToken)
            {
                Assert.Equal(HttpStatusCode.OK, (await PresentAsync(session)).Status);
                _tests._clock.Advance(TimeSpan.FromSeconds(30));
            }

            return session;
        }

        /// <summary>Presents the session's token or code, and returns the answer; for a race, the second exchange's.</summary>
        public async Task<(HttpStatusCode Status, JsonElement? Body)> PresentAsync(Session session)
        {
            if (session.Presented is Presented.RacingExchange)
                return Assert.Single(await RaceAsync(session), answer => answer.Status != HttpStatusCode.OK);

            return await SendAsync(session.Presented is Presented.ReplayedCode
                ? CodeForm(session)
                : new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = ClientId,
                    ["refresh_token"] = session.Tokens!.Value.GetProperty("refresh_token").GetString()!,
                });
        }

        /// <summary>Two exchanges of the session's code, neither redeeming it before both have read it.</summary>
        public async Task<(HttpStatusCode Status, JsonElement? Body)[]> RaceAsync(Session session)
        {
            _redemptions = new Rendezvous(2);
            return await Task.WhenAll(SendAsync(CodeForm(session)), SendAsync(CodeForm(session)))
                .WaitAsync(Patience, TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
            _client.Dispose();
        }

        private static Dictionary<string, string> CodeForm(Session session) => new()
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = HostSettings.FieldRedirectUri,
            ["code"] = session.Authorization.Code!,
            ["code_verifier"] = session.Authorization.Verifier,
        };

        /// <summary><see cref="TokenAsync"/>, abandoned when the client disconnects.</summary>
        private async Task<(HttpStatusCode Status, JsonElement? Body)> SendAsync(Dictionary<string, string> form)
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await Client.PostAsync(new Uri(OpenIddictServer.TokenPath, UriKind.Relative), content, _client.Token);
            if (response.Content.Headers.ContentType?.MediaType != "application/json")
                return (response.StatusCode, null);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            return (response.StatusCode, document.RootElement.Clone());
        }

        /// <summary>Disconnects the client, and goes on once the host knows it.</summary>
        private async ValueTask DisconnectAsync(ProcessErrorContext context, Disconnecting moment)
        {
            if (Disconnects != moment)
                return;

            var aborted = context.Transaction.GetHttpRequest()!.HttpContext.RequestAborted;
            var known = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = aborted.Register(known.SetResult);
            await _client.CancelAsync();
            await known.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Holds each arrival until all have arrived.</summary>
    private sealed class Rendezvous(int expected)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _arrived;

        public Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) == expected)
                _all.SetResult();
            return _all.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        }
    }
}
