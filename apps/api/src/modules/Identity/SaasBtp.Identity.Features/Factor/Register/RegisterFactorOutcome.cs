namespace SaasBtp.Identity.Features.Factor.Register;

/// <summary>What registering the stronger factor comes to (contract.md §3.2, "Register the factor"; ADR-ARCH-057 decision 6).</summary>
internal abstract record RegisterFactorOutcome
{
    private RegisterFactorOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : RegisterFactorOutcome;

    /// <summary>201: the factor is registered; every contact of the account is notified.</summary>
    /// <param name="Codes">The ten codes, to be answered once and never logged (contract.md §6).</param>
    internal sealed record Registered(IReadOnlyList<string> Codes) : RegisterFactorOutcome
    {
        /// <summary>Names the outcome without its codes, should it ever be written anywhere.</summary>
        public override string ToString() => nameof(Registered);
    }

    /// <summary>422: the code of the pair at <paramref name="Index"/> in the body is wrong, or the pair is malformed.</summary>
    /// <param name="Index">The pair's position in the body, from 0.</param>
    internal sealed record Wrong(int Index) : RegisterFactorOutcome;

    /// <summary>422: the body has more than <see cref="EveryContactCodes.Maximum"/> pairs; none read, held or verified, nothing written.</summary>
    internal sealed record TooManyCodes : RegisterFactorOutcome;

    /// <summary>410: the first faulty pair's code is expired, used or replaced.</summary>
    internal sealed record Expired : RegisterFactorOutcome;

    /// <summary>429: the first faulty pair's contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : RegisterFactorOutcome;

    /// <summary>409: the account already has a stronger factor; no code used, nothing written.</summary>
    internal sealed record AlreadyRegistered : RegisterFactorOutcome;

    /// <summary>403: a contact of the account has no correct pair; no code used, nothing written.</summary>
    internal sealed record NotEveryContact : RegisterFactorOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : RegisterFactorOutcome;
}
