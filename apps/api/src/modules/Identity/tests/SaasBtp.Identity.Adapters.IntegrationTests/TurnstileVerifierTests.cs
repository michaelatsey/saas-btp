using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.Turnstile;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.TurnstileHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The Turnstile verifier (ADR-ARCH-055 decision 1): Siteverify called with the client's address and
/// one idempotency key, one retry with that key when an attempt fails, then refused (fail closed); a
/// token passes only with <c>success</c>, the identity host's hostname and the request's action.
/// </summary>
/// <remarks>
/// <para>
/// The first tests call Cloudflare's real Siteverify with its test secrets (ADR-ARCH-055 decision 8),
/// sending the dummy token they accept. They need outbound HTTPS to <c>challenges.cloudflare.com</c> on
/// every run: each asserts the answer Cloudflare recorded, so that with Cloudflare unreachable it fails,
/// and never passes on the verifier's fail-closed refusal.
/// </para>
/// <para>
/// No test secret's success carries an <c>action</c>, so none can pass: the passing verdict, a wrong
/// action with the right hostname, and an unreachable or failing Siteverify are proven with a stub that
/// answers in place of Cloudflare.
/// </para>
/// </remarks>
public sealed class TurnstileVerifierTests(IdentityDatabase database)
{
    public static readonly TheoryData<string, string, string, string> TestSecrets = new()
    {
        { AlwaysFailingSecret, Hostname, "invalid-input-response", "InvalidToken" },
        { SpentSecret, Hostname, "timeout-or-duplicate", "ExpiredOrDuplicate" },
    };

    [Theory]
    [MemberData(nameof(TestSecrets))]
    public async Task ADR_ARCH_055_TheTestSecretsRefusalsAreRefused(string secret, string hostname, string errorCode, string cause)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, logs: logs, options: options =>
        {
            options.SecretKey = secret;
            options.Hostname = hostname;
        });

        var verdict = await VerifyAsync(module, DummyToken);

        var exchange = Assert.Single(exchanges.All);
        Assert.Equal(200, exchange.Status);
        Assert.Equal(DummyToken, exchange.Form["response"]);
        Assert.Contains($"\"{errorCode}\"", exchange.Body, StringComparison.Ordinal);
        Assert.Equal(TurnstileVerdict.Refused, verdict);
        Assert.Equal([cause], RefusalCauses(logs));
    }

    /// <summary>
    /// Cloudflare's always-passing test secret answers a success naming <c>example.com</c> and no
    /// action: with that hostname configured, the missing action refuses it; with another hostname,
    /// the hostname does.
    /// </summary>
    [Theory]
    [InlineData(TestSecretHostname, "ActionMismatch")]
    [InlineData(Hostname, "HostnameMismatch")]
    public async Task ADR_ARCH_055_TheAlwaysPassingTestSecretIsRefusedWithoutTheHostnameOrTheAction(string hostname, string cause)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, logs: logs, options: options =>
        {
            options.SecretKey = AlwaysPassingSecret;
            options.Hostname = hostname;
        });

        var verdict = await VerifyAsync(module, DummyToken);

        var exchange = Assert.Single(exchanges.All);
        Assert.Equal(200, exchange.Status);
        Assert.Equal(DummyToken, exchange.Form["response"]);
        Assert.Contains("\"success\":true", exchange.Body, StringComparison.Ordinal);
        Assert.Contains($"\"hostname\":\"{TestSecretHostname}\"", exchange.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"action\"", exchange.Body, StringComparison.Ordinal);
        Assert.Equal(TurnstileVerdict.Refused, verdict);
        Assert.Equal([cause], RefusalCauses(logs));
    }

    public static readonly TheoryData<string?, string> Unsendable = new()
    {
        { null, "MissingToken" },
        { "", "MissingToken" },
        { "   ", "MissingToken" },
        { new string('t', 2049), "TokenTooLong" },
    };

    [Theory]
    [MemberData(nameof(Unsendable))]
    public async Task ADR_ARCH_055_AMissingOrOverlongTokenIsRefusedWithoutACall(string? token, string cause)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, new StubScript(), logs);

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, token));
        Assert.Empty(exchanges.All);
        Assert.Equal([cause], RefusalCauses(logs));
    }

    /// <summary>The client's address is required (ADR-ARCH-055 decision 1, ADR-ARCH-084): without it, no call.</summary>
    [Fact]
    public async Task ADR_ARCH_055_ACheckWithoutTheClientAddressIsRefusedWithoutACall()
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, new StubScript(), logs);
        await using var scope = module.Scope();

        var verdict = await scope.ServiceProvider.GetRequiredService<ITurnstileVerifier>()
            .VerifyAsync(NewToken(), RequestAction, remoteIp: null, TestContext.Current.CancellationToken);

        Assert.Equal(TurnstileVerdict.Refused, verdict);
        Assert.Empty(exchanges.All);
        Assert.Equal(["NoClientAddress"], RefusalCauses(logs));
    }

    [Fact]
    public async Task ADR_ARCH_055_ASuccessForTheHostnameAndTheActionPasses()
    {
        var exchanges = new SiteverifyExchanges();
        var token = NewToken();
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(Success())), options: options => options.SecretKey = "stub-secret");

        Assert.Equal(TurnstileVerdict.Passed, await VerifyAsync(module, token));

        var exchange = Assert.Single(exchanges.All);
        Assert.Equal(SiteverifyTurnstileVerifier.Endpoint, exchange.Uri);
        Assert.Equal(["idempotency_key", "remoteip", "response", "secret"], exchange.Form.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("stub-secret", exchange.Form["secret"]);
        Assert.Equal(token, exchange.Form["response"]);
        Assert.Equal(Client.ToString(), exchange.Form["remoteip"]);
        Assert.True(Guid.TryParseExact(exchange.Form["idempotency_key"], "D", out _));
    }

    [Fact]
    public async Task ADR_ARCH_055_TheHostnameIsComparedIgnoringCase()
    {
        var exchanges = new SiteverifyExchanges();
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(Success(Hostname.ToUpperInvariant()))));

        Assert.Equal(TurnstileVerdict.Passed, await VerifyAsync(module, NewToken()));
    }

    public static readonly TheoryData<string, string> Refusals = new()
    {
        { Failure("invalid-input-response"), "InvalidToken" },
        { Failure("timeout-or-duplicate"), "ExpiredOrDuplicate" },
        { Failure("invalid-input-secret"), "SecretRejected" },
        { Failure("missing-input-secret"), "SecretRejected" },
        { Failure("bad-request"), "BadRequest" },
        { Failure("something-new"), "Other" },
        { Success(hostname: "elsewhere.example"), "HostnameMismatch" },
        { Success(action: "add-contact"), "ActionMismatch" },
        { Success(action: "Sign-In-Code"), "ActionMismatch" },
        { Success(action: null), "ActionMismatch" },
        { Success(action: ""), "ActionMismatch" },
    };

    /// <summary>
    /// A readable answer that does not pass is refused at once, without a retry: Siteverify answered
    /// (Done when: a wrong hostname or action, an invalid or expired token).
    /// </summary>
    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ADR_ARCH_055_AReadableRefusalIsRefusedAfterOneAttempt(string answer, string cause)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(answer)), logs);

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));
        Assert.Single(exchanges.All);
        Assert.Equal([cause], RefusalCauses(logs));
    }

    public static readonly TheoryData<string> Failures = new() { "unreachable", "timeout", "500", "internal-error", "unreadable", "302" };

    /// <summary>Two failed attempts, with one idempotency key: refused, fail closed.</summary>
    [Theory]
    [MemberData(nameof(Failures))]
    public async Task ADR_ARCH_055_SiteverifyFailingTwiceIsRefused(string failure)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, new StubScript(Failing(failure), Failing(failure)), logs);

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));

        Assert.Equal(2, exchanges.All.Count);
        Assert.Single(exchanges.All.Select(exchange => exchange.Form["idempotency_key"]).Distinct());
        Assert.Equal(["Unavailable"], RefusalCauses(logs));
    }

    /// <summary>A first attempt that fails, then a success: the retry, with the same key, passes.</summary>
    [Theory]
    [MemberData(nameof(Failures))]
    public async Task ADR_ARCH_055_OneFailedAttemptIsRetriedWithTheSameKey(string failure)
    {
        var exchanges = new SiteverifyExchanges();
        await using var module = Module(database.Identity, exchanges, new StubScript(Failing(failure), StubScript.Json(Success())));

        Assert.Equal(TurnstileVerdict.Passed, await VerifyAsync(module, NewToken()));

        Assert.Equal(2, exchanges.All.Count);
        Assert.Single(exchanges.All.Select(exchange => exchange.Form["idempotency_key"]).Distinct());
    }

    /// <summary>
    /// An answer whose Content-Type names a character set .NET does not know is read as UTF-8, JSON's
    /// encoding (RFC 8259 §8.1), and decided like any other: the charset never makes the check throw
    /// past its one refusal (/code-review CR1).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_055_AnAnswerWithAnUnknownCharsetIsReadAndDecided(bool passes)
    {
        var exchanges = new SiteverifyExchanges();
        await using var module = Module(database.Identity, exchanges, new StubScript((_, _) =>
        {
            var content = new StringContent(passes ? Success() : Failure("invalid-input-response"));
            content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("application/json; charset=bogus");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }));

        Assert.Equal(passes ? TurnstileVerdict.Passed : TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));
        Assert.Single(exchanges.All);
    }

    /// <summary>
    /// An answer that blames the secret is logged at Error, so that it reaches the alerts: a broken
    /// secret refuses every code request. The check is still refused, and neither the secret nor the
    /// token is logged (the maintainer's decision on /code-review CR2). A secret error takes priority
    /// over a token error in the same answer (Codex, diff review F18).
    /// </summary>
    [Theory]
    [InlineData("invalid-input-secret")]
    [InlineData("missing-input-secret")]
    [InlineData("invalid-input-response", "invalid-input-secret")]
    [InlineData("timeout-or-duplicate", "missing-input-secret")]
    public async Task ADR_ARCH_055_AnAnswerBlamingTheSecretIsLoggedAtError(params string[] codes)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        var token = NewToken();
        const string Secret = "a-secret-that-never-reaches-a-log";
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(Failure(codes))), logs, options => options.SecretKey = Secret);

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, token));

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Equal(typeof(SiteverifyTurnstileVerifier).FullName, error.Category);
        Assert.Equal("SiteverifySecretRejected", error.EventName);
        Assert.All(logs.Entries, entry =>
        {
            Assert.DoesNotContain(Secret, entry.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(token, entry.AllText, StringComparison.Ordinal);
        });
        Assert.Equal(["SecretRejected"], RefusalCauses(logs));
    }

    /// <summary>
    /// Cloudflare answers a missing or invalid secret with 400 and a Siteverify body (observed with curl
    /// on 2026-11-29: <c>missing-input-secret</c> and <c>invalid-input-secret</c>, both HTTP 400): such an
    /// answer is read and refused at once, with the Error event, not retried as a failed attempt
    /// (/code-review, final run, N1). Against the real Siteverify, with a secret that is none.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_TheRealSiteverifysRejectionOfTheSecretIsLoggedAtError()
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, logs: logs, options: options => options.SecretKey = "0x4AAAAAAAnotarealsecretkeyvalue");

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, DummyToken));

        var exchange = Assert.Single(exchanges.All);
        Assert.Equal(400, exchange.Status);
        Assert.Contains("\"invalid-input-secret\"", exchange.Body, StringComparison.Ordinal);
        Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error && entry.EventName == "SiteverifySecretRejected");
        Assert.Equal(["SecretRejected"], RefusalCauses(logs));
    }

    /// <summary>
    /// A 4xx whose body is a Siteverify refusal is decided like a 200 answer, after one attempt; a 4xx
    /// carrying a success is never a pass, but a failed attempt (fail closed).
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "invalid-input-secret", "SecretRejected", 1)]
    [InlineData(HttpStatusCode.BadRequest, "bad-request", "BadRequest", 1)]
    [InlineData(HttpStatusCode.BadRequest, null, "Unavailable", 2)]
    public async Task ADR_ARCH_055_AClientErrorIsReadOnlyAsARefusal(HttpStatusCode status, string? code, string cause, int attempts)
    {
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        var body = code is null ? Success() : Failure(code);
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(body, status), StubScript.Json(body, status)), logs);

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));

        Assert.Equal(attempts, exchanges.All.Count);
        Assert.Equal([cause], RefusalCauses(logs));
    }

    /// <summary>
    /// An answer over 64 KB fails its attempt, even a valid success padded to that size: no answer is
    /// buffered without a bound (/code-review, final run, N3).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_AnOversizedAnswerIsAFailedAttempt()
    {
        var exchanges = new SiteverifyExchanges();
        var oversized = Success().Insert(1, new string(' ', 100 * 1024));
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(oversized), StubScript.Json(oversized)));

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));
        Assert.Equal(2, exchanges.All.Count);
    }

    /// <summary>
    /// An IPv4 client seen through a dual-stack socket, <c>::ffff:a.b.c.d</c>, is sent to Siteverify as
    /// the IPv4 address Cloudflare saw (the maintainer's decision on /code-review CR3).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_AnIpv4MappedAddressIsSentAsIpv4()
    {
        var exchanges = new SiteverifyExchanges();
        await using var module = Module(database.Identity, exchanges, new StubScript(StubScript.Json(Success())));

        Assert.Equal(TurnstileVerdict.Passed, await VerifyAsync(module, NewToken(), IPAddress.Parse("::ffff:203.0.113.7")));

        Assert.Equal("203.0.113.7", Assert.Single(exchanges.All).Form["remoteip"]);
    }

    /// <summary>A blank action is a caller's defect, and its message carries no value.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ADR_ARCH_055_ABlankActionThrows(string action)
    {
        var exchanges = new SiteverifyExchanges();
        await using var module = Module(database.Identity, exchanges, new StubScript());
        var token = NewToken();

        var exception = await Assert.ThrowsAnyAsync<ArgumentException>(() => VerifyAsync(module, token, action: action));

        Assert.Equal("action", exception.ParamName);
        Assert.DoesNotContain(token, exception.ToString(), StringComparison.Ordinal);
        Assert.Empty(exchanges.All);
    }

    /// <summary>
    /// The named client follows no redirect (F14; Microsoft Learn, SocketsHttpHandler.AllowAutoRedirect:
    /// with false, "all HTTP responses with an HTTP status code from 300 to 399 are returned to the
    /// application"): a 302 to another host, twice, is two failed attempts with one key, and nothing
    /// reaches the redirect target, neither the form nor the secret. The requests go through the
    /// module's own primary handler, to a local server standing for Siteverify.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_ARedirectIsAFailedAttemptAndIsNotFollowed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var targetHits = 0;
        await using var target = await LocalServerAsync(context =>
        {
            Interlocked.Increment(ref targetHits);
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(Success(), cancellationToken);
        });
        var targetUri = new Uri(target.Address, "/siteverify");
        await using var redirecting = await LocalServerAsync(context =>
        {
            context.Response.StatusCode = StatusCodes.Status302Found;
            context.Response.Headers.Location = targetUri.ToString();
            return Task.CompletedTask;
        });
        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, exchanges, logs: logs, configure: services =>
            services.AddHttpClient(SiteverifyTurnstileVerifier.ClientName)
                .AddHttpMessageHandler(() => new ToLocalServer(new Uri(redirecting.Address, "/turnstile/v0/siteverify"))));

        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, NewToken()));

        Assert.Equal([302, 302], exchanges.All.Select(exchange => exchange.Status));
        Assert.Single(exchanges.All.Select(exchange => exchange.Form["idempotency_key"]).Distinct());
        Assert.Equal(0, targetHits);
        Assert.Equal(["Unavailable"], RefusalCauses(logs));
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Failing(string failure) => failure switch
    {
        "unreachable" => StubScript.Unreachable(),
        "timeout" => StubScript.Hang(),
        "500" => StubScript.Status(HttpStatusCode.InternalServerError),
        "internal-error" => StubScript.Json(Failure("internal-error")),
        "unreadable" => StubScript.Json("<html>Bad gateway</html>"),
        "302" => (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://elsewhere.example/") } }),
        _ => throw new ArgumentOutOfRangeException(nameof(failure)),
    };

    /// <summary>The causes of the verifier's refusals, as logged.</summary>
    internal static List<string?> RefusalCauses(CapturingLoggerProvider logs) =>
        [.. logs.Entries
            .Where(entry => entry.Category == typeof(SiteverifyTurnstileVerifier).FullName && entry.EventName == "TurnstileRefused")
            .Select(entry => entry.State.Single(pair => pair.Key == "Cause").Value)];

    /// <summary>A Kestrel server on a loopback port of its own, answering every request with <paramref name="handle"/>.</summary>
    private static async Task<LocalServer> LocalServerAsync(RequestDelegate handle)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Run(handle);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new LocalServer(app, new Uri(address));
    }

    private sealed record LocalServer(WebApplication App, Uri Address) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    /// <summary>Sends the verifier's request to a local server, through the handlers after it.</summary>
    private sealed class ToLocalServer(Uri uri) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = uri;
            return base.SendAsync(request, cancellationToken);
        }
    }
}
