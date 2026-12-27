using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Server.OpenIddictServerHandlers;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// The end of a session, 30 days after its sign-in (ADR-ARCH-044 decision 4): a handler of OpenIddict's
/// server that sets, at the code exchange, the expiry of the session's first refresh token. Every refresh
/// copies it, the host's server disabling the sliding expiration. At the exchange and at every refresh, it
/// also ends the access token with the session when its own lifetime would end it later (ADR-ARCH-089).
/// </summary>
/// <remarks>
/// <para>
/// The sign-in is the creation of the session's authorization, which <see cref="AuthorizationSignIn"/>
/// writes, read from the store; the 30 days are the refresh token lifetime the host gives its server. OpenIddict 7.9.0's <c>PrepareRefreshTokenPrincipal</c> counts that
/// lifetime from the exchange, and any duration computed before it would be added to its own, later reading
/// of the clock. So this handler runs just after it and replaces the date: no reading of the clock is part
/// of it.
/// </para>
/// <para>
/// A token states its expiry in whole seconds (<c>SetExpirationDate</c>, format <c>r</c>), so the deadline
/// loses the sign-in's fraction of a second: it is never later than the 30 days.
/// </para>
/// <para>
/// The access token's date is OpenIddict's, set earlier by <c>PrepareAccessTokenPrincipal</c> from the
/// token's own lifetime: it is only ever brought forward, so a shorter lifetime stays. OpenIddict computes
/// <c>expires_in</c> from that date, after this handler. An answer without a refresh token is that of an
/// exchange without <c>offline_access</c>, minutes after the sign-in: the session's end is 30 days away.
/// </para>
/// </remarks>
internal sealed class SessionDeadline(IOpenIddictAuthorizationManager authorizations) : IOpenIddictServerHandler<ProcessSignInContext>
{
    /// <summary>The handler's place in OpenIddict's server: before the next of its handlers, 1,000 later, and before any token is generated.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseScopedHandler<SessionDeadline>()
            .SetOrder(PrepareRefreshTokenPrincipal.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token || context.RefreshTokenPrincipal is not { } refreshToken)
            return;

        if (context.Request.IsAuthorizationCodeGrantType())
        {
            var session = refreshToken.GetAuthorizationId()
                ?? throw new InvalidOperationException("The refresh token of a code exchange names no authorization.");
            var authorization = await authorizations.FindByIdAsync(session, context.CancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The authorization of a code exchange is not in the store.");
            var signedInAt = await authorizations.GetCreationDateAsync(authorization, context.CancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The authorization of a code exchange has no creation date.");

            refreshToken.SetExpirationDate(signedInAt + context.Options.RefreshTokenLifetime);
        }

        if (context.AccessTokenPrincipal is not { } accessToken)
            return;

        var sessionEnd = refreshToken.GetExpirationDate()
            ?? throw new InvalidOperationException("The refresh token of a session has no expiry.");
        if (accessToken.GetExpirationDate() is not { } expiry || expiry > sessionEnd)
            accessToken.SetExpirationDate(sessionEnd);
    }
}
