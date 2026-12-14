using MicroKit.Domain.Rules;

namespace SaasBtp.Identity.Domain.Accounts;

/// <summary>
/// An account holds at least one confirmed contact, from its creation and after every change: its last contact is
/// never removed, only changed (BP002-R4, INV-ACCESS-11).
/// </summary>
internal sealed class AccountHoldsAConfirmedContactRule(IReadOnlyCollection<AccountContact> contacts) : BusinessRule
{
    public override string Code => "IDENTITY.ACCOUNT.NO_CONTACT";

    public override string Message => "An account always holds at least one confirmed contact: the last one cannot be removed.";

    public override bool IsBroken() => contacts.Count == 0;
}

/// <summary>
/// An account holds each contact once: no two of its contacts share a normalized value
/// (INV-ACCESS-10 within one account; across accounts, the unique key of the contacts guarantees it).
/// </summary>
internal sealed class AccountHoldsEachContactOnceRule(IReadOnlyCollection<AccountContact> contacts) : BusinessRule
{
    public override string Code => "IDENTITY.ACCOUNT.CONTACT_HELD_TWICE";

    public override string Message => "An account holds each contact once.";

    public override bool IsBroken() =>
        contacts.Select(held => held.Contact.NormalizedValue).Distinct(StringComparer.Ordinal).Count() != contacts.Count;
}
