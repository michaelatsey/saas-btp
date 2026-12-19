using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// The sign-in of an authorization request: the code checked by <see cref="SignInWithCodeHandler"/>, then,
/// once the person is signed in, their session's authorization created and the principal that carries it
/// returned for OpenIddict's server to issue its authorization code on (ADR-ARCH-059 decision 4).
/// </summary>
/// <remarks>
/// <para>
/// It runs in the authorization request's unit of work, which it never opens. The sign-in locks the
/// contact's challenge (b), then the account (e); the authorization (g) and OpenIddict's code (f) are
/// inserted after them, the exception ADR-ARCH-059 decision 4 states. All of it commits together or not
/// at all.
/// </para>
/// <para>
/// It writes what the sign-in changed after <b>every</b> answer, the ones that sign nobody in included: a
/// wrong code's count and a lock are written though the person stays on the page. A transaction that commits
/// without that write would lose them. An account the sign-in created is already written then
/// (<see cref="ISignInAccountStore"/>), its code's use not yet.
/// </para>
/// <para>
/// The session's identifier, <c>sid</c>, is the authorization's. OpenIddict creates an authorization of its
/// own for a principal that names none, so the principal names this one.
/// </para>
/// <para>
/// A sign-in that creates the account (#319, ADR-ARCH-073) creates the same authorization, its creation
/// authorization, and returns it with the account instead of a principal: nothing is signed in to OpenIddict
/// and that authorization never holds a token. <see cref="CompleteCreationAsync"/> ends the creation flow.
/// </para>
/// </remarks>
internal sealed class AuthorizationSignIn(
    SignInWithCodeHandler handler,
    ITransactionalUnitOfWork unitOfWork,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IAccountRepository accounts,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizationStore,
    TimeProvider clock)
{
    /// <summary>
    /// The authorization's property that holds the normalized value of the contact the session was signed
    /// in with (contract.md §2). A value the account no longer holds is a contact no longer held.
    /// </summary>
    public const string ContactProperty = "contact";

    /// <summary>The session's identifier, the authorization's.</summary>
    public const string SessionClaim = "sid";

    /// <summary>A JSON boolean: the account holds a confirmed contact (ADR-ARCH-043 decision 1).</summary>
    public const string ContactConfirmedClaim = "contact_confirmed";

    /// <summary>Signs in with <paramref name="contact"/> and <paramref name="code"/> for the client's authorization request.</summary>
    /// <param name="request">The authorization request, already validated by OpenIddict's server.</param>
    /// <param name="contact">The contact as entered.</param>
    /// <param name="code">The code as entered.</param>
    /// <param name="answer">The person's answer to the creation question, when it was asked.</param>
    /// <param name="issuedAt">
    /// The sending instant of the code the sign-in pages' flow was issued for, or null to skip that check
    /// (<see cref="SignInWithCodeHandler"/>).
    /// </param>
    /// <param name="cancellationToken">Cancels the sign-in.</param>
    /// <returns>The answer to give the person, or the principal to sign in.</returns>
    public async Task<AuthorizationSignInResult> SignInAsync(
        OpenIddictRequest request, string? contact, string? code, CreationAnswer answer, DateTimeOffset? issuedAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var outcome = await handler.HandleAsync(contact, code, answer, issuedAt, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        if (outcome is not SignInWithCodeOutcome.SignedIn signedIn)
            return new AuthorizationSignInResult.Answered(outcome);

        var account = signedIn.Account.Value.ToString("D", CultureInfo.InvariantCulture);
        var session = await CreateAuthorizationAsync(request, account, signedIn.Contact.NormalizedValue, cancellationToken).ConfigureAwait(false);
        return signedIn.Created
            ? new AuthorizationSignInResult.Created(new SignedInPerson(signedIn.Account, Guid.Parse(session)))
            : new AuthorizationSignInResult.Completed(Principal(request, account, session));
    }

    /// <summary>
    /// Whether <paramref name="person"/>'s creation authorization is open: valid and the account's, read without a
    /// lock (#319, ADR-ARCH-073). The finish decides again under its lock.
    /// </summary>
    public async Task<bool> IsCreationOpenAsync(SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);
        var open = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: read whether a creation authorization is open
            select a.id as "Value" from identity.authorizations a
            where a.id = {person.Session} and a.subject = {Subject(person)} and a.status = {Statuses.Valid}
            """,
            cancellationToken).ConfigureAwait(false);
        return open.Count == 1;
    }

    /// <summary>
    /// Ends the creation flow of <paramref name="person"/> for the client's authorization request (#319,
    /// ADR-ARCH-073): the account's row (e) <c>for share</c>, as a sign-in holds it, then the creation authorization
    /// (g) <c>for update</c>; when it is valid, the account's, the request's client's and less than
    /// <see cref="SignInFlow.Lifetime"/> old, it is revoked and the session's authorization created as a sign-in
    /// creates it, with the contact the account was created with (contract.md §2). Both are new rows or rows held:
    /// the exception ADR-ARCH-059 decision 4 makes for a sign-in. A replayed or concurrent finish waits for the
    /// lock, then finds the creation authorization revoked.
    /// </summary>
    /// <returns>The session's principal to sign in, or null when the creation authorization is no longer open.</returns>
    public async Task<ClaimsPrincipal?> CompleteCreationAsync(
        OpenIddictRequest request, SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(person);

        if (!await accounts.HoldAsync(person.Account, cancellationToken).ConfigureAwait(false))
            return null;

        var held = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: hold a creation authorization
            select a.id as "Value" from identity.authorizations a where a.id = {person.Session} for update of a
            """,
            cancellationToken).ConfigureAwait(false);
        if (held.Count != 1)
            return null;

        var authorization = await authorizations.FindByIdAsync(person.Session.ToString("D"), cancellationToken).ConfigureAwait(false);
        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The client of a validated authorization request is not registered.");
        var applicationId = await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false);
        var account = Subject(person);
        if (authorization is null
            || await authorizations.GetStatusAsync(authorization, cancellationToken).ConfigureAwait(false) != Statuses.Valid
            || await authorizations.GetSubjectAsync(authorization, cancellationToken).ConfigureAwait(false) != account
            || await authorizations.GetApplicationIdAsync(authorization, cancellationToken).ConfigureAwait(false) != applicationId
            || await authorizations.GetCreationDateAsync(authorization, cancellationToken).ConfigureAwait(false) is not { } created
            || clock.GetUtcNow() - created >= SignInFlow.Lifetime
            || (await authorizations.GetPropertiesAsync(authorization, cancellationToken).ConfigureAwait(false))
                .GetValueOrDefault(ContactProperty) is not { ValueKind: JsonValueKind.String } contact)
            return null;

        // The store IdentityModule registers in place of OpenIddict's: its one statement, on the row held.
        if (await ((IdentityAuthorizationStore)authorizationStore).RevokeByIdsAsync([person.Session.ToString("D")], cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("A creation authorization held for update could not be revoked.");

        var session = await CreateAuthorizationAsync(request, account, contact.GetString()!, cancellationToken).ConfigureAwait(false);
        return Principal(request, account, session);
    }

    /// <summary>The session's authorization, a new row: its identifier.</summary>
    private async Task<string> CreateAuthorizationAsync(
        OpenIddictRequest request, string account, string normalizedContact, CancellationToken cancellationToken)
    {
        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The client of a validated authorization request is not registered.");

        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false),
            CreationDate = clock.GetUtcNow(),
            Status = Statuses.Valid,
            Subject = account,
            Type = AuthorizationTypes.AdHoc,
        };
        descriptor.Scopes.UnionWith(request.GetScopes());
        descriptor.Properties[ContactProperty] = JsonSerializer.SerializeToElement(normalizedContact);

        var authorization = await authorizations.CreateAsync(descriptor, cancellationToken).ConfigureAwait(false);
        return (await authorizations.GetIdAsync(authorization, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>The principal of a session, the same for a sign-in and for the end of a creation: no claim tells them apart.</summary>
    private static ClaimsPrincipal Principal(OpenIddictRequest request, string account, string session)
    {
        var scopes = request.GetScopes();

        // Signing in with a contact's code confirms that contact, so the claim is true for every session.
        // A claim without the access token's destination is left out of that token.
        var identity = new ClaimsIdentity(authenticationType: nameof(AuthorizationSignIn))
            .SetClaim(Claims.Subject, account)
            .SetClaim(SessionClaim, session)
            .SetClaim(ContactConfirmedClaim, true);
        identity.SetDestinations(static _ => [Destinations.AccessToken]);

        return new ClaimsPrincipal(identity)
            .SetScopes(scopes)
            .SetAuthorizationId(session);
    }

    private static string Subject(SignedInPerson person) => person.Account.Value.ToString("D", CultureInfo.InvariantCulture);
}

/// <summary>What a code entered during an authorization request comes to.</summary>
internal abstract record AuthorizationSignInResult
{
    private AuthorizationSignInResult()
    {
    }

    /// <summary>Nobody is signed in: the answer the sign-in pages give the person.</summary>
    /// <param name="Outcome">The sign-in's outcome, never <see cref="SignInWithCodeOutcome.SignedIn"/>.</param>
    internal sealed record Answered(SignInWithCodeOutcome Outcome) : AuthorizationSignInResult;

    /// <summary>The account was created: its creation authorization, nothing signed in to OpenIddict (#319).</summary>
    /// <param name="Person">The account and its creation authorization.</param>
    internal sealed record Created(SignedInPerson Person) : AuthorizationSignInResult;

    /// <summary>The person is signed in: the principal to sign in with OpenIddict's server scheme.</summary>
    /// <param name="Principal">The session's principal.</param>
    internal sealed record Completed(ClaimsPrincipal Principal) : AuthorizationSignInResult;
}
