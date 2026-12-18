using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Factors;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The accounts' stronger factors (contract.md §2, "Stronger factor"; ADR-ARCH-048 decision 1): a set of ten
/// one-time codes of 12 digits, held through ASP.NET Core Identity's recovery-code API, which the Adapters
/// implement (ADR-ARCH-034 decision 1), each stored only as a salted hash.
/// </summary>
/// <remarks>
/// A factor's rows belong to its account, class (e) of ADR-ARCH-057 decision 5: the caller holds the account's
/// row in the unit of work's transaction, <c>for update</c> to register, replace, remove or prove, and the unit of
/// work's commit writes what <see cref="RegisterAsync"/>, <see cref="ReplaceAsync"/>, <see cref="RemoveAsync"/>,
/// <see cref="RedeemAsync"/>, <see cref="RecordFailureAsync"/>, <see cref="AddProofAsync"/>, <see cref="UsedAsync"/>
/// and <see cref="VoidProofsAsync"/> change. The factor proofs and the failure counts of
/// ADR-ARCH-047 decision 3 are rows of the same class (#279).
/// </remarks>
internal interface IFactorStore
{
    /// <summary>How many codes of <paramref name="account"/>'s factor remain, or null when it has none.</summary>
    /// <param name="account">The account, whose row the caller holds.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The codes no proof has used, or null.</returns>
    Task<int?> RemainingAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// Registers a factor for <paramref name="account"/>, which has none, in the caller's unit of work, and
    /// stamps the account's modification with <paramref name="at"/> and <paramref name="by"/>.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="at">The registration's instant.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The ten codes, to be shown once and never written anywhere else (contract.md §6).</returns>
    /// <exception cref="InvalidOperationException">The account already has a factor, or is not stored; nothing is written.</exception>
    Task<IReadOnlyList<string>> RegisterAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the factor of <paramref name="account"/> with a new set of ten codes in the caller's unit of work, the
    /// former codes voided (ADR-ARCH-048 decision 1; #280), and stamps the account's modification with
    /// <paramref name="at"/> and <paramref name="by"/>.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="at">The replacement's instant.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The ten new codes, to be shown once and never written anywhere else (contract.md §6).</returns>
    /// <exception cref="InvalidOperationException">The account has no factor, or is not stored; nothing is written.</exception>
    Task<IReadOnlyList<string>> ReplaceAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the factor of <paramref name="account"/>, its codes with it, in the caller's unit of work (ADR-ARCH-048
    /// decision 1; #280), and stamps the account's modification with <paramref name="at"/> and <paramref name="by"/>.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="at">The removal's instant.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <exception cref="InvalidOperationException">The account has no factor, or is not stored; nothing is written.</exception>
    Task RemoveAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken);

    /// <summary>
    /// Voids every proof of <paramref name="account"/> not used yet, of every session and for every operation, in the
    /// caller's unit of work: a proof proves the factor it was granted under, and serves nothing once that factor is
    /// replaced or removed (ADR-ARCH-048 decisions 1 and 6; #280). A proof already used, or marked used in this unit
    /// of work, is kept.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    Task VoidProofsAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// The state of the factor's locks for <paramref name="session"/>, signed in with <paramref name="contact"/>, at
    /// <paramref name="now"/> (ADR-ARCH-047 decision 3).
    /// </summary>
    /// <param name="account">The account, whose row the caller holds.</param>
    /// <param name="session">The caller's session.</param>
    /// <param name="contact">The normalized value of the contact the session was signed in with.</param>
    /// <param name="now">The instant, read once the account's row is held.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The session's failures, the contact's latest lock end, and the account lockout still running.</returns>
    Task<FactorLockState> LockStateAsync(AccountId account, Guid session, string contact, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Proves the factor with <paramref name="code"/> through Identity's recovery-code redemption: when it is one of
    /// the unused codes, that code is used at <paramref name="at"/> and the account-wide count returned to zero.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>, and which has a factor.</param>
    /// <param name="code">A well-formed code (<see cref="FactorCode.IsWellFormed"/>).</param>
    /// <param name="at">The proof's instant.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>Whether the code was correct.</returns>
    Task<bool> RedeemAsync(AccountId account, string code, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Counts a failed proof of <paramref name="session"/>, signed in with <paramref name="contact"/>: per session,
    /// per contact (locking it <see cref="FactorLocks.ContactLockDuration"/> at the
    /// <see cref="FactorLocks.ContactFailures"/>th within <see cref="FactorLocks.ContactWindow"/>), and across the
    /// account with Identity's <c>AccessFailedAsync</c>.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="session">The caller's session.</param>
    /// <param name="contact">The normalized value of the contact the session was signed in with.</param>
    /// <param name="at">The failure's instant.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The state of the locks once the failure is counted.</returns>
    Task<FactorLockState> RecordFailureAsync(AccountId account, Guid session, string contact, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Adds <paramref name="proof"/> to the unit of work.</summary>
    Task AddProofAsync(FactorProof proof, CancellationToken cancellationToken);

    /// <summary>The proofs <paramref name="session"/> of <paramref name="account"/> was granted for <paramref name="operation"/>.</summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="session">The caller's session: another session's proofs are never read.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    Task<IReadOnlyList<FactorProof>> ProofsAsync(AccountId account, Guid session, FactorOperation operation, CancellationToken cancellationToken);

    /// <summary>Writes the use of <paramref name="proof"/>, as <see cref="FactorProof.Use"/> set it, to the unit of work.</summary>
    Task UsedAsync(FactorProof proof, CancellationToken cancellationToken);
}

/// <summary>The state of the factor's locks for one session (ADR-ARCH-047 decision 3).</summary>
/// <param name="SessionFailures">The session's failed proofs.</param>
/// <param name="ContactLockedUntil">The end of the latest lock of the session's contact, or null.</param>
/// <param name="AccountLockedUntil">
/// The end of Identity's lockout of the account when it is running, on the caller's clock, or null.
/// </param>
internal sealed record FactorLockState(int SessionFailures, DateTimeOffset? ContactLockedUntil, DateTimeOffset? AccountLockedUntil)
{
    /// <summary>Whether the session may use the factor at <paramref name="now"/>.</summary>
    public FactorLock At(DateTimeOffset now) => FactorLocks.Of(SessionFailures, ContactLockedUntil, AccountLockedUntil, now);
}
