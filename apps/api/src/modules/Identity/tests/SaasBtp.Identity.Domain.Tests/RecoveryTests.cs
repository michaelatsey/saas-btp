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
/// Then its effect (#282; BP002-R13, BP002-R14): once, from its due instant on, and what it changes of the account. Then its
/// stop and its cancellation (#283; BP002-R11): once, at any time while it is pending. And the assisted recovery
/// (TSK-9; contract.md §3.4; #286): what it replaces, and that nobody signed in asks it.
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

    /// <summary>At its due instant, not a tick before (BP002-AC-36).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BP002_AC_36_ItEndsFromItsDueInstantOn(bool takesEffect)
    {
        var recovery = Ask(Holding(Phone, Address), [Phone], false, Other, Address.NormalizedValue);

        Assert.Equal("IDENTITY.RECOVERY.NOT_DUE", EndRefused(recovery, takesEffect, recovery.DueAt.AddTicks(-1)));
        Assert.Equal((null, null, null), (recovery.Outcome, recovery.EndedAt, recovery.UpdatedAt));

        End(recovery, takesEffect, recovery.DueAt);
        Assert.Equal(takesEffect ? RecoveryOutcome.TookEffect : RecoveryOutcome.DidNotTakeEffect, recovery.Outcome);
        Assert.Equal((recovery.DueAt, recovery.DueAt, Actor.System), (recovery.EndedAt, recovery.UpdatedAt, recovery.UpdatedBy));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecoveryEndsOnce(bool takesEffect)
    {
        var recovery = Ask(Holding(Phone, Address), [Phone], false, null, Address.NormalizedValue);
        End(recovery, !takesEffect, recovery.DueAt);
        var outcome = recovery.Outcome;

        Assert.Equal("IDENTITY.RECOVERY.NOT_PENDING", EndRefused(recovery, takesEffect, recovery.DueAt.AddDays(1)));
        Assert.Equal((outcome, recovery.DueAt), (recovery.Outcome, recovery.EndedAt));
    }

    /// <summary>ADR-ARCH-049 decision 6: it is stopped or cancelled while pending, its delay passed or not.</summary>
    [Theory]
    [InlineData(RecoveryOutcome.Stopped, 0)]
    [InlineData(RecoveryOutcome.Stopped, 8)]
    [InlineData(RecoveryOutcome.Cancelled, 0)]
    [InlineData(RecoveryOutcome.Cancelled, 8)]
    public void ADR_ARCH_049_Decision6_ItIsStoppedOrCancelledBeforeAndAfterItsDueInstant(RecoveryOutcome outcome, int days)
    {
        var account = Holding(Phone, Address);
        var recovery = Ask(account, [Phone], false, Other, Address.NormalizedValue);
        var at = RequestedAt.AddDays(days);

        EndByAPerson(recovery, account, outcome, at);

        Assert.Equal((outcome, at), (recovery.Outcome, recovery.EndedAt));
        Assert.Equal((at, outcome == RecoveryOutcome.Stopped ? Actor.Anonymous : Person), (recovery.UpdatedAt, recovery.UpdatedBy));
        Assert.Equal([Phone, Address], account.Contacts.Select(held => held.Contact));
        Assert.Throws<ArgumentException>(() => account.Recover(recovery));
    }

    /// <summary>Whichever end comes first, none other follows it.</summary>
    [Fact]
    public void ADR_ARCH_049_Decision6_NoEndFollowsAnother()
    {
        RecoveryOutcome[] ends = [RecoveryOutcome.TookEffect, RecoveryOutcome.DidNotTakeEffect, RecoveryOutcome.Stopped, RecoveryOutcome.Cancelled];
        foreach (var (first, second) in ends.SelectMany(_ => ends, (first, second) => (first, second)))
        {
            var account = Holding(Phone, Address);
            var recovery = Ask(account, [Phone], false, null, Address.NormalizedValue);
            EndAny(first, recovery.DueAt);

            Assert.Equal(
                "IDENTITY.RECOVERY.NOT_PENDING",
                Assert.Throws<BusinessRuleViolationException>(() => EndAny(second, recovery.DueAt.AddDays(1))).Code);
            Assert.Equal((first, recovery.DueAt), (recovery.Outcome!.Value, recovery.EndedAt));

            void EndAny(RecoveryOutcome outcome, DateTimeOffset at)
            {
                if (outcome is RecoveryOutcome.TookEffect or RecoveryOutcome.DidNotTakeEffect)
                    End(recovery, outcome == RecoveryOutcome.TookEffect, at);
                else
                    EndByAPerson(recovery, account, outcome, at);
            }
        }
    }

    /// <summary>ADR-ARCH-049 decision 2: with any contact it keeps, not the requester's alone; never with another.</summary>
    [Theory]
    [InlineData("the requester's", true)]
    [InlineData("another kept", true)]
    [InlineData("removed", false)]
    [InlineData("not held", false)]
    [InlineData("unknown", false)]
    public void ADR_ARCH_049_Decision2_ItIsCancelledOnlyWithAContactItKeeps(string contact, bool kept)
    {
        var third = Read("awa@example.org");
        var account = Holding(Phone, Address, third);
        var recovery = Ask(account, [Phone], false, Other, Address.NormalizedValue);
        var signedInWith = contact switch
        {
            "the requester's" => Address.NormalizedValue,
            "another kept" => third.NormalizedValue,
            "removed" => Phone.NormalizedValue,
            "not held" => Other.NormalizedValue,
            _ => null,
        };

        Assert.Equal(kept, recovery.Keeps(account, signedInWith));
        var clock = new FakeTimeProvider(RequestedAt.AddDays(1));
        if (kept)
        {
            recovery.Cancel(account, signedInWith, Person, clock);
            Assert.Equal(RecoveryOutcome.Cancelled, recovery.Outcome);
            return;
        }

        Assert.Equal(
            "IDENTITY.RECOVERY.CANCELLER_CONTACT_NOT_KEPT",
            Assert.Throws<BusinessRuleViolationException>(() => recovery.Cancel(account, signedInWith, Person, clock)).Code);
        Assert.Equal((null, null, null), (recovery.Outcome, recovery.EndedAt, recovery.UpdatedAt));
    }

    [Fact]
    public void AnotherAccountsContactsAreNotCompared()
    {
        var recovery = Ask(Holding(Phone, Address), [Phone], false, null, Address.NormalizedValue);

        Assert.Throws<ArgumentException>(() => recovery.Keeps(Holding(Phone, Address), Address.NormalizedValue));
    }

    /// <summary>Rebuilt from storage, it is what was asked, still pending.</summary>
    [Fact]
    public void AStoredRecoveryIsRebuiltAsAsked()
    {
        var asked = Ask(Holding(Phone, Address), [Phone], true, Other, Address.NormalizedValue);

        var stored = Recovery.Restore(
            asked.Id, asked.Account, asked.Kind, asked.RemovedContacts, asked.RemovesFactor, asked.AddedContact, asked.RequesterSession,
            asked.RequesterContact, asked.RequestedAt, asked.DueAt, asked.CreatedBy);

        Assert.Equal(
            (asked.Id, asked.Account, asked.RemovesFactor, asked.AddedContact, asked.RequesterSession, asked.RequesterContact),
            (stored.Id, stored.Account, stored.RemovesFactor, stored.AddedContact, stored.RequesterSession, stored.RequesterContact));
        Assert.Equal(asked.RemovedContacts, stored.RemovedContacts);
        Assert.Equal((asked.RequestedAt, asked.DueAt, asked.CreatedAt, asked.CreatedBy), (stored.RequestedAt, stored.DueAt, stored.CreatedAt, stored.CreatedBy));
        Assert.Equal((null, null), (stored.Outcome, stored.UpdatedAt));
        Assert.Equal(RecoveryKind.SelfService, stored.Kind);
    }

    /// <summary>BP002-R9, BP002-R10: an assisted recovery replaces every means by the new contact, after the same seven days.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BP002_R9_AnAssistedRecoveryReplacesEveryMeansByTheNewContact(bool hasFactor)
    {
        var account = Holding(Phone, Address);

        var recovery = Recovery.RequestAssisted(account, hasFactor, Other, Actor.Anonymous, new FakeTimeProvider(RequestedAt));

        Assert.Equal((RecoveryKind.Assisted, account.Id, hasFactor), (recovery.Kind, recovery.Account, recovery.RemovesFactor));
        Assert.Equal([Phone, Address], recovery.RemovedContacts);
        Assert.Equal(Other, recovery.AddedContact);
        Assert.Equal((null, null), (recovery.RequesterSession, recovery.RequesterContact));
        Assert.Equal((RequestedAt, RequestedAt.AddDays(7), Actor.Anonymous), (recovery.RequestedAt, recovery.DueAt, recovery.CreatedBy));
        Assert.Equal([Phone, Address], account.Contacts.Select(held => held.Contact));

        End(recovery, takesEffect: true, recovery.DueAt);
        account.Recover(recovery);
        Assert.Equal([Other], account.Contacts.Select(held => held.Contact));
    }

    [Fact]
    public void AnAssistedRecoveryAddsNoContactTheAccountHolds() =>
        Assert.Throws<BusinessRuleViolationException>(() =>
            Recovery.RequestAssisted(Holding(Phone, Address), false, Address, Actor.Anonymous, new FakeTimeProvider(RequestedAt)));

    /// <summary>A stored recovery names the session and contact that asked it exactly when it is a self-service one.</summary>
    [Fact]
    public void AStoredRecoveryNamesItsRequesterAsItsKindDoes()
    {
        var asked = Recovery.RequestAssisted(Holding(Phone, Address), true, Other, Actor.Anonymous, new FakeTimeProvider(RequestedAt));

        var stored = Restored(RecoveryKind.Assisted, Other, null, null);
        Assert.Equal((RecoveryKind.Assisted, null, null, Other), (stored.Kind, stored.RequesterSession, stored.RequesterContact, stored.AddedContact));
        Assert.Throws<ArgumentException>(() => Restored(RecoveryKind.Assisted, Other, Session, Address.NormalizedValue));
        Assert.Throws<ArgumentException>(() => Restored(RecoveryKind.Assisted, null, null, null));
        Assert.Throws<ArgumentException>(() => Restored(RecoveryKind.SelfService, Other, null, null));

        Recovery Restored(RecoveryKind kind, Contact? added, Guid? session, string? contact) => Recovery.Restore(
            asked.Id, asked.Account, kind, asked.RemovedContacts, true, added, session, contact, asked.RequestedAt, asked.DueAt, asked.CreatedBy);
    }

    /// <summary>The account keeps its identifier (INV-ACCESS-01); the new contact was proved at the request, not at the effect.</summary>
    [Fact]
    public void INV_ACCESS_01_AnEffectChangesTheContactsOfTheSameAccount()
    {
        var account = Holding(Phone, Address);
        var id = account.Id;
        var recovery = Ask(account, [Phone], false, Other, Address.NormalizedValue);
        End(recovery, takesEffect: true, recovery.DueAt);

        account.Recover(recovery);

        Assert.Equal(id, account.Id);
        Assert.Equal([(Address, CreatedAt.AddMinutes(1)), (Other, RequestedAt)], account.Contacts.Select(held => (held.Contact, held.ConfirmedAt)));
        Assert.Equal((recovery.DueAt, Actor.System), (account.UpdatedAt, account.UpdatedBy));
    }

    [Fact]
    public void AnEffectThatRemovesTheFactorAloneKeepsEveryContact()
    {
        var account = Holding(Phone, Address);
        var recovery = Ask(account, [], true, null, Phone.NormalizedValue);
        End(recovery, takesEffect: true, recovery.DueAt);

        account.Recover(recovery);

        Assert.Equal([Phone, Address], account.Contacts.Select(held => held.Contact));
    }

    /// <summary>An account is not changed by a recovery still pending, ended without effect, or of another account.</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("without effect")]
    [InlineData("another account's")]
    public void ARecoveryThatDidNotTakeEffectOnItChangesNoAccount(string which)
    {
        var account = Holding(Phone, Address);
        var recovery = Ask(which == "another account's" ? Holding(Phone, Address) : account, [Phone], false, Other, Address.NormalizedValue);
        if (which != "pending")
            End(recovery, takesEffect: which == "another account's", recovery.DueAt);

        Assert.Throws<ArgumentException>(() => account.Recover(recovery));
        Assert.Equal([Phone, Address], account.Contacts.Select(held => held.Contact));
        Assert.Null(account.UpdatedAt);
    }

    /// <summary>The account's two rules hold at the effect too, whatever the account became since the request.</summary>
    [Theory]
    [InlineData("holds the added contact", "IDENTITY.ACCOUNT.CONTACT_HELD_TWICE")]
    [InlineData("would hold none", "IDENTITY.ACCOUNT.NO_CONTACT")]
    public void INV_ACCESS_11_AnEffectKeepsTheAccountsRules(string which, string code)
    {
        var asked = Holding(Phone, Address);
        var recovery = Ask(asked, [Phone], false, which == "would hold none" ? null : Other, Address.NormalizedValue);
        End(recovery, takesEffect: true, recovery.DueAt);
        var now = Account.Restore(
            asked.Id, CreatedAt, Person, null, null,
            (which == "would hold none" ? new[] { Phone } : [Phone, Other]).Select(contact => new AccountContact(contact, CreatedAt)));

        Assert.Equal(code, Assert.Throws<BusinessRuleViolationException>(() => now.Recover(recovery)).Code);
        Assert.Null(now.UpdatedAt);
    }

    private static void End(Recovery recovery, bool takesEffect, DateTimeOffset at)
    {
        var clock = new FakeTimeProvider(at);
        if (takesEffect)
            recovery.TakeEffect(Actor.System, clock);
        else
            recovery.DoNotTakeEffect(Actor.System, clock);
    }

    private static void EndByAPerson(Recovery recovery, Account account, RecoveryOutcome outcome, DateTimeOffset at)
    {
        var clock = new FakeTimeProvider(at);
        if (outcome == RecoveryOutcome.Stopped)
            recovery.Stop(Actor.Anonymous, clock);
        else
            recovery.Cancel(account, Address.NormalizedValue, Person, clock);
    }

    private static string EndRefused(Recovery recovery, bool takesEffect, DateTimeOffset at) =>
        Assert.Throws<BusinessRuleViolationException>(() => End(recovery, takesEffect, at)).Code;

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
