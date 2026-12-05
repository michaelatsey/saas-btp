using System.Globalization;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// Prunes OpenIddict's tokens, then its authorizations, that are revoked, redeemed or expired and older
/// than 14 days, with OpenIddict's own pruning (ADR-ARCH-053 decision 6): <c>PruneAsync</c> on the token
/// manager, then on the authorization manager, in one unit of work, tokens (f) before authorizations (g)
/// as ADR-ARCH-057 decision 5 orders them.
/// </summary>
/// <remarks>
/// <para>
/// OpenIddict.EntityFrameworkCore 7.9.0 measures the age on the entry's creation date (threshold = the
/// clock minus 14 days, strictly before) and reads its state as it is now. A token goes when it is not
/// valid or inactive, its authorization is not valid, or it has expired; an authorization goes when it is
/// not valid, or ad-hoc, and none of its tokens is left. A valid ad-hoc authorization older than 14 days
/// with no token left therefore goes too: it has no refresh token to continue with, and
/// <c>identity.session_is_active</c> answers false once it is gone. With bulk operations, the default on
/// EF Core 10, both run batches of 1000 through <c>ExecuteDeleteAsync</c> on the module's context,
/// opening no transaction of their own, so they run in this unit of work.
/// </para>
/// <para>
/// Before pruning, the job reads the database's actual <c>deadlock_timeout</c> and sets the
/// transaction's <c>lock_timeout</c> to half of it, at least 1 ms (<c>set_config(..., true)</c>, which
/// ends with the transaction). When the bulk prune meets a row a request holds (a request revoking a
/// session's tokens through <c>RevokeByAuthorizationIdAsync</c>, today on a reused refresh token), the
/// prune usually gives up before PostgreSQL checks for a deadlock, its unit of work rolls back, the
/// scheduler logs it, and the next run takes the work again (contract.md §5). Both settings are whole
/// milliseconds and a <c>lock_timeout</c> of 0 turns it off: at <c>deadlock_timeout</c>'s 1 ms minimum
/// the lock timeout equals it, and the job logs a Warning (#266, Done when 4). OpenIddict's bulk
/// statements lock their rows in no order PostgreSQL guarantees; that remaining exposure to ADR-ARCH-057
/// decision 5 is #346's, for an ADR to settle.
/// </para>
/// <para>
/// After one failed statement, OpenIddict's loop goes on, each later batch failing on the aborted
/// transaction, and throws every error as one <see cref="AggregateException"/> after its loop; the job
/// lets it go.
/// </para>
/// </remarks>
internal sealed partial class OpenIddictPruning(
    IOpenIddictTokenManager tokens,
    IOpenIddictAuthorizationManager authorizations,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock,
    ILogger<OpenIddictPruning> logger) : IScheduledJob
{
    /// <summary>How old a revoked, redeemed or expired entry is before it is pruned.</summary>
    public static readonly TimeSpan Age = TimeSpan.FromDays(14);

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        await SetLockTimeoutAsync(cancellationToken).ConfigureAwait(false);

        var threshold = clock.GetUtcNow() - Age;
        await tokens.PruneAsync(threshold, cancellationToken).ConfigureAwait(false);
        await authorizations.PruneAsync(threshold, cancellationToken).ConfigureAwait(false);

        return false;
    }

    /// <summary>
    /// Sets the transaction's lock timeout to half the database's actual <c>deadlock_timeout</c>, read now
    /// (<c>pg_settings.setting</c> is in milliseconds for it), at least 1 ms.
    /// </summary>
    private async Task SetLockTimeoutAsync(CancellationToken cancellationToken)
    {
        var deadlockTimeout = (await sql.SqlQueryAsync<long>(
            $"""
            select setting::bigint as "Value" from pg_catalog.pg_settings where name = 'deadlock_timeout'
            """,
            cancellationToken).ConfigureAwait(false)).Single();

        var lockTimeout = Math.Max(1, deadlockTimeout / 2);
        if (lockTimeout >= deadlockTimeout)
            LogLockTimeoutNotShorter(logger, deadlockTimeout);

        var value = lockTimeout.ToString(CultureInfo.InvariantCulture) + "ms";
        await sql.SqlQueryAsync<string>(
            $"""
            select set_config('lock_timeout', {value}, true) as "Value"
            """,
            cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "deadlock_timeout is {DeadlockTimeout} ms, its minimum: the pruning's lock timeout cannot be shorter and equals it, so the prune may no longer give up before a deadlock check.")]
    private static partial void LogLockTimeoutNotShorter(ILogger logger, long deadlockTimeout);
}
