using MicroKit.Domain.ValueObjects;
using SaasBtp.Identity.Domain.Codes;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>
/// The tries of one notice of a pending recovery on the stop page (BP002-R11; ADR-ARCH-049 decisions 3 and 4): the
/// stop codes sent to its contact, the one that may be used, and the wrong factor codes. Nothing of it is shared with
/// another notice, with the contact's sign-in challenge or with the account's factor, so that nobody without the
/// notice can affect it (ADR-ARCH-056 decision 3, BP002-AC-51).
/// </summary>
/// <remarks>
/// <para>
/// A stop code is an ADR-ARCH-046 code: 8 digits, valid 10 minutes, one live code, and only its hash is held. The
/// first is sent at once; after the n-th, the next waits 60 seconds, doubling with each code, up to
/// <see cref="MaxInterval"/>. Sending one is never locked, and no count ends the codes.
/// </para>
/// <para>
/// The factor's path waits on its own: <see cref="FactorFailuresPerWait"/> wrong codes make it wait
/// <see cref="FactorWait"/>, and leave the stop codes as they are.
/// </para>
/// <para>Each operation returns the state it leaves; an entry that counts nothing returns this one.</para>
/// </remarks>
public sealed record NoticeStop : IValueObject
{
    /// <summary>The wrong codes that void the live code (ADR-ARCH-049 decision 3).</summary>
    public const int FailuresPerCode = 5;

    /// <summary>The wrong factor codes that make the factor's path wait (ADR-ARCH-049 decision 4).</summary>
    public const int FactorFailuresPerWait = 5;

    /// <summary>How long the factor's path waits (ADR-ARCH-049 decision 4).</summary>
    public static readonly TimeSpan FactorWait = TimeSpan.FromMinutes(15);

    /// <summary>The longest wait between two stop codes (ADR-ARCH-049 decision 3).</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromHours(1);

    /// <summary>A notice whose stop page nobody has used.</summary>
    public static readonly NoticeStop None = new(0, null, null, [], 0, null);

    private NoticeStop(
        int codesSent,
        DateTimeOffset? nextCodeAt,
        StopCode? live,
        IReadOnlyList<ReplacedCode> replaced,
        int factorFailures,
        DateTimeOffset? factorWaitsUntil)
    {
        CodesSent = codesSent;
        NextCodeAt = nextCodeAt;
        Live = live;
        Replaced = replaced;
        FactorFailures = factorFailures;
        FactorWaitsUntil = factorWaitsUntil;
    }

    /// <summary>The stop codes sent for the notice, those the provider definitely refused excluded.</summary>
    public int CodesSent { get; private init; }

    /// <summary>From when the next stop code may be sent, or null when one may at once.</summary>
    public DateTimeOffset? NextCodeAt { get; private init; }

    /// <summary>The latest stop code, or null when none was sent or the provider definitely refused it.</summary>
    public StopCode? Live { get; private init; }

    /// <summary>The codes later ones replaced, oldest first, kept while within the rolling hour at the latest sending.</summary>
    public IReadOnlyList<ReplacedCode> Replaced { get; private init; }

    /// <summary>The wrong factor codes since the last wait began.</summary>
    public int FactorFailures { get; private init; }

    /// <summary>The end of the latest wait of the factor's path, or null when it never waited.</summary>
    public DateTimeOffset? FactorWaitsUntil { get; private init; }

    /// <summary>Rebuilds a stored state, for the persistence adapter: no rule runs.</summary>
    /// <param name="codesSent">The stop codes sent.</param>
    /// <param name="nextCodeAt">From when the next may be sent, or null.</param>
    /// <param name="live">The latest code, or null.</param>
    /// <param name="replaced">The replaced codes, oldest first.</param>
    /// <param name="factorFailures">The wrong factor codes since the last wait began.</param>
    /// <param name="factorWaitsUntil">The end of the latest wait, or null.</param>
    public static NoticeStop Restore(
        int codesSent,
        DateTimeOffset? nextCodeAt,
        StopCode? live,
        IEnumerable<ReplacedCode> replaced,
        int factorFailures,
        DateTimeOffset? factorWaitsUntil)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        return new NoticeStop(codesSent, nextCodeAt, live, [.. replaced], factorFailures, factorWaitsUntil);
    }

    /// <summary>When a stop code may be asked again, or null when one may be sent at <paramref name="now"/>.</summary>
    /// <param name="now">The instant of the request.</param>
    public DateTimeOffset? CodeRefusedUntil(DateTimeOffset now) => NextCodeAt is { } next && now < next ? next : null;

    /// <summary>Makes the code whose hash is <paramref name="codeHash"/> the live code, sent at <paramref name="now"/>.</summary>
    /// <param name="codeHash">The new code's hash, made by Identity's hasher; never the code.</param>
    /// <param name="now">The instant of the sending.</param>
    /// <exception cref="InvalidOperationException">No code may be sent at <paramref name="now"/>.</exception>
    public NoticeStop Issue(string codeHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeHash);
        if (CodeRefusedUntil(now) is not null)
            throw new InvalidOperationException("A stop code is not sent before the notice's next one is allowed.");

        var sent = CodesSent + 1;
        return this with
        {
            CodesSent = sent,
            NextCodeAt = now + IntervalAfter(sent),
            Live = new StopCode(codeHash, now, 0),
            Replaced = Replacing(now),
        };
    }

    /// <summary>
    /// Withdraws the code whose hash is <paramref name="codeHash"/>, which the provider definitely refused to send: it
    /// counts for nothing and the next may be sent at once, while the codes it replaced stay void. Nothing changes when
    /// it is no longer the live code.
    /// </summary>
    /// <param name="codeHash">The stored hash of the refused code.</param>
    public NoticeStop Withdraw(string codeHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeHash);
        return Live is { } live && string.Equals(live.Hash, codeHash, StringComparison.Ordinal)
            ? this with { CodesSent = CodesSent - 1, NextCodeAt = null, Live = null }
            : this;
    }

    /// <summary>
    /// Verifies an entered stop code, in this order: without a live code, or once it is void, expired, nothing
    /// compared; the live code, correct under <see cref="CodeChallenge.Lifetime"/> after its sending, then expired; a
    /// code it replaced within the rolling hour, expired (ADR-ARCH-057 decision 6); any other, wrong and counted, the
    /// <see cref="FailuresPerCode"/>th voiding the live code, which is answered expired: another is to be asked.
    /// </summary>
    /// <param name="matches">Whether the entered code is the one a given hash was made from.</param>
    /// <param name="now">The instant of the entry.</param>
    /// <returns>The state left and what the entry comes to.</returns>
    public (NoticeStop State, StopCodeCheck Check) Verify(Func<string, bool> matches, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(matches);

        if (Live is not { Failures: < FailuresPerCode } live)
            return (this, StopCodeCheck.Expired);
        if (matches(live.Hash))
            return (this, now < live.SentAt + CodeChallenge.Lifetime ? StopCodeCheck.Correct : StopCodeCheck.Expired);
        if (Replaced.Any(replaced => IsWithinTheHour(replaced, now) && matches(replaced.Hash)))
            return (this, StopCodeCheck.Expired);

        var failed = live with { Failures = live.Failures + 1 };
        return (this with { Live = failed }, failed.Failures < FailuresPerCode ? StopCodeCheck.Wrong : StopCodeCheck.Expired);
    }

    /// <summary>When a factor code may be tried again, or null when one may at <paramref name="now"/>; none is verified before it.</summary>
    /// <param name="now">The instant of the try.</param>
    public DateTimeOffset? FactorRefusedUntil(DateTimeOffset now) =>
        FactorWaitsUntil is { } until && now < until ? until : null;

    /// <summary>Counts a wrong factor code at <paramref name="now"/>; the <see cref="FactorFailuresPerWait"/>th begins a wait.</summary>
    /// <param name="now">The instant of the failure.</param>
    public NoticeStop FactorFailed(DateTimeOffset now) =>
        FactorFailures + 1 < FactorFailuresPerWait
            ? this with { FactorFailures = FactorFailures + 1 }
            : this with { FactorFailures = 0, FactorWaitsUntil = now + FactorWait };

    /// <summary>60 seconds after the first code, doubling; the hour is reached at the 7th, and nothing is shifted past it.</summary>
    private static TimeSpan IntervalAfter(int sent)
    {
        const int Capped = 7;
        return sent >= Capped ? MaxInterval : CodeChallenge.Interval * (1 << (sent - 1));
    }

    private IReadOnlyList<ReplacedCode> Replacing(DateTimeOffset now)
    {
        var replaced = Live is { } former ? Replaced.Append(new ReplacedCode(former.Hash, former.SentAt)) : Replaced;
        return [.. replaced.Where(code => IsWithinTheHour(code, now))];
    }

    private static bool IsWithinTheHour(ReplacedCode code, DateTimeOffset now) => now - code.SentAt < CodeChallenge.RollingHour;
}

/// <summary>The latest stop code of a notice.</summary>
/// <param name="Hash">The code's hash, made by Identity's hasher; never the code.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="Failures">The wrong codes entered since.</param>
public sealed record StopCode(string Hash, DateTimeOffset SentAt, int Failures);

/// <summary>What an entered stop code comes to.</summary>
public enum StopCodeCheck
{
    /// <summary>The live code, within its 10 minutes.</summary>
    Correct,

    /// <summary>No code held: counted.</summary>
    Wrong,

    /// <summary>No code, or one that is void, expired or replaced: another is to be asked.</summary>
    Expired,
}
