using MicroKit.Domain.Rules;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>A recovery removes something: a contact, or the stronger factor (TSK-6).</summary>
internal sealed class RecoveryRemovesSomethingRule(IReadOnlyCollection<Contact> removed, bool removesFactor) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.REMOVES_NOTHING";

    public override string Message => "A recovery removes at least one contact or the stronger factor.";

    public override bool IsBroken() => removed.Count == 0 && !removesFactor;
}

/// <summary>A recovery removes only contacts the account holds, each once.</summary>
internal sealed class RecoveryRemovesHeldContactsRule(IReadOnlyCollection<Contact> held, IReadOnlyCollection<Contact> removed) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.REMOVES_UNHELD_CONTACT";

    public override string Message => "A recovery removes contacts the account holds, each once.";

    public override bool IsBroken() =>
        removed.Distinct().Count() != removed.Count || !removed.All(held.Contains);
}

/// <summary>
/// A recovery leaves the account at least one contact before its new one is added, which happens only at its
/// effect (BP002-R4, BP002-R8): the kept contacts are never none.
/// </summary>
internal sealed class RecoveryLeavesAContactRule(IReadOnlyCollection<Contact> held, IReadOnlyCollection<Contact> removed) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.LEAVES_NO_CONTACT";

    public override string Message => "The recovery would leave no contact.";

    public override bool IsBroken() => held.All(removed.Contains);
}

/// <summary>
/// A self-service recovery is asked signed in with a contact the account holds now and the recovery keeps
/// (BP002-R9): a contact removed since the sign-in does not serve.
/// </summary>
internal sealed class RecoveryKeepsItsRequestersContactRule(
    IReadOnlyCollection<Contact> held, IReadOnlyCollection<Contact> removed, string? requesterContact) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.REQUESTER_CONTACT_NOT_KEPT";

    public override string Message => "The recovery must be asked with a contact it keeps.";

    public override bool IsBroken() => !IsKept(held, removed, requesterContact);

    /// <summary>Whether <paramref name="normalizedValue"/> is one of <paramref name="held"/> and none of <paramref name="removed"/>.</summary>
    internal static bool IsKept(IReadOnlyCollection<Contact> held, IReadOnlyCollection<Contact> removed, string? normalizedValue) =>
        normalizedValue is not null
        && held.Any(contact => string.Equals(contact.NormalizedValue, normalizedValue, StringComparison.Ordinal) && !removed.Contains(contact));
}

/// <summary>
/// A recovery is cancelled signed in with a contact the account holds now and the recovery keeps (ADR-ARCH-049 decision 2):
/// whoever proves one it removes stops it instead.
/// </summary>
internal sealed class RecoveryIsCancelledWithAKeptContactRule(bool kept) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.CANCELLER_CONTACT_NOT_KEPT";

    public override string Message => "The recovery must be cancelled with a contact it keeps.";

    public override bool IsBroken() => !kept;
}

/// <summary>A recovery adds no contact the account holds already.</summary>
internal sealed class RecoveryAddsAnUnheldContactRule(IReadOnlyCollection<Contact> held, Contact? added) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.ADDS_HELD_CONTACT";

    public override string Message => "A recovery adds a contact the account does not hold.";

    public override bool IsBroken() => added is not null && held.Contains(added);
}

/// <summary>A recovery ends once (contract.md §5): one that ended changes no more.</summary>
internal sealed class RecoveryIsPendingRule(RecoveryOutcome? outcome) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.NOT_PENDING";

    public override string Message => "The recovery has ended.";

    public override bool IsBroken() => outcome is not null;
}

/// <summary>A recovery takes effect only once its delay has passed (BP002-R13, BP002-AC-36).</summary>
internal sealed class RecoveryIsDueRule(DateTimeOffset dueAt, DateTimeOffset at) : BusinessRule
{
    public override string Code => "IDENTITY.RECOVERY.NOT_DUE";

    public override string Message => "The recovery's delay has not passed.";

    public override bool IsBroken() => at < dueAt;
}
