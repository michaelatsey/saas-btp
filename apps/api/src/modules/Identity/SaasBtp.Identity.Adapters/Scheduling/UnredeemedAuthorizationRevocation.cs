using MicroKit.Persistence.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// Revokes the authorizations whose code was never exchanged and has expired (ADR-ARCH-059 decisions 4
/// and 14, contract.md §5): sessions nobody holds a token of. One authorization per unit of work.
/// </summary>
/// <remarks>
/// <para>
/// An unredeemed authorization is valid, has an authorization code still <c>valid</c>, which a redeemed one
/// is not, whose expiration is before now, and has no token of another type. Strictly before, as
/// OpenIddict still exchanges a code at the very instant of its expiration (7.9.0,
/// <c>ValidateExpirationDate</c>): no session is revoked while its code can be exchanged.
/// </para>
/// <para>
/// It finds one such authorization without a lock, locks it (g) <c>for update</c>, then reads the condition
/// again in a statement of its own: an exchange may have committed while the lock was awaited. It revokes
/// only if the condition still holds, and a run that finds none takes no lock at all. An exchange holds
/// the authorization <c>for share</c> until it commits (<see cref="SignIn.CodeExchangeCheck"/>), so
/// whichever of the two takes it first decides. The job locks no token (f): with the exchange, which takes (f) then (g), it
/// forms no cycle (ADR-ARCH-057 decision 5).
/// </para>
/// <para>
/// It asks to be run again while it found one. A second unit of work does not meet the same authorization:
/// it is revoked, or its code is redeemed. It is registered before <see cref="OpenIddictPruning"/>, which
/// removes the revoked ones after 14 days, and holds it back: in a run where this job fails, the pruning
/// does not run. So none is deleted without having been revoked.
/// </para>
/// </remarks>
internal sealed class UnredeemedAuthorizationRevocation(
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizations,
    TimeProvider clock) : IScheduledJob
{
    /// <summary>The type OpenIddict stores an authorization code's entry with.</summary>
    private const string CodeType = TokenTypeIdentifiers.Private.AuthorizationCode;

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var found = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: find an unredeemed authorization
            select a.id as "Value" from identity.authorizations a
            where a.status = {Statuses.Valid}
              and exists (select 1 from identity.tokens t where t.authorization_id = a.id
                and t.type = {CodeType} and t.status = {Statuses.Valid} and t.expiration_date < {now})
              and not exists (select 1 from identity.tokens t where t.authorization_id = a.id
                and t.type is distinct from {CodeType})
            order by a.id
            limit 1
            """,
            cancellationToken).ConfigureAwait(false);
        if (found is not [var id])
            return false;

        await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: hold an unredeemed authorization
            select a.id as "Value" from identity.authorizations a where a.id = {id} for update of a
            """,
            cancellationToken).ConfigureAwait(false);

        var still = await sql.SqlQueryAsync<Guid>(
            $"""
            select a.id as "Value" from identity.authorizations a
            where a.id = {id} and a.status = {Statuses.Valid}
              and exists (select 1 from identity.tokens t where t.authorization_id = a.id
                and t.type = {CodeType} and t.status = {Statuses.Valid} and t.expiration_date < {now})
              and not exists (select 1 from identity.tokens t where t.authorization_id = a.id
                and t.type is distinct from {CodeType})
            """,
            cancellationToken).ConfigureAwait(false);
        if (still.Count == 1)
        {
            // The store IdentityModule registers in place of OpenIddict's: revoking exactly one is its own.
            await ((IdentityAuthorizationStore)authorizations)
                .RevokeByIdsAsync([id.ToString()], cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}
