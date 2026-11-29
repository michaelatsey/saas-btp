using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Turnstile;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// What the Turnstile tests share: Cloudflare's test secrets (ADR-ARCH-055 decision 8; "Test your
/// Turnstile implementation", https://developers.cloudflare.com/turnstile/troubleshooting/testing/,
/// read on 2026-11-29), the module's container with a recording handler on the Siteverify client, a
/// scripted stub behind it, a capturing logger, and reads of <c>identity.turnstile_tokens</c>.
/// </summary>
internal static class TurnstileHarness
{
    /// <summary>"Always passes validation".</summary>
    public const string AlwaysPassingSecret = "1x0000000000000000000000000000000AA";

    /// <summary>"Always fails validation".</summary>
    public const string AlwaysFailingSecret = "2x0000000000000000000000000000000AA";

    /// <summary>Returns "token already spent" (<c>timeout-or-duplicate</c>).</summary>
    public const string SpentSecret = "3x0000000000000000000000000000000AA";

    /// <summary>The token Cloudflare's test sitekeys produce, the only one its test secrets accept.</summary>
    public const string DummyToken = "XXXX.DUMMY.TOKEN.XXXX";

    /// <summary>The identity host's hostname in these tests.</summary>
    public const string Hostname = "identity.saasbtp.test";

    /// <summary>The request's action in these tests.</summary>
    public const string RequestAction = "sign-in-code";

    /// <summary>The hostname a test-secret success names.</summary>
    public const string TestSecretHostname = "example.com";

    /// <summary>A client address of the documentation range (RFC 5737).</summary>
    public static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    /// <summary>A short attempt timeout for the stubbed tests, so that a timed-out attempt does not hold a test for 5 s.</summary>
    public static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(1);

    /// <summary>A token of this test's own, so that tests sharing the database never meet.</summary>
    public static string NewToken() => $"0.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))}";

    /// <summary>The SHA-256 of the token's UTF-8 bytes, as the store keeps it.</summary>
    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>A Siteverify success, as Cloudflare answers it.</summary>
    public static string Success(string hostname = Hostname, string? action = RequestAction) =>
        action is null
            ? $$"""{"success":true,"challenge_ts":"2026-11-29T18:35:21.020Z","hostname":"{{hostname}}","error-codes":[]}"""
            : $$"""{"success":true,"challenge_ts":"2026-11-29T18:35:21.020Z","hostname":"{{hostname}}","error-codes":[],"action":"{{action}}","cdata":""}""";

    /// <summary>A Siteverify refusal carrying <paramref name="codes"/>.</summary>
    public static string Failure(params string[] codes) =>
        $$"""{"success":false,"error-codes":[{{string.Join(',', codes.Select(code => $"\"{code}\""))}}],"messages":[]}""";

    /// <summary>
    /// The module's container on <paramref name="connectionString"/>, with <paramref name="exchanges"/>
    /// recording every Siteverify request, then <paramref name="stub"/>, when given, answering in place of
    /// Cloudflare; both added to the module's named client, replacing nothing.
    /// </summary>
    public static ModuleServices Module(
        string connectionString,
        SiteverifyExchanges exchanges,
        StubScript? stub = null,
        CapturingLoggerProvider? logs = null,
        Action<TurnstileOptions>? options = null,
        TimeProvider? clock = null,
        Action<IServiceCollection>? configure = null) =>
        ModuleServices.Start(
            connectionString,
            services =>
            {
                var client = services.AddHttpClient(SiteverifyTurnstileVerifier.ClientName)
                    .AddHttpMessageHandler(() => new RecordingHandler(exchanges));
                if (stub is not null)
                    client.AddHttpMessageHandler(() => new StubHandler(stub));
                if (logs is not null)
                    services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                services.Configure<TurnstileOptions>(turnstile =>
                {
                    // Only a stub answers within the short timeout for certain: a call to the real
                    // Siteverify keeps the verifier's own, so that a slow answer is not a failed attempt.
                    if (stub is not null)
                        turnstile.AttemptTimeout = ShortTimeout;
                    options?.Invoke(turnstile);
                });
                configure?.Invoke(services);
            },
            clock);

    /// <summary>Runs one check in a scope of its own.</summary>
    public static async Task<TurnstileVerdict> VerifyAsync(ModuleServices module, string? token, IPAddress? client = null, string action = RequestAction)
    {
        await using var scope = module.Scope();
        return await scope.ServiceProvider.GetRequiredService<ITurnstileVerifier>()
            .VerifyAsync(token, action, client ?? Client, TestContext.Current.CancellationToken);
    }

    /// <summary>Records <paramref name="token"/> in a unit of work of its own, which commits.</summary>
    public static Task<TokenAcceptance> AcceptAsync(ModuleServices module, string token) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, TestContext.Current.CancellationToken));

    /// <summary>Every row of the table, as the container's superuser: hash, acceptance, expiry, in order.</summary>
    public static Task<List<string>> TableAsync(IdentityDatabase database) =>
        database.ReadAsSuperuserAsync(
            """
            select encode(token_hash, 'hex') || '|' || to_char(accepted_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US')
                   || '|' || to_char(expires_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US')
            from identity.turnstile_tokens order by token_hash
            """);

    /// <summary>The row of <paramref name="token"/>, as <see cref="TableAsync"/> writes it, if any.</summary>
    public static async Task<string?> RowAsync(IdentityDatabase database, string token) =>
        (await database.ReadAsSuperuserAsync(
            """
            select encode(token_hash, 'hex') || '|' || to_char(accepted_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US')
                   || '|' || to_char(expires_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US')
            from identity.turnstile_tokens where token_hash = @hash
            """,
            ("hash", Hash(token)))).SingleOrDefault();

    /// <summary>The row <see cref="TableAsync"/> writes for a token accepted at <paramref name="at"/>.</summary>
    public static string Row(string token, DateTimeOffset at) =>
        $"{Convert.ToHexStringLower(Hash(token))}|{Utc(at)}|{Utc(at.AddSeconds(300))}";

    /// <summary>Writes a row for <paramref name="token"/> accepted at <paramref name="at"/>, committed, as <c>saasbtp_identity</c>.</summary>
    public static Task<int> InsertRowAsync(string connectionString, string token, DateTimeOffset at) =>
        IdentityDatabase.ExecuteAsync(
            connectionString,
            "insert into identity.turnstile_tokens (token_hash, accepted_at, expires_at) values (@hash, @at, @expires)",
            ("hash", Hash(token)),
            ("at", at.ToUniversalTime()),
            ("expires", at.ToUniversalTime().AddSeconds(300)));

    /// <summary>Deletes the row of <paramref name="token"/>, committed, as <c>saasbtp_identity</c>.</summary>
    public static Task<int> DeleteRowAsync(string connectionString, string token) =>
        IdentityDatabase.ExecuteAsync(
            connectionString,
            "delete from identity.turnstile_tokens where token_hash = @hash",
            ("hash", Hash(token)));

    /// <summary>Empties the table, as <c>saasbtp_identity</c>: only for tests of the non-parallel collection.</summary>
    public static Task<int> EmptyTableAsync(string connectionString) =>
        IdentityDatabase.ExecuteAsync(connectionString, "delete from identity.turnstile_tokens");

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
}

/// <summary>
/// The collection of the tests that empty, read or prune the whole of <c>identity.turnstile_tokens</c>:
/// xUnit runs it alone, after the parallel collections, so that no other test writes the table meanwhile.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TurnstileTable
{
    public const string Name = "turnstile_tokens, whole table";
}

/// <summary>One Siteverify request as sent, and what came back.</summary>
internal sealed record SiteverifyExchange(Uri? Uri, IReadOnlyDictionary<string, string> Form, int? Status, string? Body, string? Failure);

/// <summary>The Siteverify requests of one test, in order.</summary>
internal sealed class SiteverifyExchanges
{
    private readonly ConcurrentQueue<SiteverifyExchange> _exchanges = new();

    public IReadOnlyList<SiteverifyExchange> All => [.. _exchanges];

    public void Add(SiteverifyExchange exchange) => _exchanges.Enqueue(exchange);
}

/// <summary>Records each request's form and each answer, buffered so that the verifier still reads it.</summary>
internal sealed class RecordingHandler(SiteverifyExchanges exchanges) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var parsed = HttpUtility.ParseQueryString(body);
        var form = parsed.AllKeys.OfType<string>().ToDictionary(key => key, key => parsed[key] ?? string.Empty, StringComparer.Ordinal);
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            // Bytes as UTF-8: the answer's charset, which the verifier ignores, must not fail the recording.
            var answer = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            exchanges.Add(new SiteverifyExchange(request.RequestUri, form, (int)response.StatusCode, answer, null));
            return response;
        }
        catch (Exception exception)
        {
            exchanges.Add(new SiteverifyExchange(request.RequestUri, form, null, null, exception.GetType().Name));
            throw;
        }
    }
}

/// <summary>The answers a stub gives, one per request, in order; a request beyond them fails the test.</summary>
internal sealed class StubScript(params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] answers)
{
    private readonly ConcurrentQueue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new(answers);

    public Task<HttpResponseMessage> Next(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _answers.TryDequeue(out var answer)
            ? answer(request, cancellationToken)
            : throw new InvalidOperationException("The verifier sent a Siteverify request the test did not expect.");

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Status(HttpStatusCode status) =>
        (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(string.Empty) });

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Unreachable() =>
        (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused (challenges.cloudflare.com:443)"));

    /// <summary>An answer that never comes: the attempt ends only by its timeout.</summary>
    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Hang() =>
        async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        };
}

/// <summary>Answers from its script, never calling Cloudflare.</summary>
internal sealed class StubHandler(StubScript script) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        script.Next(request, cancellationToken);
}

/// <summary>One log event as written: its category, level, event, template and state, its message and exception.</summary>
internal sealed record LogEntry(
    string Category,
    LogLevel Level,
    int EventId,
    string? EventName,
    string Message,
    IReadOnlyList<KeyValuePair<string, string?>> State,
    string? Exception)
{
    /// <summary>Every text of the entry, for the leak checks.</summary>
    public string AllText => string.Join(
        '\n',
        new[] { Category, EventName, Message, Exception }.Concat(State.SelectMany(pair => new[] { pair.Key, pair.Value })));
}

/// <summary>Captures every log event of a container, at every level.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var pairs = state is IEnumerable<KeyValuePair<string, object?>> structured
                ? structured.Select(pair => new KeyValuePair<string, string?>(pair.Key, Convert.ToString(pair.Value, CultureInfo.InvariantCulture))).ToList()
                : [new KeyValuePair<string, string?>("State", Convert.ToString(state, CultureInfo.InvariantCulture))];
            entries.Enqueue(new LogEntry(category, logLevel, eventId.Id, eventId.Name, formatter(state, exception), pairs, exception?.ToString()));
        }
    }
}

/// <summary>
/// Runs a test's actions around the store's statements on <c>identity.turnstile_tokens</c>, before each
/// executes: <see cref="BeforeInsert"/> before each insert, <see cref="BeforeLock"/> before each locking
/// select, each given its count from 1.
/// </summary>
internal sealed class StoreStatements : DbCommandInterceptor
{
    private int _inserts;
    private int _locks;

    public Func<int, Task> BeforeInsert { get; init; } = _ => Task.CompletedTask;

    public Func<int, Task> BeforeLock { get; init; } = _ => Task.CompletedTask;

    public int Inserts => _inserts;

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("insert into identity.turnstile_tokens", StringComparison.Ordinal))
            await BeforeInsert(Interlocked.Increment(ref _inserts));
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("for update", StringComparison.Ordinal))
            await BeforeLock(Interlocked.Increment(ref _locks));
        return result;
    }

    /// <summary>Adds the interceptor to the module's context in <paramref name="services"/>.</summary>
    public void AddTo(IServiceCollection services) =>
        services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
}
