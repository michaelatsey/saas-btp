using MicroKit.Domain.Aggregates;
using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>
/// A recovery of an account (contract.md §2, "Recovery"; TSK-6; BP002-R8 to BP002-R15): what it removes, the
/// contact it adds once it takes effect, who asked it, and when it is due. It is pending from its request until
/// it takes effect, is stopped or is cancelled; at most one is pending per account (BP002-R12).
/// </summary>
/// <remarks>
/// While it is pending, the contacts it removes are suspended, and so is the factor when it removes it
/// (BP002-R10). This class creates a self-service one; its outcomes come with the sub-issues that take its effect
/// (#282) and stop or cancel it (#283, #284).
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
        IReadOnlyList<Contact> removed,
        bool removesFactor,
        Contact? added,
        Guid requesterSession,
        string? requesterContact)
        : base(id, requestedAt, requestedBy)
    {
        var held = account.Contacts.Select(contact => contact.Contact).ToList();
        CheckRule(new RecoveryRemovesSomethingRule(removed, removesFactor));
        CheckRule(new RecoveryRemovesHeldContactsRule(held, removed));
        CheckRule(new RecoveryLeavesAContactRule(held, removed));
        CheckRule(new RecoveryKeepsItsRequestersContactRule(held, removed, requesterContact));
        CheckRule(new RecoveryAddsAnUnheldContactRule(held, added));

        Account = account.Id;
        RemovedContacts = removed;
        RemovesFactor = removesFactor;
        AddedContact = added;
        RequesterSession = requesterSession;
        RequesterContact = requesterContact!;
        RequestedAt = requestedAt;
        DueAt = requestedAt + Delay;
    }

    /// <summary>The account it recovers.</summary>
    public AccountId Account { get; }

    /// <summary>The contacts it removes, suspended while it is pending.</summary>
    public IReadOnlyList<Contact> RemovedContacts { get; }

    /// <summary>Whether it removes the account's stronger factor, suspended while it is pending.</summary>
    public bool RemovesFactor { get; }

    /// <summary>The contact it adds when it takes effect, proved at the request, or null.</summary>
    public Contact? AddedContact { get; }

    /// <summary>The session that asked it, an authorization of the identity service.</summary>
    public Guid RequesterSession { get; }

    /// <summary>The normalized value of the contact that session was signed in with (ADR-ARCH-056 decision 1).</summary>
    public string RequesterContact { get; }

    /// <summary>When it was asked.</summary>
    public DateTimeOffset RequestedAt { get; }

    /// <summary>From when it may take effect, unless it was stopped.</summary>
    public DateTimeOffset DueAt { get; }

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
            RecoveryId.New(at), at, by, account, [.. removed], removesFactor, added, requesterSession, requesterContact);
    }
}
