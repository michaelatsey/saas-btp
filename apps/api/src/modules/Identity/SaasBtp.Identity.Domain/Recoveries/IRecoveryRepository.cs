using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>The recoveries and the request waits (contract.md §2; ADR-ARCH-034 §1: a repository port of the domain).</summary>
/// <remarks>
/// A recovery's row belongs to its account's, class (e) of ADR-ARCH-057 decision 5: it is written only by a unit of
/// work that holds that account's row <c>for update</c>, so a read under the account's row, held either way, sees
/// every recovery committed before it. A wait's row is class (c), taken before the account.
/// </remarks>
public interface IRecoveryRepository
{
    /// <summary>The pending recovery of <paramref name="account"/>, or null; read with no lock of its own.</summary>
    Task<PendingRecovery?> PendingAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>Adds <paramref name="recovery"/>, pending, in the caller's unit of work, the account's row held <c>for update</c>.</summary>
    /// <remarks>The unique key of one pending recovery per account (BP002-R12) holds it at the statement.</remarks>
    Task AddAsync(Recovery recovery, CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds, class (c), the wait of self-service requests made through <paramref name="requesterContact"/>
    /// (ADR-ARCH-056 decision 1), its row created when there is none, and returns until when it refuses a request,
    /// or null when none does now.
    /// </summary>
    /// <param name="requesterContact">The normalized value of the contact the requesting session was signed in with.</param>
    /// <param name="now">The instant asked.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    Task<DateTimeOffset?> HoldSelfServiceWaitAsync(string requesterContact, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>The pending recoveries, self-service and assisted, due at <paramref name="now"/>, the first due first; read with no lock.</summary>
    Task<IReadOnlyList<RecoveryId>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// The recovery <paramref name="recovery"/> while it is pending, or null once it has ended or is not stored: a
    /// snapshot, read with no lock of its own. Read under its account's row, it is what no other unit of work changes.
    /// </summary>
    Task<Recovery?> FindPendingAsync(RecoveryId recovery, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes how <paramref name="recovery"/>, read with <see cref="FindPendingAsync"/>, ended, in the caller's unit of
    /// work, its account's row held <c>for update</c>; for an assisted one, appends to its record the row of its outcome,
    /// dated at its end (ADR-ARCH-050 decision 3). Its effect, its end without effect and its stop are written here; a
    /// recovery deleted with its account gets its outcome row from <see cref="DeleteOfAsync"/>.
    /// </summary>
    /// <exception cref="ArgumentException">It has not ended.</exception>
    /// <exception cref="InvalidOperationException">
    /// It is not pending; or it is assisted, and was cancelled or has no request's row in its record.
    /// </exception>
    Task EndAsync(Recovery recovery, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts, at <paramref name="endedAt"/>, one more self-service request made through <paramref name="requesterContact"/>
    /// stopped or cancelled, its wait held with <see cref="HoldSelfServiceWaitAsync"/>: the next one waits as
    /// <see cref="RecoveryWait"/> says (ADR-ARCH-056 decision 1).
    /// </summary>
    Task CountStopAsync(string requesterContact, DateTimeOffset endedAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// The last ended recovery of <paramref name="account"/> still stored, or null: read with no lock of its own. Under the
    /// account's row, no other unit of work ends one after it.
    /// </summary>
    Task<EndedRecovery?> LastEndedAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a recovery that removed <paramref name="contact"/>, of whichever account, took effect at
    /// <paramref name="since"/> or after; read with no lock.
    /// </summary>
    Task<bool> TookEffectSinceAsync(Contact contact, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns to none the wait of self-service requests made through <paramref name="requesterContact"/>, held with
    /// <see cref="HoldSelfServiceWaitAsync"/>: a request of that contact took effect (ADR-ARCH-056 decision 1).
    /// </summary>
    Task ResetSelfServiceWaitAsync(string requesterContact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes, at once, every recovery of <paramref name="account"/>, whose row the caller holds <c>for update</c>:
    /// before the account itself ends (BP002-R14), which the database refuses while it has one. Its pending assisted
    /// recovery, if any, did not take effect: the row of that outcome, dated <paramref name="endedAt"/>, is appended to its
    /// record first (ADR-ARCH-050 decision 3).
    /// </summary>
    /// <param name="account">The account that ends.</param>
    /// <param name="endedAt">The instant it ends.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    Task DeleteOfAsync(AccountId account, DateTimeOffset endedAt, CancellationToken cancellationToken = default);
}

/// <summary>A pending recovery as it is read: what it removes and when it is due.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Kind">Who asked it.</param>
/// <param name="RemovedContacts">The contacts it removes, suspended, as the account holds them.</param>
/// <param name="RemovesFactor">Whether it removes the factor, suspended.</param>
/// <param name="DueAt">When it takes effect unless stopped.</param>
public sealed record PendingRecovery(
    RecoveryId Id, RecoveryKind Kind, IReadOnlyList<Contact> RemovedContacts, bool RemovesFactor, DateTimeOffset DueAt);

/// <summary>A recovery that ended, as it is read.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="RequesterContact">The normalized value of the contact the requesting session was signed in with; null for an assisted one.</param>
public sealed record EndedRecovery(RecoveryId Id, RecoveryOutcome Outcome, string? RequesterContact);

/// <summary>Who asked a recovery (ADR-ARCH-049, ADR-ARCH-056).</summary>
public enum RecoveryKind
{
    /// <summary>Asked signed in, through a contact it keeps (TSK-6).</summary>
    SelfService = 1,

    /// <summary>Asked through the operator (TSK-9), with the assisted-recovery sub-issue (#286).</summary>
    Assisted = 2,
}
