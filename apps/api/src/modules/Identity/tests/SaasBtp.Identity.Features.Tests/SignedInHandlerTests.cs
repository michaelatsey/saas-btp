using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Means.Read;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Sessions.EndCurrent;
using SaasBtp.Identity.Features.Sessions.EndOthers;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The base of the signed-in operations (contract.md §3.2, ADR-ARCH-057 decisions 4 and 5; #274) on fake
/// ports: the order of its steps, the session that ended outranking every outcome, and what its endpoint
/// side answers.
/// </summary>
public sealed class SignedInHandlerTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeSessions _sessions = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeRecoveries _recoveries = new();

    private readonly SignedInPerson _person;

    public SignedInHandlerTests() =>
        _person = new SignedInPerson(_bench.Seed(SignInWithCodeBench.P1, SignInWithCodeBench.E1).Id, Guid.NewGuid());

    [Fact]
    public async Task TheAccountIsHeldThenReadThenTheSessionIsReadAgain()
    {
        var means = await Means(_person).HandleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(_person.Account, means!.Account.Id);
        Assert.Equal(["hold", "find by id"], _bench.Accounts.Calls);
        Assert.Equal(["begin", "hold", "commit"], _sessions.Calls);
    }

    [Fact]
    public async Task ASessionEndedMeanwhileOutranksTheOutcomeAndRollsBack()
    {
        _sessions.Active = false;

        Assert.Null(await Means(_person).HandleAsync(TestContext.Current.CancellationToken));
        Assert.Null(await new EndCurrentSessionHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));
        Assert.Null(await new EndOtherSessionsHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["begin", "hold", "roll back", "begin", "end", "roll back", "begin", "end others", "roll back"], _sessions.Calls);
    }

    /// <summary>BP002-R12: a pending recovery refuses neither the reading of the means nor the endings; they do not read it.</summary>
    [Fact]
    public async Task APendingRecoveryRefusesNeitherTheMeansNorTheEndings()
    {
        _recoveries.PendingFrom = 1;

        Assert.NotNull(await Means(_person).HandleAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(await new EndCurrentSessionHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(await new EndOtherSessionsHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["begin", "hold", "commit", "begin", "end", "commit", "begin", "end others", "commit"], _sessions.Calls);
    }

    /// <summary>An ending holds the account for a change, and its ending is the only step on the sessions.</summary>
    [Fact]
    public async Task AnEndingReplacesTheReadOfTheSession()
    {
        Assert.NotNull(await new EndCurrentSessionHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(await new EndOtherSessionsHandler(new FakeCaller(_person), _bench.Accounts, _sessions, _recoveries).HandleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["hold for change", "hold for change"], _bench.Accounts.Calls);
        Assert.Equal(["begin", "end", "commit", "begin", "end others", "commit"], _sessions.Calls);
    }

    [Fact]
    public async Task AnAccountThatNoLongerExistsHasNoSession()
    {
        var gone = _person with { Account = AccountId.New(SignInWithCodeBench.Start) };

        Assert.Null(await Means(gone).HandleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(["hold"], _bench.Accounts.Calls);
        Assert.Equal(["begin", "roll back"], _sessions.Calls);
    }

    [Fact]
    public async Task WithoutACallerNothingRuns()
    {
        Assert.Null(await Means(null).HandleAsync(TestContext.Current.CancellationToken));

        Assert.Empty(_bench.Accounts.Calls);
        Assert.Empty(_sessions.Calls);
    }

    /// <summary>
    /// contract.md §3.2: each contact's kind, value and whether it is confirmed, and no factor, with the host's
    /// JSON names.
    /// </summary>
    [Fact]
    public async Task TheMeansAreTheContacts()
    {
        var means = await Means(_person).HandleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"contacts":[{"kind":"phone","value":"+2250747318432","confirmed":true},{"kind":"email","value":"awa@example.ci","confirmed":true}],"factor":null,"recovery":null}""",
            JsonSerializer.Serialize(MeansResponse.Of(means!), Json));
    }

    /// <summary>contract.md §3.2 (#278): the factor, read under the account's row, by how many of its codes remain.</summary>
    [Fact]
    public async Task TheMeansReportTheFactorsRemainingCodes()
    {
        _factors.Remaining[_person.Account] = 7;

        var means = await Means(_person).HandleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["hold", "find by id"], _bench.Accounts.Calls);
        Assert.Equal(["remaining"], _factors.Calls);
        Assert.EndsWith(
            ""","factor":{"codesRemaining":7},"recovery":null}""",
            JsonSerializer.Serialize(MeansResponse.Of(means!), Json),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEndedSessionIsAnswered401WithTheBareChallenge()
    {
        _sessions.Active = false;

        var context = await AnswerAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal("Bearer", context.Response.Headers.WWWAuthenticate.ToString());
        Assert.Equal(0, context.Response.Body.Length);
    }

    /// <summary>A failure is answered 500 with no body, and named by its class only.</summary>
    [Fact]
    public async Task AFailureIsAnswered500AndLoggedByItsClass()
    {
        _sessions.Failure = new InvalidOperationException("awa@example.ci");

        var context = await AnswerAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
        var line = Assert.Single(_bench.Logs.Lines, line => line.Level == LogLevel.Error);
        Assert.Contains(nameof(InvalidOperationException), line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("awa", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClientThatWentAwayIsNotAFailure()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        _sessions.Failure = new OperationCanceledException(aborted.Token);

        await Assert.ThrowsAsync<OperationCanceledException>(() => AnswerAsync(aborted.Token));
        Assert.DoesNotContain(_bench.Logs.Lines, line => line.Level == LogLevel.Error);
    }

    private ReadMeansHandler Means(SignedInPerson? person) => new(new FakeCaller(person), _bench.Accounts, _sessions, _recoveries, _factors);

    private async Task<HttpContext> AnswerAsync(CancellationToken requestAborted)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILoggerFactory>(_bench.Logs);
        services.AddSingleton(Means(_person));
        await using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider, RequestAborted = requestAborted };
        context.Response.Body = new MemoryStream();

        var result = await SignedInEndpoint.AnswerAsync<ReadMeansHandler, AccountMeans>(
            context, "ReadMeans", static _ => TypedResults.NoContent());
        await result.ExecuteAsync(context);

        return context;
    }

    private sealed class FakeCaller(SignedInPerson? person) : ICaller
    {
        public SignedInPerson? Current => person;
    }

    /// <summary>The sessions' store: every call it received, in order, and how each unit of work ended.</summary>
    private sealed class FakeSessions : ISessionStore
    {
        public bool Active { get; set; } = true;

        public Exception? Failure { get; set; }

        public List<string> Calls { get; } = [];

        public Task<string?> SignedInContactAsync(SignedInPerson person, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public async Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(
            Func<CancellationToken, Task<TOutcome?>> operation, Func<TOutcome, bool> rolledBack, CancellationToken cancellationToken = default)
            where TOutcome : class
        {
            Calls.Add("begin");
            if (Failure is not null)
                throw Failure;
            var outcome = await operation(cancellationToken);
            Calls.Add(outcome is null || rolledBack(outcome) ? "roll back" : "commit");
            return outcome;
        }

        public Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default) => AnswerAsync("hold");

        public Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default) => AnswerAsync("end");

        public Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default) => AnswerAsync("end others");

        public Task EndAllAsync(AccountId account, CancellationToken cancellationToken = default) => AnswerAsync("end all");

        private Task<bool> AnswerAsync(string call)
        {
            Calls.Add(call);
            return Task.FromResult(Active);
        }
    }
}
