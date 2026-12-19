using System.Net;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Every change of the means, a factor proof and a code request while a recovery of the account is pending, on fake
/// ports (BP002-R12; contract.md §3.2, §5 "A change and a recovery request racing"; #281): refused before any code or
/// proof is read when the recovery was there at the start, and refused under the account's row, the unit of work rolled
/// back, when it was requested meanwhile.
/// </summary>
public sealed class RecoveryPendingTests
{
    private const string WrongCode = "00000000";

    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly FakeRecoveries _recoveries = new();

    private readonly SignedInPerson _person;

    private readonly SignedInFakes _fakes;

    public RecoveryPendingTests()
    {
        _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());
        _fakes = new SignedInFakes(_person);
    }

    public static TheoryData<string> Changes =>
        ["add", "remove", "remove without code", "change", "change without code", "register", "replace", "remove factor", "prove"];

    /// <summary>Pending from the start: neither a challenge, the factor nor the account's row is read, a wrong code not counted.</summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task APendingRecoveryRefusesTheChangeBeforeAnyCodeOrProofIsRead(string change)
    {
        Send();
        _recoveries.PendingFrom = 1;

        var refused = await RunAsync(change, _ => WrongCode, "000000000000");

        Assert.True(refused);
        Assert.Equal(1, _fakes.RolledBack);
        Assert.Equal(1, _recoveries.Reads);
        Assert.Equal(0, _bench.Challenges.Holds);
        Assert.Empty(_factors.Calls);
        Assert.Empty(_bench.Accounts.Calls);
        Assert.Empty(_notices.Recorded);
        Assert.Equal(0, _notices.Sends);
    }

    /// <summary>
    /// Requested between the two reads: refused once the account's row is held, rolled back, the correct codes not used,
    /// no factor proof, code or registration written, nobody notified.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task ARecoveryRequestedMeanwhileRefusesTheChangeUnderTheAccountsRowAndRollsBack(string change)
    {
        var codes = Send();
        if (change is not "register")
            _factors.Remaining[_person.Account] = 10;
        _recoveries.PendingFrom = 2;

        var refused = await RunAsync(change, contact => codes[contact], FakeFactors.Code);

        Assert.True(refused);
        Assert.Equal(1, _fakes.RolledBack);
        Assert.Equal(2, _recoveries.Reads);
        Assert.Contains(_bench.Accounts.Calls, call => call is "hold" or "hold for change");
        Assert.DoesNotContain("update", _bench.Accounts.Calls);
        Assert.All(codes.Keys, contact => Assert.False(_bench.Challenges.Of(_bench.Read(contact)).Live!.Used));
        Assert.DoesNotContain(_factors.Calls, call => call is not "remaining");
        Assert.Empty(_notices.Recorded);
        Assert.Equal(0, _notices.Sends);
    }

    /// <summary>
    /// Too many pairs on the factor's routes are a fault of the body, answered before the pending recovery is read
    /// (contract.md §3.2, the order of checks; ADR-ARCH-078).
    /// </summary>
    [Fact]
    public async Task TooManyPairsAreAnsweredBeforeThePendingRecovery()
    {
        var token = TestContext.Current.CancellationToken;
        _recoveries.PendingFrom = 1;
        ReceivedContactCode[] pairs = [.. Enumerable.Range(0, 11).Select(index => new ReceivedContactCode($"awa.{index}@example.ci", WrongCode))];

        Assert.IsType<RegisterFactorOutcome.TooManyCodes>(await Registration().RegisterAsync(pairs, token, token));
        Assert.IsType<ChangeFactorOutcome.TooManyCodes>(await FactorChanges().ChangeAsync(FactorChange.Replace, pairs, token, token));
        Assert.IsType<ChangeFactorOutcome.TooManyCodes>(await FactorChanges().ChangeAsync(FactorChange.Remove, pairs, token, token));

        Assert.Equal(0, _recoveries.Reads);
    }

    /// <summary>A session that ended outranks the pending recovery: no outcome, so 401.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AnEndedSessionOutranksThePendingRecovery(int pendingFrom)
    {
        var codes = Send();
        _recoveries.PendingFrom = pendingFrom;
        _fakes.Active = false;

        Assert.Null(await Removal().RemoveAsync(E1, codes[E1], TestContext.Current.CancellationToken, TestContext.Current.CancellationToken));
    }

    /// <summary>A code request with a token is refused once its check has read the pending recovery, Siteverify not called.</summary>
    [Fact]
    public async Task ACodeRequestIsRefusedBeforeSiteverify()
    {
        var bench = new SignInCodeBench();
        var store = new FakeSignedInCodeStore { Check = ContactCheck.RecoveryPending };

        var accepted = await Requests(bench, store).AcceptAsync(P2, "a-token", IPAddress.Loopback, TestContext.Current.CancellationToken);

        Assert.Same(ContactCodeAnswer.RecoveryPending.Instance, Assert.IsType<ContactCodeAcceptance.Answered>(accepted).Answer);
        Assert.Equal(["check"], store.Calls);
        Assert.Empty(bench.Calls);
    }

    /// <summary>A code request whose recording finds the pending recovery sends nothing.</summary>
    [Fact]
    public async Task ACodeRequestRefusedByItsRecordingSendsNothing()
    {
        var bench = new SignInCodeBench();
        var store = new FakeSignedInCodeStore { Recording = SignedInRecording.RecoveryPending.Instance };
        var handler = Requests(bench, store);

        var accepted = Assert.IsType<ContactCodeAcceptance.Accepted>(
            await handler.AcceptAsync(P1, null, IPAddress.Loopback, TestContext.Current.CancellationToken));
        var answer = await handler.IssueAsync(accepted, TestContext.Current.CancellationToken);

        Assert.Same(ContactCodeAnswer.RecoveryPending.Instance, answer);
        Assert.Equal(["record"], store.Calls);
        Assert.Empty(bench.Calls);
    }

    private Dictionary<string, string> Send() => new[] { P1, E1, P2 }.ToDictionary(contact => contact, _bench.Send);

    /// <summary>Runs <paramref name="change"/>, and returns whether it came to its pending recovery's refusal.</summary>
    private async Task<bool> RunAsync(string change, Func<string, string> code, string factorCode)
    {
        var token = TestContext.Current.CancellationToken;
        ReceivedContactCode[] everyContact = [new(P1, code(P1)), new(E1, code(E1))];
        return change switch
        {
            "add" => await Addition().AddAsync(P2, code(P2), token, token) is AddContactOutcome.RecoveryPending,
            "remove" => await Removal().RemoveAsync(E1, code(E1), token, token) is RemoveContactOutcome.RecoveryPending,
            "remove without code" => await Removal().RemoveAsync(E1, null, token, token) is RemoveContactOutcome.RecoveryPending,
            "change" => await Change().ChangeAsync(E1, code(E1), P2, code(P2), token, token) is ChangeContactOutcome.RecoveryPending,
            "change without code" => await Change().ChangeAsync(E1, null, P2, code(P2), token, token) is ChangeContactOutcome.RecoveryPending,
            "register" => await Registration().RegisterAsync(everyContact, token, token) is RegisterFactorOutcome.RecoveryPending,
            "replace" => await FactorChanges().ChangeAsync(FactorChange.Replace, everyContact, token, token) is ChangeFactorOutcome.RecoveryPending,
            "remove factor" => await FactorChanges().ChangeAsync(FactorChange.Remove, null, token, token) is ChangeFactorOutcome.RecoveryPending,
            "prove" => await Proving().ProveAsync("removeContact", E1, factorCode, token) is ProveFactorOutcome.RecoveryPending,
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Not a change of the means."),
        };
    }

    private AddContactHandler Addition() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _bench.Challenges, Verifier(), _factors, Proofs(), _notices, _bench.Clock, _bench.Logs.CreateLogger<AddContactHandler>());

    private RemoveContactHandler Removal() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _bench.Challenges, Verifier(), _factors, Proofs(), _notices, _bench.Clock, _bench.Logs.CreateLogger<RemoveContactHandler>());

    private ChangeContactHandler Change() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _bench.Challenges, Verifier(), _factors, Proofs(), _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeContactHandler>());

    private RegisterFactorHandler Registration() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _bench.Challenges, Verifier(), _factors, _notices, _bench.Clock, _bench.Logs.CreateLogger<RegisterFactorHandler>());

    private ChangeFactorHandler FactorChanges() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _bench.Challenges, Verifier(), _factors, Proofs(), _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeFactorHandler>());

    private ProveFactorHandler Proving() =>
        new(_fakes, _bench.Accounts, _fakes, _recoveries, Reader(), _factors, _bench.Clock, _bench.Logs.CreateLogger<ProveFactorHandler>());

    private RequestContactCodeHandler Requests(SignInCodeBench bench, FakeSignedInCodeStore store) =>
        new(_fakes, Reader(), bench.Turnstile, store, bench.Store, bench.Delivery, bench.Clock, bench.Logs.CreateLogger<RequestContactCodeHandler>());

    private CodeTries Verifier() => new(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher));

    private FactorProofs Proofs() => new(_factors, _fakes, _bench.Clock);

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());

    /// <summary>The signed-in code request's units of work, answering what the test gives.</summary>
    private sealed class FakeSignedInCodeStore : ISignedInCodeStore
    {
        public ContactCheck Check { get; init; } = ContactCheck.NotHeld;

        public SignedInRecording? Recording { get; init; }

        public List<string> Calls { get; } = [];

        public Task<ContactCheck> CheckAsync(SignedInPerson person, Contact contact, CancellationToken cancellationToken = default)
        {
            Calls.Add("check");
            return Task.FromResult(Check);
        }

        public Task<SignedInRecording?> RecordAsync(
            SignedInPerson person, Contact contact, string? passedToken, IPAddress? client, bool newContactOnly, CancellationToken cancellationToken = default)
        {
            Calls.Add("record");
            return Task.FromResult(Recording);
        }
    }
}
