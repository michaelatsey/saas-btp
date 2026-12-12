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
/// The session and the account of a code exchange, checked in the transaction that issues its tokens
/// (ADR-ARCH-059 decisions 4 and 14): a handler of OpenIddict's server, for
/// <c>grant_type=authorization_code</c> only.
/// </summary>
/// <remarks>
/// <para>
/// It runs after OpenIddict's <c>RedeemTokenEntry</c>, which redeems the code (f), and before its
/// <c>RestoreInternalClaims</c>, hence before any token is generated: the lock order (f) then (g) of
/// ADR-ARCH-057 decision 5. OpenIddict checks the authorization's status earlier, without a lock, so a
/// session revoked since is only seen here.
/// </para>
/// <para>
/// The authorization is taken <c>for share</c>: an exchange that holds it first keeps its session, since
/// <see cref="Scheduling.UnredeemedAuthorizationRevocation"/> waits, then reads the code redeemed; one that
/// finds it revoked is refused, in OAuth 2.0's format. The account is read once that lock is held, and is
/// not locked.
/// </para>
/// <para>
/// The session and the account are those of the code, from the principal OpenIddict authenticated it into,
/// not those of the principal the endpoint signs in.
/// </para>
/// </remarks>
internal sealed partial class CodeExchangeCheck(
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ILogger<CodeExchangeCheck> logger) : IOpenIddictServerHandler<ProcessSignInContext>
{
    /// <summary>The refusal's description, which no check of OpenIddict gives.</summary>
    public const string Refusal = "The session of the authorization code is no longer active.";

    /// <summary>The handler's place in OpenIddict's server: between two of its handlers, 1,000 apart.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseScopedHandler<CodeExchangeCheck>()
            .SetOrder(RedeemTokenEntry.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public async ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EndpointType is not OpenIddictServerEndpointType.Token || !context.Request.IsAuthorizationCodeGrantType())
            return;

        var code = context.Transaction.GetProperty<ProcessAuthenticationContext>(typeof(ProcessAuthenticationContext).FullName!)
            ?.AuthorizationCodePrincipal;
        if (!Guid.TryParse(code?.GetAuthorizationId(), out var session) || !Guid.TryParse(code?.GetClaim(Claims.Subject), out var account))
        {
            Refuse(context, "no session");
            return;
        }

        var cancellationToken = context.CancellationToken;
        var statuses = await sql.SqlQueryAsync<string>(
            $"""
            -- saasbtp: check the session of a code exchange
            select coalesce(a.status, '') as "Value" from identity.authorizations a
            where a.id = {session}
            for share of a
            """,
            cancellationToken).ConfigureAwait(false);
        if (statuses is not [Statuses.Valid])
        {
            Refuse(context, "session not valid");
            return;
        }

        var accounts = await sql.SqlQueryAsync<Guid>(
            $"""
            select u.id as "Value" from identity.accounts u where u.id = {account}
            """,
            cancellationToken).ConfigureAwait(false);
        if (accounts.Count == 0)
            Refuse(context, "no account");
    }

    private void Refuse(ProcessSignInContext context, string @class)
    {
        Refused(logger, @class);
        context.Reject(Errors.InvalidGrant, Refusal);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Code exchange refused: {Class}")]
    private static partial void Refused(ILogger logger, string @class);
}
