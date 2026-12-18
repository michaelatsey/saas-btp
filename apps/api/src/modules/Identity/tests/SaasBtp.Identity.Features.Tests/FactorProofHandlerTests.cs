using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Proving the stronger factor and the operations that require or accept the proof, on fake ports (contract.md §3.2,
/// "Prove the factor", "Add a contact", "Remove a contact", "Change a contact"; ADR-ARCH-047 decision 3; ADR-ARCH-048
/// decision 6; BP002-AC-21, BP002-AC-35; INV-ACCESS-11 level 2; #279).
/// </summary>
public sealed class FactorProofHandlerTests
{
    private const string Wrong = "999999999999";

    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly SignedInPerson _person;

    public FactorProofHandlerTests()
    {
        _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());
        _factors.Remaining[_person.Account] = 10;
    }

    [Fact]
    public async Task ACorrectCodeUsesItAndGrantsAProofForTheOperationAndItsTarget()
    {
        var outcome = await ProveAsync("addContact", P2, FakeFactors.Code);

        Assert.IsType<ProveFactorOutcome.Proved>(outcome);
        Assert.Equal(9, _factors.Remaining[_person.Account]);
        var proof = Assert.Single(_factors.Proofs);
        Assert.Equal((_person.Session, FactorOperation.AddContact, _bench.Read(P2).NormalizedValue), (proof.Session, proof.Operation, proof.Target));
        Assert.Equal(Start, proof.ProvedAt);
        Assert.Null(proof.UsedAt);
    }

    [Fact]
    public async Task WithoutAFactorAProofIsAnswered409AndNothingIsCounted()
    {
        _factors.Remaining.Clear();

        var outcome = await ProveAsync("removeFactor", null, Wrong);

        Assert.IsType<ProveFactorOutcome.NoFactor>(outcome);
        Assert.Empty(_factors.Failures);
        Assert.Empty(_factors.Proofs);
    }

    [Theory]
    [InlineData("signIn", P2, FakeFactors.Code, "operation")]
    [InlineData("addContact", null, FakeFactors.Code, "target")]
    [InlineData("removeContact", "not a contact", FakeFactors.Code, "target")]
    [InlineData("replaceFactor", P2, FakeFactors.Code, "target")]
    [InlineData("addContact", P2, "12345678", "code")]
    [InlineData("addContact", P2, null, "code")]
    public async Task AMalformedFieldIsAnswered422ForItAloneWithNothingHeldOrCounted(string? operation, string? target, string? code, string field)
    {
        var outcome = await ProveAsync(operation, target, code);

        Assert.Equal([field], Assert.IsType<ProveFactorOutcome.Unusable>(outcome).Fields);
        Assert.Empty(_factors.Calls);
        Assert.Empty(_bench.Accounts.Calls);
    }

    [Fact]
    public async Task ARecoveryMayNameItsNewContactOrNone()
    {
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("requestRecovery", null, FakeFactors.Code));
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("requestRecovery", P2, FakeFactors.Code));
    }

    /// <summary>The 5th failure of a session retires it: 403, then 403 without the code being verified, even the right one.</summary>
    [Fact]
    public async Task BP002_AC_21_TheFifthFailureOfASessionRetiresItsAttempts()
    {
        for (var i = 0; i < 4; i++)
            Assert.IsType<ProveFactorOutcome.Wrong>(await ProveAsync("addContact", P2, Wrong));

        Assert.IsType<ProveFactorOutcome.Retired>(await ProveAsync("addContact", P2, Wrong));
        _factors.Calls.Clear();
        Assert.IsType<ProveFactorOutcome.Retired>(await ProveAsync("addContact", P2, FakeFactors.Code));

        Assert.DoesNotContain("redeem", _factors.Calls);
        Assert.Equal(10, _factors.Remaining[_person.Account]);
        Assert.Empty(_factors.Proofs);
    }

    /// <summary>Another session's failures do not retire the caller's session.</summary>
    [Fact]
    public async Task BP002_AC_21_AnotherSessionsFailuresDoNotRetireTheCallersSession()
    {
        var other = _person with { Session = Guid.NewGuid() };
        for (var i = 0; i < 5; i++)
            await ProveAsync("addContact", P2, Wrong, other);

        Assert.IsType<ProveFactorOutcome.Retired>(await ProveAsync("addContact", P2, FakeFactors.Code, other));
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("addContact", P2, FakeFactors.Code));
    }

    /// <summary>
    /// Two sessions of one contact each fail 5 times: the 10th failure retires the second session and locks the contact
    /// 24 hours, every failure counted towards the account; a third session of that contact is answered 429 until the
    /// lock's end, a session of the other contact proves.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_TenFailuresThroughOneContactLockItsSessionsAndNotTheOtherContacts()
    {
        var (first, second, third) = (Session(), Session(), Session());
        for (var i = 0; i < 5; i++)
            await ProveAsync("addContact", P2, Wrong, first);
        for (var i = 0; i < 4; i++)
            await ProveAsync("addContact", P2, Wrong, second);

        Assert.IsType<ProveFactorOutcome.Retired>(await ProveAsync("addContact", P2, Wrong, second));
        Assert.Equal(10, _factors.AccountFailures);
        Assert.Equal(Start + FactorLocks.ContactLockDuration, _factors.Failures[^1].ContactLockedUntil);

        var locked = Assert.IsType<ProveFactorOutcome.Locked>(await ProveAsync("addContact", P2, FakeFactors.Code, third));
        Assert.Equal(Start + FactorLocks.ContactLockDuration, locked.RetryAt);
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("addContact", P2, FakeFactors.Code, Session(), E1));

        _bench.Clock.Advance(FactorLocks.ContactLockDuration);
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("addContact", P2, FakeFactors.Code, third));
    }

    /// <summary>The 100th consecutive failure locks the account 15 minutes: answered with that lock, a correct code then refused unverified.</summary>
    [Fact]
    public async Task BP002_AC_21_TheHundredthConsecutiveFailureLocksTheAccount()
    {
        _factors.AccountFailures = 99;

        var locked = Assert.IsType<ProveFactorOutcome.Locked>(await ProveAsync("addContact", P2, Wrong));
        Assert.Equal(Start + FactorLocks.AccountLockDuration, locked.RetryAt);

        _factors.Calls.Clear();
        Assert.IsType<ProveFactorOutcome.Locked>(await ProveAsync("addContact", P2, FakeFactors.Code, Session(), E1));
        Assert.DoesNotContain("redeem", _factors.Calls);
    }

    /// <summary>A proof granted before a lock is not accepted during it: nothing that requires the factor is.</summary>
    [Fact]
    public async Task BP002_AC_21_AProofGrantedBeforeALockIsNotAcceptedDuringIt()
    {
        Assert.IsType<ProveFactorOutcome.Proved>(await ProveAsync("addContact", P2, FakeFactors.Code));
        _factors.AccountLockedUntil = Start + FactorLocks.AccountLockDuration;

        var outcome = await AddAsync(P2, _bench.Send(P2));

        Assert.IsType<AddContactOutcome.StrongerAuthenticationRequired>(outcome);
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);
    }

    [Fact]
    public async Task BP002_AC_30_WithAnAddContactProofForTheContactTheAdditionGoesThroughAndUsesIt()
    {
        await ProveAsync("addContact", P2, FakeFactors.Code);

        var outcome = await AddAsync(P2, _bench.Send(P2));

        Assert.IsType<AddContactOutcome.Added>(outcome);
        Assert.Equal(Start, Assert.Single(_factors.Proofs).UsedAt);
        Assert.Equal(MessageKind.ContactAdded, Assert.Single(_notices.Recorded).Kind);
    }

    /// <summary>BP002-AC-35: a proof for adding a contact does not serve removing P1, which needs its own proof.</summary>
    [Fact]
    public async Task BP002_AC_35_AProofForAddingDoesNotServeRemoving()
    {
        await ProveAsync("addContact", P1, FakeFactors.Code);

        Assert.IsType<RemoveContactOutcome.NotProved>(await RemoveAsync(P1, null));
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);

        await ProveAsync("removeContact", P1, FakeFactors.Code);
        Assert.IsType<RemoveContactOutcome.Removed>(await RemoveAsync(P1, null));
        Assert.Equal(MessageKind.ContactRemoved, Assert.Single(_notices.Recorded).Kind);
    }

    /// <summary>BP002-AC-35: a proof is used once; a second removal needs a second proof.</summary>
    [Fact]
    public async Task BP002_AC_35_AProofIsUsedOnce()
    {
        await ProveAsync("removeContact", P1, FakeFactors.Code);

        Assert.IsType<RemoveContactOutcome.Removed>(await RemoveAsync(P1, null));
        _factors.Calls.Clear();
        Assert.IsType<RemoveContactOutcome.NotProved>(await RemoveAsync(P1, null));
        Assert.Contains("proofs", _factors.Calls);
    }

    /// <summary>BP002-AC-35: a proof is void 5 minutes after it was granted.</summary>
    [Fact]
    public async Task BP002_AC_35_AProofIsVoidAfterFiveMinutes()
    {
        await ProveAsync("removeContact", P1, FakeFactors.Code);
        _bench.Clock.Advance(FactorProof.Lifetime);

        Assert.IsType<RemoveContactOutcome.NotProved>(await RemoveAsync(P1, null));
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);
    }

    /// <summary>
    /// A proof still valid when the removal starts, whose 5 minutes end while the removal waits for the account's
    /// row, does not serve: its validity is read once the row is held.
    /// </summary>
    [Fact]
    public async Task AProofThatExpiresWhileTheOperationWaitsForTheAccountDoesNotServe()
    {
        await ProveAsync("removeContact", P1, FakeFactors.Code);
        _bench.Clock.Advance(FactorProof.Lifetime - TimeSpan.FromSeconds(1));
        _bench.Accounts.HoldingForChange = () => _bench.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.IsType<RemoveContactOutcome.NotProved>(await RemoveAsync(P1, null));
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);
    }

    /// <summary>The same for an addition: refused 403, the contact not added and the proof unused.</summary>
    [Fact]
    public async Task AnAdditionProofThatExpiresWhileTheAdditionWaitsForTheAccountDoesNotServe()
    {
        await ProveAsync("addContact", P2, FakeFactors.Code);
        var code = _bench.Send(P2);
        _bench.Clock.Advance(FactorProof.Lifetime - TimeSpan.FromSeconds(1));
        _bench.Accounts.HoldingForChange = () => _bench.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.IsType<AddContactOutcome.StrongerAuthenticationRequired>(await AddAsync(P2, code));
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>The same for a change: refused 403, nothing changed and the proof unused.</summary>
    [Fact]
    public async Task AChangeProofThatExpiresWhileTheChangeWaitsForTheAccountDoesNotServe()
    {
        await ProveAsync("changeContact", P2, FakeFactors.Code);
        var code = _bench.Send(P2);
        _bench.Clock.Advance(FactorProof.Lifetime - TimeSpan.FromSeconds(1));
        _bench.Accounts.HoldingForChange = () => _bench.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.IsType<ChangeContactOutcome.StrongerAuthenticationRequired>(await ChangeAsync(P1, null, P2, code));
        Assert.Null(Assert.Single(_factors.Proofs).UsedAt);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>A proof of another session does not serve the caller's.</summary>
    [Fact]
    public async Task INV_ACCESS_11_AProofOfAnotherSessionDoesNotServe()
    {
        await ProveAsync("removeContact", P1, FakeFactors.Code, Session());

        Assert.IsType<RemoveContactOutcome.NotProved>(await RemoveAsync(P1, null));
    }

    /// <summary>
    /// With a factor, a change needs one changeContact proof whose target is the new contact: without it, 403 Stronger
    /// authentication is required; with an addContact proof, or one for another contact, the same; with it, the change
    /// goes through without the former contact's code, and the proof is used.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_11_TheChangeIsServedOnlyByAChangeContactProofForTheNewContact()
    {
        Assert.IsType<ChangeContactOutcome.StrongerAuthenticationRequired>(await ChangeAsync(P1, null, P2, _bench.Send(P2)));

        await ProveAsync("addContact", P2, FakeFactors.Code);
        await ProveAsync("changeContact", E1, FakeFactors.Code);
        _bench.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.IsType<ChangeContactOutcome.StrongerAuthenticationRequired>(await ChangeAsync(P1, null, P2, _bench.Send(P2)));
        Assert.All(_factors.Proofs, proof => Assert.Null(proof.UsedAt));

        await ProveAsync("changeContact", P2, FakeFactors.Code);
        _bench.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.IsType<ChangeContactOutcome.Changed>(await ChangeAsync(P1, null, P2, _bench.Send(P2)));
        Assert.Equal([false, false, true], _factors.Proofs.Select(proof => proof.UsedAt is not null));
        Assert.Equal(MessageKind.ContactChanged, Assert.Single(_notices.Recorded).Kind);
    }

    /// <summary>With a factor and a proof, the former contact's code given too is verified and used.</summary>
    [Fact]
    public async Task WithAProofTheFormerCodeGivenIsVerifiedAndUsed()
    {
        await ProveAsync("changeContact", P2, FakeFactors.Code);

        Assert.IsType<ChangeContactOutcome.Changed>(await ChangeAsync(P1, _bench.Send(P1), P2, _bench.Send(P2)));
        Assert.True(_bench.Challenges.Of(_bench.Read(P1)).Live!.Used);
    }

    /// <summary>Without a factor, a change without the former contact's code is refused 403 The contact must be proved.</summary>
    [Fact]
    public async Task WithoutAFactorAChangeWithoutTheFormerCodeIsNotProved()
    {
        _factors.Remaining.Clear();

        Assert.IsType<ChangeContactOutcome.NotProved>(await ChangeAsync(P1, null, P2, _bench.Send(P2)));
        Assert.False(_bench.Challenges.Of(_bench.Read(P2)).Live!.Used);
    }

    private static Guid Session() => Guid.NewGuid();

    private Task<ProveFactorOutcome?> ProveAsync(string? operation, string? target, string? code, Guid? session = null, string contact = P1)
    {
        var person = session is { } other ? _person with { Session = other } : _person;
        return ProveAsync(operation, target, code, person, contact);
    }

    private Task<ProveFactorOutcome?> ProveAsync(string? operation, string? target, string? code, SignedInPerson person, string contact = P1)
    {
        var fakes = new SignedInFakes(person, _bench.Read(contact).NormalizedValue);
        var handler = new ProveFactorHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _factors, _bench.Clock, _bench.Logs.CreateLogger<ProveFactorHandler>());
        return handler.ProveAsync(operation, target, code, TestContext.Current.CancellationToken);
    }

    private Task<AddContactOutcome?> AddAsync(string contact, string code)
    {
        var fakes = new SignedInFakes(_person);
        return new AddContactHandler(
                fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
                _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<AddContactHandler>())
            .AddAsync(contact, code, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private Task<RemoveContactOutcome?> RemoveAsync(string contact, string? code)
    {
        var fakes = new SignedInFakes(_person);
        return new RemoveContactHandler(
                fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
                _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<RemoveContactHandler>())
            .RemoveAsync(contact, code, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private Task<ChangeContactOutcome?> ChangeAsync(string former, string? formerCode, string replacement, string replacementCode)
    {
        var fakes = new SignedInFakes(_person);
        return new ChangeContactHandler(
                fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
                _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeContactHandler>())
            .ChangeAsync(former, formerCode, replacement, replacementCode, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());
}
