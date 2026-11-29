using System.Globalization;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.TurnstileHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The refusal is the same for a contact an account holds and for one none holds (BP002-R2,
/// contract.md §4; the maintainer's decision on F5, "everything observable"): for each refusal case,
/// a run for a contact seeded through <see cref="IdentityAccounts.SeedAsync"/> and a run for a contact
/// no account holds give the same verdict, the same requests to Siteverify apart from their random
/// <c>idempotency_key</c>, the same whole table before and after, and the same log events.
/// </summary>
/// <remarks>
/// <para>
/// Neither port takes a contact (<see cref="TheTurnstilePortsTakeNoContact"/>), so the two runs cannot
/// differ by it: these tests hold that against a later change of signature. The comparison of whole
/// HTTP responses is proven again at the host by the sign-in code request (#270).
/// </para>
/// <para>
/// Both runs start from the same table (F11): emptied, then, for the repeat, the same row written at
/// fixed timestamps, which the run must keep. Log events are compared on their category, level, event,
/// template and state, with only the measured elapsed times and the trace and span identifiers left
/// out (F15). In the non-parallel collection: the tests empty and read the whole
/// table.
/// </para>
/// </remarks>
[Collection(TurnstileTable.Name)]
public sealed class TurnstileContactTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset At = TurnstileTokenStoreTests.At;

    /// <summary>
    /// The log state values measured or correlated per request, and nothing else: the HTTP client
    /// factory's <c>ElapsedMilliseconds</c>, EF Core's same measurement of a command, which its
    /// <c>CommandExecuted</c> event names <c>elapsed</c>, and the trace and span identifiers.
    /// </summary>
    private static readonly HashSet<string> PerRequestFields = new(StringComparer.Ordinal) { "ElapsedMilliseconds", "elapsed", "TraceId", "SpanId", "ParentId" };

    public static readonly TheoryData<string> Cases = new() { "missing", "invalid", "expired", "repeated", "unreachable", "hostname", "action" };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task BP002_R2_ARefusalIsTheSameForAHeldAndAnUnheldContact(string refusal)
    {
        var held = NewMobile();
        await IdentityAccounts.SeedAsync(database.Identity, At, new SeededContact("phone", held, held));
        var unheld = NewMobile();
        var token = refusal is "invalid" or "expired" ? DummyToken : NewToken();

        var forHeld = await RunAsync(refusal, token, held);
        var forUnheld = await RunAsync(refusal, token, unheld);

        Assert.Equal(forHeld.Verdict, forUnheld.Verdict);
        Assert.Equal(refusal == "repeated" ? TurnstileVerdict.Passed : TurnstileVerdict.Refused, forHeld.Verdict);
        Assert.Equal(forHeld.Acceptance, forUnheld.Acceptance);
        Assert.Equal(forHeld.Requests, forUnheld.Requests);
        Assert.Equal(forHeld.TableBefore, forUnheld.TableBefore);
        Assert.Equal(forHeld.TableAfter, forUnheld.TableAfter);
        Assert.Equal(forHeld.Logs, forUnheld.Logs);
        if (refusal == "repeated")
        {
            Assert.Equal(TokenAcceptance.Repeated, forHeld.Acceptance);
            Assert.Equal([Row(token, At.AddSeconds(-10))], forHeld.TableAfter);
        }
        else
        {
            Assert.Equal(forHeld.TableBefore, forHeld.TableAfter);
        }
    }

    /// <summary>The public members of both ports take a token, an action, an address and a cancellation, never a contact.</summary>
    [Fact]
    public void TheTurnstilePortsTakeNoContact()
    {
        Type[] allowed = [typeof(string), typeof(IPAddress), typeof(CancellationToken)];
        var parameters = new[] { typeof(ITurnstileVerifier), typeof(ITurnstileTokenStore) }
            .SelectMany(port => port.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .SelectMany(method => method.GetParameters())
            .ToList();

        Assert.NotEmpty(parameters);
        Assert.All(parameters, parameter =>
        {
            Assert.Contains(parameter.ParameterType, allowed);
            Assert.DoesNotContain("contact", parameter.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>One run of <paramref name="refusal"/>, for <paramref name="contact"/>, from the same table state.</summary>
    private async Task<Observed> RunAsync(string refusal, string token, string contact)
    {
        _ = contact; // The ports take no contact: the run is labelled with it, and nothing else.
        await EmptyTableAsync(database.Identity);
        if (refusal == "repeated")
            await InsertRowAsync(database.Identity, token, At.AddSeconds(-10));
        var before = await TableAsync(database);

        var exchanges = new SiteverifyExchanges();
        var logs = new CapturingLoggerProvider();
        var (stub, secret) = refusal switch
        {
            "missing" => (new StubScript(), "stub-secret"),
            "invalid" => ((StubScript?)null, AlwaysFailingSecret),
            "expired" => (null, SpentSecret),
            "repeated" => (new StubScript(StubScript.Json(Success())), "stub-secret"),
            "unreachable" => (new StubScript(StubScript.Unreachable(), StubScript.Unreachable()), "stub-secret"),
            "hostname" => (new StubScript(StubScript.Json(Success(hostname: "elsewhere.example"))), "stub-secret"),
            "action" => (new StubScript(StubScript.Json(Success(action: "add-contact"))), "stub-secret"),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
        };
        await using var module = Module(database.Identity, exchanges, stub, logs, options => options.SecretKey = secret, new FakeTimeProvider(At));

        var verdict = await VerifyAsync(module, refusal == "missing" ? null : token);
        TokenAcceptance? acceptance = verdict == TurnstileVerdict.Passed ? await AcceptAsync(module, token) : null;
        if (refusal == "invalid" || refusal == "expired")
            Assert.Equal(200, Assert.Single(exchanges.All).Status);

        return new Observed(
            verdict,
            acceptance,
            [.. exchanges.All.Select(Request)],
            before,
            await TableAsync(database),
            [.. logs.Entries.Select(Event)]);
    }

    private static string Request(SiteverifyExchange exchange) =>
        $"{exchange.Uri}|{exchange.Status}|{exchange.Failure}|"
        + string.Join('&', exchange.Form.Where(pair => pair.Key != "idempotency_key").OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));

    private static string Event(LogEntry entry) =>
        $"{entry.Category}|{entry.Level}|{entry.EventId}|{entry.EventName}|"
        + string.Join('&', entry.State.Where(pair => !PerRequestFields.Contains(pair.Key)).Select(pair => $"{pair.Key}={pair.Value}"));

    private static string NewMobile() => string.Create(CultureInfo.InvariantCulture, $"+22507{Random.Shared.Next(0, 100_000_000):D8}");

    private sealed record Observed(
        TurnstileVerdict Verdict,
        TokenAcceptance? Acceptance,
        List<string> Requests,
        List<string> TableBefore,
        List<string> TableAfter,
        List<string> Logs);
}
