using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Registering the stronger factor (contract.md §3.2, "Register the factor"; #278) on fake ports: which pairs are
/// required, verified and used, in what order, and what is written.
/// </summary>
public sealed class RegisterFactorHandlerTests
{
    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly SignedInPerson _person;

    public RegisterFactorHandlerTests() => _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());

    [Fact]
    public async Task ACodeForEveryContactRegistersTheFactorUsesEachCodeAndNotifiesEachContact()
    {
        var outcome = await RegisterAsync((P1, _bench.Send(P1)), (E1, _bench.Send(E1)));

        Assert.Equal(10, Assert.IsType<RegisterFactorOutcome.Registered>(outcome).Codes.Count);
        Assert.Equal(["remaining", "register"], _factors.Calls);
        Assert.True(Live(P1).Used);
        Assert.True(Live(E1).Used);
        var notice = Assert.Single(_notices.Recorded);
        Assert.Equal(MessageKind.FactorRegistered, notice.Kind);
        Assert.Equal([P1, E1], notice.To.Select(contact => contact.Value));
        Assert.Equal(1, _notices.Sends);
        Assert.Equal(nameof(RegisterFactorOutcome.Registered), outcome.ToString());
    }

    /// <summary>
    /// The codes exist only in the answer, the factor once committed: a send the host's stop cuts short still
    /// answers them, the notices left to the retries.
    /// </summary>
    [Fact]
    public async Task ASendCutShortByTheHostsStopStillAnswersTheCodes()
    {
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        _notices.Sending = token => token.ThrowIfCancellationRequested();
        var p1 = _bench.Send(P1);
        var e1 = _bench.Send(E1);

        var outcome = await Handler().RegisterAsync(
            [new ReceivedContactCode(P1, p1), new ReceivedContactCode(E1, e1)], TestContext.Current.CancellationToken, stopped.Token);

        Assert.Equal(10, Assert.IsType<RegisterFactorOutcome.Registered>(outcome).Codes.Count);
        Assert.Equal(1, _notices.Sends);
        Assert.Single(_notices.Recorded);
    }

    /// <summary>The first faulty pair in the body is answered; the pairs before it are not used, those after it not verified.</summary>
    [Fact]
    public async Task TheFirstFaultyPairInTheBodyStopsTheVerification()
    {
        var p1 = _bench.Send(P1);
        var e1 = _bench.Send(E1);

        Assert.Equal(new RegisterFactorOutcome.Wrong(0), await RegisterAsync((E1, Bench.Other(e1)), (P1, p1)));
        Assert.Equal(1, _bench.Challenges.Of(Read(E1)).ConsecutiveFailures);
        Assert.Equal(0, _bench.Challenges.Of(Read(P1)).ConsecutiveFailures);

        Assert.Equal(new RegisterFactorOutcome.Wrong(1), await RegisterAsync((P1, p1), (E1, Bench.Other(e1))));
        Assert.False(Live(P1).Used);
        Assert.Equal(2, _bench.Challenges.Of(Read(E1)).ConsecutiveFailures);

        Assert.Empty(_factors.Calls);
        Assert.Empty(_notices.Recorded);
        Assert.Equal(["hold for change", "hold for change"], _bench.Accounts.Calls);
    }

    /// <summary>A missing first pair, an unreadable contact or a malformed code first is a malformed field: nothing is held.</summary>
    [Fact]
    public async Task AMalformedFirstPairIsAnswered422WithNothingHeld()
    {
        var p1 = _bench.Send(P1);

        Assert.Equal(new RegisterFactorOutcome.Wrong(0), await RegisterAsync(("not a contact", p1), (P1, p1)));
        Assert.Equal(new RegisterFactorOutcome.Wrong(0), await RegisterAsync((P1, "1234")));
        Assert.Equal(
            new RegisterFactorOutcome.Wrong(0),
            await Handler().RegisterAsync([null], TestContext.Current.CancellationToken, TestContext.Current.CancellationToken));

        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.Empty(_bench.Accounts.Calls);
        Assert.False(Live(P1).Used);
    }

    /// <summary>
    /// One pair above the maximum (ADR-ARCH-078) is refused whatever the pairs are, with nothing held and no try
    /// reserved; at the maximum the pairs are read, held and verified.
    /// </summary>
    [Fact]
    public async Task MoreThanTenPairsAreRefusedWithNothingHeldAndNoTryReserved()
    {
        var first = (P1, _bench.Send(P1));
        var others = Enumerable.Range(0, 10).Select(index => ($"awa.{index}@example.ci", "12345678")).ToArray();

        Assert.IsType<RegisterFactorOutcome.TooManyCodes>(await RegisterAsync([first, .. others]));
        Assert.IsType<RegisterFactorOutcome.TooManyCodes>(await RegisterAsync([("not a contact", "1"), .. others]));

        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.Equal(0, _bench.Tries.Asked);
        Assert.Empty(_bench.Accounts.Calls);

        Assert.Equal(new RegisterFactorOutcome.Wrong(1), await RegisterAsync([first, .. others[1..]]));
        Assert.Equal(10, _bench.Challenges.Holds);
        Assert.Equal(1, _bench.Tries.Asked);
        Assert.False(Live(P1).Used);
    }

    /// <summary>
    /// The first faulty pair in the body is answered whatever makes it faulty (contract.md §3.2, codes in a body): a
    /// wrong, replaced or locked code before a malformed pair is answered, and a wrong one counted; a malformed pair,
    /// a contact given twice included, is answered once every pair before it is correct, and no code is used.
    /// </summary>
    [Fact]
    public async Task AFaultyCodeBeforeAMalformedPairIsTheOneAnswered()
    {
        var p1 = _bench.Send(P1);
        var e1 = _bench.Send(E1);

        Assert.Equal(new RegisterFactorOutcome.Wrong(0), await RegisterAsync((P1, Bench.Other(p1)), (E1, "1234")));
        Assert.Equal(1, _bench.Challenges.Of(Read(P1)).ConsecutiveFailures);

        Assert.Equal(new RegisterFactorOutcome.Wrong(1), await RegisterAsync((P1, p1), (P1, p1)));
        Assert.Equal(new RegisterFactorOutcome.Wrong(1), await RegisterAsync((E1, e1), ("not a contact", p1), (P1, p1)));
        Assert.False(Live(P1).Used);
        Assert.False(Live(E1).Used);

        _bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var replacing = _bench.Send(P1);
        Assert.IsType<RegisterFactorOutcome.Expired>(await RegisterAsync((P1, p1), (E1, "1234")));

        await _bench.LockAsync(P1, replacing);
        Assert.IsType<RegisterFactorOutcome.Locked>(await RegisterAsync((P1, replacing), (E1, "1234")));

        Assert.Empty(_factors.Calls);
        Assert.Empty(_notices.Recorded);
    }

    /// <summary>A pair for a contact the account does not hold proves nothing: it is neither required nor used.</summary>
    [Fact]
    public async Task APairForAContactTheAccountDoesNotHoldIsNotUsed()
    {
        var outcome = await RegisterAsync((P1, _bench.Send(P1)), (P2, _bench.Send(P2)), (E1, _bench.Send(E1)));

        Assert.IsType<RegisterFactorOutcome.Registered>(outcome);
        Assert.False(Live(P2).Used);
        Assert.Equal([P1, E1], Assert.Single(_notices.Recorded).To.Select(contact => contact.Value));
    }

    [Fact]
    public async Task AContactWithoutAPairIsAnswered403AndNoCodeIsUsed()
    {
        Assert.IsType<RegisterFactorOutcome.NotEveryContact>(await RegisterAsync((P1, _bench.Send(P1))));
        Assert.IsType<RegisterFactorOutcome.NotEveryContact>(
            await Handler().RegisterAsync(null, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken));

        Assert.False(Live(P1).Used);
        Assert.Equal(["remaining", "remaining"], _factors.Calls);
        Assert.Empty(_notices.Recorded);
    }

    [Fact]
    public async Task AnAccountWithAFactorIsAnswered409AndNoCodeIsUsed()
    {
        _factors.Remaining[_person.Account] = 10;

        Assert.IsType<RegisterFactorOutcome.AlreadyRegistered>(await RegisterAsync((P1, _bench.Send(P1)), (E1, _bench.Send(E1))));

        Assert.False(Live(P1).Used);
        Assert.False(Live(E1).Used);
        Assert.Equal(["remaining"], _factors.Calls);
        Assert.Empty(_notices.Recorded);
        Assert.Equal(0, _notices.Sends);
    }

    /// <summary>
    /// The maintainer's direction on #278: an account with a factor is refused the addition of a contact after a
    /// correct code, before any other check, the code not used and nobody notified.
    /// </summary>
    [Fact]
    public async Task AnAccountWithAFactorIsRefusedTheAdditionOfAContact()
    {
        _factors.Remaining[_person.Account] = 10;
        var code = _bench.Send(P2);
        var fakes = new SignedInFakes(_person);
        var addition = new AddContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
            _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<AddContactHandler>());

        var outcome = await addition.AddAsync(P2, code, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);

        Assert.IsType<AddContactOutcome.StrongerAuthenticationRequired>(outcome);
        Assert.False(Live(P2).Used);
        Assert.DoesNotContain("update", _bench.Accounts.Calls);
        Assert.Empty(_notices.Recorded);
        Assert.Equal(0, _notices.Sends);
    }

    private Task<RegisterFactorOutcome?> RegisterAsync(params (string Contact, string Code)[] pairs) =>
        Handler().RegisterAsync(
            [.. pairs.Select(pair => new ReceivedContactCode(pair.Contact, pair.Code))],
            TestContext.Current.CancellationToken,
            TestContext.Current.CancellationToken);

    private RegisterFactorHandler Handler()
    {
        var fakes = new SignedInFakes(_person);
        return new RegisterFactorHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
            _factors, _notices, _bench.Clock, _bench.Logs.CreateLogger<RegisterFactorHandler>());
    }

    private Domain.Codes.LiveCode Live(string contact) => _bench.Challenges.Of(Read(contact)).Live!;

    private Contact Read(string contact) => _bench.Read(contact);

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());
}
