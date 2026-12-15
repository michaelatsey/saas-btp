using MicroKit.Domain.ValueObjects.Common;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// The accounts' stronger factors on ASP.NET Core Identity's recovery-code API (ADR-ARCH-048 decision 1): the
/// registration runs Identity's own generation (<see cref="FactorCodeManager"/>) over the factor's store
/// (<see cref="FactorCodeStore"/>), in the request's unit of work, whose commit writes it.
/// </summary>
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
}
