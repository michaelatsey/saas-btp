using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// What the tests of the person endpoints share (#274): the identity host on its real pipeline, at the test's
/// clock, sessions obtained through the code exchange, tokens signed claim by claim with the host's own key,
/// and what PostgreSQL holds.
/// </summary>
internal sealed class PersonRequests : IAsyncDisposable
{
    public const string AllScopes = "offline_access api identity sync";

    public const string SyncAudience = "https://sync.example.test";

    /// <summary>The issuer the host states: the identity host's origin of <see cref="HostSettings.Delivery"/>.</summary>
    public const string Issuer = "https://id.saasbtp.ci/";

    public const string Means = "/api/v1/me/means";

    public const string CurrentSession = "/api/v1/me/sessions/current";

    public const string OtherSessions = "/api/v1/me/sessions/others";

    public const string ContactCodes = "/api/v1/me/codes";

    public const string Contacts = "/api/v1/me/contacts";

    public const string ContactRemovals = "/api/v1/me/contacts/removals";

    public const string ContactChanges = "/api/v1/me/contacts/changes";

    public const string Factor = "/api/v1/me/factor";

    public const string FactorProofs = "/api/v1/me/factor/proofs";

    public const string Recoveries = "/api/v1/me/recoveries";

    public const string PendingRecovery = "/api/v1/me/recoveries/pending";

    /// <summary>The stop of a recovery at sign-in: anonymous.</summary>
    public const string SignInStops = "/api/v1/sign-in/stops";

    /// <summary>The operations of contract.md §3.2 the host serves.</summary>
    public static readonly (HttpMethod Method, string Path)[] Operations =
        [(HttpMethod.Get, Means), (HttpMethod.Delete, CurrentSession), (HttpMethod.Delete, OtherSessions)];

    /// <summary>How long a test waits for what must come.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly ReadinessDatabase _database;

    private PersonRequests(ReadinessDatabase database, SignInStandInHost host, HttpClient client, SignInCodeRequestTests.SettableClock clock)
    {
        _database = database;
        Host = host;
        Client = client;
        Clock = clock;
    }

    public SignInStandInHost Host { get; }

    public HttpClient Client { get; }

    public SignInCodeRequestTests.SettableClock Clock { get; }

    public static async Task<PersonRequests> StartAsync(
        ReadinessDatabase database,
        Action<IWebHostBuilder>? configure = null,
        string? connectionString = null,
        SignInCodeRequestTests.SettableClock? clock = null,
        bool kestrel = false)
    {
        clock ??= new SignInCodeRequestTests.SettableClock(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        var host = new SignInStandInHost(connectionString ?? database.Migrated.Database.IdentityConnectionString, clock, builder =>
        {
            builder.UseSetting("Identity:SyncAudience", SyncAudience);
            // The destination list an account's contacts are read with (ADR-ARCH-055 decision 2).
            builder.UseSetting("Contacts:Destinations:0", "+225");
            configure?.Invoke(builder);
        });
        // The in-process server rethrows what the pipeline throws; Kestrel answers it.
        if (kestrel)
            host.UseKestrel(0);
        var client = await host.StartAsync();
        if (kestrel)
            client.BaseAddress = new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        return new PersonRequests(database, host, client, clock);
    }

    /// <summary>Seeds an account holding one e-mail address and, when given, a phone number.</summary>
    public async Task<(Guid Account, string Contact)> SeedAsync(string? phone = null)
    {
        var email = $"awa.{Guid.NewGuid():N}@example.ci";
        SeededContact[] more = phone is null ? [] : [new SeededContact("phone", phone, phone)];
        var account = await IdentityAccounts.SeedAsync(
            _database.Migrated.Database.IdentityConnectionString, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()), more);
        return (account, email);
    }

    /// <summary>Signs in to <paramref name="account"/>, then refreshes once with <c>scope=identity</c>.</summary>
    public async Task<PersonSession> SignInAsync(Guid account, string contact)
    {
        var (status, exchanged) = await ExchangeAsync(Client, await AuthorizeAsync(Client, account, contact, AllScopes));
        Assert.Equal(HttpStatusCode.OK, status);
        var refreshed = await RefreshAsync(exchanged!.Value.GetProperty("refresh_token").GetString()!, "identity");
        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        var token = refreshed.Body!.Value.GetProperty("access_token").GetString()!;
        return new PersonSession(
            account,
            Guid.Parse(new JsonWebToken(token).GetClaim("sid").Value),
            exchanged.Value.GetProperty("access_token").GetString()!,
            token,
            refreshed.Body.Value.GetProperty("refresh_token").GetString()!);
    }

    /// <summary>
    /// Signs in to <paramref name="account"/> through the web client, as the BFF does, then refreshes once with
    /// <c>scope=identity</c>. A request with its identity token needs the proof of the browser's address.
    /// </summary>
    public async Task<PersonSession> SignInWebAsync(Guid account, string contact)
    {
        Dictionary<string, string> Assertion() => new()
        {
            ["client_assertion_type"] = TestClientKeys.JwtBearer,
            ["client_assertion"] = TestClientKeys.Assertion(Issuer, now: Clock.Now),
        };

        var authorization = await AuthorizeAsync(
            Client, account, contact, "offline_access api identity", TestClientKeys.WebClientId, HostSettings.WebRedirectUri);
        var (status, exchanged) = await ExchangeAsync(Client, authorization, Assertion());
        Assert.Equal(HttpStatusCode.OK, status);
        var form = Assertion();
        form["grant_type"] = "refresh_token";
        form["client_id"] = TestClientKeys.WebClientId;
        form["refresh_token"] = exchanged!.Value.GetProperty("refresh_token").GetString()!;
        form["scope"] = "identity";
        var refreshed = await TokenAsync(Client, form);
        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        var token = refreshed.Body!.Value.GetProperty("access_token").GetString()!;
        return new PersonSession(
            account,
            Guid.Parse(new JsonWebToken(token).GetClaim("sid").Value),
            exchanged.Value.GetProperty("access_token").GetString()!,
            token,
            refreshed.Body.Value.GetProperty("refresh_token").GetString()!);
    }

    /// <summary>Seeds an account and signs in to it.</summary>
    public async Task<PersonSession> SignInAsync()
    {
        var (account, contact) = await SeedAsync();
        return await SignInAsync(account, contact);
    }

    public Task<(HttpStatusCode Status, JsonElement? Body)> RefreshAsync(string refreshToken, string? scope = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
        };
        if (scope is not null)
            form["scope"] = scope;
        return TokenAsync(Client, form);
    }

    /// <summary>Sends a request of a person endpoint, with a bearer token, a cookie and a host when given.</summary>
    public async Task<PersonAnswer> SendAsync(HttpMethod method, string path, string? token = null, string? cookie = null, string? host = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        if (cookie is not null)
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (host is not null)
            request.Headers.Host = host;
        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        return new PersonAnswer(
            response.StatusCode,
            [.. response.Headers.WwwAuthenticate.Select(challenge => challenge.ToString())],
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    public Task<PersonAnswer> MeansAsync(string? token) => SendAsync(HttpMethod.Get, Means, token);

    public Task<PersonAnswer> SignOutAsync(string token) => SendAsync(HttpMethod.Delete, CurrentSession, token);

    public Task<PersonAnswer> EndOthersAsync(string token) => SendAsync(HttpMethod.Delete, OtherSessions, token);

    /// <summary>The claims of a valid identity access token of <paramref name="session"/>, issued now, for 10 minutes.</summary>
    public Dictionary<string, object> Claims(PersonSession session)
    {
        var now = Clock.Now.ToUnixTimeSeconds();
        return new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["aud"] = "saasbtp-identity",
            ["sub"] = session.Account.ToString("D"),
            ["sid"] = session.Session.ToString("D"),
            ["iat"] = now,
            ["exp"] = now + 600,
            ["contact_confirmed"] = true,
        };
    }

    /// <summary>The key the host signs with.</summary>
    public SigningCredentials HostKey =>
        Host.Services.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue.SigningCredentials[0];

    public static string Sign(Dictionary<string, object> claims, SigningCredentials credentials, string type = "at+jwt") =>
        new JsonWebTokenHandler().CreateToken(
            JsonSerializer.Serialize(claims), credentials, new Dictionary<string, object> { ["typ"] = type });

    /// <summary>Every row of the sessions, the tokens, the accounts and their contacts, as committed.</summary>
    public Task<List<string>> SnapshotAsync() => ReadAsync(
        """
        select 'authorization|' || a::text from identity.authorizations a
        union all select 'token|' || t::text from identity.tokens t
        union all select 'account|' || u::text from identity.accounts u
        union all select 'contact|' || c::text from identity.contacts c
        order by 1
        """);

    public async Task<string> SessionStatusAsync(Guid session) =>
        Assert.Single(await ReadAsync("select status from identity.authorizations where id = @id", ("id", session)));

    public Task<List<string>> TokenStatusesAsync(Guid session) =>
        ReadAsync("select distinct status from identity.tokens where authorization_id = @id order by 1", ("id", session));

    /// <summary>The first column of every row, as text, read as the container's superuser.</summary>
    public async Task<List<string>> ReadAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(_database.Migrated.Database.SuperuserConnectionString);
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

    /// <summary>Returns once <paramref name="count"/> connections named <paramref name="application"/> wait on a lock.</summary>
    public async Task WaitingAsync(string application, int count)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(Patience);
        while ((await ReadAsync(
                   "select pid::text from pg_stat_activity where application_name = @name and wait_event_type = 'Lock'", ("name", application))).Count < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    /// <summary>A transaction of the superuser that ran <paramref name="sql"/> and holds its locks until it is released.</summary>
    public async Task<HeldLocks> HoldAsync(string sql, params (string Name, object Value)[] parameters)
    {
        var connection = new NpgsqlConnection(_database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new HeldLocks(connection, transaction);
    }

    /// <summary>The host's connection string, its connections named so that a test sees them wait.</summary>
    public static string Named(ReadinessDatabase database, string application) =>
        new NpgsqlConnectionStringBuilder(database.Migrated.Database.IdentityConnectionString) { ApplicationName = application }.ConnectionString;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
    }
}

/// <summary>One signed-in session: its API token of the exchange, its identity token and its last refresh token.</summary>
internal sealed record PersonSession(Guid Account, Guid Session, string ApiToken, string IdentityToken, string RefreshToken);

/// <summary>An answer of a person endpoint.</summary>
internal sealed record PersonAnswer(HttpStatusCode Status, IReadOnlyList<string> Challenges, string Body)
{
    /// <summary>401 with the one challenge <c>Bearer</c>, nothing after it, and no body (ADR-ARCH-038 decision 4, ADR-ARCH-040).</summary>
    public void AssertBare401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, Status);
        Assert.Equal(["Bearer"], Challenges);
        Assert.Empty(Body);
    }

    public void AssertNoContent()
    {
        Assert.Equal(HttpStatusCode.NoContent, Status);
        Assert.Empty(Body);
    }
}

/// <summary>Locks a test holds, released once.</summary>
internal sealed class HeldLocks(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
{
    private bool _released;

    public async Task ReleaseAsync()
    {
        _released = true;
        await transaction.RollbackAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_released)
            await transaction.RollbackAsync();
        await connection.DisposeAsync();
    }
}
