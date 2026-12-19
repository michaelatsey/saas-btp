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
/// the contact up again and decides on that second reading (ADR-ARCH-059 decision 4); when a recovery's effect
/// gave the contact to another account meanwhile, it looks the contact up once more, no account's row held (#482). A signed-in
/// operation takes (e) first, <see cref="HoldAsync"/> to read and <see cref="HoldForChangeAsync"/> to
/// change the account's means or end its sessions, then reads the account with <see cref="FindAsync"/>.
/// It writes a changed account back with <see cref="UpdateAsync"/>.
/// </para>
/// <para>
/// The addition of a contact (#276; ADR-ARCH-057 decision 5) takes the contact's code challenge (b) and
/// verifies the code; only after a correct code does it look up, with <see cref="FindByContactAsync"/>,
/// the account that holds the contact, for its identifier alone; then (e) on the caller's row
/// <c>for update</c> and, when another account held the contact, that account's row <c>for share</c>,
/// the two in ascending order of identifier; then it reads both again under those locks and decides on
/// that second reading. Additions and creations of a contact all take its challenge first, so they do
/// not race; a recovery's effect (#282) passes a contact without its challenge (ADR-ARCH-054 decision 3):
/// an addition that finds it passed under its locks, or meets the contacts' unique key at its commit,
/// is answered 409 as a contact another account holds, and writes nothing of the addition.
/// </para>
/// <para>
/// A recovery's effect (#282) takes (e) on the recovered account's row and on the row of the account that
/// holds its new contact, both <c>for update</c>, in ascending order of identifier, after that other
/// account's advisory lock (a), and reads both again under them; without a profile, that other account
/// ends with <see cref="EndAsync"/> (BP002-R14).
/// </para>
/// <para>
/// The removal of a contact (#277) takes the removed contact's challenge (b) and verifies its code, then (e)
/// on the caller's row <c>for update</c>, and reads the account again under it. The change of a contact takes
/// the challenges of both contacts (b), in <see cref="Codes.ChallengeOrder"/>, verifies both codes, then
/// takes the same rows as the addition does; a contact passed by an effect meanwhile is answered 409, as the
/// addition.
/// </para>
/// <para>
/// It does not extend MicroKit's <c>IRepository&lt;Account, AccountId&gt;</c>: of that port's five
/// members, only <c>AddAsync</c> holds for this account. <c>GetVersion</c> and the
/// <c>FindAsync</c> that takes an expected version need an aggregate version, which the account
/// does not carry (sql.md "Optimistic concurrency", its exception for this root). That port's
/// <c>FindAsync</c> by identifier promises a tracked aggregate whose changes the next commit writes;
/// this port's <see cref="FindAsync"/> returns a snapshot, written back by <see cref="UpdateAsync"/>.
/// <c>DeleteAsync</c> deletes a tracked aggregate at the commit, when <see cref="EndAsync"/> deletes the
/// row at once. The domain then references no persistence abstraction, as the Access module's
/// <c>IProfileRepository</c>.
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
    /// The account <paramref name="account"/>, or null when it does not exist: a snapshot taken without a
    /// lock, as <see cref="FindByContactAsync"/>'s. Read once the caller holds the account's row, it is
    /// what no other unit of work changes until the caller's transaction ends.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The account, not <see cref="Account.IsNew"/>, or null.</returns>
    ValueTask<Account?> FindAsync(AccountId account, CancellationToken cancellationToken = default);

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
    /// Takes class (e) on the account's row <c>for update</c>, until the caller's transaction ends: for a
    /// unit of work that changes the account's means or ends its sessions. Every sign-in and every other
    /// signed-in operation of the account waits for it. It is the unit of work's first lock on that row,
    /// never an upgrade of <see cref="HoldAsync"/>'s.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">Cancels the hold.</param>
    /// <returns>True when the row is held; false when the account does not exist.</returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    ValueTask<bool> HoldForChangeAsync(AccountId account, CancellationToken cancellationToken = default);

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

    /// <summary>
    /// Writes <paramref name="account"/>, read with <see cref="FindAsync"/> and changed since, to the unit
    /// of work: each contact it holds that is not stored is added, each stored contact it no longer holds is
    /// deleted, and its modification stamp written. The unit of work's commit writes all of it at once, so a
    /// change of a contact is never written half; it fails on the contacts' unique key when another account
    /// holds an added contact (INV-ACCESS-10), and then writes nothing.
    /// </summary>
    /// <remarks>
    /// The caller holds the account's row <c>for update</c> (<see cref="HoldForChangeAsync"/>), in the unit
    /// of work's transaction, and the account it writes holds at least one contact (<see cref="Account"/>'s
    /// rules, INV-ACCESS-11): the removal and the change of a contact (#277) read the account again under that
    /// lock, so two removals at once of an account's two contacts serialize, and the second sees one contact.
    /// </remarks>
    /// <param name="account">The account, not <see cref="Account.IsNew"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task completed once the changes are in the unit of work.</returns>
    /// <exception cref="ArgumentException">The account is <see cref="Account.IsNew"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// No unit of work's transaction is open, or the account is not stored. Nothing is written.
    /// </exception>
    ValueTask UpdateAsync(Account account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends <paramref name="account"/>: deletes its row at once, with its contacts, its factor and its proofs, so that
    /// a contact it held can be given to another account by the same unit of work's commit (BP002-R14).
    /// </summary>
    /// <remarks>
    /// The caller holds its row <c>for update</c> (<see cref="HoldForChangeAsync"/>), has deleted its recoveries, and
    /// ends its sessions, which no key binds to it.
    /// </remarks>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">Cancels the deletion.</param>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open, or the account is not stored.</exception>
    ValueTask EndAsync(AccountId account, CancellationToken cancellationToken = default);
}
