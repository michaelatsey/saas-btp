using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using OpenIddict.Abstractions;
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
/// without that write would lose them.
/// </para>
/// <para>
/// The session's identifier, <c>sid</c>, is the authorization's. OpenIddict creates an authorization of its
/// own for a principal that names none, so the principal names this one.
/// </para>
/// </remarks>
internal sealed class AuthorizationSignIn(
    SignInWithCodeHandler handler,
    ITransactionalUnitOfWork unitOfWork,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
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

        return outcome is SignInWithCodeOutcome.SignedIn signedIn
            ? new AuthorizationSignInResult.Completed(await CreateSessionAsync(request, signedIn, cancellationToken).ConfigureAwait(false))
            : new AuthorizationSignInResult.Answered(outcome);
    }

    private async Task<ClaimsPrincipal> CreateSessionAsync(
        OpenIddictRequest request, SignInWithCodeOutcome.SignedIn signedIn, CancellationToken cancellationToken)
    {
        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The client of a validated authorization request is not registered.");

        var account = signedIn.Account.Value.ToString("D", CultureInfo.InvariantCulture);
        var scopes = request.GetScopes();
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false),
            CreationDate = clock.GetUtcNow(),
            Status = Statuses.Valid,
            Subject = account,
            Type = AuthorizationTypes.AdHoc,
        };
        descriptor.Scopes.UnionWith(scopes);
        descriptor.Properties[ContactProperty] = JsonSerializer.SerializeToElement(signedIn.Contact.NormalizedValue);

        var authorization = await authorizations.CreateAsync(descriptor, cancellationToken).ConfigureAwait(false);
        var session = await authorizations.GetIdAsync(authorization, cancellationToken).ConfigureAwait(false);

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

    /// <summary>The person is signed in: the principal to sign in with OpenIddict's server scheme.</summary>
    /// <param name="Principal">The session's principal.</param>
    internal sealed record Completed(ClaimsPrincipal Principal) : AuthorizationSignInResult;
}
