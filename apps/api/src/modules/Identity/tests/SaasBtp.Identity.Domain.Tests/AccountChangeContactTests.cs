using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// Changing a contact for another (TSK-4 with TSK-3, one operation; contract.md §3.2, "Change a contact";
/// BP002-AC-25): the new contact held confirmed and the former no longer, with one modification stamp; a former
/// contact not held, a replacement rebuilt from storage or already held refused, the account as it was.
/// </summary>
public sealed class AccountChangeContactTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ChangedAt = new(2026, 12, 14, 10, 15, 30, 123, TimeSpan.FromHours(1));

    private static readonly Actor Creator = new("account-change-tests");

    private static readonly Actor Person = new("0193b7a0-0000-7000-8000-000000000001");

    [Fact]
    public void BP002_AC_25_ChangingAContactHoldsTheNewOneConfirmedAndNotTheFormer()
    {
        var account = Restored(Read("+225 07 47 31 84 32"));
        var p2 = Read("+225 05 44 33 22 11");

        var added = account.ChangeContact(Read("0747318432"), p2, Person, new FakeTimeProvider(ChangedAt));

        var held = Assert.Single(account.Contacts);
        Assert.Equal(p2, held.Contact);
        Assert.Equal(held, added);
        Assert.Equal(ChangedAt, held.ConfirmedAt);
        Assert.Equal(TimeSpan.Zero, held.ConfirmedAt.Offset);
        Assert.Equal(ChangedAt, account.UpdatedAt);
        Assert.Equal(Person, account.UpdatedBy);
    }

    [Fact]
    public void ChangingOneOfTwoContactsKeepsTheOther()
    {
        var e1 = Read("awa@example.com");
        var account = Restored(Read("+225 07 47 31 84 32"), e1);
        var p2 = Read("+225 05 44 33 22 11");

        account.ChangeContact(Read("+2250747318432"), p2, Person, new FakeTimeProvider(ChangedAt));

        Assert.Equal([e1, p2], account.Contacts.Select(contact => contact.Contact));
    }

    [Fact]
    public void AFormerContactTheAccountDoesNotHoldIsRefusedAndNothingChanges()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var account = Restored(p1);

        Assert.Throws<ArgumentException>(
            () => account.ChangeContact(Read("koffi@example.com"), Read("+225 05 44 33 22 11"), Person, new FakeTimeProvider(ChangedAt)));

        Assert.Equal([p1], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void INV_ACCESS_10_AReplacementTheAccountHoldsIsRefusedAndNothingChanges()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var e1 = Read("awa@example.com");
        var account = Restored(p1, e1);

        Assert.Throws<BusinessRuleViolationException>(
            () => account.ChangeContact(p1, Read("AWA@example.com"), Person, new FakeTimeProvider(ChangedAt)));
        Assert.Throws<BusinessRuleViolationException>(
            () => account.ChangeContact(p1, Read("0747318432"), Person, new FakeTimeProvider(ChangedAt)));

        Assert.Equal([p1, e1], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void ARestoredReplacementIsRefusedAndNothingChanges()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var account = Restored(p1);
        var restored = Readers.InProduction().Restore(ContactKind.Email, "awa@example.com", "AWA@EXAMPLE.COM");

        Assert.Throws<ArgumentException>(() => account.ChangeContact(p1, restored, Person, new FakeTimeProvider(ChangedAt)));

        Assert.Equal([p1], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void NullArgumentsAreRefused()
    {
        var p1 = Read("+225 07 47 31 84 32");
        var account = Restored(p1);
        var p2 = Read("+225 05 44 33 22 11");
        var clock = new FakeTimeProvider(ChangedAt);

        Assert.Throws<ArgumentNullException>(() => account.ChangeContact(null!, p2, Person, clock));
        Assert.Throws<ArgumentNullException>(() => account.ChangeContact(p1, null!, Person, clock));
        Assert.Throws<ArgumentNullException>(() => account.ChangeContact(p1, p2, null!, clock));
        Assert.Throws<ArgumentNullException>(() => account.ChangeContact(p1, p2, Person, null!));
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
