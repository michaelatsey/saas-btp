using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The identity host's authorization store (ADR-ARCH-061 decision 3): OpenIddict 7.9.0's EF Core
/// authorization store, whose bulk statements on authorization rows, class (g) of ADR-ARCH-057 decision 5,
/// are replaced by statements that lock their rows in ascending identifier first. Registered by
/// <c>IdentityModule</c> with <c>ReplaceAuthorizationStore</c>, in place of OpenIddict's.
/// </summary>
/// <remarks>
/// <para>
/// <b>A revocation</b> keeps OpenIddict's selection, locks its rows in one statement,
/// <c>select ... order by a.id for update of a</c>, ADR-ARCH-057 decision 5's lock to revoke one, then
/// revokes exactly those rows, <c>where id = any(@ids)</c>.
/// </para>
/// <para>
/// <b>The prune</b> (ADR-ARCH-061 decision 4) keeps OpenIddict's selection, authorizations not valid or
/// ad-hoc with no token left, and runs batches as the token store does, locked <c>skip locked</c>. The
/// selection reads "no token" in the locking statement's snapshot, which does not see a token committed
/// after it was taken and before the statement locked the authorization. So the <c>delete</c> of the locked
/// identifiers keeps the condition, read again by the <c>delete</c> once the rows are locked: an authorization
/// that has a token by then stays. Once it is locked <c>for update</c>, no token can reference it until the
/// prune's transaction ends, since the foreign key check of an insert waits on that lock. A batch counts as
/// locking rows by the identifiers its locking statement returned, not by what it deleted.
/// </para>
/// <para>
/// <see cref="RevokeAsync"/>, <see cref="RevokeByApplicationIdAsync"/> and <see cref="DeleteAsync"/> are
/// refused (ADR-ARCH-061 decision 1). Every other method is OpenIddict's.
/// </para>
/// </remarks>
internal sealed class IdentityAuthorizationStore(
    IMemoryCache cache,
    IOpenIddictEntityFrameworkCoreContext context,
    IOptionsMonitor<OpenIddictEntityFrameworkCoreOptions> options,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    OpenIddictPruneBatch batch)
    : OpenIddictEntityFrameworkCoreAuthorizationStore<
        OpenIddictEntityFrameworkCoreAuthorization<Guid>,
        OpenIddictEntityFrameworkCoreApplication<Guid>,
        OpenIddictEntityFrameworkCoreToken<Guid>,
        Guid>(cache, context, options)
{
    /// <summary>
    /// Revokes every authorization of the subject, whatever its status, as OpenIddict 7.9.0's statement
    /// (line 852) selects them, its rows locked first in ascending identifier.
    /// </summary>
    public override async ValueTask<long> RevokeBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);

        var ids = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: revoke authorizations by subject
            select a.id as "Value" from identity.authorizations a
            where a.subject = {subject}
            order by a.id
            for update of a
            """,
            cancellationToken).ConfigureAwait(false);

        return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes exactly the authorizations named, whatever their status, as <see cref="RevokeBySubjectAsync"/>
    /// revokes every one of a subject, their rows locked in one statement in ascending identifier
    /// (ADR-ARCH-061 decision 2). OpenIddict has no such statement.
    /// </summary>
    /// <param name="identifiers">The authorizations' identifiers.</param>
    /// <param name="cancellationToken">Propagates notification that operations should be cancelled.</param>
    /// <returns>The number of authorizations revoked.</returns>
    public async ValueTask<long> RevokeByIdsAsync(IReadOnlyCollection<string> identifiers, CancellationToken cancellationToken)
    {
        var keys = KeysOf(identifiers);
        if (keys.Length == 0)
            return 0;

        var ids = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: revoke authorizations by identifiers
            select a.id as "Value" from identity.authorizations a
            where a.id = any({keys})
            order by a.id
            for update of a
            """,
            cancellationToken).ConfigureAwait(false);

        return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes, of the authorizations named, those still valid: every row is locked as
    /// <see cref="RevokeByIdsAsync"/> locks it, then its status is read under that lock, so that a session
    /// another transaction has ended, while this one waited included, is not written again (ADR-ARCH-061
    /// decision 8).
    /// </summary>
    /// <param name="identifiers">The authorizations' identifiers.</param>
    /// <param name="cancellationToken">Propagates notification that operations should be cancelled.</param>
    /// <returns>The number of authorizations revoked.</returns>
    public async ValueTask<long> RevokeValidByIdsAsync(IReadOnlyCollection<string> identifiers, CancellationToken cancellationToken)
    {
        var keys = KeysOf(identifiers);
        if (keys.Length == 0)
            return 0;

        var ids = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: revoke valid authorizations by identifiers
            with held as materialized (
                select a.id, a.status from identity.authorizations a
                where a.id = any({keys})
                order by a.id
                for update of a)
            select h.id as "Value" from held h where h.status = {Statuses.Valid}
            """,
            cancellationToken).ConfigureAwait(false);

        return await RevokeLockedAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes <paramref name="ended"/> on behalf of <paramref name="session"/>, unless that session has
    /// itself ended: one statement locks its row and theirs, <c>for update</c>, in ascending identifier, its
    /// result being the re-read of the session (ADR-ARCH-057 decisions 4 and 5, ADR-ARCH-061 decisions 2 and
    /// 5). OpenIddict has no such statement.
    /// </summary>
    /// <param name="session">The session that ends the others, or itself.</param>
    /// <param name="subject">The subject every one of them belongs to.</param>
    /// <param name="isWithinItsLifetime">Whether a session created at that instant is still active, asked once the rows are held: the wait for them may outlast it.</param>
    /// <param name="ended">The authorizations to revoke; one that is not valid, or not the subject's, is left as it is.</param>
    /// <param name="cancellationToken">Propagates notification that operations should be cancelled.</param>
    /// <returns>Whether <paramref name="session"/> was active; when not, nothing is revoked.</returns>
    public async ValueTask<bool> RevokeFromSessionAsync(
        Guid session, string subject, Func<DateTime?, bool> isWithinItsLifetime, IReadOnlyCollection<Guid> ended, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);
        ArgumentNullException.ThrowIfNull(isWithinItsLifetime);
        ArgumentNullException.ThrowIfNull(ended);
        Guid[] keys = [session, .. ended];

        var held = await sql.SqlQueryAsync<HeldAuthorization>(
            $"""
            -- saasbtp: revoke authorizations from a session
            select a.id as "Id", a.creation_date as "CreationDate" from identity.authorizations a
            where a.id = any({keys}) and a.subject = {subject} and a.status = {Statuses.Valid}
            order by a.id
            for update of a
            """,
            cancellationToken).ConfigureAwait(false);
        if (!held.Any(row => row.Id == session && isWithinItsLifetime(row.CreationDate)))
            return false;

        await RevokeLockedAsync([.. held.Select(row => row.Id).Where(ended.Contains)], cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Deletes the authorizations OpenIddict 7.9.0's prune selects (lines 597 to 603), in batches locked
    /// <c>skip locked</c>, each deleting only those of its locked rows that still have no token, until a
    /// batch locks no row or the phase has run its batches (ADR-ARCH-061 decision 4). It catches nothing.
    /// </summary>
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
                -- saasbtp: prune authorizations
                select a.id as "Value" from identity.authorizations a
                where a.creation_date < {date}
                  and (a.status is distinct from {Statuses.Valid} or a.type = {AuthorizationTypes.AdHoc})
                  and not exists (select 1 from identity.tokens t where t.authorization_id = a.id)
                order by a.id
                limit {rows}
                for update of a skip locked
                """,
                cancellationToken).ConfigureAwait(false);

            if (ids.Count == 0)
                break;

            var keys = ids.ToArray();
            result += await dbContext.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>()
                .Where(authorization => EF.Parameter(keys).Contains(authorization.Id) && !authorization.Tokens.Any())
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Refused (ADR-ARCH-061 decision 1).</summary>
    public override ValueTask<long> RevokeAsync(string? subject, string? client, string? status, string? type, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityAuthorizationStore), nameof(RevokeAsync));

    /// <summary>Refused (ADR-ARCH-061 decision 1).</summary>
    public override ValueTask<long> RevokeByApplicationIdAsync(string identifier, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityAuthorizationStore), nameof(RevokeByApplicationIdAsync));

    /// <summary>Refused (ADR-ARCH-061 decision 1): it deletes the authorization's tokens in bulk.</summary>
    public override ValueTask DeleteAsync(OpenIddictEntityFrameworkCoreAuthorization<Guid> authorization, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityAuthorizationStore), nameof(DeleteAsync));

    private Guid[] KeysOf(IReadOnlyCollection<string> identifiers)
    {
        ArgumentNullException.ThrowIfNull(identifiers);
        return [.. identifiers.Select(identifier =>
        {
            ArgumentException.ThrowIfNullOrEmpty(identifier, nameof(identifiers));
            return ConvertIdentifierFromString(identifier);
        })];
    }

    /// <summary>Sets the locked authorizations revoked, in one statement on exactly their identifiers.</summary>
    private async ValueTask<long> RevokeLockedAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return 0;

        var dbContext = await Context.GetDbContextAsync(cancellationToken).ConfigureAwait(false);
        var keys = ids.ToArray();

        return await dbContext.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>()
            .Where(authorization => EF.Parameter(keys).Contains(authorization.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(authorization => authorization.Status, Statuses.Revoked), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>An authorization whose row is locked, as read under that lock.</summary>
    private sealed class HeldAuthorization
    {
        public Guid Id { get; init; }

        public DateTime? CreationDate { get; init; }
    }
}
