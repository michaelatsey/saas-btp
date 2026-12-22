using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The removal of a contact (#277) and a sign-in with the same contact's code at the same time, both as the
/// module delivers them: the removal's handler with a caller the test names, the sign-in through the module's
/// code sign-in. Both hold the contact's challenge first (ADR-ARCH-057 decision 5, class (b)), so they serialize.
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class ContactRemovalSignInTests(IdentityDatabase database)
{
    /// <summary>
    /// The removal of E1 holds E1's challenge and waits on the account's row; a sign-in with E1's same code waits
    /// on the challenge. Released, the removal removes E1 and uses the code; the sign-in is then answered as an
    /// expired code: no account created for E1, no deadlock and no failure, the account holding P1 alone, and the
    /// "Contact removed" notice recorded once to each contact held before.
    /// </summary>
    [Fact]
    public async Task ASignInWithTheCodeOfAContactBeingRemovedIsAnsweredAsAnExpiredCode()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var caller = new NamedCaller();
        await using var server = await SignInServer.StartAsync(database);
        using var pool = new NamedPool(database, "removal-meets-sign-in");
        await using var module = Module(pool.ConnectionString, server.Clock, configure: services => services.AddSingleton<ICaller>(caller));
        var (p1, e1) = (NewPhone(), NewEmail());
        var account = await SeedPhoneAsync(database, p1, e1);
        var signedIn = await server.SignInAsync(p1);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        caller.Person = new SignedInPerson(new AccountId(account), Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value));
        var code = await server.SendCodeAsync(e1);

        Task<RemoveContactOutcome?> removal;
        Task<AuthorizationAnswer> signIn;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", account));
            removal = RemoveAsync(module, e1, code);
            await Rows.WaitingOnALockAsync(database, pool.ApplicationName);
            signIn = server.AuthorizeAsync(e1, code);
            await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        }

        Assert.IsType<RemoveContactOutcome.Removed>(await removal.WaitAsync(Patience, cancellationToken));
        var answer = await signIn.WaitAsync(Patience, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(nameof(SignInWithCodeOutcome.Expired), answer.Body);
        Assert.Null(server.Failed);
        Assert.Empty(await AccountsAsync(database, e1));
        Assert.Equal([account.ToString()], await database.ReadAsSuperuserAsync(
            "select account_id::text from identity.contacts where normalized_value = @value", ("value", p1)));
        Assert.Equal([p1], await database.ReadAsSuperuserAsync(
            "select value from identity.contacts where account_id = @id", ("id", account)));
        Assert.Equal(["true"], await CodeUsedAsync(database, e1));
        Assert.Equal(
            new[] { "contact_removed|" + p1, "contact_removed|" + e1 }.Order(StringComparer.Ordinal),
            await database.ReadAsSuperuserAsync(
                "select kind || '|' || recipient_value from identity.notices where account_id = @id order by kind || '|' || recipient_value collate \"C\"", ("id", account)));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 11, the sign-in first (#289): it holds E1's challenge and the account's row up to its commit,
    /// its session and OpenIddict's code written; the removal of E1 with the same code waits on the challenge. Released, the
    /// sign-in signs in and uses the code; the removal is then answered as an expired code: no deadlock and no failure, E1
    /// still held, nobody notified.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ASignInFirstLeavesTheRemovalOfItsContactAnExpiredCode()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var caller = new NamedCaller();
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database);
        using var pool = new NamedPool(database, "sign-in-meets-removal");
        await using var module = Module(pool.ConnectionString, server.Clock, configure: services =>
        {
            services.AddSingleton<ICaller>(caller);
            gate.AddTo(services);
        });
        var (p1, e1) = (NewPhone(), NewEmail());
        var account = await SeedPhoneAsync(database, p1, e1);
        var signedIn = await server.SignInAsync(p1);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        caller.Person = new SignedInPerson(new AccountId(account), Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value));
        var code = await server.SendCodeAsync(e1);
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        server.BeforeCommit = async _ =>
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(Patience, cancellationToken);
        };

        var signIn = server.AuthorizeAsync(e1, code);
        await reached.Task.WaitAsync(Patience, cancellationToken);
        var removal = RemoveAsync(module, e1, code);
        await Rows.WaitingOnALockAsync(database, pool.ApplicationName);
        gate.AssertWaitsOnAChallengeBeforeAnyAccount();
        release.SetResult();

        Assert.Equal(HttpStatusCode.Redirect, (await signIn.WaitAsync(Patience, cancellationToken)).Status);
        Assert.IsType<RemoveContactOutcome.Expired>(await removal.WaitAsync(Patience, cancellationToken));
        Assert.Null(server.Failed);
        Assert.Empty(gate.Failed);
        Assert.Equal([account.ToString()], await AccountsAsync(database, e1));
        Assert.Equal("valid", Assert.Single(await SessionsAsync(database, e1)).Split('|')[2]);
        Assert.Equal(["true"], await CodeUsedAsync(database, e1));
        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select kind from identity.notices where account_id = @id", ("id", account)));
    }

    private static async Task<RemoveContactOutcome?> RemoveAsync(ModuleServices module, string contact, string code)
    {
        await using var scope = module.Scope();
        var cancellationToken = TestContext.Current.CancellationToken;
        return await scope.ServiceProvider.GetRequiredService<RemoveContactHandler>().RemoveAsync(contact, code, cancellationToken, cancellationToken);
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Person { get; set; }

        public SignedInPerson? Current => Person;
    }
}
