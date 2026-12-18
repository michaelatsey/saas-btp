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
/// Proving the factor (<see cref="RedeemCodeAsync"/>, #279) compares the candidate with the hash of each code not used
/// yet, and marks the matching one used. Replacing a set (#280) runs the same generation in the replacing mode
/// (<see cref="Replacing"/>), which voids the former codes.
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

    /// <summary>The instant the next redemption uses its code at, which the caller sets before it.</summary>
    public DateTimeOffset? RedeemingAt { get; set; }

    /// <summary>
    /// Whether the next set replaces the account's factor's codes (#280) rather than registering a factor, which the
    /// caller sets before the generation.
    /// </summary>
    public bool Replacing { get; set; }

    /// <summary>
    /// Registers <paramref name="recoveryCodes"/> as the account's factor: one <c>identity.factors</c> row and one
    /// hash a code, added to the unit of work. In the replacing mode (<see cref="Replacing"/>), the codes of the
    /// account's factor are removed from the unit of work, voided (ADR-ARCH-048 decision 1), and the new hashes added
    /// under the same factor, whose row and registration instant are kept.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The instant is not set; the set is not ten distinct codes; the account already has a factor, when registering;
    /// or it has none, when replacing. Nothing is added or removed.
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

        var existing = await Context.Set<FactorRecord>().SingleOrDefaultAsync(factor => factor.AccountId == user.Id, cancellationToken).ConfigureAwait(false);
        FactorRecord factor;
        if (Replacing)
        {
            factor = existing ?? throw new InvalidOperationException("The account has no factor to replace.");
            var former = await Context.Set<FactorCodeRecord>().Where(code => code.FactorId == factor.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            Context.Set<FactorCodeRecord>().RemoveRange(former);
        }
        else
        {
            if (existing is not null)
                throw new InvalidOperationException("The account already has a factor: replacing it is its own operation.");

            factor = new FactorRecord { Id = Guid.CreateVersion7(at), AccountId = user.Id, RegisteredAt = at.ToUniversalTime() };
            Context.Set<FactorRecord>().Add(factor);
        }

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

    /// <summary>
    /// Whether <paramref name="code"/> is one of the account's codes no proof has used: each unused hash is compared
    /// with the container's hasher, a match (a hash in an older format included) is marked used at
    /// <see cref="RedeemingAt"/> in the unit of work, and nothing is saved here. At most ten comparisons
    /// (ADR-ARCH-048 decision 7).
    /// </summary>
    /// <exception cref="InvalidOperationException">The instant is not set; nothing is changed.</exception>
    public override async Task<bool> RedeemCodeAsync(AccountUser user, string code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(code);
        cancellationToken.ThrowIfCancellationRequested();

        var at = RedeemingAt ?? throw new InvalidOperationException("A factor code is used at an instant the caller sets.");
        var unused = await (
                from stored in Context.Set<FactorCodeRecord>()
                join factor in Context.Set<FactorRecord>() on stored.FactorId equals factor.Id
                where factor.AccountId == user.Id && stored.UsedAt == null
                orderby stored.Id
                select stored)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var stored in unused)
        {
            if (_hasher.VerifyHashedPassword(user, stored.Hash, code) is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded)
            {
                stored.UsedAt = at.ToUniversalTime();
                return true;
            }
        }

        return false;
    }
}
