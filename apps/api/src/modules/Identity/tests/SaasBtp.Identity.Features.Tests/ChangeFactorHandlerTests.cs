using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Replacing and removing the stronger factor (contract.md §3.2, "Replace the factor", "Remove the factor"; #280) on
/// fake ports: which proof or pairs prove the change, in what order the refusals come, and what is written.
/// </summary>
public sealed class ChangeFactorHandlerTests
{
    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly SignedInPerson _person;

    public ChangeFactorHandlerTests()
    {
        _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());
        _factors.Remaining[_person.Account] = 10;
    }

    /// <summary>Without codes and without a proof, nothing is held and nothing changes: 403.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutCodesOrAProofTheChangeIsNotProvedAndNothingIsHeld(bool replace)
    {
        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeAsync(replace ? FactorChange.Replace : FactorChange.Remove, null));

        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.DoesNotContain("replace", _factors.Calls);
        Assert.DoesNotContain("remove", _factors.Calls);
        Assert.DoesNotContain("void", _factors.Calls);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>A proof for the other change, or of another session, does not serve (BP002-AC-35).</summary>
    [Fact]
    public async Task OnlyAProofOfThisSessionForThisChangeServes()
    {
        Grant(FactorOperation.RemoveFactor);
        Grant(FactorOperation.ReplaceFactor, Guid.NewGuid());

        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeAsync(FactorChange.Replace, null));
        Assert.Equal(10, _factors.Remaining[_person.Account]);
    }

    /// <summary>
    /// With a proof the factor is replaced: the proof used, every other unused proof voided after it, and every contact
    /// notified once the unit of work has committed.
    /// </summary>
    [Fact]
    public async Task AProofReplacesTheFactorUsesTheProofAndVoidsTheOthers()
    {
        var used = Grant(FactorOperation.ReplaceFactor);
        Grant(FactorOperation.RemoveFactor);
        Grant(FactorOperation.AddContact, Guid.NewGuid(), _bench.Read(P2));

        var outcome = await ChangeAsync(FactorChange.Replace, null);

        Assert.Equal(10, Assert.IsType<ChangeFactorOutcome.Replaced>(outcome).Codes.Count);
        Assert.Equal(nameof(ChangeFactorOutcome.Replaced), outcome.ToString());
        Assert.NotNull(used.UsedAt);
        Assert.Equal([used], _factors.Proofs);
        Assert.True(_factors.Calls.IndexOf("used") < _factors.Calls.IndexOf("void"));
        var notice = Assert.Single(_notices.Recorded);
        Assert.Equal(MessageKind.FactorReplaced, notice.Kind);
        Assert.Equal([P1, E1], notice.To.Select(contact => contact.Value));
        Assert.Equal(1, _notices.Sends);
        Assert.Equal(0, _bench.Challenges.Holds);
    }

    /// <summary>A proof that serves on an account with no factor any more: 409, the proof not used, nothing written.</summary>
    [Fact]
    public async Task AServingProofWithoutAFactorIsAnswered409AndNotUsed()
    {
        var proof = Grant(FactorOperation.RemoveFactor);
        _factors.Remaining.Clear();

        Assert.IsType<ChangeFactorOutcome.NoFactor>(await ChangeAsync(FactorChange.Remove, null));

        Assert.Null(proof.UsedAt);
        Assert.DoesNotContain("void", _factors.Calls);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>
    /// With a code for every contact the factor is removed, each code used, the unused proofs voided, every contact
    /// notified; a proof that would serve is not used.
    /// </summary>
    [Fact]
    public async Task ACodeForEveryContactRemovesTheFactorWithoutUsingAProof()
    {
        var proof = Grant(FactorOperation.RemoveFactor);

        var outcome = await ChangeAsync(FactorChange.Remove, [(P1, _bench.Send(P1)), (E1, _bench.Send(E1))]);

        Assert.IsType<ChangeFactorOutcome.Removed>(outcome);
        Assert.False(_factors.Remaining.ContainsKey(_person.Account));
        Assert.True(Live(P1).Used);
        Assert.True(Live(E1).Used);
        Assert.Null(proof.UsedAt);
        Assert.Empty(_factors.Proofs);
        Assert.Equal(MessageKind.FactorRemoved, Assert.Single(_notices.Recorded).Kind);
    }

    /// <summary>
    /// Without a factor, a correct code for every contact is answered 409; a code for one contact or none is answered
    /// 403, every contact being checked first; no code is used. A wrong code comes first, 422, counted.
    /// </summary>
    [Fact]
    public async Task WithoutAFactorEveryContactsCorrectCodeIs409AndAWrongCodeIsAnsweredFirst()
    {
        _factors.Remaining.Clear();
        var p1 = _bench.Send(P1);
        var e1 = _bench.Send(E1);

        Assert.IsType<ChangeFactorOutcome.NoFactor>(await ChangeAsync(FactorChange.Replace, [(P1, p1), (E1, e1)]));
        Assert.IsType<ChangeFactorOutcome.NoFactor>(await ChangeAsync(FactorChange.Remove, [(E1, e1), (P1, p1)]));
        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeAsync(FactorChange.Remove, [(P1, p1)]));
        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeAsync(FactorChange.Replace, []));
        Assert.False(Live(P1).Used);
        Assert.False(Live(E1).Used);

        Assert.Equal(new ChangeFactorOutcome.Wrong(1), await ChangeAsync(FactorChange.Replace, [(E1, e1), (P1, Bench.Other(p1))]));
        Assert.Equal(1, _bench.Challenges.Of(_bench.Read(P1)).ConsecutiveFailures);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>With a factor, a contact without a pair is answered 403 and no code is used.</summary>
    [Fact]
    public async Task AContactWithoutAPairIsNotProvedAndNoCodeIsUsed()
    {
        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeAsync(FactorChange.Replace, [(P1, _bench.Send(P1))]));

        Assert.False(Live(P1).Used);
        Assert.DoesNotContain("replace", _factors.Calls);
        Assert.DoesNotContain("void", _factors.Calls);
    }

    /// <summary>A malformed first pair is answered 422 with nothing held.</summary>
    [Fact]
    public async Task AMalformedFirstPairIsAnswered422WithNothingHeld()
    {
        Assert.Equal(new ChangeFactorOutcome.Wrong(0), await ChangeAsync(FactorChange.Remove, [("not a contact", "12345678")]));

        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.Empty(_bench.Accounts.Calls);
    }

    /// <summary>
    /// One pair above the maximum (ADR-ARCH-078) is refused whatever the pairs are, with nothing held and no try
    /// reserved; at the maximum the pairs are read, held and verified.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoreThanTenPairsAreRefusedWithNothingHeldAndNoTryReserved(bool replace)
    {
        var change = replace ? FactorChange.Replace : FactorChange.Remove;
        var first = (P1, _bench.Send(P1));
        var others = Enumerable.Range(0, 10).Select(index => ($"awa.{index}@example.ci", "12345678")).ToArray();

        Assert.IsType<ChangeFactorOutcome.TooManyCodes>(await ChangeAsync(change, [first, .. others]));
        Assert.IsType<ChangeFactorOutcome.TooManyCodes>(await ChangeAsync(change, [("not a contact", "1"), .. others]));

        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.Equal(0, _bench.Tries.Asked);
        Assert.Empty(_bench.Accounts.Calls);

        Assert.Equal(new ChangeFactorOutcome.Wrong(1), await ChangeAsync(change, [first, .. others[1..]]));
        Assert.Equal(10, _bench.Challenges.Holds);
        Assert.Equal(1, _bench.Tries.Asked);
        Assert.False(Live(P1).Used);
    }

    private FactorProof Grant(FactorOperation operation, Guid? session = null, Contact? target = null)
    {
        var proof = FactorProof.Grant(_person.Account, session ?? _person.Session, operation, target, _bench.Clock.GetUtcNow());
        _factors.Proofs.Add(proof);
        return proof;
    }

    private Task<ChangeFactorOutcome?> ChangeAsync(FactorChange change, (string Contact, string Code)[]? pairs)
    {
        var fakes = new SignedInFakes(_person);
        var handler = new ChangeFactorHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
            _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeFactorHandler>());
        return handler.ChangeAsync(
            change,
            pairs is null ? null : [.. pairs.Select(pair => new ReceivedContactCode(pair.Contact, pair.Code))],
            TestContext.Current.CancellationToken,
            TestContext.Current.CancellationToken);
    }

    private Domain.Codes.LiveCode Live(string contact) => _bench.Challenges.Of(_bench.Read(contact)).Live!;

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());
}
