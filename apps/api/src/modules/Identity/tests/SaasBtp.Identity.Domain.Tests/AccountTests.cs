using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The account (contract.md §2, "Account"): created only holding one contact, confirmed
/// (BP002-D1, BP002-AC-09), it holds at least one confirmed contact from its creation
/// (BP002-R4, INV-ACCESS-11) and each contact once (INV-ACCESS-10); its creation audit comes from
/// the injected clock and the acting actor (sql.md "Audit / lifecycle").
/// </summary>
public sealed class AccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 10, 15, 30, 123, TimeSpan.FromHours(2));

    private static readonly Actor Creator = new("account-tests");

    [Fact]
    public void BP002_AC_09_ANewAccountHoldsItsContactConfirmed()
    {
        var contact = Read("+225 07 47 31 84 32");

        var account = Account.Create(contact, Creator, new FakeTimeProvider(Now));

        var held = Assert.Single(account.Contacts);
        Assert.Equal(contact, held.Contact);
        Assert.Equal(contact.Value, held.Contact.Value);
        Assert.Equal(Now, held.ConfirmedAt);
        Assert.Equal(TimeSpan.Zero, held.ConfirmedAt.Offset);
        Assert.Equal(7, account.Id.Value.Version);
        Assert.Equal(Now.ToUnixTimeMilliseconds(), UnixMillisecondsOf(account.Id.Value));
        Assert.Equal(Now, account.CreatedAt);
        Assert.Equal(Creator, account.CreatedBy);
        Assert.Null(account.UpdatedAt);
        Assert.Null(account.UpdatedBy);
        Assert.True(account.IsNew);
    }

    /// <summary>
    /// A contact rebuilt from storage never enters a new account: only a contact
    /// <see cref="ContactReader.Read"/> gave has passed ADR-ARCH-052 decision 1's checks (valid,
    /// mobile, on the destination list), and decision 4 applies one reading to every input.
    /// </summary>
    [Theory]
    [InlineData("+2252722445566")]
    [InlineData("+33612345678")]
    public void ANewAccountRefusesARestoredContact(string e164)
    {
        var reader = Readers.InProduction();
        var restored = reader.Restore(ContactKind.Phone, e164, e164);

        Assert.Throws<ArgumentException>(() => Account.Create(restored, Creator, new FakeTimeProvider(Now)));
        Assert.False(reader.Read(e164).IsSuccess);
    }

    [Fact]
    public void RestoreKeepsTheStoredAuditValues()
    {
        var createdAt = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.FromHours(1));
        var updatedAt = createdAt.AddDays(3);
        var updater = new Actor("account-tests-updater");
        var contact = new AccountContact(Read("0747318432"), createdAt);
        var id = AccountId.New(createdAt);

        var account = Account.Restore(id, createdAt, Creator, updatedAt, updater, [contact]);

        Assert.Equal(id, account.Id);
        Assert.Equal(createdAt, account.CreatedAt);
        Assert.Equal(Creator, account.CreatedBy);
        Assert.Equal(updatedAt, account.UpdatedAt);
        Assert.Equal(updater, account.UpdatedBy);
        Assert.Equal([contact], account.Contacts);
        Assert.False(account.IsNew);
        Assert.Empty(account.DomainEvents);

        var never = Account.Restore(id, createdAt, Creator, null, null, [contact]);
        Assert.Null(never.UpdatedAt);
        Assert.Null(never.UpdatedBy);
        Assert.False(never.IsNew);

        Assert.Throws<ArgumentException>(() => Account.Restore(id, createdAt, Creator, updatedAt, null, [contact]));
        Assert.Throws<ArgumentException>(() => Account.Restore(id, createdAt, Creator, null, updater, [contact]));
    }

    [Fact]
    public void INV_ACCESS_11_AnAccountHoldsAConfirmedContactFromItsCreation()
    {
        Assert.Throws<ArgumentNullException>(() => Account.Create(null!, Creator, new FakeTimeProvider(Now)));

        var id = AccountId.New(Now);
        Assert.Throws<BusinessRuleViolationException>(() => Account.Restore(id, Now, Creator, null, null, []));

        AccountContact[] contacts =
        [
            new(Read("+225 07 47 31 84 32"), Now),
            new(Read("Awa.Kone@Example.com"), Now.AddDays(1)),
        ];
        Assert.Equal(contacts, Account.Restore(id, Now, Creator, null, null, contacts).Contacts);
    }

    [Fact]
    public void INV_ACCESS_10_AnAccountHoldsOneContactOnce()
    {
        AccountContact[] twice =
        [
            new(Read("+225 07 47 31 84 32"), Now),
            new(Read("0747318432"), Now.AddDays(1)),
        ];

        Assert.Throws<BusinessRuleViolationException>(() => Account.Restore(AccountId.New(Now), Now, Creator, null, null, twice));
    }

    private static Contact Read(string written) => Readers.InProduction().Read(written).Value;

    /// <summary>The Unix milliseconds a UUIDv7 carries in its first 48 bits (RFC 9562 §5.7).</summary>
    private static long UnixMillisecondsOf(Guid uuid)
    {
        var bytes = uuid.ToByteArray(bigEndian: true);
        long milliseconds = 0;
        for (var i = 0; i < 6; i++)
            milliseconds = (milliseconds << 8) | bytes[i];
        return milliseconds;
    }
}
