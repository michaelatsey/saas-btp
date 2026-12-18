using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// Asking a self-service recovery (TSK-6; contract.md §3.2, "Ask for a self-service recovery"; BP002-R8 to BP002-R10):
/// what it keeps of the request, when it is due, and each request it refuses, in the order the contract answers them.
/// </summary>
public sealed class RecoveryTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset RequestedAt = new(2026, 12, 14, 10, 15, 30, 123, TimeSpan.Zero);

    private static readonly Guid Session = Guid.Parse("0193b7a0-0000-7000-8000-00000000000a");

    private static readonly Actor Person = new("0193b7a0-0000-7000-8000-000000000001");

    private static Contact Phone => Read("+225 07 47 31 84 32");

    private static Contact Address => Read("Awa.Kone@example.com");

    private static Contact Other => Read("koffi@example.com");

    [Fact]
    public void BP002_R10_ARequestIsPendingForSevenDaysWithWhatItRemovesAndAdds()
    {
        var account = Holding(Phone, Address);

        var recovery = Ask(account, [Phone], removesFactor: true, added: Other, requester: Address.NormalizedValue);

        Assert.Equal(account.Id, recovery.Account);
        Assert.Equal([Phone], recovery.RemovedContacts);
        Assert.True(recovery.RemovesFactor);
        Assert.Equal(Other, recovery.AddedContact);
        Assert.Equal((Session, Address.NormalizedValue), (recovery.RequesterSession, recovery.RequesterContact));
        Assert.Equal((RequestedAt, RequestedAt.AddDays(7)), (recovery.RequestedAt, recovery.DueAt));
        Assert.Equal((RequestedAt, Person), (recovery.CreatedAt, recovery.CreatedBy));
        Assert.Null(recovery.UpdatedAt);
        Assert.NotEqual(Guid.Empty, recovery.Id.Value);
    }

    /// <summary>The request changes nothing of the account: what it removes is suspended, not removed (BP002-R10).</summary>
    [Fact]
    public void BP002_R10_TheAccountKeepsItsContactsUntilTheEffect()
    {
        var account = Holding(Phone, Address);

        Ask(account, [Phone], removesFactor: false, added: Other, requester: Address.NormalizedValue);

        Assert.Equal([Phone, Address], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
    }

    [Fact]
    public void ItMayRemoveTheFactorAlone()
    {
        var recovery = Ask(Holding(Phone), [], removesFactor: true, added: null, requester: Phone.NormalizedValue);

        Assert.Empty(recovery.RemovedContacts);
        Assert.Null(recovery.AddedContact);
    }

    [Fact]
    public void ARequestThatRemovesNothingIsRefused() =>
        Assert.Equal("IDENTITY.RECOVERY.REMOVES_NOTHING", Refused(Holding(Phone, Address), [], false, Other, Address.NormalizedValue));

    [Fact]
    public void AContactTheAccountDoesNotHoldIsNotRemoved() =>
        Assert.Equal("IDENTITY.RECOVERY.REMOVES_UNHELD_CONTACT", Refused(Holding(Phone, Address), [Other], false, null, Address.NormalizedValue));

    [Fact]
    public void AContactRemovedTwiceIsRefused() =>
        Assert.Equal("IDENTITY.RECOVERY.REMOVES_UNHELD_CONTACT", Refused(Holding(Phone, Address), [Phone, Phone], false, null, Address.NormalizedValue));

    /// <summary>The contact it adds does not count: it joins only at the effect, and may by then be another account's.</summary>
    [Fact]
    public void ARecoveryThatLeavesNoContactIsRefused_WhateverItAdds() =>
        Assert.Equal("IDENTITY.RECOVERY.LEAVES_NO_CONTACT", Refused(Holding(Phone, Address), [Phone, Address], false, Other, Address.NormalizedValue));

    [Theory]
    [InlineData("removed")]
    [InlineData("not held")]
    [InlineData("unknown")]
    public void ARequestMadeWithAContactItDoesNotKeepIsRefused(string contact)
    {
        var requester = contact switch { "removed" => Phone.NormalizedValue, "not held" => Other.NormalizedValue, _ => null };

        Assert.Equal("IDENTITY.RECOVERY.REQUESTER_CONTACT_NOT_KEPT", Refused(Holding(Phone, Address), [Phone], false, null, requester));
    }

    [Theory]
    [InlineData("kept")]
    [InlineData("removed")]
    public void AContactTheAccountHoldsIsNotAdded(string which) =>
        Assert.Equal(
            "IDENTITY.RECOVERY.ADDS_HELD_CONTACT",
            Refused(Holding(Phone, Address), [Phone], false, which == "kept" ? Address : Phone, Address.NormalizedValue));

    private static string Refused(Account account, Contact[] removed, bool removesFactor, Contact? added, string? requester) =>
        Assert.Throws<BusinessRuleViolationException>(() => Ask(account, removed, removesFactor, added, requester)).Code;

    private static Recovery Ask(Account account, Contact[] removed, bool removesFactor, Contact? added, string? requester) =>
        Recovery.RequestSelfService(account, removed, removesFactor, added, Session, requester, Person, new FakeTimeProvider(RequestedAt));

    private static Account Holding(params Contact[] contacts) =>
        Account.Restore(
            AccountId.New(CreatedAt),
            CreatedAt,
            new Actor("recovery-tests"),
            null,
            null,
            contacts.Select((contact, i) => new AccountContact(contact, CreatedAt.AddMinutes(i))));

    private static Contact Read(string written) => Readers.InProduction().Read(written).Value;
}
