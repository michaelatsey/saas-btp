using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>The code challenges, one per normalized contact (ADR-ARCH-034 §1: a repository port of the domain).</summary>
/// <remarks>
/// <para>
/// A challenge is held, never only read: <see cref="HoldAsync"/> creates the contact's challenge if none
/// exists, by an insert that does nothing on conflict, then locks it for the rest of the caller's
/// transaction, class (b) of ADR-ARCH-057 decision 5, so that two requests for one contact, the first two
/// included, serialize on its row. What it holds belongs to that transaction: a later unit of work, even
/// in the same scope, holds the row again, under its own lock, and reads it as committed.
/// </para>
/// <para>
/// Within one unit of work, challenges are held in ascending order of the normalized value, compared
/// byte-wise in UTF-8, never by the database's collation nor by UTF-16 code units: SQL that orders
/// challenges for locking sorts with <c>collate "C"</c>. A unit of work takes the accepted Turnstile token's row before any
/// challenge, and a challenge before any later class.
/// </para>
/// <para>
/// The caller changes the challenge through its methods and saves nothing itself: the unit of work's
/// <c>CommitAsync</c>, called inside the transaction before the operation returns, writes every challenge
/// held in it. MicroKit's <c>ExecuteAsync</c> commits the transaction without that flush, so an operation
/// that does not call <c>CommitAsync</c> writes no change it made to a challenge; the row
/// <see cref="HoldAsync"/> created, with no code, is still committed with the transaction. A unit of work that counts the daily ceiling,
/// class (h), flushes before counting it, so that nothing but the commit follows the count.
/// </para>
/// <para>
/// A unit of work that verified a code commits after a wrong or locking answer too: one that ends in a
/// failed result through <c>TryExecuteAsync</c>, or throws, rolls back, and the failure it counted and
/// any lock are lost (ADR-ARCH-047 decision 1).
/// </para>
/// <para>
/// It does not extend MicroKit's <c>IRepository&lt;CodeChallenge, CodeChallengeId&gt;</c>: no caller finds
/// a challenge by identifier or states an expected version, and only <see cref="ForgetCreatedAsync"/>
/// deletes a row, the one its own transaction created; every caller holds the challenge of a contact it read.
/// </para>
/// <para>
/// The identity host's scheduler erases the challenges that no longer serve, outside this port (ADR-ARCH-079
/// decision 1), never one that a unit of work holds. <see cref="HoldAsync"/> creates again a challenge erased
/// before it locked it, so its caller never sees the erasure: the contact is one never seen.
/// </para>
/// </remarks>
public interface ICodeChallengeRepository
{
    /// <summary>
    /// The challenge of <paramref name="contact"/>, created with no code if none exists, locked until the
    /// caller's transaction ends; the same instance when this transaction already holds it.
    /// </summary>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/> in the caller's unit of work.</param>
    /// <param name="cancellationToken">Cancels the hold.</param>
    /// <returns>The challenge, whose contact is <paramref name="contact"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// No unit of work's transaction is open; or this transaction already holds a challenge whose
    /// normalized value sorts after <paramref name="contact"/>'s.
    /// </exception>
    ValueTask<CodeChallenge> HoldAsync(Contact contact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the row of <paramref name="challenge"/> when this transaction's <see cref="HoldAsync"/> created
    /// it and it still holds no code, no failure and no lock: for a refusal that commits and must leave no new
    /// challenge row (contract.md §3.2, "A refusal writes nothing of the operation"; #276). A row that existed
    /// before, empty or not, is left to the scheduler's erasure (ADR-ARCH-079 decision 1);
    /// a concurrent insert waits on the uncommitted row and inserts it again once it is gone. The challenge is
    /// no longer held afterwards.
    /// </summary>
    /// <param name="challenge">A challenge this transaction holds.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <returns>Whether the row was deleted.</returns>
    ValueTask<bool> ForgetCreatedAsync(CodeChallenge challenge, CancellationToken cancellationToken = default);
}
