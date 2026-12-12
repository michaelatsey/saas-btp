using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.Persistence;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Server.OpenIddictServerHandlers;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// The session and the account of a token request, checked in the transaction that issues its tokens
/// (ADR-ARCH-059 decisions 4 and 14, ADR-ARCH-044 decision 4): a handler of OpenIddict's server, for the
/// code exchange and the refresh.
/// </summary>
/// <remarks>
/// <para>
/// It runs after OpenIddict's <c>RedeemTokenEntry</c>, which redeems the presented code or refresh token
/// (f), and before its <c>RestoreInternalClaims</c>, hence before any token is generated: the lock order
/// (f) then (g) of ADR-ARCH-057 decision 5. OpenIddict checks the authorization's status earlier, without
/// a lock, so a session revoked since is only seen here.
/// </para>
/// <para>
/// The authorization is taken <c>for share</c>: a request that holds it first keeps its session until it
/// commits, since whatever revokes the session waits (<see cref="Scheduling.UnredeemedAuthorizationRevocation"/>,
/// which then reads the code redeemed, among them); one that finds it revoked is refused, in OAuth 2.0's
/// format. The account is read once that lock is held, and is not locked.
/// </para>
/// <para>
/// A refresh states <c>contact_confirmed</c> as of its own issuance (ADR-ARCH-043 decision 1.5): whether the
/// account holds a contact now, every row of <c>identity.contacts</c> being a confirmed one. A code exchange
/// keeps what <see cref="AuthorizationSignIn"/> stated at the sign-in, at most a code's lifetime before.
/// </para>
/// <para>
/// The session and the account are those of the presented token, from the principal OpenIddict authenticated
/// it into, not those of the principal the endpoint signs in. A refresh is refused earlier, by
/// <see cref="RefreshCheck"/>, when its session or its account is already gone.
/// </para>
/// </remarks>
internal sealed partial class SessionCheck(
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ILogger<SessionCheck> logger) : IOpenIddictServerHandler<ProcessSignInContext>
{
    /// <summary>The description of a refused code exchange, which no check of OpenIddict gives.</summary>
    public const string CodeRefusal = "The session of the authorization code is no longer active.";

    /// <summary>The description of a refused refresh, which no check of OpenIddict gives.</summary>
    public const string RefreshRefusal = "The session of the refresh token is no longer active.";

    /// <summary>The handler's place in OpenIddict's server: between two of its handlers, 1,000 apart.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseScopedHandler<SessionCheck>()
            .SetOrder(RedeemTokenEntry.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token
            || !(context.Request.IsAuthorizationCodeGrantType() || context.Request.IsRefreshTokenGrantType()))
        {
            return;
        }

        if (Presented(context) is not var (session, account))
        {
            Refuse(context, logger, "no session");
            return;
        }

        var cancellationToken = context.CancellationToken;
        var statuses = await sql.SqlQueryAsync<string>(
            $"""
            -- saasbtp: check the session of a token request
            select coalesce(a.status, '') as "Value" from identity.authorizations a
            where a.id = {session}
            for share of a
            """,
            cancellationToken).ConfigureAwait(false);
        if (statuses is not [Statuses.Valid])
        {
            Refuse(context, logger, "session not valid");
            return;
        }

        var accounts = await sql.SqlQueryAsync<bool>(
            $"""
            select exists (select 1 from identity.contacts c where c.account_id = u.id) as "Value"
            from identity.accounts u where u.id = {account}
            """,
            cancellationToken).ConfigureAwait(false);
        if (accounts is not [var contactConfirmed])
        {
            Refuse(context, logger, "no account");
            return;
        }

        if (!context.Request.IsRefreshTokenGrantType())
            return;

        // SetClaim replaces the claim, its destination included: without the access token's, it is left out of it.
        context.Principal!.SetClaim(AuthorizationSignIn.ContactConfirmedClaim, contactConfirmed);
        foreach (var claim in context.Principal!.FindAll(AuthorizationSignIn.ContactConfirmedClaim))
            claim.SetDestinations(Destinations.AccessToken);
    }

    /// <summary>The session and the account of the code or the refresh token the request presented.</summary>
    internal static (Guid Session, Guid Account)? Presented(ProcessSignInContext context)
    {
        var authenticated = context.Transaction.GetProperty<ProcessAuthenticationContext>(typeof(ProcessAuthenticationContext).FullName!);
        var token = context.Request.IsRefreshTokenGrantType() ? authenticated?.RefreshTokenPrincipal : authenticated?.AuthorizationCodePrincipal;

        return Guid.TryParse(token?.GetAuthorizationId(), out var session) && Guid.TryParse(token?.GetClaim(Claims.Subject), out var account)
            ? (session, account)
            : null;
    }

    internal static void Refuse(ProcessSignInContext context, ILogger logger, string @class)
    {
        var refresh = context.Request.IsRefreshTokenGrantType();
        Refused(logger, refresh ? "Refresh" : "Code exchange", @class);
        context.Reject(Errors.InvalidGrant, refresh ? RefreshRefusal : CodeRefusal);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Grant} refused: {Class}")]
    private static partial void Refused(ILogger logger, string grant, string @class);
}
