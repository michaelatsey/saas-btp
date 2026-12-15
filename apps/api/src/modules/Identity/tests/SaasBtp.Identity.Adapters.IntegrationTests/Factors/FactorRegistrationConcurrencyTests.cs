using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Factors;

/// <summary>
/// ADR-ARCH-057 decision 11: "a correct sign-in with a contact concurrent with a signed-in operation proving it
/// (... registering the factor)". An account holds P1 and E1; the sign-in with P1 runs through OpenIddict's real
/// server and the registration, with codes for E1 and P1, through the module's handler, on the same database and
/// the same clock, with the same code of P1: whichever holds P1's code challenge first uses the code, the other is
/// answered as for an expired code, and neither deadlocks (no 40P01) nor fails (no error logged) (#278).
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class FactorRegistrationConcurrencyTests(IdentityDatabase database)
{
    /// <summary>The sign-in holds the challenge first: the registration waits for it, then finds the code used.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ASignInFirstLeavesTheRegistrationAnExpiredCode()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await SignInServer.StartAsync(database, logs: logs);
        var (p1, e1, person) = await SignedInAsync(server);
        var caller = new NamedCaller(person);
        var connectionString = Rows.Named(database, "factor-registration");
        await using var module = Module(connectionString, server.Clock, logs, services => services.AddSingleton<ICaller>(caller));
        server.Clock.Advance(TimeSpan.FromSeconds(61));
        var (code, e1Code) = (await server.SendCodeAsync(p1), await server.SendCodeAsync(e1));
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        server.Completed = async () =>
        {
            reached.TrySetResult();
            await release.Task;
        };

        var signIn = server.AuthorizeAsync(p1, code);
        await reached.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        var registration = RegisterAsync(module, (e1, e1Code), (p1, code));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(connectionString));
        release.SetResult();

        Assert.Equal(HttpStatusCode.Redirect, (await signIn).Status);
        Assert.IsType<RegisterFactorOutcome.Expired>(await registration);
        Assert.Equal(["0"], await FactorsAsync(person.Account));
        Assert.Equal(["false"], await CodeUsedAsync(database, e1));
        NoDeadlockNorError(logs);
    }

    /// <summary>The registration holds the challenge first, up to its commit: the sign-in waits for it, then finds the code used.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ARegistrationFirstLeavesTheSignInAnExpiredCode()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await SignInServer.StartAsync(database, logs: logs);
        var (p1, e1, person) = await SignedInAsync(server);
        var caller = new NamedCaller(person);
        var gate = new StatementGate();
        var connectionString = Rows.Named(database, "factor-registration");
        await using var module = Module(connectionString, server.Clock, logs, services =>
        {
            services.AddSingleton<ICaller>(caller);
            gate.AddTo(services);
        });
        server.Clock.Advance(TimeSpan.FromSeconds(61));
        var (code, e1Code) = (await server.SendCodeAsync(p1), await server.SendCodeAsync(e1));
        var writing = gate.PauseBefore("INSERT INTO identity.factors ");

        var registration = RegisterAsync(module, (e1, e1Code), (p1, code));
        await writing.Reached;
        var signIn = server.AuthorizeAsync(p1, code);
        await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        writing.Release();

        Assert.Equal(10, Assert.IsType<RegisterFactorOutcome.Registered>(await registration).Codes.Count);
        Assert.Equal(nameof(SignInWithCodeOutcome.Expired), (await signIn).Body);
        Assert.Equal(["1"], await FactorsAsync(person.Account));
        Assert.Equal(["true"], await CodeUsedAsync(database, e1));
        Assert.Empty(gate.Failed);
        NoDeadlockNorError(logs);
    }

    /// <summary>An account holding P1 and E1, signed in with P1, and its person: the account and the session.</summary>
    private async Task<(string P1, string E1, SignedInPerson Person)> SignedInAsync(SignInServer server)
    {
        var (p1, e1) = (NewPhone(), NewEmail());
        await IdentityAccounts.SeedAsync(
            database.Identity, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1), new SeededContact("email", e1, e1.ToUpperInvariant()));
        var signedIn = await server.SignInAsync(p1);
        var token = (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken();
        return (p1, e1, new SignedInPerson(new AccountId(Guid.Parse(token.Subject)), Guid.Parse(token.GetClaim("sid").Value)));
    }

    /// <summary>Registers the factor with <paramref name="pairs"/>, in their order, in a scope of its own.</summary>
    private static Task<RegisterFactorOutcome?> RegisterAsync(ModuleServices module, params (string Contact, string Code)[] pairs) =>
        Task.Run(async () =>
        {
            await using var scope = module.Scope();
            return await scope.ServiceProvider.GetRequiredService<RegisterFactorHandler>().RegisterAsync(
                [.. pairs.Select(pair => new ReceivedContactCode(pair.Contact, pair.Code))],
                TestContext.Current.CancellationToken,
                TestContext.Current.CancellationToken);
        });

    /// <summary>
    /// Neither side deadlocked (PostgreSQL's 40P01) nor logged an error. The notices' send after a registration
    /// is left out: the module here has no delivery provider configured, so each send fails and is logged by the
    /// notices, after the commit and outside the race.
    /// </summary>
    private static void NoDeadlockNorError(CapturingLoggerProvider logs)
    {
        Assert.Empty(logs.Entries
            .Where(entry => entry.Level >= LogLevel.Error && !entry.Category.StartsWith("SaasBtp.Identity.Adapters.Notices.", StringComparison.Ordinal))
            .Select(entry => $"{entry.Category}: {entry.Message}"));
        Assert.DoesNotContain(
            logs.Entries, entry => entry.AllText.Contains("40P01", StringComparison.Ordinal));
    }

    private Task<List<string>> FactorsAsync(AccountId account) =>
        database.ReadAsSuperuserAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account.Value));

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller(SignedInPerson person) : ICaller
    {
        public SignedInPerson? Current => person;
    }
}
