using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static SaasBtp.Identity.Features.Tests.SignInWithCodeBench;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The sign-in with a code (TSK-2; contract.md §3.1's table of answers):
/// the code checked first, the account read only after a correct one, a creation only on the person's
/// confirmation, and the code used once by the sign-in it performs.
/// </summary>
public sealed class SignInWithCodeHandlerTests
{
    private static readonly string[] SignedInCalls = ["find", "hold", "find"];

    [Theory]
    [InlineData(P1)]
    [InlineData(E1)]
    public async Task BP002_AC_01_BP002_AC_02_AConfirmedCreationSignsInToANewAccountHoldingOnlyThatContact(string contact)
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(contact);
        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(contact, code));

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(contact, code, CreationAnswer.Confirm));

        var account = Assert.Single(bench.Accounts.Added);
        Assert.True(signedIn.Created);
        Assert.Equal(account.Id, signedIn.Account);
        Assert.Equal(bench.Read(contact), signedIn.Contact);
        var held = Assert.Single(account.Contacts);
        Assert.Equal(bench.Read(contact), held.Contact);
        Assert.Equal(bench.Clock.GetUtcNow(), held.ConfirmedAt);
        Assert.Equal(Actor.Anonymous, account.CreatedBy);
        Assert.True(bench.Challenges.Of(bench.Read(contact)).Live!.Used);
    }

    [Fact]
    public async Task BP002_AC_04_EitherContactSignsInToTheSameAccount()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);

        foreach (var contact in new[] { P1, E1 })
        {
            var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(contact, bench.Send(contact)));

            Assert.Equal(account.Id, signedIn.Account);
            Assert.Equal(bench.Read(contact), signedIn.Contact);
            Assert.False(signedIn.Created);
        }

        Assert.Empty(bench.Accounts.Added);
    }

    /// <summary>
    /// BP002-R10: a correct code of a contact a pending recovery removes signs nobody in and is not used, read again as
    /// often as it is entered; the recovery is read once the account's row is held. A contact it keeps signs in.
    /// </summary>
    [Fact]
    public async Task BP002_R10_BP002_AC_37_ASuspendedContactsCodeSignsNobodyInAndIsNotUsed()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);
        bench.Recoveries.Removed = [bench.Read(P1)];
        bench.Accounts.Holding = () => bench.Recoveries.PendingFrom = 1;
        var code = bench.Send(P1);

        Assert.IsType<SignInWithCodeOutcome.Suspended>(await bench.EnterAsync(P1, code));
        Assert.IsType<SignInWithCodeOutcome.Suspended>(await bench.EnterAsync(P1, code));

        Assert.False(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
        Assert.Equal(account.Id, Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(E1, bench.Send(E1))).Account);
    }

    /// <summary>contract.md §4: before a correct code, the recovery is not read, so nothing differs for a suspended contact.</summary>
    [Fact]
    public async Task BP002_R10_TheSuspensionIsReadOnlyAfterACorrectCode()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1, E1);
        (bench.Recoveries.Removed, bench.Recoveries.PendingFrom) = ([bench.Read(P1)], 1);
        var (suspended, free) = (bench.Send(P1), bench.Send(P2));

        Assert.Equal(await bench.EnterAsync(P2, Bench.Other(free)), await bench.EnterAsync(P1, Bench.Other(suspended)));
        bench.Clock.Advance(CodeChallenge.Lifetime);
        Assert.Equal(await bench.EnterAsync(P2, free), await bench.EnterAsync(P1, suspended));

        Assert.Equal(0, bench.Recoveries.Reads);
    }

    /// <summary>A creation confirmed for a contact an account took meanwhile, and lost again to a recovery, creates nothing.</summary>
    [Fact]
    public async Task BP002_R10_AConfirmedCreationDoesNotPassTheSuspension()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(P1);
        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(P1, code));
        bench.Seed(P1, E1);
        (bench.Recoveries.Removed, bench.Recoveries.PendingFrom) = ([bench.Read(P1)], 1);

        Assert.IsType<SignInWithCodeOutcome.Suspended>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Empty(bench.Accounts.Added);
        Assert.False(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    [Fact]
    public async Task BP002_AC_05_AContactNoAccountHoldsAsksForAConfirmationAndADeclineCreatesNothing()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var code = bench.Send(P2);
        var challenge = bench.Challenges.Of(bench.Read(P2));

        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(P2, code));
        Assert.False(challenge.Live!.Used);

        bench.Accounts.Calls.Clear();
        Assert.IsType<SignInWithCodeOutcome.Declined>(await bench.EnterAsync(P2, code, CreationAnswer.Decline));
        Assert.False(challenge.Live!.Used);
        Assert.Empty(bench.Accounts.Calls);
        Assert.Empty(bench.Accounts.Added);

        // The code the decline left unused still answers.
        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(P2, code));
    }

    [Fact]
    public async Task BP002_AC_06_BP002_AC_12_AWrongCodeIsAnsweredTheSameWithAndWithoutAnAccountThenTheRightOneSignsIn()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var (held, free) = (bench.Send(P1), bench.Send(P2));

        Assert.Equal(await bench.EnterAsync(P1, Bench.Other(held)), await bench.EnterAsync(P2, Bench.Other(free)));
        Assert.IsType<SignInWithCodeOutcome.Wrong>(await bench.EnterAsync(P1, Bench.Other(held)));
        Assert.Empty(bench.Accounts.Calls);

        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, held));
    }

    [Fact]
    public async Task BP002_AC_06_BP002_AC_13_AnExpiredCodeIsAnsweredTheSameWithAndWithoutAnAccountThenANewOneSignsIn()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var (held, free) = (bench.Send(P1), bench.Send(P2));
        bench.Clock.Advance(CodeChallenge.Lifetime);

        Assert.Equal(await bench.EnterAsync(P1, held), await bench.EnterAsync(P2, free));
        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterAsync(P1, held));
        Assert.Empty(bench.Accounts.Calls);

        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, bench.Send(P1)));
    }

    /// <summary>A replaced code is answered as an expired one, with and without an account.</summary>
    [Fact]
    public async Task BP002_AC_13_AReplacedCodeIsAnsweredExpired()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var (held, free) = (bench.Send(P1), bench.Send(P2));
        bench.Clock.Advance(CodeChallenge.Interval);
        bench.Send(P1);
        bench.Send(P2);

        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterAsync(P1, held));
        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterAsync(P2, free));
        Assert.Empty(bench.Accounts.Calls);
    }

    /// <summary>An account that holds one contact only is signed in, nothing asked of a second (BP002-R5).</summary>
    [Fact]
    public async Task BP002_AC_08_AnAccountHoldingOneContactSignsIn()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, bench.Send(P1)));

        Assert.Equal(account.Id, signedIn.Account);
        Assert.Equal(SignedInCalls, bench.Accounts.Calls);
    }

    [Theory]
    [InlineData(P1, "07 47 31 84 32")]
    [InlineData(P1, "+225 07-47-31-84-32")]
    [InlineData(P1, "00225 0747318432")]
    [InlineData(E1, "AWA@Example.CI")]
    public async Task BP002_AC_10_BP002_AC_11_AContactHoweverWrittenSignsInToTheSameAccount(string contact, string written)
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(contact);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(written, bench.Send(contact)));

        Assert.Equal(account.Id, signedIn.Account);
        Assert.Empty(bench.Accounts.Added);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BP002_AC_14_TheSameCodeAgainIsRefused(bool holds)
    {
        var bench = new SignInWithCodeBench();
        if (holds)
            bench.Seed(P1);
        var code = bench.Send(P1);
        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));
        bench.Accounts.Calls.Clear();

        foreach (var answer in Enum.GetValues<CreationAnswer>())
            Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterAsync(P1, code, answer));

        Assert.Empty(bench.Accounts.Calls);
        Assert.Single(bench.Accounts.Held);
    }

    [Fact]
    public async Task BP002_AC_16_BP002_AC_18_ALockRefusesTheRightCodeAndLeavesTheOtherContactUsable()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);
        var code = bench.Send(P1);
        await bench.LockAsync(P1, code);

        var locked = Assert.IsType<SignInWithCodeOutcome.Locked>(await bench.EnterAsync(P1, code));
        Assert.Equal(Start + CodeChallenge.LockDuration, locked.RetryAt);
        Assert.Empty(bench.Accounts.Calls);

        var other = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(E1, bench.Send(E1)));
        Assert.Equal(account.Id, other.Account);

        bench.Clock.Advance(CodeChallenge.LockDuration);
        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, bench.Send(P1)));
    }

    [Fact]
    public async Task BP002_AC_19_ALockAnswersTheSameWithAndWithoutAnAccount()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var (held, free) = (bench.Send(P1), bench.Send(P2));

        var answers = await bench.LockAsync(P1, held);

        Assert.Equal(answers, await bench.LockAsync(P2, free));
        Assert.IsType<SignInWithCodeOutcome.Locked>(answers[^1]);
        Assert.Equal(await bench.EnterAsync(P1, held), await bench.EnterAsync(P2, free));
        Assert.Empty(bench.Accounts.Calls);
    }

    [Fact]
    public async Task BP002_AC_20_OnceTheLockIsOverANewCodeSignsInAndNothingElseChanged()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1);
        await bench.LockAsync(P1, bench.Send(P1));
        bench.Clock.Advance(CodeChallenge.LockDuration);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, bench.Send(P1)));

        Assert.Equal(account.Id, signedIn.Account);
        Assert.Same(account, Assert.Single(bench.Accounts.Held));
        Assert.Equal(bench.Read(P1), Assert.Single(account.Contacts).Contact);
        Assert.Null(account.UpdatedAt);
    }

    /// <summary>"Created meanwhile by another" (contract.md §3.1): the confirmation signs in, creating nothing.</summary>
    [Fact]
    public async Task INV_ACCESS_10_AConfirmationForAContactAnAccountNowHoldsSignsInToIt()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(P1);
        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(P1, code));
        var account = bench.Seed(P1);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Equal(account.Id, signedIn.Account);
        Assert.False(signedIn.Created);
        Assert.Empty(bench.Accounts.Added);
    }

    /// <summary>
    /// The contact left the account between the lookup and the lock: the second reading decides, so the
    /// contact is one no account holds.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAccountIsDecidedOnOnlyUnderItsLock(bool accountRemains)
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);
        var code = bench.Send(P1);
        bench.Accounts.Holding = () =>
        {
            bench.Accounts.Held.Clear();
            if (accountRemains)
                bench.Accounts.Held.Add(Stored(account.Id, bench.Read(E1)));
        };

        Assert.IsType<SignInWithCodeOutcome.CreationRequired>(await bench.EnterAsync(P1, code));

        Assert.False(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    /// <summary>
    /// With the row of the account found held and the contact free, a confirmed creation goes through. Another account
    /// takes the contact before it is written (#482): that row is let go before the other account's is taken, and the
    /// person is signed in to it (contract.md §3.1).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task INV_ACCESS_10_ACreationUnderTheRowOfAnAccountThatLostTheContactGoesThroughUnlessItIsTaken(bool taken)
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);
        var code = bench.Send(P1);
        Account? holder = null;
        bench.Accounts.Holding = () =>
        {
            bench.Accounts.Holding = null;
            bench.Accounts.Held[0] = Stored(account.Id, bench.Read(E1));
        };
        if (taken)
            bench.Accounts.Creating = () => holder = Pass(bench, P1);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        string[] calls = taken ? ["find", "hold", "find", "refused", "let go", "find", "hold", "find"] : ["find", "hold", "find", "add"];
        Assert.Equal(calls, bench.Accounts.Calls);
        Assert.Equal((taken ? holder!.Id : Assert.Single(bench.Accounts.Added).Id, !taken), (signedIn.Account, signedIn.Created));
        Assert.True(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    /// <summary>
    /// The account found ended before its row was held, a recovery's effect having passed the contact on (#482): the
    /// person is signed in to the account that now holds it, under its row, whatever they answered (contract.md §3.1).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task INV_ACCESS_10_AContactPassedOnAsItsAccountEndedSignsInToItsNewAccount(bool confirmed)
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var code = bench.Send(P1);
        Account? holder = null;
        bench.Accounts.Holding = () =>
        {
            bench.Accounts.Holding = null;
            bench.Accounts.Held.Clear();
            holder = Pass(bench, P1);
        };

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, confirmed ? CreationAnswer.Confirm : CreationAnswer.None));

        Assert.Equal((holder!.Id, false), (signedIn.Account, signedIn.Created));
        Assert.Equal(["find", "hold", "find", "hold", "find"], bench.Accounts.Calls);
        Assert.Empty(bench.Accounts.Added);
        Assert.True(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    /// <summary>
    /// The contact given to another account before the one created was written (#482): the person is signed in to that
    /// account, nothing created, the code tried once, used, and one outcome logged (contract.md §3.1).
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_AContactTakenBeforeTheCreationIsWrittenSignsInToItsAccount()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(P1);
        Account? holder = null;
        bench.Accounts.Creating = () => holder = Pass(bench, P1);

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Equal((holder!.Id, false), (signedIn.Account, signedIn.Created));
        Assert.Equal(["find", "refused", "find", "hold", "find"], bench.Accounts.Calls);
        Assert.Empty(bench.Accounts.Added);
        Assert.True(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
        Assert.Equal(LogLevel.Information, Assert.Single(bench.Logs.Lines).Level);
    }

    /// <summary>The account that took the contact meanwhile suspends it (BP002-R10): nobody is signed in, the code unused.</summary>
    [Fact]
    public async Task BP002_R10_AContactTakenBeforeTheCreationIsWrittenIsStillSuspended()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(P1);
        bench.Accounts.Creating = () => Pass(bench, P1);
        (bench.Recoveries.Removed, bench.Recoveries.PendingFrom) = ([bench.Read(P1)], 1);

        Assert.IsType<SignInWithCodeOutcome.Suspended>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Empty(bench.Accounts.Added);
        Assert.False(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    /// <summary>
    /// The contact is another account's once the row of the one found, which still exists, is held (#482): that row is let
    /// go before the other account's is taken (ADR-ARCH-057 decision 5 (e)), and the person is signed in to it.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_AContactPassedOnByAnAccountThatRemainsSignsInToItsNewAccount()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(P1, E1);
        var code = bench.Send(P1);
        Account? holder = null;
        bench.Accounts.Holding = () =>
        {
            bench.Accounts.Holding = null;
            bench.Accounts.Held[0] = Stored(account.Id, bench.Read(E1));
            holder = Pass(bench, P1);
        };

        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code));

        Assert.Equal((holder!.Id, false), (signedIn.Account, signedIn.Created));
        Assert.Equal(["find", "hold", "find", "let go", "find", "hold", "find"], bench.Accounts.Calls);
        Assert.True(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
    }

    /// <summary>A contact that changes hands at every lookup ends the sign-in at the third, the code unused.</summary>
    [Fact]
    public async Task AContactThatChangesHandsAtEveryLookupFailsWithTheCodeUnused()
    {
        var bench = new SignInWithCodeBench();
        bench.Seed(P1);
        var code = bench.Send(P1);
        bench.Accounts.Holding = () =>
        {
            bench.Accounts.Held.Clear();
            Pass(bench, P1);
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => bench.EnterAsync(P1, code));

        Assert.Equal(["find", "hold", "find", "hold", "find", "hold"], bench.Accounts.Calls);
        Assert.False(bench.Challenges.Of(bench.Read(P1)).Live!.Used);
        Assert.Equal(LogLevel.Warning, Assert.Single(bench.Logs.Lines).Level);
    }

    /// <summary>Gives <paramref name="contact"/> to an account of its own, as a recovery's effect passes it.</summary>
    private static Account Pass(SignInWithCodeBench bench, string contact)
    {
        var account = Stored(AccountId.New(Start.AddSeconds(1)), bench.Read(contact));
        bench.Accounts.Held.Add(account);
        return account;
    }

    /// <summary>
    /// A code verified 9 min 59 s after its sending is used at that instant, not at the one the lookup or
    /// the account's lock ends at, 10 min 1 s after it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACodeVerifiedBeforeItsExpirySignsInWhenTheAccountIsReadAfterIt(bool holds)
    {
        var bench = new SignInWithCodeBench();
        if (holds)
            bench.Seed(P1);
        var code = bench.Send(P1);
        bench.Clock.Advance(CodeChallenge.Lifetime - TimeSpan.FromSeconds(1));
        bench.Accounts.Finding = () =>
        {
            bench.Clock.Advance(TimeSpan.FromSeconds(2));
            bench.Accounts.Finding = null;
        };

        Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Equal(Start + CodeChallenge.Lifetime + TimeSpan.FromSeconds(1), bench.Clock.GetUtcNow());
        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterAsync(P1, code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a contact")]
    [InlineData("+33612345678")]
    public async Task AnUnreadableContactIsAnsweredWrongAndHoldsNothing(string? contact)
    {
        var bench = new SignInWithCodeBench();

        Assert.IsType<SignInWithCodeOutcome.Wrong>(await bench.EnterAsync(contact, "12345678", CreationAnswer.Confirm));

        Assert.Equal(0, bench.Challenges.Holds);
        Assert.Empty(bench.Accounts.Calls);
    }

    /// <summary>
    /// A code that is not 8 digits is answered without the contact's challenge, which holding would create:
    /// an entry must not store a contact that never asked for a code, nor wait for one that did.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("1234567x")]
    public async Task AMalformedCodeIsAnsweredWrongAndHoldsNothing(string? code)
    {
        var bench = new SignInWithCodeBench();

        Assert.IsType<SignInWithCodeOutcome.Wrong>(await bench.EnterAsync(P1, code, CreationAnswer.Confirm));

        Assert.Equal(0, bench.Challenges.Holds);
        Assert.Empty(bench.Accounts.Calls);
    }

    /// <summary>contract.md §6: one line an outcome, naming its class, without the contact or the code.</summary>
    [Fact]
    public async Task EachOutcomeIsLoggedOnceByItsClass()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(P1);

        await bench.EnterAsync(P1, Bench.Other(code));
        await bench.EnterAsync(P1, code);
        await bench.EnterAsync(P1, code, CreationAnswer.Decline);
        await bench.EnterAsync(P1, code, CreationAnswer.Confirm);
        await bench.EnterAsync(P1, code);

        string[] classes = ["Wrong", "CreationRequired", "Declined", "SignedIn", "Expired"];
        Assert.Equal(classes, bench.Logs.Lines.Select(line => line.Message.Split(' ')[^1]));
        foreach (var value in new[] { code, Bench.Other(code), P1, bench.Accounts.Added[0].Id.Value.ToString() })
            Assert.DoesNotContain(bench.Logs.Lines, line => line.Message.Contains(value, StringComparison.Ordinal));
    }

    /// <summary>
    /// #318: under a flow issued for one code, a later code for the same contact is answered as replaced,
    /// neither verified nor counted, and the code of that issuance still signs in.
    /// </summary>
    [Fact]
    public async Task ALaterCodeUnderAnEarlierIssuanceIsAnsweredExpiredWithoutBeingVerifiedOrCounted()
    {
        var bench = new SignInWithCodeBench();
        var account = bench.Seed(E1);
        var first = bench.Send(E1);
        var firstIssuance = bench.Challenges.Of(bench.Read(E1)).Live!.SentAt;
        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        var later = bench.Send(E1);
        var laterIssuance = bench.Challenges.Of(bench.Read(E1)).Live!.SentAt;

        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterIssuedAsync(E1, later, firstIssuance));
        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterIssuedAsync(E1, "12345678", firstIssuance));

        var challenge = bench.Challenges.Of(bench.Read(E1));
        Assert.Equal(0, challenge.ConsecutiveFailures);
        Assert.False(challenge.Live!.Used);
        Assert.Empty(bench.Accounts.Calls);
        Assert.IsType<SignInWithCodeOutcome.Expired>(await bench.EnterIssuedAsync(E1, first, laterIssuance));
        var signedIn = Assert.IsType<SignInWithCodeOutcome.SignedIn>(await bench.EnterIssuedAsync(E1, later, laterIssuance));
        Assert.Equal(account.Id, signedIn.Account);
    }

    /// <summary>#318: under an earlier issuance, a locked contact is answered with its lock, nothing verified.</summary>
    [Fact]
    public async Task ALockedContactUnderAnEarlierIssuanceIsAnsweredWithTheLock()
    {
        var bench = new SignInWithCodeBench();
        var code = bench.Send(E1);
        var issuance = bench.Challenges.Of(bench.Read(E1)).Live!.SentAt;
        var locked = Assert.IsType<SignInWithCodeOutcome.Locked>((await bench.LockAsync(E1, code))[^1]);

        var answer = await bench.EnterIssuedAsync(E1, code, issuance - TimeSpan.FromMinutes(1));

        Assert.Equal(locked, answer);
    }
}
