using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The limit on code tries per client address (ADR-ARCH-076; #439) on fake ports: what the verifier counts against
/// the address, that it verifies only in an admitted try, and that every handler that takes a contact code is
/// refused above the limit with its lock's answer, holding no challenge and counting nothing against a contact.
/// </summary>
public sealed class CodeTriesTests
{
    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly SignedInPerson _person;

    public CodeTriesTests() => _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());

    /// <summary>Each wrong code counts one place, the tenth, which locks the contact, included (decision 1).</summary>
    [Fact]
    public void AWrongCodeAndTheOneThatLocksTheContactAreCountedAgainstTheAddress()
    {
        var (bench, limit, tries) = Tries();
        var code = bench.Send();

        for (var attempt = 1; attempt < CodeChallenge.FailuresPerLock; attempt++)
            Assert.IsType<VerifyCodeOutcome.Wrong>(Enter(tries, bench, Bench.Other(code)));
        Assert.IsType<VerifyCodeOutcome.Locked>(Enter(tries, bench, Bench.Other(code)));
        tries.Dispose();

        Assert.Equal(CodeChallenge.FailuresPerLock, limit.Taken.Count);
        Assert.Equal(limit.Taken, limit.Counted);
    }

    /// <summary>
    /// A correct code, an expired one, a malformed one and a try on a locked contact count nothing: their try's place
    /// is freed when the next try begins or the scope ends (decision 1).
    /// </summary>
    [Fact]
    public void ACorrectExpiredMalformedOrLockedContactTryCountsNothing()
    {
        var (bench, limit, tries) = Tries();
        var code = bench.Send();

        Assert.IsType<VerifyCodeOutcome.Correct>(Enter(tries, bench, code));
        Assert.IsType<VerifyCodeOutcome.Wrong>(Enter(tries, bench, "not a code"));
        bench.Wait(TimeSpan.FromMinutes(10));
        Assert.IsType<VerifyCodeOutcome.Expired>(Enter(tries, bench, code));
        tries.Dispose();
        Assert.Empty(limit.Taken);
        Assert.Empty(limit.Counted);

        for (var attempt = 1; attempt <= CodeChallenge.FailuresPerLock; attempt++)
            Enter(tries, bench, Bench.Other(code));
        Assert.IsType<VerifyCodeOutcome.Locked>(Enter(tries, bench, code));
        tries.Dispose();
        Assert.Equal(CodeChallenge.FailuresPerLock, limit.Taken.Count);
    }

    /// <summary>A code already used, or replaced by a later one, counts nothing either (decision 1).</summary>
    [Fact]
    public void AUsedOrReplacedCodeCountsNothing()
    {
        var (bench, limit, tries) = Tries();
        var replaced = bench.Send();
        bench.Wait(TimeSpan.FromSeconds(61));
        var code = bench.Send();
        Assert.IsType<VerifyCodeOutcome.Expired>(Enter(tries, bench, replaced));
        bench.Challenge.Use(Assert.IsType<VerifyCodeOutcome.Correct>(Enter(tries, bench, code)).VerifiedAt);
        Assert.IsType<VerifyCodeOutcome.Expired>(Enter(tries, bench, code));
        tries.Dispose();

        Assert.Empty(limit.Taken);
        Assert.Empty(limit.Counted);
    }

    /// <summary>
    /// With one place left, of two requests in progress at once only the first is admitted; the second is admitted
    /// once the first ends with no wrong code, and no other is once it counted one (decision 4).
    /// </summary>
    [Fact]
    public void WithOnePlaceLeftOfTwoRequestsInProgressOnlyOneVerifies()
    {
        var bench = new Bench();
        var limit = new FakeCodeTryLimit();
        var code = bench.Send();
        limit.Fill(left: 1);
        using var first = new CodeTries(limit, FakeClientAddress.Peer, bench.Verifier);
        using var second = new CodeTries(limit, FakeClientAddress.Peer, bench.Verifier);

        Assert.Null(first.Admit());
        Assert.Equal(limit.RetryAt, second.Admit());
        Assert.Throws<InvalidOperationException>(() => second.Handle(bench.Challenge, Bench.Other(code)));
        Assert.IsType<VerifyCodeOutcome.Correct>(first.Handle(bench.Challenge, code));
        first.Dispose();

        Assert.Null(second.Admit());
        Assert.IsType<VerifyCodeOutcome.Wrong>(second.Handle(bench.Challenge, Bench.Other(code)));
        second.Dispose();
        Assert.Equal(limit.RetryAt, first.Admit());
        Assert.Single(limit.Counted);
    }

    /// <summary>A code is verified only in an admitted try, and none after a wrong one in the same try (decision 4).</summary>
    [Fact]
    public void AVerificationOutsideAnAdmittedTryOrAfterAWrongCodeInItThrows()
    {
        var (bench, _, tries) = Tries();
        var code = bench.Send();

        Assert.Throws<InvalidOperationException>(() => tries.Handle(bench.Challenge, code));
        Assert.Null(tries.Admit());
        Assert.IsType<VerifyCodeOutcome.Wrong>(tries.Handle(bench.Challenge, Bench.Other(code)));
        Assert.Throws<InvalidOperationException>(() => tries.HandleKeepingReplaced(bench.Challenge, code));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
    }

    /// <summary>Above the limit an admission is refused with the limit's moment, takes no place, and nothing may be verified.</summary>
    [Fact]
    public void AboveTheLimitTheAdmissionIsRefusedWithTheLimitsMoment()
    {
        var (bench, limit, tries) = Tries();
        var code = bench.Send();
        limit.Fill();

        Assert.Equal(limit.RetryAt, tries.Admit());
        Assert.Equal(ICodeTryLimit.Limit, limit.Taken.Count);
        Assert.Throws<InvalidOperationException>(() => tries.Handle(bench.Challenge, code));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    /// <summary>
    /// No type of the Features verifies a contact code but through <see cref="CodeTries"/>, so no route goes unlimited;
    /// the Adapters' are checked in their own tests (<c>CodeVerifierGuardTests</c>).
    /// </summary>
    [Fact]
    public void NoTypeButTheCodeTriesTakesTheVerifier()
    {
        var takers = typeof(CodeTries).Assembly.GetTypes()
            .Where(type => type.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(VerifyCodeHandler))));

        Assert.Equal([typeof(CodeTries)], takers);
    }

    /// <summary>
    /// The sign-in pages' code step above the limit: the lock's answer with the limit's moment, the right code
    /// included, the challenge neither held nor counted, the code not used.
    /// </summary>
    [Fact]
    public async Task AboveTheLimitASignInIsAnsweredLockedAndHoldsNoChallenge()
    {
        var code = _bench.Send(P1);
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();

        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(P1, Bench.Other(code)));
        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(P1, code));
        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(P2, Bench.Other(code)));

        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.Equal(0, Challenge(P1).ConsecutiveFailures);
        Assert.False(Challenge(P1).Live!.Used);
        Assert.Empty(_bench.Accounts.Calls);
    }

    /// <summary>The addition of a contact above the limit: its lock's answer, no challenge held.</summary>
    [Fact]
    public async Task AboveTheLimitAnAdditionIsAnsweredLockedAndHoldsNoChallenge()
    {
        var code = _bench.Send(P2);
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();
        var fakes = new SignedInFakes(_person);
        var addition = new AddContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
            _notices, _bench.Clock, _bench.Logs.CreateLogger<AddContactHandler>());

        var outcome = await addition.AddAsync(P2, code, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);

        Assert.Equal(new AddContactOutcome.Locked(_bench.Tries.RetryAt), outcome);
        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.False(Challenge(P2).Live!.Used);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>The removal of a contact by its code above the limit: its lock's answer, no challenge held.</summary>
    [Fact]
    public async Task AboveTheLimitARemovalByCodeIsAnsweredLockedAndHoldsNoChallenge()
    {
        var code = _bench.Send(E1);
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();
        var fakes = new SignedInFakes(_person);
        var removal = new RemoveContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
            _notices, _bench.Clock, _bench.Logs.CreateLogger<RemoveContactHandler>());

        var outcome = await removal.RemoveAsync(E1, code, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);

        Assert.Equal(new RemoveContactOutcome.Locked(_bench.Tries.RetryAt), outcome);
        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.False(Challenge(E1).Live!.Used);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>The change of a contact above the limit: its lock's answer, neither challenge held.</summary>
    [Fact]
    public async Task AboveTheLimitAChangeIsAnsweredLockedAndHoldsNoChallenge()
    {
        var (formerCode, newCode) = (_bench.Send(P1), _bench.Send(P2));
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();

        var outcome = await ChangeAsync(P1, formerCode, P2, newCode);

        Assert.Equal(new ChangeContactOutcome.Locked(_bench.Tries.RetryAt), outcome);
        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.False(Challenge(P1).Live!.Used);
        Assert.False(Challenge(P2).Live!.Used);
    }

    /// <summary>The registration of the factor above the limit: its lock's answer, no challenge held.</summary>
    [Fact]
    public async Task AboveTheLimitARegistrationIsAnsweredLockedAndHoldsNoChallenge()
    {
        var (p1Code, e1Code) = (_bench.Send(P1), _bench.Send(E1));
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();

        var outcome = await RegisterAsync((P1, p1Code), (E1, e1Code));

        Assert.Equal(new RegisterFactorOutcome.Locked(_bench.Tries.RetryAt), outcome);
        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.All(_factors.Calls, call => Assert.Equal("remaining", call));
    }

    /// <summary>
    /// With one place left, a change whose two codes are wrong counts the former only: the new contact's failures stay
    /// as they were, and the next try is refused (decision 4).
    /// </summary>
    [Fact]
    public async Task WithOnePlaceLeftAChangeWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused()
    {
        var (formerCode, newCode) = (_bench.Send(P1), _bench.Send(P2));
        _bench.Tries.Fill(left: 1);

        var outcome = await ChangeAsync(P1, Bench.Other(formerCode), P2, Bench.Other(newCode));

        Assert.IsType<ChangeContactOutcome.Wrong>(outcome);
        Assert.Equal(1, Challenge(P1).ConsecutiveFailures);
        Assert.Equal(0, Challenge(P2).ConsecutiveFailures);
        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(E1, "12345678"));
    }

    /// <summary>The same for a registration with two wrong codes: the first pair counted alone, the next try refused.</summary>
    [Fact]
    public async Task WithOnePlaceLeftARegistrationWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused()
    {
        var (p1Code, e1Code) = (_bench.Send(P1), _bench.Send(E1));
        _bench.Tries.Fill(left: 1);

        var outcome = await RegisterAsync((P1, Bench.Other(p1Code)), (E1, Bench.Other(e1Code)));

        Assert.Equal(new RegisterFactorOutcome.Wrong(0), outcome);
        Assert.Equal(1, Challenge(P1).ConsecutiveFailures);
        Assert.Equal(0, Challenge(E1).ConsecutiveFailures);
        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(P2, "12345678"));
    }

    /// <summary>
    /// The replacement and the removal of the factor with codes above the limit: their lock's answer, no challenge
    /// held, no code used, the factor as it was.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AboveTheLimitAFactorChangeWithCodesIsAnsweredLockedAndHoldsNoChallenge(bool replace)
    {
        _factors.Remaining[_person.Account] = 7;
        var (p1Code, e1Code) = (_bench.Send(P1), _bench.Send(E1));
        var holds = _bench.Challenges.Holds;
        _bench.Tries.Fill();

        var outcome = await ChangeFactorAsync(replace, (P1, p1Code), (E1, e1Code));

        Assert.Equal(new ChangeFactorOutcome.Locked(_bench.Tries.RetryAt), outcome);
        Assert.Equal(holds, _bench.Challenges.Holds);
        Assert.False(Challenge(P1).Live!.Used);
        Assert.False(Challenge(E1).Live!.Used);
        Assert.Equal(7, _factors.Remaining[_person.Account]);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>A change of the factor with two wrong codes: the first pair counted alone, the next try refused.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithOnePlaceLeftAFactorChangeWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused(bool replace)
    {
        _factors.Remaining[_person.Account] = 10;
        var (p1Code, e1Code) = (_bench.Send(P1), _bench.Send(E1));
        _bench.Tries.Fill(left: 1);

        var outcome = await ChangeFactorAsync(replace, (P1, Bench.Other(p1Code)), (E1, Bench.Other(e1Code)));

        Assert.Equal(new ChangeFactorOutcome.Wrong(0), outcome);
        Assert.Equal(1, Challenge(P1).ConsecutiveFailures);
        Assert.Equal(0, Challenge(E1).ConsecutiveFailures);
        Assert.Equal(new SignInWithCodeOutcome.Locked(_bench.Tries.RetryAt), await _bench.EnterAsync(P2, "12345678"));
    }

    /// <summary>
    /// Nothing to verify asks for no place: above the limit, a change with a factor proof succeeds, and one with an
    /// empty list of codes is answered as below it (decision 3).
    /// </summary>
    [Fact]
    public async Task AboveTheLimitAFactorChangeThatVerifiesNoCodeIsNotRefused()
    {
        _factors.Remaining[_person.Account] = 10;
        _factors.Proofs.Add(FactorProof.Grant(_person.Account, _person.Session, FactorOperation.RemoveFactor, null, _bench.Clock.GetUtcNow()));
        _bench.Tries.Fill();
        var asked = _bench.Tries.Asked;

        Assert.IsType<ChangeFactorOutcome.NotProved>(await ChangeFactorAsync(replace: false, []));
        Assert.IsType<ChangeFactorOutcome.Removed>(await ChangeFactorAsync(replace: false, null));

        Assert.Equal(asked, _bench.Tries.Asked);
    }

    /// <summary>
    /// A request whose codes are correct gives its place back once they are verified, not when it ends: what it does
    /// next, the notices' send included, refuses no one else at its address (decision 4). The tries of these handlers
    /// are never disposed here, as a request's are not before it ends.
    /// </summary>
    [Fact]
    public async Task ACorrectCodeGivesThePlaceBackBeforeTheRequestEnds()
    {
        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await _bench.EnterAsync(P1, _bench.Send(P1)));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        var stale = _bench.Send(P1);
        Assert.IsType<SignInWithCodeOutcome.Expired>(await _bench.EnterIssuedAsync(P1, stale, _bench.Clock.GetUtcNow().AddMinutes(-1)));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        Assert.IsType<RegisterFactorOutcome.Registered>(await RegisterAsync((P1, _bench.Send(P1)), (E1, _bench.Send(E1))));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        Assert.IsType<ChangeFactorOutcome.Removed>(await ChangeFactorAsync(replace: false, (P1, _bench.Send(P1)), (E1, _bench.Send(E1))));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        Assert.IsType<ChangeContactOutcome.Changed>(await ChangeAsync(P1, _bench.Send(P1), P2, _bench.Send(P2)));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        var fakes = new SignedInFakes(_person);
        var removal = new RemoveContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
            _notices, _bench.Clock, _bench.Logs.CreateLogger<RemoveContactHandler>());
        Assert.IsType<RemoveContactOutcome.Removed>(
            await removal.RemoveAsync(E1, _bench.Send(E1), TestContext.Current.CancellationToken, TestContext.Current.CancellationToken));
        Assert.Empty(_bench.Tries.Taken);

        Again();
        var addition = new AddContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
            _notices, _bench.Clock, _bench.Logs.CreateLogger<AddContactHandler>());
        Assert.IsType<AddContactOutcome.Added>(
            await addition.AddAsync(E1, _bench.Send(E1), TestContext.Current.CancellationToken, TestContext.Current.CancellationToken));
        Assert.Empty(_bench.Tries.Taken);
        Assert.Empty(_bench.Tries.Counted);

        void Again() => _bench.Clock.Advance(TimeSpan.FromMinutes(61));
    }

    private CodeTries Verifier() => new(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher));

    private static (Bench Bench, FakeCodeTryLimit Limit, CodeTries Tries) Tries()
    {
        var bench = new Bench();
        var limit = new FakeCodeTryLimit();
        return (bench, limit, new CodeTries(limit, FakeClientAddress.Peer, bench.Verifier));
    }

    /// <summary>Enters <paramref name="entered"/> in a try of its own, admitted first.</summary>
    private static VerifyCodeOutcome Enter(CodeTries tries, Bench bench, string entered)
    {
        Assert.Null(tries.Admit());
        return tries.Handle(bench.Challenge, entered);
    }

    private Task<ChangeContactOutcome?> ChangeAsync(string former, string formerCode, string replacement, string replacementCode)
    {
        var fakes = new SignedInFakes(_person);
        var handler = new ChangeContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
            _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeContactHandler>());
        return handler.ChangeAsync(
            former, formerCode, replacement, replacementCode, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private Task<RegisterFactorOutcome?> RegisterAsync(params (string Contact, string Code)[] pairs)
    {
        var fakes = new SignedInFakes(_person);
        return new RegisterFactorHandler(
                fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, _notices, _bench.Clock,
                _bench.Logs.CreateLogger<RegisterFactorHandler>())
            .RegisterAsync([.. pairs.Select(pair => new ReceivedContactCode(pair.Contact, pair.Code))], TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private Task<ChangeFactorOutcome?> ChangeFactorAsync(bool replace, params (string Contact, string Code)[]? pairs)
    {
        var fakes = new SignedInFakes(_person);
        return new ChangeFactorHandler(
                fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, Verifier(), _factors, new FactorProofs(_factors, fakes, _bench.Clock),
                _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeFactorHandler>())
            .ChangeAsync(
                replace ? FactorChange.Replace : FactorChange.Remove,
                pairs is null ? null : [.. pairs.Select(pair => new ReceivedContactCode(pair.Contact, pair.Code))],
                TestContext.Current.CancellationToken,
                TestContext.Current.CancellationToken);
    }

    private CodeChallenge Challenge(string contact) => _bench.Challenges.Of(_bench.Read(contact));

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());
}
