using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The identity host's token store (ADR-ARCH-061 decision 3): OpenIddict 7.9.0's EF Core token store,
/// whose bulk statements on token rows, class (f) of ADR-ARCH-057 decision 5, are replaced by statements
/// that lock their rows in ascending identifier first. Registered by <c>IdentityModule</c> with
/// <c>ReplaceTokenStore</c>, in place of OpenIddict's.
/// </summary>
/// <remarks>
/// <para>
/// <b>A revocation</b> keeps OpenIddict's selection and locks the rows it selects in one statement,
/// <c>select ... order by t.id for no key update of t</c>, the lock an <c>update</c> that changes no key
/// takes (PostgreSQL 13.3.2); then it revokes exactly those rows, <c>where id = any(@ids)</c>, in the same
/// transaction. PostgreSQL sorts the result, then locks its rows ("The Locking Clause"), so two revocations
/// lock the rows they share in the same order and cannot wait on each other in opposite orders. The
/// selection is OpenIddict's, written in SQL with the null semantics EF Core gives its C# comparisons
/// (<c>is distinct from</c>). A row changed by another transaction while the lock waits is read again by
/// PostgreSQL, and kept only if it still matches.
/// </para>
/// <para>
/// <b>The prune</b> (ADR-ARCH-061 decision 4) keeps OpenIddict's selection, less one deliberate exclusion
/// (ADR-ARCH-072): a redeemed refresh token that has an expiration date is kept until it expires, so that
/// its reuse still reaches OpenIddict's <c>ValidateTokenEntry</c> while its session can be refreshed. It runs batches of at most
/// <see cref="OpenIddictPruneBatch.Rows"/> rows, each locked <c>order by t.id limit n for update of t skip
/// locked</c>, then deleted; the phase ends at its first batch that locks no row, or after
/// <see cref="OpenIddictPruneBatch.Batches"/> batches. It catches nothing: its first failed statement ends
/// it with that statement's exception, so it never loops on the aborted transaction as OpenIddict's own
/// loop does (the loop at line 599, its catch at line 628). Skipping the rows another transaction holds, it never waits on a row, and
/// leaves those rows to a later run.
/// </para>
/// <para>
/// Each locking statement starts with a comment naming it, and runs through MicroKit's
/// <see cref="IUnitOfWorkSqlQuery{TContext}"/>, on the unit of work's own transaction and nowhere else; the
/// <c>update</c> and the <c>delete</c> run on the same context, the identifiers passed as one array parameter
/// (<c>EF.Parameter</c>, translated by Npgsql to <c>= ANY (@ids)</c>). Every value is a parameter.
/// </para>
/// <para>
/// <see cref="RevokeAsync"/> and <see cref="RevokeByApplicationIdAsync"/> are refused (ADR-ARCH-061 decision
/// 1). Every other method is OpenIddict's.
/// </para>
/// <para>
/// <see cref="RevokeByAuthorizationIdAsync"/> and <see cref="UpdateAsync"/> record in
/// <see cref="SessionsToEnd"/> what OpenIddict's server does not tell the host (ADR-ARCH-061 decision 8).
/// </para>
/// </remarks>
internal sealed class IdentityTokenStore(
    IMemoryCache cache,
    IOpenIddictEntityFrameworkCoreContext context,
    IOptionsMonitor<OpenIddictEntityFrameworkCoreOptions> options,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    OpenIddictPruneBatch batch,
    SessionsToEnd sessions)
    : OpenIddictEntityFrameworkCoreTokenStore<
        OpenIddictEntityFrameworkCoreToken<Guid>,
        OpenIddictEntityFrameworkCoreApplication<Guid>,
        OpenIddictEntityFrameworkCoreAuthorization<Guid>,
        Guid>(cache, context, options)
{
    /// <summary>
    /// Revokes every token of the authorization that is not revoked, as OpenIddict 7.9.0's statement
    /// (line 862) selects them, its rows locked first in ascending identifier. The authorization is recorded
    /// in <see cref="SessionsToEnd"/> before the statement runs, and its failure if it does not complete
    /// (ADR-ARCH-061 decision 8): OpenIddict's server calls it when a redeemed token or code is presented
    /// again, and catches that failure (event 6229).
    /// </summary>
    public override async ValueTask<long> RevokeByAuthorizationIdAsync(string identifier, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        var key = ConvertIdentifierFromString(identifier);
        sessions.Record(identifier);

        try
        {
            var ids = await sql.SqlQueryAsync<Guid>(
                $"""
                -- saasbtp: revoke tokens by authorization
                select t.id as "Value" from identity.tokens t
                where t.authorization_id = {key} and t.status is distinct from {Statuses.Revoked}
                order by t.id
                for no key update of t
                """,
                cancellationToken).ConfigureAwait(false);

            return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            sessions.RecordFailure(exception);
            throw;
        }
    }

    /// <summary>
    /// Updates the token as OpenIddict 7.9.0 does (line 1198), and records what the update of an authorization
    /// code, its redemption, meets (ADR-ARCH-061 decisions 7 and 8): <c>TryRedeemAsync</c> catches it and
    /// OpenIddict's server only refuses the request. A concurrency conflict (event 6169) means that another
    /// transaction changed the code first, a second exchange of it or the end of its session: its
    /// authorization is recorded. Any other failure (event 6170) is no second use: it is recorded as a
    /// statement that did not complete, and ends no session.
    /// </summary>
    /// <remarks>A refresh token's redemption is not recorded: OpenIddict ignores its failure by design.</remarks>
    public override async ValueTask UpdateAsync(OpenIddictEntityFrameworkCoreToken<Guid> token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Type is not TokenTypeIdentifiers.Private.AuthorizationCode)
        {
            await base.UpdateAsync(token, cancellationToken).ConfigureAwait(false);
            return;
        }

        string? authorization = null;
        try
        {
            // Already loaded with the token (FindByIdAsync), so this sends no statement.
            authorization = await GetAuthorizationIdAsync(token, cancellationToken).ConfigureAwait(false);
            await base.UpdateAsync(token, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenIddictExceptions.ConcurrencyException) when (authorization is not null)
        {
            sessions.Record(authorization);
            throw;
        }
        catch (Exception exception)
        {
            sessions.RecordFailure(exception);
            throw;
        }
    }

    /// <summary>
    /// Revokes every token of the subject that is not revoked, as OpenIddict 7.9.0's statement (line 931)
    /// selects them, its rows locked first in ascending identifier.
    /// </summary>
    public override async ValueTask<long> RevokeBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);

        var ids = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: revoke tokens by subject
            select t.id as "Value" from identity.tokens t
            where t.subject = {subject} and t.status is distinct from {Statuses.Revoked}
            order by t.id
            for no key update of t
            """,
            cancellationToken).ConfigureAwait(false);

        return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes every token that is not revoked of any of the authorizations, the rows of all of them locked
    /// in one statement in ascending identifier (ADR-ARCH-061 decision 2: the tokens of several sessions
    /// interleave, so one statement per session would not lock them in one order). The rows are those
    /// <see cref="RevokeByAuthorizationIdAsync"/> selects for each authorization.
    /// </summary>
    /// <param name="identifiers">The authorizations' identifiers.</param>
    /// <param name="cancellationToken">Propagates notification that operations should be cancelled.</param>
    /// <returns>The number of tokens revoked.</returns>
    public async ValueTask<long> RevokeByAuthorizationIdsAsync(IReadOnlyCollection<string> identifiers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identifiers);
        var keys = identifiers.Select(identifier =>
        {
            ArgumentException.ThrowIfNullOrEmpty(identifier, nameof(identifiers));
            return ConvertIdentifierFromString(identifier);
        }).ToArray();
        if (keys.Length == 0)
            return 0;

        var ids = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: revoke tokens by authorizations
            select t.id as "Value" from identity.tokens t
            where t.authorization_id = any({keys}) and t.status is distinct from {Statuses.Revoked}
            order by t.id
            for no key update of t
            """,
            cancellationToken).ConfigureAwait(false);

        return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the tokens OpenIddict 7.9.0's prune selects (lines 610 to 613), less the redeemed refresh
    /// tokens that have an expiration date (ADR-ARCH-072), in batches locked <c>skip locked</c>, until a batch
    /// locks no row or the phase has run its batches (ADR-ARCH-061 decision 4). It catches nothing.
    /// </summary>
    /// <remarks>
    /// A refresh token's expiry is its session's deadline (<c>SessionDeadline</c>, sliding expiration
    /// disabled), so a redeemed one is kept while the session can be refreshed and goes, once older than the
    /// threshold, when it has expired or its authorization is no longer valid. A redeemed code, and any token
    /// of another status that is neither valid nor inactive, goes as OpenIddict selects it. An OpenIddict
    /// upgrade compares this selection with the new version's, the exclusion being deliberate.
    /// </remarks>
    public override async ValueTask<long> PruneAsync(DateTimeOffset threshold, CancellationToken cancellationToken)
    {
        var dbContext = await Context.GetDbContextAsync(cancellationToken).ConfigureAwait(false);
        var date = threshold.UtcDateTime;
        var rows = batch.Rows;
        var result = 0L;

        for (var index = 0; index < batch.Batches; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ids = await sql.SqlQueryAsync<Guid>(
                $"""
                -- saasbtp: prune tokens
                select t.id as "Value" from identity.tokens t
                left join identity.authorizations a on a.id = t.authorization_id
                where t.creation_date < {date}
                  and ((t.status is distinct from {Statuses.Inactive} and t.status is distinct from {Statuses.Valid}
                      and not (t.type is not distinct from {TokenTypeIdentifiers.RefreshToken}
                        and t.status is not distinct from {Statuses.Redeemed} and t.expiration_date is not null))
                    or (a.id is not null and a.status is distinct from {Statuses.Valid})
                    or t.expiration_date < now())
                order by t.id
                limit {rows}
                for update of t skip locked
                """,
                cancellationToken).ConfigureAwait(false);

            if (ids.Count == 0)
                break;

            var keys = ids.ToArray();
            result += await dbContext.Set<OpenIddictEntityFrameworkCoreToken<Guid>>()
                .Where(token => EF.Parameter(keys).Contains(token.Id))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Refused (ADR-ARCH-061 decision 1).</summary>
    public override ValueTask<long> RevokeAsync(string? subject, string? client, string? status, string? type, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityTokenStore), nameof(RevokeAsync));

    /// <summary>Refused (ADR-ARCH-061 decision 1).</summary>
    public override ValueTask<long> RevokeByApplicationIdAsync(string identifier, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityTokenStore), nameof(RevokeByApplicationIdAsync));

    /// <summary>Sets the locked tokens revoked, in one statement on exactly their identifiers.</summary>
    private async ValueTask<long> RevokeLockedAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return 0;

        var dbContext = await Context.GetDbContextAsync(cancellationToken).ConfigureAwait(false);
        var keys = ids.ToArray();

        return await dbContext.Set<OpenIddictEntityFrameworkCoreToken<Guid>>()
            .Where(token => EF.Parameter(keys).Contains(token.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.Status, Statuses.Revoked), cancellationToken)
            .ConfigureAwait(false);
    }
}
