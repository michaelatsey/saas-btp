using MicroKit.Domain.Aggregates;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>
/// The code challenge of one contact (contract.md §2, one per normalized contact; ADR-ARCH-042
/// decision 2): the code it may use, the codes that code replaced within the rolling hour, the
/// consecutive failure count and the lock. It holds hashes only, never a code (ADR-ARCH-046
/// decision 3), and nothing of an account: every answer is built without reading whether an account
/// holds the contact (BP002-R2).
/// </summary>
/// <remarks>
/// <para>
/// Sending (ADR-ARCH-046 decisions 3 to 5): a code is sent 60 seconds after the previous one at the
/// earliest, at most 5 in any rolling hour, and never during a lock. A new code becomes the live code
/// and the former one a replaced code. The failure count and the lock are left as they are.
/// </para>
/// <para>
/// Verifying, in this order: a lock answers first, nothing compared or counted; then the live code's
/// hash (correct when unused and unexpired, otherwise expired); then the hashes of the codes it
/// replaced within the rolling hour (expired); any other entry is wrong and counted, whatever the
/// state of the live code, so that whether it was used, which depends on whether an account holds the
/// contact, never shows in the answer to a wrong code (contract.md §4). A replaced code never makes a
/// code correct: one live code (decision 3).
/// </para>
/// <para>
/// The lock (ADR-ARCH-047 decision 1): each time the count reaches a multiple of 10, the contact is
/// locked for 15 minutes; only a correct code returns the count to zero; a new code and the end of a
/// lock leave it as it is.
/// </para>
/// <para>
/// The rolling hour is half-open: a code sent at <c>t</c> counts, and its hash is kept if replaced,
/// while <c>now - t</c> is under one hour. A code expires <see cref="Lifetime"/> after its sending:
/// it is valid while <c>now</c> is before <see cref="LiveCode.ExpiresAt"/>. Every operation first
/// drops the replaced codes that left the rolling hour, but <see cref="VerifyKeepingReplaced"/>, which
/// only ignores them, so that the addition of a contact's refusal writes nothing but the failure count
/// and the lock (#276); one left in the state is never counted or compared. The live hash is kept, whatever its age, until a new code
/// replaces it, or the provider definitely refuses it; then the code it replaced, if any, takes the
/// live slot again, used (<see cref="Withdraw"/>). The whole challenge is erased once it no longer serves,
/// at the earliest 24 hours after that code's sending (ADR-ARCH-079 decision 1).
/// </para>
/// </remarks>
public sealed class CodeChallenge : AggregateRoot<CodeChallengeId>
{
    /// <summary>How long a code is valid after its sending (ADR-ARCH-046 decision 2).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The shortest time between two codes (ADR-ARCH-046 decision 4).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>The window of the hourly limit (ADR-ARCH-046 decision 4).</summary>
    public static readonly TimeSpan RollingHour = TimeSpan.FromHours(1);

    /// <summary>How long a lock lasts (ADR-ARCH-047 decision 1).</summary>
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    /// <summary>The most codes sent in a rolling hour (ADR-ARCH-046 decision 4).</summary>
    public const int CodesPerHour = 5;

    /// <summary>The consecutive failures at each multiple of which the contact is locked (ADR-ARCH-047 decision 1).</summary>
    public const int FailuresPerLock = 10;

    private readonly List<ReplacedCode> _replaced = [];

    private CodeChallenge(CodeChallengeId id, Contact contact)
        : base(id)
    {
        Contact = contact;
    }

    /// <summary>The contact the codes are sent to.</summary>
    public Contact Contact { get; }

    /// <summary>The latest code sent, or null when none was.</summary>
    public LiveCode? Live { get; private set; }

    /// <summary>The codes the live code replaced, oldest first, as long as each is within the rolling hour.</summary>
    public IReadOnlyList<ReplacedCode> Replaced => _replaced.AsReadOnly();

    /// <summary>The consecutive wrong codes since the last correct one.</summary>
    public int ConsecutiveFailures { get; private set; }

    /// <summary>The end of the latest lock, or null when the contact was never locked.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>Opens the challenge of <paramref name="contact"/>, with no code sent.</summary>
    /// <param name="contact">The contact, read as ADR-ARCH-052 states.</param>
    /// <param name="at">The instant of the creation, read from the injected clock.</param>
    public static CodeChallenge Open(Contact contact, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return new CodeChallenge(CodeChallengeId.New(at), contact);
    }

    /// <summary>
    /// Rebuilds a stored challenge exactly as it was held: no rule runs and no hash is dropped, so a
    /// replaced code older than the rolling hour stays until the next operation drops it, as on the
    /// challenge it was taken from. The persistence adapter calls it (#394); it changes nothing else.
    /// </summary>
    /// <param name="id">The challenge's identifier.</param>
    /// <param name="contact">
    /// The contact the challenge is held for, read in the caller's unit of work: the row is found by its
    /// normalized value, which is what a challenge is unique on.
    /// </param>
    /// <param name="live">The live code, or null when none was sent.</param>
    /// <param name="replaced">The replaced codes as stored, oldest first.</param>
    /// <param name="consecutiveFailures">The consecutive wrong codes.</param>
    /// <param name="lockedUntil">The end of the latest lock, or null.</param>
    /// <returns>The challenge.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="contact"/> or <paramref name="replaced"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The state is not one a challenge holds: a negative failure count, replaced codes without a live
    /// code, or not oldest first. The message names no hash and no contact.
    /// </exception>
    public static CodeChallenge Restore(
        CodeChallengeId id,
        Contact contact,
        LiveCode? live,
        IEnumerable<ReplacedCode> replaced,
        int consecutiveFailures,
        DateTimeOffset? lockedUntil)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(replaced);
        var codes = replaced.ToList();

        if (consecutiveFailures < 0)
            throw new InvalidOperationException($"The stored code challenge {id.Value} has a negative failure count.");
        if (codes.Count > 0 && live is null)
            throw new InvalidOperationException($"The stored code challenge {id.Value} holds replaced codes without a live code.");
        for (var i = 1; i < codes.Count; i++)
        {
            if (codes[i].SentAt < codes[i - 1].SentAt)
                throw new InvalidOperationException($"The stored code challenge {id.Value} holds replaced codes not oldest first.");
        }

        var challenge = new CodeChallenge(id, contact)
        {
            Live = live,
            ConsecutiveFailures = consecutiveFailures,
            LockedUntil = lockedUntil,
        };
        challenge._replaced.AddRange(codes);
        return challenge;
    }

    /// <summary>Why no code may be sent at <paramref name="now"/>, or null when one may.</summary>
    /// <param name="now">The instant of the request.</param>
    /// <returns>
    /// The refusal whose time to try again is the latest of those that apply (a lock, then the hourly
    /// limit, then the interval on a tie), so that a request at that time is accepted; or null.
    /// </returns>
    public CodeRefusal? RefusalAt(DateTimeOffset now)
    {
        var sent = SentWithinTheHour(now);
        CodeRefusal? refusal = null;

        if (IsLockedAt(now))
            refusal = Later(refusal, new CodeRefusal(CodeRefusalReason.Locked, LockedUntil!.Value));

        if (sent.Count >= CodesPerHour)
            refusal = Later(refusal, new CodeRefusal(CodeRefusalReason.HourlyLimit, sent[^CodesPerHour] + RollingHour));

        if (sent.Count > 0 && now < sent[^1] + Interval)
            refusal = Later(refusal, new CodeRefusal(CodeRefusalReason.Interval, sent[^1] + Interval));

        return refusal;
    }

    /// <summary>Makes the code whose hash is <paramref name="codeHash"/> the live code, sent at <paramref name="now"/>.</summary>
    /// <param name="codeHash">The new code's hash, made by Identity's hasher.</param>
    /// <param name="now">The instant of the sending.</param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// A limit refuses a code at <paramref name="now"/>: <see cref="RefusalAt"/> is not null.
    /// </exception>
    public void Issue(string codeHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeHash);
        DropReplacedOutsideTheHour(now);
        CheckRule(new CodeMayBeSentRule(RefusalAt(now)));

        if (Live is { } former)
        {
            _replaced.Add(new ReplacedCode(former.Hash, former.SentAt));
            DropReplacedOutsideTheHour(now);
        }

        Live = new LiveCode(codeHash, now, Used: false);
    }

    /// <summary>
    /// Withdraws the code whose hash is <paramref name="codeHash"/>, which the provider definitely refused
    /// to send (#395, the maintainer's direction on #270): only that code is dropped, and the code it
    /// replaced stays voided (BP002-R1, ADR-ARCH-046 decision 3). The person asks again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When it is the live code, unused, the newest replaced code, if any, takes the live slot again,
    /// marked used: answered expired, never usable and counted by its sending time, as it was while
    /// replaced, so that the challenge never holds replaced codes without a live code (what
    /// <see cref="Restore"/> and the store refuse). With no replaced code, no live code remains. When a
    /// newer code has replaced it, it leaves the replaced codes and the newer code stays live.
    /// </para>
    /// <para>
    /// The withdrawn code counts for nothing afterwards, neither for the interval nor for the hourly
    /// limit. Nothing changes when the hash is not held or the live code was used; the failure count
    /// and the lock are left as they are. No replaced code is dropped first: a replaced code that left
    /// the rolling hour since and returns to the live slot was answered expired before and still is.
    /// </para>
    /// </remarks>
    /// <param name="codeHash">The stored hash of the refused code.</param>
    public void Withdraw(string codeHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeHash);

        if (Live is { Used: false } live && string.Equals(live.Hash, codeHash, StringComparison.Ordinal))
        {
            if (_replaced.Count == 0)
            {
                Live = null;
                return;
            }

            var previous = _replaced[^1];
            _replaced.RemoveAt(_replaced.Count - 1);
            Live = new LiveCode(previous.Hash, previous.SentAt, Used: true);
            return;
        }

        if (Live is not null)
            _replaced.RemoveAll(replaced => string.Equals(replaced.Hash, codeHash, StringComparison.Ordinal));
    }

    /// <summary>Verifies an entered code at <paramref name="now"/>, and counts it when it is wrong.</summary>
    /// <param name="matches">Whether the entered code is the one a given hash was made from.</param>
    /// <param name="now">The instant of the entry.</param>
    /// <returns>What the entry comes to; a correct code is not used by its verification.</returns>
    public CodeVerification Verify(Func<string, bool> matches, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(matches);
        DropReplacedOutsideTheHour(now);
        return Check(matches, now);
    }

    /// <summary>
    /// Verifies an entered code as <see cref="Verify"/> does, but writes nothing besides the failure count
    /// and the lock: the replaced codes that left the rolling hour are ignored, not dropped, and stay stored
    /// until the next <see cref="Issue"/> or <see cref="Use"/>. The addition of a contact verifies so, as a
    /// refusal of it writes nothing else (contract.md §3.2; #276).
    /// </summary>
    /// <param name="matches">Whether the entered code is the one a given hash was made from.</param>
    /// <param name="now">The instant of the entry.</param>
    /// <returns>What the entry comes to; a correct code is not used by its verification.</returns>
    public CodeVerification VerifyKeepingReplaced(Func<string, bool> matches, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return Check(matches, now);
    }

    private CodeVerification Check(Func<string, bool> matches, DateTimeOffset now)
    {
        if (IsLockedAt(now))
            return new CodeVerification(CodeCheck.Locked, LockedUntil);

        if (Live is { } live && matches(live.Hash))
        {
            if (live.Used || now >= live.ExpiresAt)
                return new CodeVerification(CodeCheck.Expired);

            ConsecutiveFailures = 0;
            return new CodeVerification(CodeCheck.Correct);
        }

        if (_replaced.Exists(replaced => IsWithinTheHour(replaced.SentAt, now) && matches(replaced.Hash)))
            return new CodeVerification(CodeCheck.Expired);

        ConsecutiveFailures++;
        if (ConsecutiveFailures % FailuresPerLock != 0)
            return new CodeVerification(CodeCheck.Wrong);

        LockedUntil = now + LockDuration;
        return new CodeVerification(CodeCheck.Locked, LockedUntil);
    }

    /// <summary>
    /// Uses the live code: the operation it performs (a sign-in, a creation, a stop) calls this after a
    /// correct verification, in the same unit of work (contract.md §3.1). A used code is answered as
    /// expired (contract.md §4).
    /// </summary>
    /// <param name="verifiedAt">
    /// The instant the code was verified at, not the instant the operation ends: a code verified
    /// within its 10 minutes is used even when the operation ends after them.
    /// </param>
    /// <exception cref="MicroKit.Domain.Exceptions.BusinessRuleViolationException">
    /// No live code, or at <paramref name="verifiedAt"/> it was used or expired, or the contact locked.
    /// </exception>
    public void Use(DateTimeOffset verifiedAt)
    {
        DropReplacedOutsideTheHour(verifiedAt);
        var live = Live;
        CheckRule(new LiveCodeMayBeUsedRule(
            live is not null && !live.Used && verifiedAt < live.ExpiresAt && !IsLockedAt(verifiedAt)));

        Live = live! with { Used = true };
    }

    private bool IsLockedAt(DateTimeOffset now) => LockedUntil is { } until && now < until;

    private static bool IsWithinTheHour(DateTimeOffset sentAt, DateTimeOffset now) => now - sentAt < RollingHour;

    private void DropReplacedOutsideTheHour(DateTimeOffset now) =>
        _replaced.RemoveAll(replaced => !IsWithinTheHour(replaced.SentAt, now));

    /// <summary>The sending instants of the codes within the rolling hour, oldest first.</summary>
    private List<DateTimeOffset> SentWithinTheHour(DateTimeOffset now)
    {
        var sent = _replaced.Select(replaced => replaced.SentAt).ToList();
        if (Live is { } live)
            sent.Add(live.SentAt);

        sent.RemoveAll(at => !IsWithinTheHour(at, now));
        sent.Sort();
        return sent;
    }

    private static CodeRefusal Later(CodeRefusal? current, CodeRefusal candidate) =>
        current is null || candidate.RetryAt > current.RetryAt ? candidate : current;
}
