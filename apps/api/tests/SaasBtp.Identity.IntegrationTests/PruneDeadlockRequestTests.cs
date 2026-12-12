using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// ADR-ARCH-061 decision 6 (#356 Done when 8): a request made to fail with a deadlock against the prune is
/// answered 500, logged, and commits nothing, and the prune commits. The request revokes tokens as a redeemed
/// token presented again does, so decision 8 applies to it: its sessions are then ended, each by a unit of
/// work of its own (#357).
/// </summary>
/// <remarks>
/// <para>
/// The test runs the real middleware and the Identity module in an in-process Kestrel on loopback, its
/// pipeline as <c>Program.cs</c> builds it (the middleware, then authentication, no exception handler
/// middleware), with an endpoint of its own at the token path: OpenIddict's server is not registered, and
/// <see cref="PresentedAgainRequestTests"/> runs the presentations themselves through it.
/// </para>
/// <para>
/// In the request's unit of work, the endpoint revokes the tokens of session S2 (a write that must not
/// commit), holds <c>identity.authorizations</c> in exclusive mode and sets its own
/// <c>deadlock_timeout</c> to 10 ms. The prune, the module's scheduler on a fake clock, deletes the old
/// redeemed token X of session S, then waits on that table. Once it is seen waiting there, the endpoint
/// revokes S's tokens, which waits on X: the request's own deadlock check, after 10 ms, finds the cycle and
/// aborts the request with 40P01. The database is the class fixture's own container, whose
/// <c>deadlock_timeout</c> is raised to 10 s, so that the prune's lock timeout, half of it, is 5 s: the
/// request's check runs well within it, and the prune is never the victim.
/// </para>
/// </remarks>
public sealed class PruneDeadlockRequestTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly string[] OneValid = ["valid"];
    private static readonly string[] TwoValid = ["valid", "valid"];
    private static readonly string[] TwoRevoked = ["revoked", "revoked"];

    [Fact]
    public async Task ARequestDeadlockedAgainstThePruneIsAnswered500AndCommitsNothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var databases = database.Migrated.Database;
        await ExecuteAsync(databases.SuperuserConnectionString, "grant set on parameter deadlock_timeout to saasbtp_identity");
        await ExecuteAsync(databases.SuperuserConnectionString, "alter system set deadlock_timeout = '10s'");
        await ExecuteAsync(databases.SuperuserConnectionString, "select pg_reload_conf()");

        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromDays(20);
        var subject = Guid.NewGuid().ToString();
        var session = await InsertAuthorizationAsync(databases.IdentityConnectionString, subject, old);
        var deleted = await InsertTokenAsync(databases.IdentityConnectionString, subject, session, "redeemed", old);
        var kept = await InsertTokenAsync(databases.IdentityConnectionString, subject, session, "valid", now);
        var otherSession = await InsertAuthorizationAsync(databases.IdentityConnectionString, subject, now);
        Guid[] otherTokens =
        [
            await InsertTokenAsync(databases.IdentityConnectionString, subject, otherSession, "valid", now),
            await InsertTokenAsync(databases.IdentityConnectionString, subject, otherSession, "valid", now),
        ];

        var applicationName = $"prune-deadlock-{Guid.NewGuid():N}"[..30];
        var connectionString = new NpgsqlConnectionStringBuilder(databases.IdentityConnectionString) { ApplicationName = applicationName }.ConnectionString;
        var clock = new FakeTimeProvider(now);
        var logs = new CapturingLogs();
        var requestHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pruneWaits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Staging: outside Production, so the module starts without the delivery settings, and outside
        // Development, where WebApplication would add the developer exception page that Program.cs's
        // deployed pipeline does not have.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Staging" });
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Information);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SaasBtp"] = connectionString,
            ["Contacts:Destinations:0"] = "+225",
        });
        builder.Services.AddIdentityModule(builder.Configuration);
        builder.Services.AddAuthentication();
        await using var app = builder.Build();
        app.UseMiddleware<OpenIddictUnitOfWorkMiddleware>();
        app.UseAuthentication();
        app.MapPost(OpenIddictServer.TokenPath, async (HttpContext context) =>
        {
            var services = context.RequestServices;
            var tokens = services.GetRequiredService<IOpenIddictTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>>>();
            var store = await services.GetRequiredService<IOpenIddictEntityFrameworkCoreContext>().GetDbContextAsync(context.RequestAborted);

            await tokens.RevokeByAuthorizationIdAsync(otherSession.ToString(), context.RequestAborted);
            await store.Database.ExecuteSqlRawAsync("lock table identity.authorizations in exclusive mode", context.RequestAborted);
            await store.Database.ExecuteSqlRawAsync("set local deadlock_timeout = '10ms'", context.RequestAborted);
            requestHolds.SetResult();
            await pruneWaits.Task.WaitAsync(Patience, context.RequestAborted);

            await tokens.RevokeByAuthorizationIdAsync(session.ToString(), context.RequestAborted);
            return Results.Ok();
        });
        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = Patience };
        var answering = client.PostAsync(OpenIddictServer.TokenPath, new FormUrlEncodedContent([]), cancellationToken);
        await requestHolds.Task.WaitAsync(Patience, cancellationToken);

        // The scheduler's first run, a minute after the start; the prune deletes X, then waits on the table.
        clock.Advance(TimeSpan.FromMinutes(1));
        await WaitAsync(async () => (await ReadAsync(
            databases.SuperuserConnectionString,
            "select pid::text from pg_stat_activity where application_name = @name and wait_event_type = 'Lock' and wait_event = 'relation'",
            ("name", applicationName))).Count == 1);
        pruneWaits.SetResult();

        using var answer = await answering.WaitAsync(Patience, cancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);

        // The prune got the table once the request rolled back, and committed.
        await WaitAsync(async () => (await ReadAsync(
            databases.SuperuserConnectionString, "select id::text from identity.tokens where id = @id", ("id", deleted))).Count == 0);

        // Kestrel logs the unhandled exception once (EF Core also logs the failed command, in its own
        // categories); the scheduler logs no failure of the prune.
        var error = Assert.Single(logs.Entries, entry => entry.Level >= LogLevel.Error && entry.Category.StartsWith("Microsoft.AspNetCore.Server.Kestrel", StringComparison.Ordinal));
        Assert.NotNull(FindSqlState(error.Exception, PostgresErrorCodes.DeadlockDetected));
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning && entry.Category.StartsWith("SaasBtp.Identity.Adapters.Scheduling", StringComparison.Ordinal));
        Assert.Equal(
            TwoValid,
            await ReadAsync(databases.SuperuserConnectionString, "select status from identity.tokens where id = any(@ids)", ("ids", otherTokens)));
        Assert.Equal(
            OneValid,
            await ReadAsync(databases.SuperuserConnectionString, "select status from identity.tokens where id = @id", ("id", kept)));
        // The tokens above show that the request committed nothing; the units of work of their own did end
        // the two sessions it had recorded.
        Assert.Equal(
            TwoRevoked,
            await ReadAsync(
                databases.SuperuserConnectionString, "select status from identity.authorizations where id = any(@ids)", ("ids", new[] { session, otherSession })));

        await app.StopAsync(cancellationToken);
    }

    private static async Task WaitAsync(Func<Task<bool>> done)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(Patience);
        while (!await done())
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
    }

    private static PostgresException? FindSqlState(Exception? exception, string sqlState) => exception switch
    {
        null => null,
        PostgresException postgres when postgres.SqlState == sqlState => postgres,
        AggregateException aggregate => aggregate.InnerExceptions.Select(inner => FindSqlState(inner, sqlState)).FirstOrDefault(found => found is not null),
        _ => FindSqlState(exception.InnerException, sqlState),
    };

    private static async Task<Guid> InsertAuthorizationAsync(string connectionString, string subject, DateTimeOffset created)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            "insert into identity.authorizations (id, creation_date, status, subject, type) values (@id, @created, 'valid', @subject, 'ad-hoc')",
            ("id", id), ("created", created.UtcDateTime), ("subject", subject));
        return id;
    }

    private static async Task<Guid> InsertTokenAsync(string connectionString, string subject, Guid authorization, string status, DateTimeOffset created)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            values (@id, @authorization, @created, @expires, @status, @subject, 'refresh_token')
            """,
            ("id", id), ("authorization", authorization), ("created", created.UtcDateTime),
            ("expires", DateTime.UtcNow.AddDays(10)), ("status", status), ("subject", subject));
        return id;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<string>> ReadAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
            rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>Every log entry of the in-process host, with its exception.</summary>
    private sealed class CapturingLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, LogLevel Level, Exception? Exception)> _entries = new();

        public IReadOnlyList<(string Category, LogLevel Level, Exception? Exception)> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<(string, LogLevel, Exception?)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((category, logLevel, exception));
        }
    }
}
