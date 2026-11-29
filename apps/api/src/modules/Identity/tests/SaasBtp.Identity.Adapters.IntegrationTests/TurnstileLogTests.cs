using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.TurnstileHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// No Turnstile token is written to a log (contract.md §6; issue #268, Done when): every event of the
/// module's container, at every level and in every category, the HTTP client factory's own included,
/// captured over a refusal by the real Siteverify, a pass and a refusal by the stub, the latter echoing
/// the token in its error codes, an acceptance by the store, and the guard exceptions of both ports
/// written through a logger. No captured text holds a token, a secret, or a token's hash.
/// </summary>
public sealed class TurnstileLogTests(IdentityDatabase database)
{
    private const string StubSecret = "stub-secret-never-logged";

    /// <summary>A guard exception written as an endpoint's exception logging would write it.</summary>
    private static readonly Action<ILogger, Exception?> GuardLogged =
        LoggerMessage.Define(LogLevel.Error, new EventId(1, "GuardLogged"), "A Turnstile port refused its argument.");

    [Fact]
    public async Task ADR_ARCH_055_NoTurnstileTokenIsWrittenToALog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var logs = new CapturingLoggerProvider();
        var (passed, echoed) = (NewToken(), NewToken());
        var overlong = NewToken().PadRight(2049, 'z');
        var withBlankAction = NewToken();

        // A refusal by Cloudflare's real Siteverify, with its always-failing test secret.
        var realExchanges = new SiteverifyExchanges();
        await using (var real = Module(database.Identity, realExchanges, logs: logs, options: options => options.SecretKey = AlwaysFailingSecret))
        {
            Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(real, DummyToken));
        }

        Assert.Equal(200, Assert.Single(realExchanges.All).Status);

        // Two failed attempts, unreachable then timed out: the verifier's and the client factory's
        // failure events.
        var failing = NewToken();
        await using (var unavailable = Module(database.Identity, new SiteverifyExchanges(), new StubScript(StubScript.Unreachable(), StubScript.Hang()), logs, options => options.SecretKey = StubSecret))
        {
            Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(unavailable, failing));
        }

        // A pass by the stub, then the store's acceptance; a refusal whose error codes echo the token.
        var stub = new StubScript(StubScript.Json(Success()), StubScript.Json(Failure(echoed)));
        await using var module = Module(database.Identity, new SiteverifyExchanges(), stub, logs, options => options.SecretKey = StubSecret, new FakeTimeProvider(TurnstileTokenStoreTests.At));
        Assert.Equal(TurnstileVerdict.Passed, await VerifyAsync(module, passed));
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, passed));
        Assert.Equal(TurnstileVerdict.Refused, await VerifyAsync(module, echoed));

        // The guard exceptions, as an endpoint's or the host's exception logging would write them.
        await using var loggerScope = module.Scope();
        var logger = loggerScope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Guards");
        var storeGuard = await Assert.ThrowsAnyAsync<ArgumentException>(() => AcceptAsync(module, overlong));
        GuardLogged(logger, storeGuard);
        await using (var scope = module.Scope())
        {
            var verifierGuard = await Assert.ThrowsAnyAsync<ArgumentException>(() =>
                scope.ServiceProvider.GetRequiredService<ITurnstileVerifier>().VerifyAsync(withBlankAction, " ", Client, cancellationToken));
            GuardLogged(logger, verifierGuard);
        }

        string[] tokens = [DummyToken, passed, echoed, failing, overlong, withBlankAction];
        string[] forbidden =
        [
            .. tokens,
            .. tokens.Select(token => Convert.ToHexString(Hash(token))),
            .. tokens.Select(token => Convert.ToHexStringLower(Hash(token))),
            .. tokens.Select(token => Convert.ToBase64String(Hash(token))),
            AlwaysFailingSecret,
            StubSecret,
        ];
        var entries = logs.Entries;
        Assert.Contains(entries, entry => entry.Level == LogLevel.Trace && entry.Category.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Exception is not null);
        Assert.Equal(2, entries.Count(entry => entry.EventName == "SiteverifyAttemptFailed"));
        Assert.All(entries, entry => Assert.All(forbidden, value => Assert.DoesNotContain(value, entry.AllText, StringComparison.Ordinal)));
    }
}
