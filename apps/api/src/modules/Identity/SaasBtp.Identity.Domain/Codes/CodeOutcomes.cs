namespace SaasBtp.Identity.Domain.Codes;

/// <summary>Why a code is not sent now.</summary>
public enum CodeRefusalReason
{
    /// <summary>The contact is locked after 10 consecutive wrong codes (ADR-ARCH-047 decision 1).</summary>
    Locked,

    /// <summary>Less than 60 seconds since the previous code (ADR-ARCH-046 decision 4).</summary>
    Interval,

    /// <summary>5 codes already sent in the rolling hour (ADR-ARCH-046 decision 4).</summary>
    HourlyLimit,
}

/// <summary>A code request refused, and when a request would be accepted.</summary>
/// <param name="Reason">The limit that holds the latest.</param>
/// <param name="RetryAt">The first instant at which a request is accepted, every limit considered.</param>
public sealed record CodeRefusal(CodeRefusalReason Reason, DateTimeOffset RetryAt);

/// <summary>What an entered code comes to.</summary>
public enum CodeCheck
{
    /// <summary>The live code, unused and unexpired: the failure count returns to zero; the code is not used.</summary>
    Correct,

    /// <summary>Matching no code held: counted.</summary>
    Wrong,

    /// <summary>The live code once used or expired, or a code it replaced within the rolling hour: not counted.</summary>
    Expired,

    /// <summary>The contact is locked: not compared, not counted; or this wrong code locked it.</summary>
    Locked,
}

/// <summary>The answer to an entered code.</summary>
/// <param name="Check">What the code comes to.</param>
/// <param name="RetryAt">For <see cref="CodeCheck.Locked"/>, the lock's end; otherwise null.</param>
public sealed record CodeVerification(CodeCheck Check, DateTimeOffset? RetryAt = null);
