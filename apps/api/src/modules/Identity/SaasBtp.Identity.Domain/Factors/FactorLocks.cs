namespace SaasBtp.Identity.Domain.Factors;

/// <summary>
/// The stronger factor's locks (ADR-ARCH-047 decision 3; BP002-R3; BP002-AC-21).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A session that has failed <see cref="SessionFailures"/> proofs can never try again: a new sign-in is
/// needed, answered 403 "Sign in again to use your backup codes." (ADR-ARCH-057 decision 6).</item>
/// <item>When the sessions signed in with one contact have failed <see cref="ContactFailures"/> proofs within
/// <see cref="ContactWindow"/>, no session signed in with that contact may try for
/// <see cref="ContactLockDuration"/>, from that failure. The account's other contacts are not affected.</item>
/// <item>Across the account, <see cref="AccountFailures"/> consecutive failures lock the factor for
/// <see cref="AccountLockDuration"/>: ASP.NET Core Identity's lockout, whose end the caller gives.</item>
/// </list>
/// A refused proof is not counted: during a lock nothing is verified.
/// </remarks>
public static class FactorLocks
{
    /// <summary>The failures that retire a session's attempts.</summary>
    public const int SessionFailures = 5;

    /// <summary>The failures within <see cref="ContactWindow"/> that lock a contact's sessions.</summary>
    public const int ContactFailures = 10;

    /// <summary>The account-wide consecutive failures of Identity's lockout.</summary>
    public const int AccountFailures = 100;

    /// <summary>The window in which a contact's failures are counted.</summary>
    public static readonly TimeSpan ContactWindow = TimeSpan.FromHours(24);

    /// <summary>How long a contact's sessions are refused.</summary>
    public static readonly TimeSpan ContactLockDuration = TimeSpan.FromHours(24);

    /// <summary>How long Identity's lockout lasts.</summary>
    public static readonly TimeSpan AccountLockDuration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Whether the factor may be used now by a session: retired first, since that never ends; otherwise the later
    /// end of a contact lock and the account lock still running; otherwise open.
    /// </summary>
    /// <param name="sessionFailures">The session's failed proofs, all time.</param>
    /// <param name="contactLockedUntil">The end of the latest lock of the session's contact, or null.</param>
    /// <param name="accountLockedUntil">The end of the account's lockout, on the same clock as <paramref name="now"/>, or null.</param>
    /// <param name="now">The instant, read once the account's row is held.</param>
    public static FactorLock Of(int sessionFailures, DateTimeOffset? contactLockedUntil, DateTimeOffset? accountLockedUntil, DateTimeOffset now)
    {
        if (sessionFailures >= SessionFailures)
            return new FactorLock.Retired();

        DateTimeOffset? until = null;
        foreach (var end in new[] { contactLockedUntil, accountLockedUntil })
        {
            if (end is { } running && now < running && (until is null || running > until))
                until = running;
        }

        return until is { } retryAt ? new FactorLock.Locked(retryAt) : new FactorLock.Open();
    }

    /// <summary>
    /// The end of the contact lock a failure at <paramref name="at"/> starts, or null: one when it is at least the
    /// <see cref="ContactFailures"/>th of the contact's sessions within <see cref="ContactWindow"/> up to it.
    /// </summary>
    /// <param name="failuresWithinTheWindow">The contact's failures within the window ending at <paramref name="at"/>, this one included.</param>
    /// <param name="at">The failure's instant.</param>
    public static DateTimeOffset? ContactLockAfter(int failuresWithinTheWindow, DateTimeOffset at) =>
        failuresWithinTheWindow >= ContactFailures ? at + ContactLockDuration : null;
}

/// <summary>Whether a session may use the factor now.</summary>
public abstract record FactorLock
{
    private FactorLock()
    {
    }

    /// <summary>No lock applies.</summary>
    public sealed record Open : FactorLock;

    /// <summary>The session's attempts are retired: a new sign-in is needed.</summary>
    public sealed record Retired : FactorLock;

    /// <summary>A contact or account lock runs until <paramref name="RetryAt"/>.</summary>
    /// <param name="RetryAt">When the person may try again.</param>
    public sealed record Locked(DateTimeOffset RetryAt) : FactorLock;
}

/// <summary>The form of a code of the stronger factor (ADR-ARCH-048 decision 1).</summary>
public static class FactorCode
{
    /// <summary>The digits of a code.</summary>
    public const int Digits = 12;

    /// <summary>Whether <paramref name="code"/> is <see cref="Digits"/> ASCII decimal digits, nothing else.</summary>
    public static bool IsWellFormed(string? code) =>
        code is { Length: Digits } && code.All(char.IsAsciiDigit);
}
