using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Accounts;

/// <summary>The accounts (ADR-ARCH-034 §1: a repository port of the domain).</summary>
/// <remarks>
/// <para>
/// The lookup returns a snapshot taken without a lock. ADR-ARCH-057 decision 5 places the lookup
/// before the account row's lock, (e): a sign-in "looks the account up" after a correct code, then
/// takes (e) (ADR-ARCH-059 keeps it); and a recovery's effect takes ADR-ARCH-054 decision 3's
/// advisory lock on the other account first, (a), so that account is found without taking (e).
/// </para>
/// <para>
/// A unit of work that then reads the account's means to decide on them, or changes them, takes (e)
/// on the account row and reads its contacts again under that lock: it never decides on the
/// snapshot. Contacts are locked only by a unit of work that holds their account's row, per (e). A
/// sign-in, which reads the means and changes none, takes (e) with <see cref="HoldAsync"/>, then looks
/// the contact up again and decides on that second reading (ADR-ARCH-059 decision 4). The load that
/// locks the account row <c>for update</c> before it reads the contacts, and the write-back of changed
/// contacts, come with the first change of contacts; this port has neither.
/// </para>
/// <para>
/// It does not extend MicroKit's <c>IRepository&lt;Account, AccountId&gt;</c>: of that port's five
/// members, only <c>AddAsync</c> holds for this account. <c>GetVersion</c> and the
/// <c>FindAsync</c> that takes an expected version need an aggregate version, which the account
/// does not carry (sql.md "Optimistic concurrency", its exception for this root). <c>FindAsync</c>
/// by identifier promises a tracked aggregate whose changes the next commit writes, which needs the
/// load that takes (e) and the write-back of contacts, both left to the first change of contacts.
/// <c>DeleteAsync</c> deletes an account, which BP-002 never does. The domain then references no
/// persistence abstraction, as the Access module's <c>IProfileRepository</c>.
/// </para>
/// </remarks>
public interface IAccountRepository
{
    /// <summary>
    /// The account that holds <paramref name="contact"/>, compared on its normalized value, or null
    /// when none does: a snapshot taken without a lock, with every contact the account holds and its
    /// four audit values.
    /// </summary>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The account, not <see cref="Account.IsNew"/>, or null.</returns>
    ValueTask<Account?> FindByContactAsync(Contact contact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes class (e) of ADR-ARCH-057 decision 5 on the account's row, <c>for share</c>, until the
    /// caller's transaction ends: while it is held, no other unit of work changes the account's means or
    /// ends its sessions, which take the row <c>for update</c>, and another sign-in to the same account
    /// does not wait. What the caller read of the account before is a snapshot: it reads it again.
    /// </summary>
    /// <param name="account">The account, as <see cref="FindByContactAsync"/> found it.</param>
    /// <param name="cancellationToken">Cancels the hold.</param>
    /// <returns>True when the row is held; false when the account no longer exists.</returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    ValueTask<bool> HoldAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new account to the unit of work: only the instance <see cref="Account.Create"/> returned
    /// (<see cref="Account.IsNew"/>). Its commit fails on the contacts' unique key when another account
    /// holds one of its contacts, whatever its writing (INV-ACCESS-10).
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">Cancels the addition.</param>
    /// <returns>A task completed once the account is added.</returns>
    /// <exception cref="ArgumentException">
    /// The account is not <see cref="Account.IsNew"/>, whatever its identifier or contacts; nothing is
    /// added.
    /// </exception>
    ValueTask AddAsync(Account account, CancellationToken cancellationToken = default);
}
