using MicroKit.Domain.Aggregates;
using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Accounts;

/// <summary>
/// A person's account (contract.md §2, "Account"): an Identity user (ADR-ARCH-042 decision 2),
/// identified by the UUIDv7 that is its <c>sub</c>, that holds at least one confirmed contact from
/// its creation (BP002-R4, INV-ACCESS-11) and each contact once (INV-ACCESS-10).
/// </summary>
/// <remarks>
/// <para>
/// It is created only holding one contact, confirmed (BP002-D1, BP002-AC-09), by
/// <see cref="Create"/>; the persistence adapter rebuilds a stored one with <see cref="Restore"/>.
/// It is auditable (sql.md "Audit / lifecycle"): its creation is stamped once, from the injected
/// clock and the acting actor, and its modification stamps stay null until its first modification.
/// </para>
/// <para>
/// It is not an EF Core entity: the persistence adapter translates it to and from Identity's user
/// row and the rows of its contacts, so it carries no aggregate version (sql.md "Optimistic
/// concurrency", its exception for this root).
/// </para>
/// </remarks>
public sealed class Account : AuditableAggregateRoot<AccountId>
{
    private readonly List<AccountContact> _contacts;

    private Account(AccountId id, DateTimeOffset createdAt, Actor createdBy, List<AccountContact> contacts, bool isNew)
        : base(id, createdAt, createdBy)
    {
        _contacts = contacts;
        IsNew = isNew;

        CheckRule(new AccountHoldsAConfirmedContactRule(_contacts));
        CheckRule(new AccountHoldsEachContactOnceRule(_contacts));
    }

    /// <summary>The contacts the account holds, each confirmed.</summary>
    public IReadOnlyList<AccountContact> Contacts => _contacts.AsReadOnly();

    /// <summary>
    /// Whether this instance is the one <see cref="Create"/> returned: true only there, false on every
    /// instance <see cref="Restore"/> returns. It is not stored. It marks the one instance a repository
    /// may insert (<see cref="IAccountRepository.AddAsync"/>), so that no rebuilt account is inserted
    /// as a new one.
    /// </summary>
    public bool IsNew { get; }

    /// <summary>
    /// Creates an account holding <paramref name="contact"/>, confirmed at the instant the clock gives,
    /// the account's creation instant and the timestamp of its identifier (BP002-D1, BP002-AC-09).
    /// </summary>
    /// <remarks>
    /// The contact must be one <see cref="ContactReader.Read"/> gave in the creating unit of work: a
    /// contact rebuilt from storage by <see cref="ContactReader.Restore"/>, a code challenge's stored
    /// contact included, is refused, since only <see cref="ContactReader.Read"/> checks that a phone
    /// number is valid, mobile and on the destination list (ADR-ARCH-052 decision 1), and decision 4
    /// applies that one reading to every input of a contact. Who <paramref name="createdBy"/> is at
    /// sign-in is the sign-in's choice.
    /// </remarks>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="createdBy">The acting actor.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <returns>The new account, <see cref="IsNew"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="contact"/> was rebuilt from storage.</exception>
    public static Account Create(Contact contact, Actor createdBy, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(createdBy);
        ArgumentNullException.ThrowIfNull(clock);
        if (contact.IsRestored)
            throw new ArgumentException(
                "A new account holds a contact read by ContactReader.Read, never one rebuilt from storage (ADR-ARCH-052 decisions 1 and 4).",
                nameof(contact));

        var at = clock.GetUtcNow();
        return new Account(AccountId.New(at), at, createdBy, [new AccountContact(contact, at)], isNew: true);
    }

    /// <summary>
    /// Adds <paramref name="contact"/>, confirmed at the instant the clock gives, which is also the
    /// account's modification stamp (TSK-3; contract.md §3.2, "Add a contact"; BP002-AC-03).
    /// </summary>
    /// <remarks>
    /// The caller has proved the contact's code and checked that no other account holds it: across
    /// accounts, the contacts' unique key refuses it at the commit (INV-ACCESS-10). The contact must be
    /// one <see cref="ContactReader.Read"/> gave in the caller's unit of work, as for <see cref="Create"/>
    /// (ADR-ARCH-052 decision 4). No limit on the number of contacts is set: process.md leaves it open.
    /// </remarks>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="contact"/> was rebuilt from storage.</exception>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// The account already holds the contact; nothing changed.
    /// </exception>
    public void AddContact(Contact contact, Actor by, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(clock);
        if (contact.IsRestored)
            throw new ArgumentException(
                "An added contact is read by ContactReader.Read, never rebuilt from storage (ADR-ARCH-052 decisions 1 and 4).",
                nameof(contact));

        var at = clock.GetUtcNow();
        var added = new AccountContact(contact, at);
        Mutate(at, by, () =>
        {
            // Checked before the assignment, so that a broken rule leaves the account as it was.
            CheckRule(new AccountHoldsEachContactOnceRule([.. _contacts, added]));
            _contacts.Add(added);
        });
    }

    /// <summary>
    /// Rebuilds a stored account, for the persistence adapter: its rules are checked again, so an
    /// account rebuilt from storage holds at least one contact, each once; a stored modification
    /// stamp is replayed, so the account carries the four audit values stored.
    /// </summary>
    /// <param name="id">Its identifier.</param>
    /// <param name="createdAt">When it was created.</param>
    /// <param name="createdBy">Who created it.</param>
    /// <param name="updatedAt">When it was last modified, or null when never; given with <paramref name="updatedBy"/>.</param>
    /// <param name="updatedBy">Who last modified it, or null when never; given with <paramref name="updatedAt"/>.</param>
    /// <param name="contacts">Its contacts.</param>
    /// <returns>The account, not <see cref="IsNew"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="createdBy"/> or <paramref name="contacts"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The identifier is empty, a contact is null, or only one of <paramref name="updatedAt"/> and
    /// <paramref name="updatedBy"/> is given.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="updatedAt"/> precedes <paramref name="createdAt"/>.</exception>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// The account holds no contact, or one contact twice.
    /// </exception>
    public static Account Restore(
        AccountId id,
        DateTimeOffset createdAt,
        Actor createdBy,
        DateTimeOffset? updatedAt,
        Actor? updatedBy,
        IEnumerable<AccountContact> contacts)
    {
        ArgumentNullException.ThrowIfNull(createdBy);
        ArgumentNullException.ThrowIfNull(contacts);
        if (id.Value == Guid.Empty)
            throw new ArgumentException("An account has an identifier.", nameof(id));
        if (updatedAt.HasValue != updatedBy is not null)
            throw new ArgumentException("A modification is stamped with its instant and its actor together.", nameof(updatedBy));

        var held = contacts.ToList();
        if (held.Any(contact => contact is null))
            throw new ArgumentException("A held contact is not null.", nameof(contacts));

        var account = new Account(id, createdAt, createdBy, held, isNew: false);
        if (updatedAt is { } at)
            account.Mutate(at, updatedBy!, static () => { });

        return account;
    }
}
