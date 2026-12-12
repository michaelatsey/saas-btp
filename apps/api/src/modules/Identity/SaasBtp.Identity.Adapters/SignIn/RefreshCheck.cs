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
/// The first reads of a refresh (ADR-ARCH-057 decision 5): its session and its account, without a lock,
/// before its refresh token is redeemed. A refresh whose session has ended or whose account no longer
/// exists is refused <c>invalid_grant</c> with nothing redeemed. What ends between these reads and the
/// redemption is <see cref="SessionCheck"/>'s to refuse, under a lock.
/// </summary>
/// <remarks>
/// ADR-ARCH-057 decision 5 writes these reads in the endpoint's pass-through. They run in OpenIddict's
/// server instead, in the same transaction and at the same place in the order, just before
/// <c>RedeemTokenEntry</c>, since the host calls nothing of the module but its entry point (ADR-ARCH-034 §2).
/// </remarks>
internal sealed class RefreshCheck(
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ILogger<RefreshCheck> logger) : IOpenIddictServerHandler<ProcessSignInContext>
{
    /// <summary>The handler's place in OpenIddict's server: between two of its handlers, 1,000 apart.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseScopedHandler<RefreshCheck>()
            .SetOrder(RedeemTokenEntry.Descriptor.Order - 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token || !context.Request.IsRefreshTokenGrantType())
            return;

        if (SessionCheck.Presented(context) is not var (session, account))
        {
            SessionCheck.Refuse(context, logger, "no session");
            return;
        }

        var found = await sql.SqlQueryAsync<bool>(
            $"""
            -- saasbtp: read the session of a refresh
            select exists (select 1 from identity.accounts u where u.id = {account}) as "Value"
            from identity.authorizations a
            where a.id = {session} and a.status = {Statuses.Valid}
            """,
            context.CancellationToken).ConfigureAwait(false);
        if (found is not [true])
            SessionCheck.Refuse(context, logger, found.Count == 0 ? "session not valid" : "no account");
    }
}
