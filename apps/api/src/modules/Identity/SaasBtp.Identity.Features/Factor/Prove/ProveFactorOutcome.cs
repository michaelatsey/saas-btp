namespace SaasBtp.Identity.Features.Factor.Prove;

/// <summary>What proving the factor comes to (contract.md §3.2, "Prove the factor"; ADR-ARCH-057 decision 6).</summary>
internal abstract record ProveFactorOutcome
{
    private ProveFactorOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : ProveFactorOutcome;

    /// <summary>204: the code is used and a proof granted to the session for the operation and its target.</summary>
    internal sealed record Proved : ProveFactorOutcome;

    /// <summary>409: the account has no stronger factor; nothing written.</summary>
    internal sealed record NoFactor : ProveFactorOutcome;

    /// <summary>422: fields of the body at fault, nothing read or written.</summary>
    /// <param name="Fields">The fields at fault: <c>operation</c>, <c>target</c>, <c>code</c>.</param>
    internal sealed record Unusable(IReadOnlyList<string> Fields) : ProveFactorOutcome;

    /// <summary>422: a wrong code, counted.</summary>
    internal sealed record Wrong : ProveFactorOutcome;

    /// <summary>403: the session's attempts are retired (ADR-ARCH-047 decision 3); it has no end.</summary>
    internal sealed record Retired : ProveFactorOutcome;

    /// <summary>429: the session's contact or the account is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : ProveFactorOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : ProveFactorOutcome;
}
