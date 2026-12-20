using MicroKit.Domain.Aggregates;
using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>
/// A recovery of an account (contract.md §2, "Recovery"; TSK-6, TSK-9; BP002-R8 to BP002-R15): what it removes, the
/// contact it adds once it takes effect, who asked it, the person signed in or the platform operator for them, and when it is due. It is pending from its request until
/// it takes effect, is stopped or is cancelled; at most one is pending per account (BP002-R12).
/// </summary>
/// <remarks>
/// While it is pending, the contacts it removes are suspended, and so is the factor when it removes it
/// (BP002-R10). It ends once, at its effect (#282), by its stop or by its cancellation (#283), whichever is written
/// first (ADR-ARCH-049 decision 6).
/// </remarks>
public sealed class Recovery : AuditableAggregateRoot<RecoveryId>
{
    /// <summary>The recovery delay, counted from the request (ADR-ARCH-049 decision 1).</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromDays(7);

    private Recovery(
        RecoveryId id,
        DateTimeOffset requestedAt,
        Actor requestedBy,
        Account account,
        RecoveryKind kind,
        IReadOnlyList<Contact> removed,
        bool removesFactor,
        Contact? added,
        Guid? requesterSession,
        string? requesterContact)
        : base(id, requestedAt, requestedBy)
    {
        var held = account.Contacts.Select(contact => contact.Contact).ToList();
        CheckRule(new RecoveryRemovesSomethingRule(removed, removesFactor));
        CheckRule(new RecoveryRemovesHeldContactsRule(held, removed));
        if (kind == RecoveryKind.SelfService)
        {
            CheckRule(new RecoveryLeavesAContactRule(held, removed));
            CheckRule(new RecoveryKeepsItsRequestersContactRule(held, removed, requesterContact));
        }

        CheckRule(new RecoveryAddsAnUnheldContactRule(held, added));

        Account = account.Id;
        Kind = kind;
        RemovedContacts = removed;
        RemovesFactor = removesFactor;
        AddedContact = added;
        RequesterSession = requesterSession;
        RequesterContact = requesterContact;
        RequestedAt = requestedAt;
        DueAt = requestedAt + Delay;
    }

    private Recovery(
        RecoveryId id,
        AccountId account,
        RecoveryKind kind,
        IReadOnlyList<Contact> removed,
        bool removesFactor,
        Contact? added,
        Guid? requesterSession,
        string? requesterContact,
        DateTimeOffset requestedAt,
        DateTimeOffset dueAt,
        Actor requestedBy)
        : base(id, requestedAt, requestedBy)
    {
        Account = account;
        Kind = kind;
        RemovedContacts = removed;
        RemovesFactor = removesFactor;
        AddedContact = added;
        RequesterSession = requesterSession;
        RequesterContact = requesterContact;
        RequestedAt = requestedAt;
        DueAt = dueAt;
    }

    /// <summary>The account it recovers.</summary>
    public AccountId Account { get; }

    /// <summary>Who asked it: the person, signed in, or the platform operator for them.</summary>
    public RecoveryKind Kind { get; }

    /// <summary>The contacts it removes, suspended while it is pending.</summary>
    public IReadOnlyList<Contact> RemovedContacts { get; }

    /// <summary>Whether it removes the account's stronger factor, suspended while it is pending.</summary>
    public bool RemovesFactor { get; }

    /// <summary>The contact it adds when it takes effect, proved at the request, or null.</summary>
    public Contact? AddedContact { get; }

    /// <summary>The session that asked it, an authorization of the identity service; null for an assisted one, which no session asks.</summary>
    public Guid? RequesterSession { get; }

    /// <summary>
    /// The normalized value of the contact that session was signed in with, whose requests a stop delays (ADR-ARCH-056
    /// decision 1); null for an assisted one, whose budget is its new contact's.
    /// </summary>
    public string? RequesterContact { get; }

    /// <summary>When it was asked.</summary>
    public DateTimeOffset RequestedAt { get; }

    /// <summary>From when it may take effect, unless it was stopped.</summary>
    public DateTimeOffset DueAt { get; }

    /// <summary>How it ended, or null while it is pending.</summary>
    public RecoveryOutcome? Outcome { get; private set; }

    /// <summary>When it ended, or null while it is pending.</summary>
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>
    /// Asks a self-service recovery of <paramref name="account"/>, pending from the instant the clock gives
    /// (TSK-6; contract.md §3.2, "Ask for a self-service recovery").
    /// </summary>
    /// <param name="account">The account, as read under its lock.</param>
    /// <param name="removed">The contacts it removes, as the account holds them.</param>
    /// <param name="removesFactor">Whether it removes the account's factor.</param>
    /// <param name="added">The contact it adds, proved now, or null.</param>
    /// <param name="requesterSession">The session asking.</param>
    /// <param name="requesterContact">The normalized value of the contact that session was signed in with.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// It removes nothing; it removes a contact the account does not hold; it would leave no contact; the
    /// requester's contact is not one it keeps; or it adds a contact the account holds. Checked in that order.
    /// </exception>
    public static Recovery RequestSelfService(
        Account account,
        IReadOnlyCollection<Contact> removed,
        bool removesFactor,
        Contact? added,
        Guid requesterSession,
        string? requesterContact,
        Actor by,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(clock);

        var at = clock.GetUtcNow();
        return new Recovery(
            RecoveryId.New(at), at, by, account, RecoveryKind.SelfService, [.. removed], removesFactor, added, requesterSession, requesterContact);
    }

    /// <summary>
    /// Asks an assisted recovery of <paramref name="account"/>, pending from the instant the clock gives (TSK-9; BP002-R9,
    /// BP002-R10; contract.md §3.4): it removes every contact and the factor if there is one, and adds the contact the
    /// requester has just proved, the only one the account then keeps.
    /// </summary>
    /// <param name="account">The account, as read under its lock.</param>
    /// <param name="hasFactor">Whether the account has a stronger factor.</param>
    /// <param name="added">The new contact, proved now.</param>
    /// <param name="by">The acting actor: the requester, who is not signed in.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">The account holds the new contact.</exception>
    public static Recovery RequestAssisted(Account account, bool hasFactor, Contact added, Actor by, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(clock);

        var at = clock.GetUtcNow();
        return new Recovery(
            RecoveryId.New(at), at, by, account, RecoveryKind.Assisted, [.. account.Contacts.Select(held => held.Contact)], hasFactor, added, null, null);
    }

    /// <summary>
    /// Takes effect, at the instant the clock gives, which is also its modification stamp (TSK-6, BP002-AC-36): once,
    /// from <see cref="DueAt"/> on. The account it recovers is changed with <see cref="Accounts.Account.Recover"/>.
    /// </summary>
    /// <param name="by">The acting actor.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">It has ended, or is not due; nothing changed.</exception>
    public void TakeEffect(Actor by, TimeProvider clock) => End(RecoveryOutcome.TookEffect, by, clock, AtItsDelay);

    /// <summary>
    /// Ends without effect, since its new contact's account has a profile (BP002-R14, BP002-AC-50): once, from
    /// <see cref="DueAt"/> on.
    /// </summary>
    /// <param name="by">The acting actor.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">It has ended, or is not due; nothing changed.</exception>
    public void DoNotTakeEffect(Actor by, TimeProvider clock) => End(RecoveryOutcome.DidNotTakeEffect, by, clock, AtItsDelay);

    /// <summary>
    /// Is stopped by whoever proved a contact it suspends or, from one of its notices, that notice's contact or the factor
    /// it removes (TSK-7, BP002-R11; ADR-ARCH-049 decisions 2, 4 and 6): once, at any time while it is pending, its delay
    /// passed or not. The account changes nothing: what it removes is suspended no more.
    /// </summary>
    /// <param name="by">The acting actor: nobody is signed in, at sign-in or from a notice (<see cref="Actor.Anonymous"/>).</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">It has ended; nothing changed.</exception>
    public void Stop(Actor by, TimeProvider clock) => End(RecoveryOutcome.Stopped, by, clock);

    /// <summary>
    /// Is cancelled signed in with a contact it keeps, whichever session asked it (TSK-7; ADR-ARCH-049 decision 2): once,
    /// as <see cref="Stop"/>.
    /// </summary>
    /// <param name="account">The account it recovers, as read under its lock.</param>
    /// <param name="signedInWith">The normalized value of the contact the cancelling session was signed in with, or null.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="clock">The injected clock, read once.</param>
    /// <exception cref="ArgumentException"><paramref name="account"/> is not the one it recovers.</exception>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// It has ended, or does not keep that contact (<see cref="Keeps"/>); nothing changed.
    /// </exception>
    public void Cancel(Account account, string? signedInWith, Actor by, TimeProvider clock) =>
        End(RecoveryOutcome.Cancelled, by, clock, _ => CheckRule(new RecoveryIsCancelledWithAKeptContactRule(Keeps(account, signedInWith))));

    /// <summary>Whether <paramref name="normalizedValue"/> is a contact <paramref name="account"/> holds now and this recovery does not remove.</summary>
    /// <param name="account">The account it recovers, as read under its lock.</param>
    /// <param name="normalizedValue">A contact's normalized value, or null for none.</param>
    /// <exception cref="ArgumentException"><paramref name="account"/> is not the one it recovers.</exception>
    public bool Keeps(Account account, string? normalizedValue)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Id != Account)
            throw new ArgumentException("A recovery keeps contacts of the account it recovers.", nameof(account));

        return RecoveryKeepsItsRequestersContactRule.IsKept([.. account.Contacts.Select(held => held.Contact)], RemovedContacts, normalizedValue);
    }

    /// <summary>
    /// Rebuilds a stored pending recovery, for the persistence adapter. The rules of its request compare it with the
    /// account as it was then, and are not checked again: the account's own are, when it takes effect.
    /// </summary>
    /// <param name="id">Its identifier.</param>
    /// <param name="account">The account it recovers.</param>
    /// <param name="kind">Who asked it.</param>
    /// <param name="removed">The contacts it removes.</param>
    /// <param name="removesFactor">Whether it removes the account's factor.</param>
    /// <param name="added">The contact it adds, or null.</param>
    /// <param name="requesterSession">The session that asked it; null for an assisted one, and only for it.</param>
    /// <param name="requesterContact">The normalized value of the contact that session was signed in with; null with it.</param>
    /// <param name="requestedAt">When it was asked, which is its creation.</param>
    /// <param name="dueAt">When it is due.</param>
    /// <param name="requestedBy">Who asked it.</param>
    /// <exception cref="ArgumentException">The requester's session and contact are not those of the kind, or an assisted one adds nothing.</exception>
    public static Recovery Restore(
        RecoveryId id,
        AccountId account,
        RecoveryKind kind,
        IReadOnlyCollection<Contact> removed,
        bool removesFactor,
        Contact? added,
        Guid? requesterSession,
        string? requesterContact,
        DateTimeOffset requestedAt,
        DateTimeOffset dueAt,
        Actor requestedBy)
    {
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(requestedBy);
        var fits = kind switch
        {
            RecoveryKind.SelfService => requesterSession is not null && !string.IsNullOrWhiteSpace(requesterContact),
            RecoveryKind.Assisted => requesterSession is null && requesterContact is null && added is not null,
            _ => false,
        };
        if (!fits)
            throw new ArgumentException($"A stored {kind} recovery does not name its requester and its new contact as its kind does.", nameof(kind));

        return new Recovery(
            id, account, kind, [.. removed], removesFactor, added, requesterSession, requesterContact, requestedAt, dueAt, requestedBy);
    }

    private void AtItsDelay(DateTimeOffset at) => CheckRule(new RecoveryIsDueRule(DueAt, at));

    private void End(RecoveryOutcome outcome, Actor by, TimeProvider clock, Action<DateTimeOffset>? check = null)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(clock);

        var at = clock.GetUtcNow();
        Mutate(at, by, () =>
        {
            CheckRule(new RecoveryIsPendingRule(Outcome));
            check?.Invoke(at);
            Outcome = outcome;
            EndedAt = at;
        });
    }
}
