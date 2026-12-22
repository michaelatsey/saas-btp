using System.Net;
using System.Text.RegularExpressions;
using MicroKit.Result;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// ADR-ARCH-057 decision 11: "a signed-in code request concurrent with a sign-in with the same contact" (#289). An
/// account holds P1; the sign-in with P1's code runs through OpenIddict's real server and the signed-in request for a
/// code to P1 through the module's handler, on the same database and the same clock. Both hold P1's challenge (b) before
/// the account's row (e), so they serialize on the challenge, and neither deadlocks nor fails.
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed partial class ContactCodeSignInTests(IdentityDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The sign-in holds the challenge first, up to its commit: it signs in, then the request that waited sends a new code, which signs in too.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ASignInFirstThenTheCodeRequestSendsANewCode()
    {
        await using var server = await SignInServer.StartAsync(database);
        var (p1, person) = await SignedInAsync(server);
        var (gate, delivery) = (new StatementGate(), new KeptCodes());
        using var pool = new NamedPool(database, "code-request-second");
        await using var module = Start(pool, server, person, gate, delivery);
        var code = await CodeToAsync(server, p1);
        var (reached, release) = (NewSignal(), NewSignal());
        server.BeforeCommit = async _ =>
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(Patience, Token);
        };

        var signIn = server.AuthorizeAsync(p1, code);
        await reached.Task.WaitAsync(Patience, Token);
        var request = RequestAsync(module, p1);
        await Rows.WaitingOnALockAsync(database, pool.ApplicationName);
        gate.AssertWaitsOnAChallengeBeforeAnyAccount();
        server.BeforeCommit = null;
        release.SetResult();

        Assert.Equal(HttpStatusCode.Redirect, (await signIn.WaitAsync(Patience, Token)).Status);
        Assert.IsType<ContactCodeAnswer.Sent>(await request.WaitAsync(Patience, Token));
        Assert.Null(server.Failed);
        Assert.Empty(gate.Failed);
        Assert.Equal(["false"], await CodeUsedAsync(database, p1));
        Assert.Equal(HttpStatusCode.Redirect, (await server.AuthorizeAsync(p1, Assert.Single(delivery.Codes))).Status);
        Assert.Equal(["valid", "valid", "valid"], await StatusesAsync(p1));
    }

    /// <summary>
    /// The request holds the challenge and the account first: the sign-in that waited finds its code replaced, is answered as
    /// for an expired one and creates no session; the new code signs in (ADR-ARCH-046 decisions 3 and 4).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ACodeRequestFirstLeavesTheSignInAnExpiredCode()
    {
        var serverGate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, serverGate.AddTo);
        var (p1, person) = await SignedInAsync(server);
        var (gate, delivery) = (new StatementGate(), new KeptCodes());
        using var pool = new NamedPool(database, "code-request-first");
        await using var module = Start(pool, server, person, gate, delivery);
        var code = await CodeToAsync(server, p1);
        var session = gate.PauseBefore("-- saasbtp: hold the session of a signed-in person");

        var request = RequestAsync(module, p1);
        await session.Reached;
        var before = serverGate.Statements.Count;
        var signIn = server.AuthorizeAsync(p1, code);
        await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        serverGate.AssertWaitsOnAChallengeBeforeAnyAccount(before);
        session.Release();

        Assert.IsType<ContactCodeAnswer.Sent>(await request.WaitAsync(Patience, Token));
        Assert.Equal(nameof(SignInWithCodeOutcome.Expired), (await signIn.WaitAsync(Patience, Token)).Body);
        Assert.Null(server.Failed);
        Assert.Empty(gate.Failed);
        Assert.Equal(["valid"], await StatusesAsync(p1));
        Assert.Equal(HttpStatusCode.Redirect, (await server.AuthorizeAsync(p1, Assert.Single(delivery.Codes))).Status);
        Assert.Equal(["valid", "valid"], await StatusesAsync(p1));
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ModuleServices Start(NamedPool pool, SignInServer server, SignedInPerson person, StatementGate gate, KeptCodes delivery) =>
        Module(pool.ConnectionString, server.Clock, configure: services =>
        {
            services.AddSingleton<ICaller>(new NamedCaller(person));
            services.AddSingleton<IMessageDelivery>(delivery);
            gate.AddTo(services);
        });

    /// <summary>An account holding P1, signed in with it.</summary>
    private async Task<(string P1, SignedInPerson Person)> SignedInAsync(SignInServer server)
    {
        var p1 = NewPhone();
        var account = await SeedPhoneAsync(database, p1);
        var signedIn = await server.SignInAsync(p1);
        var token = (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken();
        return (p1, new SignedInPerson(new AccountId(account), Guid.Parse(token.GetClaim("sid").Value)));
    }

    /// <summary>A code to <paramref name="contact"/>, sent long enough after the last and before now for another to be sent.</summary>
    private static async Task<string> CodeToAsync(SignInServer server, string contact)
    {
        server.Clock.Advance(TimeSpan.FromSeconds(61));
        var code = await server.SendCodeAsync(contact);
        server.Clock.Advance(TimeSpan.FromSeconds(61));
        return code;
    }

    /// <summary>The delivered request, without a Turnstile token as for a held contact, in a scope of its own.</summary>
    private static Task<ContactCodeAnswer> RequestAsync(ModuleServices module, string contact) => Task.Run(async () =>
    {
        await using var scope = module.Scope();
        var handler = scope.ServiceProvider.GetRequiredService<RequestContactCodeHandler>();
        var accepted = Assert.IsType<ContactCodeAcceptance.Accepted>(
            await handler.AcceptAsync(contact, null, IPAddress.Parse("203.0.113.89"), Token));
        return await handler.IssueAsync(accepted, Token);
    });

    /// <summary>The status of each session signed in with <paramref name="contact"/>.</summary>
    private async Task<List<string>> StatusesAsync(string contact) =>
        [.. (await SessionsAsync(database, contact)).Select(row => row.Split('|')[2])];

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex Digits();

    /// <summary>Accepts each message and keeps the code it carries.</summary>
    private sealed class KeptCodes : IMessageDelivery
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _codes = new();

        public IReadOnlyList<string> Codes => [.. _codes];

        public Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken)
        {
            _codes.Enqueue(Digits().Match(NoticeBench.Renderer.Sms(message).Text).Value);
            return Task.FromResult(Result<SentMessage>.Success(new SentMessage($"kept-{Guid.NewGuid():N}")));
        }
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller(SignedInPerson person) : ICaller
    {
        public SignedInPerson? Current => person;
    }
}
