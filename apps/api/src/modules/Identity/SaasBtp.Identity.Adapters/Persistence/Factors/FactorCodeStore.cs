using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// The recovery-code store of the stronger factor (ADR-ARCH-048 decision 1): Identity's
/// <see cref="IUserTwoFactorRecoveryCodeStore{TUser}"/> on the module's context, which keeps each code only as the
/// salted hash the container's <see cref="IPasswordHasher{TUser}"/> makes of it, in <c>identity.factor_codes</c>,
/// under the account's one row of <c>identity.factors</c>, never in plain text (contract.md §6).
/// </summary>
/// <remarks>
/// <para>
/// Identity's own store keeps the codes in plain text, joined in one token row (dotnet/aspnetcore
/// <c>v10.0.16</c>, <c>src/Identity/Extensions.Stores/src/UserStoreBase.cs</c>, <c>ReplaceCodesAsync</c>): its
/// three recovery-code methods are overridden here, and every other member stays Identity's. It saves nothing
/// itself (<c>AutoSaveChanges</c> off): the
/// unit of work's commit writes what it adds, in the transaction that holds the account's row.
/// </para>
/// <para>
/// The salt: Identity's hasher, in its version 3 format, draws a salt of <c>128 / 8</c> bytes for each hash
/// (dotnet/aspnetcore <c>v10.0.16</c>, <c>src/Identity/Extensions.Core/src/PasswordHasher.cs</c>,
/// <c>HashPasswordV3</c>: <c>saltSize: 128 / 8</c>; its header: "Version 3: PBKDF2 with HMAC-SHA512, 128-bit
/// salt, 256-bit subkey"), at least the 32 bits NIST SP 800-63B-4 §3.1.2.2 requires. The hasher that runs is the
/// shared framework's (<c>Microsoft.AspNetCore.App</c>, 10.0); <c>FactorRegistrationTests</c> reads the salt
/// length of every stored hash.
/// </para>
/// <para>
/// Proving the factor (<see cref="RedeemCodeAsync"/>) is the factor proof's (#279), and replacing a set is its
/// own sub-issue: both are refused here until they come.
/// </para>
/// </remarks>
internal sealed class FactorCodeStore : UserOnlyStore<AccountUser, IdentityStoreDbContext, Guid>
{
    /// <summary>The codes of a factor (ADR-ARCH-048 decision 1).</summary>
    public const int CodeCount = 10;

    private readonly IPasswordHasher<AccountUser> _hasher;

    /// <summary>The store on the module's context, hashing with the container's hasher.</summary>
    public FactorCodeStore(IdentityStoreDbContext context, IPasswordHasher<AccountUser> hasher, IdentityErrorDescriber? describer = null)
        : base(context, describer)
    {
        _hasher = hasher;
        AutoSaveChanges = false;
    }

    /// <summary>The instant the next set is registered at, which the caller sets before the generation.</summary>
    public DateTimeOffset? RegisteringAt { get; set; }

    /// <summary>
    /// Registers <paramref name="recoveryCodes"/> as the account's factor: one <c>identity.factors</c> row and one
    /// hash a code, added to the unit of work.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The instant is not set; the set is not ten distinct codes; or the account already has a factor. Nothing is
    /// added.
    /// </exception>
    public override async Task ReplaceCodesAsync(AccountUser user, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(recoveryCodes);
        cancellationToken.ThrowIfCancellationRequested();

        var at = RegisteringAt ?? throw new InvalidOperationException("A factor is registered at an instant the caller sets.");
        var codes = recoveryCodes.ToList();
        if (codes.Count != CodeCount || codes.Distinct(StringComparer.Ordinal).Count() != CodeCount)
            throw new InvalidOperationException($"A factor is a set of {CodeCount} distinct codes.");
        if (await Context.Set<FactorRecord>().AnyAsync(factor => factor.AccountId == user.Id, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("The account already has a factor: replacing it is its own operation.");

        var factor = new FactorRecord { Id = Guid.CreateVersion7(at), AccountId = user.Id, RegisteredAt = at.ToUniversalTime() };
        Context.Set<FactorRecord>().Add(factor);
        foreach (var code in codes)
        {
            Context.Set<FactorCodeRecord>().Add(new FactorCodeRecord
            {
                Id = Guid.CreateVersion7(at),
                FactorId = factor.Id,
                Hash = _hasher.HashPassword(user, code),
            });
        }
    }

    /// <summary>The codes of the account's factor that no proof has used; 0 when it has none.</summary>
    public override async Task<int> CountCodesAsync(AccountUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        return await (
                from code in Context.Set<FactorCodeRecord>().AsNoTracking()
                join factor in Context.Set<FactorRecord>().AsNoTracking() on code.FactorId equals factor.Id
                where factor.AccountId == user.Id && code.UsedAt == null
                select code.Id)
            .CountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Refused: proving the factor is the factor proof's (#279).</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override Task<bool> RedeemCodeAsync(AccountUser user, string code, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Proving the factor comes with the factor proof (#279).");
}
