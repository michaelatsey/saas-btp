using System.Net;
using System.Security.Claims;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters.SignIn;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The sign-in's completion through OpenIddict's authorization endpoint (ADR-ARCH-059 decision 4): the
/// session's authorization, its identifier the <c>sid</c>, its contact recorded, in one transaction with
/// the account, the used code and OpenIddict's authorization code.
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class AuthorizationSignInTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_059_Decision4_ASignInCreatesOneAuthorizationWhoseIdentifierIsTheSid()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);

        var signedIn = await server.SignInAsync(contact);

        Assert.StartsWith(SignInServer.RedirectUri + "?", signedIn.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(signedIn.State, signedIn.Query["state"]);
        var session = await SessionAsync(database, contact);
        Assert.Equal([$"{session}|{account}|valid|ad-hoc"], await SessionsAsync(database, contact));
        Assert.Equal(
            [session.ToString()],
            await database.ReadAsSuperuserAsync("select id::text from identity.authorizations where subject = @subject", ("subject", account.ToString())));
        Assert.Equal(
            [$"{SignInServer.ClientId}|offline_access,api,identity,sync|{server.Clock.GetUtcNow():yyyy-MM-dd HH:mm:ss}"],
            await database.ReadAsSuperuserAsync(
                """
                select p.client_id
                  || '|' || (select string_agg(s, ',') from jsonb_array_elements_text(a.scopes::jsonb) s)
                  || '|' || to_char(a.creation_date at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS')
                from identity.authorizations a join identity.applications p on p.id = a.application_id where a.id = @id
                """,
                ("id", session)));
        Assert.Equal([$"{CodeType}|valid"], await TokensAsync(database, session));
        Assert.Equal(["true"], await CodeUsedAsync(database, contact));

        var token = (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken();
        Assert.Equal(account.ToString(), token.Subject);
        Assert.Equal(session.ToString(), token.GetClaim("sid").Value);
        Assert.Equal("true", token.GetClaim("contact_confirmed").Value);
        Assert.True(token.TryGetPayloadValue<bool>("contact_confirmed", out var confirmed) && confirmed);
    }

    /// <summary>The session holds the scopes the client asked for, no more.</summary>
    [Fact]
    public async Task TheSessionHoldsTheScopesOfTheRequest()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        await SeedAsync(database, contact);

        var signedIn = await server.AuthorizeAsync(contact, await server.SendCodeAsync(contact), scope: "offline_access api");

        Assert.Equal("offline_access api", (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken().GetClaim("scope").Value);
    }

    /// <summary>BP002-AC-01's end and INV-ACCESS-01: an account created by this sign-in has no profile.</summary>
    [Fact]
    public async Task INV_ACCESS_01_BP002_AC_02_AnAccountCreatedByTheSignInHoldsTheContactAndHasNoProfile()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        var code = await server.SendCodeAsync(contact);

        var asked = await server.AuthorizeAsync(contact, code);
        Assert.Equal((HttpStatusCode.OK, nameof(SignInWithCodeOutcome.CreationRequired)), (asked.Status, asked.Body));
        Assert.Empty(await AccountsAsync(database, contact));
        Assert.Equal(["false"], await CodeUsedAsync(database, contact));

        var created = await server.AuthorizeAsync(contact, code, CreationAnswer.Confirm);
        Assert.Equal(HttpStatusCode.Redirect, created.Status);
        var account = Assert.Single(await AccountsAsync(database, contact));
        Assert.Equal(
            ["1|$anonymous"],
            await database.ReadAsSuperuserAsync(
                "select (select count(*) from identity.contacts c where c.account_id = a.id) || '|' || a.created_by from identity.accounts a where a.id = @id",
                ("id", Guid.Parse(account))));
        Assert.Equal(account, (await server.ExchangeAsync(created.Code, created.Verifier)).ReadAccessToken().Subject);
        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from access.profiles where user_id = @id", ("id", Guid.Parse(account))));
    }

    /// <summary>The failure count and the lock are written though nobody is signed in (ADR-ARCH-047 decision 1).</summary>
    [Fact]
    public async Task BP002_AC_16_WrongCodesAreCountedAndLockTheContactAcrossRequests()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        await SeedAsync(database, contact);
        var code = await server.SendCodeAsync(contact);
        var wrong = code == "12345678" ? "87654321" : "12345678";

        for (var entry = 1; entry <= 9; entry++)
            Assert.Equal(nameof(SignInWithCodeOutcome.Wrong), (await server.AuthorizeAsync(contact, wrong)).Body);
        Assert.Equal(nameof(SignInWithCodeOutcome.Locked), (await server.AuthorizeAsync(contact, wrong)).Body);
        Assert.Equal(nameof(SignInWithCodeOutcome.Locked), (await server.AuthorizeAsync(contact, code)).Body);

        Assert.Empty(await SessionsAsync(database, contact));
    }

    /// <summary>One challenge a contact (contract.md §9): P1's lock refuses P1 only.</summary>
    [Fact]
    public async Task BP002_AC_18_ALockLeavesTheAccountsOtherContactUsable()
    {
        await using var server = await SignInServer.StartAsync(database);
        var (phone, email) = (NewPhone(), NewEmail());
        var account = await SeedPhoneAsync(database, phone, email);
        var code = await server.SendCodeAsync(phone);
        await LockAsync(server, phone, code);

        var signedIn = await server.SignInAsync(email);

        Assert.Equal([$"{await SessionAsync(database, email)}|{account}|valid|ad-hoc"], await SessionsAsync(database, email));
        Assert.Equal(account.ToString(), (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken().Subject);
        // Signing in with the other contact has not lifted the lock.
        Assert.Equal(nameof(SignInWithCodeOutcome.Locked), (await server.AuthorizeAsync(phone, code)).Body);
        Assert.Empty(await SessionsAsync(database, phone));
    }

    /// <summary>The lock ends after 15 minutes; a new code signs in; the account is unchanged (contract.md §9).</summary>
    [Fact]
    public async Task BP002_AC_20_OnceTheLockIsOverANewCodeSignsInToTheUnchangedAccount()
    {
        await using var server = await SignInServer.StartAsync(database);
        var phone = NewPhone();
        var account = await SeedPhoneAsync(database, phone);
        var before = await AccountRowsAsync(database, account);
        var code = await server.SendCodeAsync(phone);
        await LockAsync(server, phone, code);

        server.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromMicroseconds(1));
        Assert.Equal(nameof(SignInWithCodeOutcome.Locked), (await server.AuthorizeAsync(phone, code)).Body);
        server.Clock.Advance(TimeSpan.FromMicroseconds(1));
        var signedIn = await server.SignInAsync(phone);

        Assert.Equal(account.ToString(), (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken().Subject);
        Assert.Equal(2, before.Count);
        Assert.Equal(before, await AccountRowsAsync(database, account));
    }

    [Fact]
    public async Task BP002_AC_14_TheSameCodeSignsInOnce()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        await SeedAsync(database, contact);
        var code = await server.SendCodeAsync(contact);

        Assert.Equal(HttpStatusCode.Redirect, (await server.AuthorizeAsync(contact, code)).Status);
        Assert.Equal(nameof(SignInWithCodeOutcome.Expired), (await server.AuthorizeAsync(contact, code)).Body);

        Assert.Single(await SessionsAsync(database, contact));
    }

    /// <summary>
    /// One transaction (ADR-ARCH-059 decision 4, Lock order): the request fails at a point where the
    /// account, the used code and the authorization are written, and, at the second point, OpenIddict's own
    /// authorization code too. Nothing of it is kept, and the contact code still signs in.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureAfterTheWritesOfACreationLeavesNothing(bool onceOpenIddictWroteItsCode)
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var contact = NewEmail();
        var code = await server.SendCodeAsync(contact);
        var failure = new InvalidOperationException("The request fails.");
        if (onceOpenIddictWroteItsCode)
            server.BeforeCommit = _ => throw failure;
        else
            server.Completed = () => throw failure;

        var failed = await server.AuthorizeAsync(contact, code, CreationAnswer.Confirm);

        // Another server's sign-in meanwhile, as a class running beside this one writes a code (#513).
        await using (var other = await SignInServer.StartAsync(database))
        {
            var stranger = NewEmail();
            await SeedAsync(database, stranger);
            await other.SignInAsync(stranger);
        }

        Assert.Same(failure, server.Failed);
        Assert.Equal(onceOpenIddictWroteItsCode, gate.Statements.Any(statement => Inserts(statement, "tokens")));
        Assert.Contains(gate.Statements, statement => Inserts(statement, "authorizations"));
        Assert.Equal((HttpStatusCode.InternalServerError, null, ""), (failed.Status, failed.Location, failed.Body));
        Assert.Empty(await AccountsAsync(database, contact));
        Assert.Empty(await SessionsAsync(database, contact));
        Assert.Empty(await CodesWrittenAsync(gate));
        Assert.Equal(["false"], await CodeUsedAsync(database, contact));

        (server.BeforeCommit, server.Completed) = (null, null);
        Assert.Equal(HttpStatusCode.Redirect, (await server.AuthorizeAsync(contact, code, CreationAnswer.Confirm)).Status);
        Assert.Single(await CodesWrittenAsync(gate));
    }

    /// <summary>
    /// Two confirmations at once serialize on the contact's challenge: the second waits, then finds the
    /// code used (contract.md §5, "A creation confirmed twice at once").
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_TwoCreationsConfirmedAtOnceGiveOneAccountAndAnExpiredCode()
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        var code = await server.SendCodeAsync(contact);
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        server.Completed = async () =>
        {
            reached.TrySetResult();
            await release.Task;
        };

        var first = server.AuthorizeAsync(contact, code, CreationAnswer.Confirm);
        await reached.Task.WaitAsync(Scheduling.SchedulerHarness.Patience, TestContext.Current.CancellationToken);
        var second = server.AuthorizeAsync(contact, code, CreationAnswer.Confirm);
        await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        release.SetResult();

        Assert.Equal(HttpStatusCode.Redirect, (await first).Status);
        Assert.Equal(nameof(SignInWithCodeOutcome.Expired), (await second).Body);
        Assert.Single(await AccountsAsync(database, contact));

        // One session; beside it, the creation authorization its end revoked (ADR-ARCH-073 decision 4).
        Assert.Equal(["revoked", "valid"], (await SessionsAsync(database, contact)).Select(row => row.Split('|')[2]).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The end of a creation flow (#319, ADR-ARCH-073 decision 4): only the account's creation authorization,
    /// valid and less than 30 minutes old, is ended, revoked, and replaced by the session's, a new row with the
    /// same contact; another account's, an older one, or one already ended gives nothing and changes nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_073_TheEndOfACreationRevokesOnlyAnOpenCreationAuthorizationOfItsAccountAndCreatesTheSession()
    {
        await using var server = await SignInServer.StartAsync(database);
        var (contact, other) = (NewEmail(), NewEmail());
        var (account, stranger) = (await SeedAsync(database, contact), await SeedAsync(database, other));
        var request = new OpenIddictRequest { ClientId = SignInServer.ClientId, Scope = "offline_access api" };
        var creation = await CreationAuthorizationAsync(server, account, contact);
        var late = await CreationAuthorizationAsync(server, account, contact);
        server.Clock.Advance(TimeSpan.FromMinutes(20));
        var fresh = await CreationAuthorizationAsync(server, account, contact);

        Assert.Null(await CompleteAsync(new SignedInPerson(new AccountId(stranger), creation)));
        server.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(await CompleteAsync(new SignedInPerson(new AccountId(account), late)));
        var principal = await CompleteAsync(new SignedInPerson(new AccountId(account), fresh));
        Assert.Null(await CompleteAsync(new SignedInPerson(new AccountId(account), fresh)));

        var session = Assert.IsType<ClaimsPrincipal>(principal).GetClaim("sid");
        Assert.NotEqual(fresh.ToString(), session);
        Assert.Equal(
            new[] { $"{creation}|{account}|valid|ad-hoc", $"{fresh}|{account}|revoked|ad-hoc", $"{late}|{account}|valid|ad-hoc", $"{session}|{account}|valid|ad-hoc" }.Order(StringComparer.Ordinal),
            (await SessionsAsync(database, contact)).Order(StringComparer.Ordinal));
        Assert.Equal(account.ToString(), principal!.GetClaim(Claims.Subject));

        Task<ClaimsPrincipal?> CompleteAsync(SignedInPerson person) => server.InUnitOfWorkAsync(async services =>
        {
            var completed = await services.GetRequiredService<AuthorizationSignIn>().CompleteCreationAsync(request, person, TestContext.Current.CancellationToken);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
            return completed;
        });
    }

    /// <summary>A creation authorization of <paramref name="account"/>, as a confirmed creation leaves it, created at the server's clock.</summary>
    private static Task<Guid> CreationAuthorizationAsync(SignInServer server, Guid account, string contact) => server.InUnitOfWorkAsync(async services =>
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync((await applications.FindByClientIdAsync(SignInServer.ClientId, cancellationToken))!, cancellationToken),
            CreationDate = server.Clock.GetUtcNow(),
            Status = Statuses.Valid,
            Subject = account.ToString(),
            Type = AuthorizationTypes.AdHoc,
        };
        descriptor.Properties["contact"] = JsonSerializer.SerializeToElement(contact.ToUpperInvariant());
        var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
        var id = await authorizations.GetIdAsync(await authorizations.CreateAsync(descriptor, cancellationToken), cancellationToken);
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken);
        return Guid.Parse(id!);
    });

    /// <summary>Enters wrong codes until the contact is locked; the right one is then refused.</summary>
    private static async Task LockAsync(SignInServer server, string contact, string code)
    {
        var wrong = code == "12345678" ? "87654321" : "12345678";
        for (var entry = 1; entry <= 10; entry++)
            await server.AuthorizeAsync(contact, wrong);
        Assert.Equal(nameof(SignInWithCodeOutcome.Locked), (await server.AuthorizeAsync(contact, code)).Body);
    }

    private static bool Inserts(Statement statement, string table) =>
        statement.Text.Contains($"INSERT INTO identity.{table} ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The authorization codes kept in the database among the tokens the statements of <paramref name="gate"/>'s server
    /// inserted, by identifier: never another test's, which may write some meanwhile (#513).
    /// </summary>
    private Task<List<string>> CodesWrittenAsync(StatementGate gate) =>
        database.ReadAsSuperuserAsync(
            "select id::text from identity.tokens where type = @type and id = any(@inserted)",
            ("type", CodeType),
            ("inserted", gate.Statements
                .Where(statement => Inserts(statement, "tokens"))
                .SelectMany(statement => statement.Parameters)
                .Select(parameter => parameter.Value)
                .OfType<Guid>()
                .ToArray()));
}
