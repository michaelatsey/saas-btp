using System.Globalization;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// Prunes OpenIddict's tokens, then its authorizations, that are revoked, redeemed or expired and older
/// than 14 days (ADR-ARCH-053 decision 6), a redeemed refresh token excepted until it expires
/// (ADR-ARCH-072): <c>PruneAsync</c> on the token manager, then on the authorization manager, in one unit
/// of work, tokens (f) before authorizations (g) as ADR-ARCH-057 decision 5 orders them. Both reach the
/// identity host's stores, which keep OpenIddict 7.9.0's selection, less that exception for the tokens,
/// and replace its statements (ADR-ARCH-061 decision 4).
/// </summary>
/// <remarks>
/// <para>
/// The age is measured on the entry's creation date (threshold = the clock minus 14 days, strictly
/// before), and its state read as it is now. A token goes when it is not valid or inactive, its
/// authorization is not valid, or it has expired; a redeemed refresh token that has an expiration date goes
/// only in the last two cases, so that it is kept while its session can be refreshed, its expiry being the
/// session's deadline, and its reuse still ends the session (ADR-ARCH-072). An authorization goes when it is not valid, or ad-hoc,
/// and none of its tokens is left. A valid ad-hoc authorization older than 14 days with no token left
/// therefore goes too: it has no refresh token to continue with, and <c>identity.session_is_active</c>
/// answers false once it is gone. Each phase runs batches of at most 1,000 rows, each locked in ascending
/// identifier with <c>skip locked</c>, then deleted, on the module's context and in this unit of work; a
/// phase ends at its first batch that locks no row, or after 1,000 batches. An authorization batch deletes
/// only those of its locked authorizations that still have no token.
/// </para>
/// <para>
/// Before pruning, the job reads the database's actual <c>deadlock_timeout</c> and sets the
/// transaction's <c>lock_timeout</c> to half of it, at least 1 ms (<c>set_config(..., true)</c>, which
/// ends with the transaction). The prune skips the rows another transaction holds, a request revoking a
/// session's tokens for one, and leaves them to a later run; it waits on no row it changes, so it meets
/// another unit of work in the lock order of ADR-ARCH-057 decision 5 without a cycle (ADR-ARCH-061
/// decision 4). It can still wait on a table lock, and gives up there before PostgreSQL checks for a
/// deadlock: its unit of work rolls back, the scheduler logs it, and the next run takes the work again
/// (contract.md §5). ADR-ARCH-061 decision 4 names its other wait, any lock PostgreSQL's check of
/// <c>fk_tokens__authorizations</c> takes when an authorization is deleted, also bounded by the lock
/// timeout; and it records as a known limit that a request meeting a row the prune holds waits until the
/// prune's transaction ends, bounded only by the run, such as a new token whose foreign key check meets an
/// authorization the prune holds (a wait the module's tests observe; that the check takes <c>for key
/// share</c>, decision 4 notes, the PostgreSQL pages it read do not state). Both settings are whole milliseconds and a <c>lock_timeout</c> of 0 turns it off: at
/// <c>deadlock_timeout</c>'s 1 ms minimum the lock timeout equals it, and the job logs a Warning (#266,
/// Done when 4).
/// </para>
/// <para>
/// The stores catch nothing: the first failed statement ends the prune with its exception, the
/// authorization phase is not run after a failed token phase, and the job lets the exception go, so that
/// the unit of work rolls back, both phases' deletions included.
/// </para>
/// </remarks>
internal sealed partial class OpenIddictPruning(
    IOpenIddictTokenManager tokens,
    IOpenIddictAuthorizationManager authorizations,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock,
    ILogger<OpenIddictPruning> logger) : IScheduledJob
{
    /// <summary>How old an entry is, measured on its creation date, before the prune may select it; which entries it selects, the remarks state.</summary>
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
