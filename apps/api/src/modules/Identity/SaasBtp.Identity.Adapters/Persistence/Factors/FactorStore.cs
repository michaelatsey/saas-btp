using MicroKit.Domain.ValueObjects.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// The accounts' stronger factors on ASP.NET Core Identity's recovery-code API (ADR-ARCH-048 decision 1): the
/// registration runs Identity's own generation (<see cref="FactorCodeManager"/>) over the factor's store
/// (<see cref="FactorCodeStore"/>), in the request's unit of work, whose commit writes it. A proof runs Identity's
/// recovery-code redemption and lockout on the same manager, whose lockout is the factor's own (ADR-ARCH-047
/// decision 3); the proofs and the failed proofs are rows of the module's own (#279).
/// </summary>
/// <remarks>
/// Identity's lockout reads and writes its end on the wall clock (dotnet/aspnetcore <c>v10.0.16</c>,
/// <c>src/Identity/Extensions.Core/src/UserManager.cs</c>: <c>AccessFailedAsync</c> sets
/// <c>DateTimeOffset.UtcNow.Add(Options.Lockout.DefaultLockoutTimeSpan)</c>, <c>IsLockedOutAsync</c> compares with
/// <c>DateTimeOffset.UtcNow</c>). The account lock's remaining time is therefore measured on that clock,
/// <see cref="TimeProvider.System"/>, and given to the caller from its own instant, so that its answer, its
/// <c>Retry-After</c> included, is the same clock throughout.
/// </remarks>
internal sealed class FactorStore(IdentityStoreDbContext context, FactorCodeManager manager, FactorCodeStore store) : IFactorStore
{
    /// <inheritdoc />
    public async Task<int?> RemainingAsync(AccountId account, CancellationToken cancellationToken)
    {
        var remaining = await context.Set<FactorRecord>().AsNoTracking()
            .Where(factor => factor.AccountId == account.Value)
            .Select(factor => context.Set<FactorCodeRecord>().Count(code => code.FactorId == factor.Id && code.UsedAt == null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return remaining.Count == 0 ? null : remaining[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// Identity's generation validates and updates the user once the store has taken the codes
    /// (<c>UpdateUserAndRecordMetricAsync</c>): the account's record, tracked here, carries the modification's
    /// stamps into that update, and nothing is saved before the unit of work commits. A generation Identity
    /// reports failed returns no code and leaves the unit of work to be rolled back by the exception.
    /// </remarks>
    public async Task<IReadOnlyList<string>> RegisterAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);

        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == account.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The account {account.Value} to register a factor for is not stored.");
        user.UpdatedAt = at.ToUniversalTime();
        user.UpdatedBy = by.Value;

        store.RegisteringAt = at;
        try
        {
            var codes = await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, FactorCodeStore.CodeCount).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Identity did not generate the factor's codes.");
            return [.. codes];
        }
        finally
        {
            store.RegisteringAt = null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Identity's generation, as <see cref="RegisterAsync"/> runs it, with the store in its replacing mode: the store
    /// removes the former codes of the account's factor and adds the new ones under the same factor
    /// (<see cref="FactorCodeStore.ReplaceCodesAsync"/>).
    /// </remarks>
    public async Task<IReadOnlyList<string>> ReplaceAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);

        var user = await StampAsync(account, at, by, cancellationToken).ConfigureAwait(false);
        store.RegisteringAt = at;
        store.Replacing = true;
        try
        {
            var codes = await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, FactorCodeStore.CodeCount).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Identity did not generate the factor's codes.");
            return [.. codes];
        }
        finally
        {
            store.RegisteringAt = null;
            store.Replacing = false;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The factor's row is removed from the unit of work; its codes, not loaded, are deleted with it by the database's
    /// <c>on delete cascade</c> (<c>0014__identity__create_factor.sql</c>) when the unit of work commits.
    /// </remarks>
    public async Task RemoveAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);

        var factor = await context.Set<FactorRecord>().SingleOrDefaultAsync(row => row.AccountId == account.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account has no factor to remove.");
        await StampAsync(account, at, by, cancellationToken).ConfigureAwait(false);
        context.Set<FactorRecord>().Remove(factor);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The rows are read tracked, and filtered on their tracked state: a proof this unit of work has just marked used
    /// (<see cref="UsedAsync"/>) is still unused in the database until the commit, and is kept.
    /// </remarks>
    public async Task VoidProofsAsync(AccountId account, CancellationToken cancellationToken)
    {
        var unused = await context.Set<FactorProofRecord>()
            .Where(proof => proof.AccountId == account.Value && proof.UsedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        context.Set<FactorProofRecord>().RemoveRange(unused.Where(proof => proof.UsedAt is null));
    }

    /// <inheritdoc />
    public async Task<FactorLockState> LockStateAsync(AccountId account, Guid session, string contact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sessionFailures = await Failures(account).CountAsync(failure => failure.SessionId == session, cancellationToken).ConfigureAwait(false);
        var contactLockedUntil = await Failures(account)
            .Where(failure => failure.Contact == contact)
            .MaxAsync(failure => failure.ContactLockedUntil, cancellationToken).ConfigureAwait(false);
        var user = await UserAsync(account, cancellationToken).ConfigureAwait(false);
        return new FactorLockState(sessionFailures, contactLockedUntil, await AccountLockedUntilAsync(user, now).ConfigureAwait(false));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Identity's redemption calls the factor's store, which marks the code used, then updates the user in the unit
    /// of work; a code no unused hash matches comes back as Identity's <c>RecoveryCodeRedemptionFailed</c>. A
    /// correct code returns the account's count to zero with <c>ResetAccessFailedCountAsync</c>. Any other failure
    /// Identity reports is thrown, the unit of work then rolled back.
    /// </remarks>
    public async Task<bool> RedeemAsync(AccountId account, string code, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var user = await UserAsync(account, cancellationToken).ConfigureAwait(false);
        store.RedeemingAt = at;
        IdentityResult redeemed;
        try
        {
            redeemed = await manager.RedeemTwoFactorRecoveryCodeAsync(user, code).ConfigureAwait(false);
        }
        finally
        {
            store.RedeemingAt = null;
        }

        if (!redeemed.Succeeded)
        {
            var refused = manager.ErrorDescriber.RecoveryCodeRedemptionFailed().Code;
            return redeemed.Errors.All(error => error.Code == refused)
                ? false
                : throw new InvalidOperationException("Identity failed to redeem a factor code: " + string.Join(", ", redeemed.Errors.Select(error => error.Code)));
        }

        // On the tracked user, through the store, and not with the manager's ResetAccessFailedCountAsync: that one
        // updates the user a second time, and with nothing saved in between the second update takes the first one's
        // concurrency stamp as the row's, so that the unit of work's commit conflicts with itself. The redemption's
        // own update has already marked the user modified: the commit writes the count with it.
        await store.ResetAccessFailedCountAsync(user, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<FactorLockState> RecordFailureAsync(AccountId account, Guid session, string contact, DateTimeOffset at, CancellationToken cancellationToken)
    {
        // Read before the failure is added: nothing here saves, and the unit of work's commit writes it.
        var before = await LockStateAsync(account, session, contact, at, cancellationToken).ConfigureAwait(false);
        var since = at - FactorLocks.ContactWindow;
        var withinTheWindow = await Failures(account)
            .CountAsync(failure => failure.Contact == contact && failure.FailedAt > since, cancellationToken).ConfigureAwait(false);
        var contactLock = FactorLocks.ContactLockAfter(withinTheWindow + 1, at);
        context.Set<FactorFailureRecord>().Add(new FactorFailureRecord
        {
            Id = Guid.CreateVersion7(at),
            AccountId = account.Value,
            SessionId = session,
            Contact = contact,
            FailedAt = at.ToUniversalTime(),
            ContactLockedUntil = contactLock?.ToUniversalTime(),
        });

        // Every tier counts the failure, whatever the others reach (ADR-ARCH-047 decision 3).
        var user = await UserAsync(account, cancellationToken).ConfigureAwait(false);
        Succeeded(await manager.AccessFailedAsync(user).ConfigureAwait(false), "count a failed proof of the factor");

        return new FactorLockState(
            before.SessionFailures + 1,
            Later(before.ContactLockedUntil, contactLock),
            await AccountLockedUntilAsync(user, at).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task AddProofAsync(FactorProof proof, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proof);
        context.Set<FactorProofRecord>().Add(new FactorProofRecord
        {
            Id = proof.Id.Value,
            AccountId = proof.Account.Value,
            SessionId = proof.Session,
            Operation = FactorOperations.NameOf(proof.Operation),
            Target = proof.Target,
            ProvedAt = proof.ProvedAt.ToUniversalTime(),
            UsedAt = proof.UsedAt?.ToUniversalTime(),
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FactorProof>> ProofsAsync(AccountId account, Guid session, FactorOperation operation, CancellationToken cancellationToken)
    {
        var name = FactorOperations.NameOf(operation);
        var records = await context.Set<FactorProofRecord>().AsNoTracking()
            .Where(proof => proof.AccountId == account.Value && proof.SessionId == session && proof.Operation == name)
            .OrderBy(proof => proof.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. records.Select(record => FactorProof.Restore(
            new FactorProofId(record.Id), new AccountId(record.AccountId), record.SessionId, operation, record.Target, record.ProvedAt, record.UsedAt))];
    }

    /// <inheritdoc />
    public async Task UsedAsync(FactorProof proof, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proof);
        var usedAt = proof.UsedAt ?? throw new InvalidOperationException("A proof is written used only once it is used.");
        var record = await context.Set<FactorProofRecord>().SingleAsync(row => row.Id == proof.Id.Value, cancellationToken).ConfigureAwait(false);
        if (record.UsedAt is not null)
            throw new InvalidOperationException("A factor proof serves one operation: it was already used.");

        record.UsedAt = usedAt.ToUniversalTime();
    }

    /// <summary>The account's record, tracked, its modification stamped: the unit of work's commit writes it.</summary>
    private async Task<AccountUser> StampAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == account.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The account {account.Value} whose factor changes is not stored.");
        user.UpdatedAt = at.ToUniversalTime();
        user.UpdatedBy = by.Value;
        return user;
    }

    private IQueryable<FactorFailureRecord> Failures(AccountId account) =>
        context.Set<FactorFailureRecord>().AsNoTracking().Where(failure => failure.AccountId == account.Value);

    private async Task<AccountUser> UserAsync(AccountId account, CancellationToken cancellationToken) =>
        await context.Users.SingleOrDefaultAsync(row => row.Id == account.Value, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"The account {account.Value} whose factor is proved is not stored.");

    /// <summary>The end of the account's lockout while it runs, moved onto the caller's clock; null when it does not.</summary>
    private async Task<DateTimeOffset?> AccountLockedUntilAsync(AccountUser user, DateTimeOffset now)
    {
        if (!await manager.IsLockedOutAsync(user).ConfigureAwait(false)
            || await manager.GetLockoutEndDateAsync(user).ConfigureAwait(false) is not { } end)
            return null;

        // Identity compares its end with the wall clock (inclusive): the remaining time is measured there.
        var remaining = end - TimeProvider.System.GetUtcNow();
        return now + (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) + TimeSpan.FromTicks(1);
    }

    private static DateTimeOffset? Later(DateTimeOffset? x, DateTimeOffset? y) =>
        x is null ? y : y is null ? x : x > y ? x : y;

    private static void Succeeded(IdentityResult result, string what)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Identity failed to {what}: " + string.Join(", ", result.Errors.Select(error => error.Code)));
    }
}
