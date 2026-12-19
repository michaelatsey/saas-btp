using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Factors;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>
/// Erases the records kept under an account that no longer serve: its factor proofs, its factor failures and its ended
/// recoveries (ADR-ARCH-079 decisions 4 and 5; sql.md, "Audit / lifecycle").
/// </summary>
/// <remarks>
/// Lock order: class (e) of ADR-ARCH-057 decision 5. Every writer of these rows holds their account's row, so it locks
/// the accounts first, in ascending id, then deletes their rows. It skips an account another unit of work holds, and
/// leaves it to a later run.
/// </remarks>
internal sealed class AccountRecordErasure(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IOptionsMonitor<OpenIddictServerOptions> server,
    TimeProvider clock)
{
    /// <summary>How many accounts one call goes through at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>How long a recovery is kept after it ended.</summary>
    internal static readonly TimeSpan RecoveryKeptFor = TimeSpan.FromDays(90);

    /// <summary>
    /// Erases, for one batch of accounts, each factor proof used or past <see cref="FactorProof.Lifetime"/>; each factor
    /// failure that counts towards no lock: as old as a session's whole life, so that its session is over (ADR-ARCH-044
    /// decision 4), and as <see cref="FactorLocks.ContactWindow"/>, its contact's lock over; and each recovery ended
    /// <see cref="RecoveryKeptFor"/> ago or more, with its removals (on delete cascade). A pending recovery is never erased.
    /// </summary>
    /// <returns>How many accounts it went through.</returns>
    public async Task<int> EraseAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var provedBy = now - FactorProof.Lifetime;
        var sessionLifetime = server.CurrentValue.RefreshTokenLifetime!.Value;
        var failedBy = now - (sessionLifetime > FactorLocks.ContactWindow ? sessionLifetime : FactorLocks.ContactWindow);
        var endedBy = now - RecoveryKeptFor;
        var accounts = await sql.SqlQueryAsync<Guid>(
            $"""
            select id as "Value" from identity.accounts
            where id in (
              select account_id from identity.factor_proofs where used_at is not null or proved_at <= {provedBy}
              union
              select account_id from identity.factor_failures
              where failed_at <= {failedBy} and (contact_locked_until is null or contact_locked_until <= {now})
              union
              select account_id from identity.recoveries where ended_at <= {endedBy})
            order by id
            limit {BatchSize}
            for update skip locked
            """,
            cancellationToken).ConfigureAwait(false);
        if (accounts.Count == 0)
            return 0;

        var ids = accounts.ToArray();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.factor_proofs where account_id = any({ids}) and (used_at is not null or proved_at <= {provedBy})",
            cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.factor_failures
            where account_id = any({ids}) and failed_at <= {failedBy} and (contact_locked_until is null or contact_locked_until <= {now})
            """,
            cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.recoveries where account_id = any({ids}) and ended_at <= {endedBy}",
            cancellationToken).ConfigureAwait(false);
        return accounts.Count;
    }
}
