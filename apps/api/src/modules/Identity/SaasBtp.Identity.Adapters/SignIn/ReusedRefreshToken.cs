using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// Ends the session of a refresh token reused beyond the leeway (ADR-ARCH-044 decision 3): a handler of
/// OpenIddict's server on the refused refresh. OpenIddict 7.9.0 has then revoked the session's tokens
/// (<c>ValidateTokenEntry</c>) and left its authorization valid, which is what
/// <c>identity.session_is_active</c> reads; this handler revokes it.
/// </summary>
/// <remarks>
/// <para>
/// It revokes the authorizations <see cref="RevokedChains"/> holds, in the request's unit of work, after the
/// tokens: (f), then one row of (g) <c>for update</c>, taken last (ADR-ARCH-057 decision 5, ADR-ARCH-061
/// decision 2). The tokens and the authorization commit together.
/// </para>
/// <para>
/// It catches nothing. OpenIddict catches a failure of the tokens' statement and refuses the request as if
/// it had succeeded; PostgreSQL has then aborted the transaction, so this handler's statement fails, the
/// request is answered 500 and nothing is committed. The token is still redeemed: presented again, it ends
/// the session. A client that disconnects before the commit has the same effect, since the request's unit
/// of work ends with the request.
/// </para>
/// <para>
/// ADR-ARCH-061 decision 8 writes this revocation in the host's unit of work middleware. It is here because
/// the record and the stores are the module's own (ADR-ARCH-034 §2); the transaction, the locks and their
/// order are those decided. That decision's other parts, a replayed authorization code and the ending that
/// survives a failed statement, are #357's, which moves or extends this handler: the authorization of one
/// request is revoked in one place.
/// </para>
/// </remarks>
internal sealed class ReusedRefreshToken(
    RevokedChains revoked,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizations) : IOpenIddictServerHandler<ProcessErrorContext>
{
    /// <summary>The handler's place in OpenIddict's server: before its first, so that no answer is written yet.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessErrorContext>()
            .UseScopedHandler<ReusedRefreshToken>()
            .SetOrder(int.MinValue + 50_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessErrorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token
            || context.Request?.IsRefreshTokenGrantType() is not true
            || revoked.Authorizations.Count == 0)
        {
            return;
        }

        // The store IdentityModule registers in place of OpenIddict's: revoking by identifier is its own.
        await ((IdentityAuthorizationStore)authorizations)
            .RevokeByIdsAsync(revoked.Authorizations, context.CancellationToken).ConfigureAwait(false);
    }
}
