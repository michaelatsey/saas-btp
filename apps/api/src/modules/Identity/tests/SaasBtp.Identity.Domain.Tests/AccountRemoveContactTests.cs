using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// Removing a contact from an account (TSK-4; contract.md §3.2, "Remove a contact"; BP002-AC-26, BP002-AC-27):
/// the contact no longer held, the modification stamped; the last contact never removed (BP002-R4,
/// INV-ACCESS-11), a refusal leaving the account as it was.
/// </summary>
public sealed class AccountRemoveContactTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset RemovedAt = new(2026, 12, 14, 10, 15, 30, 123, TimeSpan.FromHours(1));

    private static readonly Actor Creator = new("account-remove-tests");

    private static readonly Actor Person = new("0193b7a0-0000-7000-8000-000000000001");

    [Fact]
    public void BP002_AC_26_RemovingOneOfTwoContactsLeavesTheOtherAndStampsTheAccount()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var account = Restored(p1, Read("Awa.Kone@Example.com"));

        var removed = account.RemoveContact(Read("awa.kone@example.com"), Person, new FakeTimeProvider(RemovedAt));

        Assert.Equal("Awa.Kone@Example.com", removed.Contact.Value);
        Assert.Equal([p1], account.Contacts.Select(held => held.Contact));
        Assert.Equal(RemovedAt, account.UpdatedAt);
        Assert.Equal(Person, account.UpdatedBy);
        Assert.Equal(CreatedAt, account.CreatedAt);
    }

    [Fact]
    public void BP002_AC_27_TheLastContactIsNotRemovedAndTheAccountIsUnchanged()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var account = Restored(p1);

        var refused = Assert.Throws<BusinessRuleViolationException>(
            () => account.RemoveContact(Read("0747318432"), Person, new FakeTimeProvider(RemovedAt)));

        Assert.Equal("IDENTITY.ACCOUNT.NO_CONTACT", refused.Code);
        Assert.Equal([p1], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
        Assert.Null(account.UpdatedBy);
    }

    [Fact]
    public void AContactTheAccountDoesNotHoldIsRefusedAndNothingChanges()
    {
        var account = Restored(Read("+225 07 47 31 84 32"), Read("awa@example.com"));

        Assert.Throws<ArgumentException>(
            () => account.RemoveContact(Read("koffi@example.com"), Person, new FakeTimeProvider(RemovedAt)));

        Assert.Equal(2, account.Contacts.Count);
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void NullArgumentsAreRefused()
    {
        var account = Restored(Read("+225 07 47 31 84 32"), Read("awa@example.com"));
        var clock = new FakeTimeProvider(RemovedAt);

        Assert.Throws<ArgumentNullException>(() => account.RemoveContact(null!, Person, clock));
        Assert.Throws<ArgumentNullException>(() => account.RemoveContact(Read("awa@example.com"), null!, clock));
        Assert.Throws<ArgumentNullException>(() => account.RemoveContact(Read("awa@example.com"), Person, null!));
    }

    private static Account Restored(params Contact[] contacts) =>
        Account.Restore(
            AccountId.New(CreatedAt),
            CreatedAt,
            Creator,
            null,
            null,
            contacts.Select((contact, i) => new AccountContact(contact, CreatedAt.AddMinutes(i))));

    private static Contact Read(string written) => Readers.InProduction().Read(written).Value;
}
