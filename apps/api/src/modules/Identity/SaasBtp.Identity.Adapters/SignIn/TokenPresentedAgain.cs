using MicroKit.Persistence.Abstractions;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// Ends the session of a redeemed refresh token or authorization code presented again (ADR-ARCH-044 decision
/// 3, ADR-ARCH-061 decisions 7 and 8): a handler of OpenIddict's server on a refused token request. OpenIddict
/// 7.9.0 leaves the authorization valid, which is what <c>identity.session_is_active</c> reads; this handler
/// revokes it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SessionsToEnd"/> names the authorizations: of a refresh token reused beyond the leeway, of a
/// replayed code (<c>ValidateTokenEntry</c>, which has then revoked the tokens), and of a code whose second
/// exchange raced the first (<c>RedeemTokenEntry</c>, which revokes nothing). Both refusals reach this event
/// before OpenIddict writes its answer.
/// </para>
/// <para>
/// It revokes them in the request's unit of work, after the tokens: (f), then one row of (g)
/// <c>for update</c>, taken last (ADR-ARCH-057 decision 5, ADR-ARCH-061 decision 2). The tokens and the
/// authorization commit together.
/// </para>
/// <para>
/// When a recorded statement did not complete, it throws instead and sends nothing: MicroKit's unit of work
/// rolls back on an exception, so the request never commits after a failure that OpenIddict caught. It
/// catches nothing either. The request is then answered 500, and <see cref="SessionEndingAfterFailure"/>
/// ends the sessions recorded.
/// </para>
/// <para>
/// ADR-ARCH-061 decision 8 writes this revocation in the host's unit of work middleware. It is here because
/// the record and the stores are the module's own (ADR-ARCH-034 §2); the transaction, the locks and their
/// order are those decided.
/// </para>
/// </remarks>
internal sealed class TokenPresentedAgain(
    SessionsToEnd sessions,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizations) : IOpenIddictServerHandler<ProcessErrorContext>
{
    /// <summary>The handler's place in OpenIddict's server: before its first, so that no answer is written yet.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessErrorContext>()
            .UseScopedHandler<TokenPresentedAgain>()
            .SetOrder(int.MinValue + 50_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessErrorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token)
            return;

        if (sessions.Failure is { } failure)
            throw new PersistenceException("A statement of the token request did not complete: its unit of work does not commit.", failure);

        // The store IdentityModule registers in place of OpenIddict's: revoking by identifier is its own.
        await ((IdentityAuthorizationStore)authorizations)
            .RevokeValidByIdsAsync(sessions.Authorizations, context.CancellationToken).ConfigureAwait(false);
    }
}
