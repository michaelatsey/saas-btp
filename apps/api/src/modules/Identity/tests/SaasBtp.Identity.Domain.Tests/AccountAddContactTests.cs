using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// Adding a contact to an account (TSK-3; contract.md §3.2, "Add a contact"; BP002-AC-03, BP002-AC-22): the
/// contact held confirmed at once, the modification stamped; a contact rebuilt from storage, or one the
/// account already holds, refused (ADR-ARCH-052 decision 4, INV-ACCESS-10).
/// </summary>
public sealed class AccountAddContactTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset AddedAt = new(2026, 12, 14, 10, 15, 30, 123, TimeSpan.FromHours(1));

    private static readonly Actor Creator = new("account-add-tests");

    private static readonly Actor Person = new("0193b7a0-0000-7000-8000-000000000001");

    [Fact]
    public void BP002_AC_03_TheAddedContactIsHeldConfirmedAtOnceAndTheModificationStamped()
    {
        var account = Restored(Read("+225 07 47 31 84 32"));
        var email = Read("Awa.Kone@Example.com");

        account.AddContact(email, Person, new FakeTimeProvider(AddedAt));

        Assert.Equal(2, account.Contacts.Count);
        var added = account.Contacts[^1];
        Assert.Equal(email, added.Contact);
        Assert.Equal(AddedAt, added.ConfirmedAt);
        Assert.Equal(TimeSpan.Zero, added.ConfirmedAt.Offset);
        Assert.Equal(AddedAt, account.UpdatedAt);
        Assert.Equal(Person, account.UpdatedBy);
        Assert.Equal(CreatedAt, account.CreatedAt);
        Assert.Equal(Creator, account.CreatedBy);
    }

    [Fact]
    public void AThirdContactIsAddedAsTheSecondWas()
    {
        var account = Restored(Read("+225 07 47 31 84 32"), Read("Awa.Kone@Example.com"));

        account.AddContact(Read("+225 05 44 33 22 11"), Person, new FakeTimeProvider(AddedAt));

        Assert.Equal(3, account.Contacts.Count);
    }

    [Fact]
    public void INV_ACCESS_10_AContactTheAccountHoldsIsRefusedAndNothingChanges()
    {
        var account = Restored(Read("+225 07 47 31 84 32"));

        Assert.Throws<BusinessRuleViolationException>(
            () => account.AddContact(Read("0747318432"), Person, new FakeTimeProvider(AddedAt)));

        Assert.Single(account.Contacts);
        Assert.Null(account.UpdatedAt);
        Assert.Null(account.UpdatedBy);
    }

    [Fact]
    public void ARestoredContactIsRefusedAndNothingChanges()
    {
        var account = Restored(Read("+225 07 47 31 84 32"));
        var restored = Readers.InProduction().Restore(ContactKind.Email, "awa@example.com", "AWA@EXAMPLE.COM");

        Assert.Throws<ArgumentException>(() => account.AddContact(restored, Person, new FakeTimeProvider(AddedAt)));

        Assert.Single(account.Contacts);
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void NullArgumentsAreRefused()
    {
        var account = Restored(Read("+225 07 47 31 84 32"));
        var clock = new FakeTimeProvider(AddedAt);

        Assert.Throws<ArgumentNullException>(() => account.AddContact(null!, Person, clock));
        Assert.Throws<ArgumentNullException>(() => account.AddContact(Read("awa@example.com"), null!, clock));
        Assert.Throws<ArgumentNullException>(() => account.AddContact(Read("awa@example.com"), Person, null!));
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
