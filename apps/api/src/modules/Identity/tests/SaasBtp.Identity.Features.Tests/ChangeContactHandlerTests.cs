using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Changing a contact (contract.md §3.2, "Change a contact") on fake ports, for what the stronger factor changes in
/// it (the maintainer's direction on #278): refused once the account has a factor, before the change's own answers.
/// </summary>
public sealed class ChangeContactHandlerTests
{
    private readonly SignInWithCodeBench _bench = new();

    private readonly FakeFactors _factors = new();

    private readonly FakeNotices _notices = new();

    private readonly SignedInPerson _person;

    public ChangeContactHandlerTests() => _person = new SignedInPerson(_bench.Seed(P1, E1).Id, Guid.NewGuid());

    /// <summary>
    /// With a factor, P1 changed for P2 with both codes correct is refused 403: nothing written, neither code used,
    /// nobody notified.
    /// </summary>
    [Fact]
    public async Task AnAccountWithAFactorIsRefusedTheChangeOfAContact()
    {
        _factors.Remaining[_person.Account] = 10;

        var outcome = await ChangeAsync(P1, _bench.Send(P1), P2, _bench.Send(P2));

        Assert.IsType<ChangeContactOutcome.StrongerAuthenticationRequired>(outcome);
        Assert.False(Live(P1).Used);
        Assert.False(Live(P2).Used);
        Assert.DoesNotContain("update", _bench.Accounts.Calls);
        Assert.Empty(_notices.Recorded);
        Assert.Equal(0, _notices.Sends);
    }

    /// <summary>
    /// With a factor, a change to a contact the account already holds is refused 403 too, not answered 200 as it is:
    /// the factor's refusal comes before the change's own answers.
    /// </summary>
    [Fact]
    public async Task WithAFactorAChangeToAHeldContactIsRefusedBeforeItIsAnsweredUnchanged()
    {
        _factors.Remaining[_person.Account] = 10;

        var outcome = await ChangeAsync(P1, _bench.Send(P1), E1, _bench.Send(E1));

        Assert.IsType<ChangeContactOutcome.StrongerAuthenticationRequired>(outcome);
        Assert.False(Live(P1).Used);
        Assert.False(Live(E1).Used);
    }

    /// <summary>Without a factor, the same change goes through: P2 held, both codes used, the former contacts notified.</summary>
    [Fact]
    public async Task WithoutAFactorTheChangeGoesThrough()
    {
        var outcome = await ChangeAsync(P1, _bench.Send(P1), P2, _bench.Send(P2));

        Assert.IsType<ChangeContactOutcome.Changed>(outcome);
        Assert.True(Live(P1).Used);
        Assert.True(Live(P2).Used);
        Assert.Single(_notices.Recorded);
        Assert.Equal(1, _notices.Sends);
    }

    /// <summary>
    /// The new contact given to another account once the change looked it up (#482): under the locks it is another
    /// account's, though not the one locked, and the change is answered so, neither code used (INV-ACCESS-10).
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_ANewContactTakenBeforeTheLocksBelongsToAnother()
    {
        var (former, added) = (_bench.Send(P1), _bench.Send(P2));
        _bench.Accounts.HoldingForChange = () => _bench.Seed(P2);

        var outcome = await ChangeAsync(P1, former, P2, added);

        Assert.IsType<ChangeContactOutcome.BelongsToAnother>(outcome);
        Assert.False(Live(P1).Used);
        Assert.False(Live(P2).Used);
        Assert.DoesNotContain("update", _bench.Accounts.Calls);
        Assert.Empty(_notices.Recorded);
    }

    private Task<ChangeContactOutcome?> ChangeAsync(string former, string formerCode, string replacement, string replacementCode)
    {
        var fakes = new SignedInFakes(_person);
        var handler = new ChangeContactHandler(
            fakes, _bench.Accounts, fakes, new FakeRecoveries(), Reader(), _bench.Challenges, new CodeTries(_bench.Tries, FakeClientAddress.Peer, new VerifyCodeHandler(_bench.Clock, _bench.Hasher)),
            _factors, new FactorProofs(_factors, fakes, _bench.Clock), _notices, _bench.Clock, _bench.Logs.CreateLogger<ChangeContactHandler>());
        return handler.ChangeAsync(
            former, formerCode, replacement, replacementCode, TestContext.Current.CancellationToken, TestContext.Current.CancellationToken);
    }

    private Domain.Codes.LiveCode Live(string contact) => _bench.Challenges.Of(_bench.Read(contact)).Live!;

    private static ContactReader Reader() => new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());
}
