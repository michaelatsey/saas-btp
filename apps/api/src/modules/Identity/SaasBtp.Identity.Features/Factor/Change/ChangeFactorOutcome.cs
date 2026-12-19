namespace SaasBtp.Identity.Features.Factor.Change;

/// <summary>Which change of the stronger factor runs (contract.md §3.2, "Replace the factor", "Remove the factor"; #280).</summary>
internal enum FactorChange
{
    /// <summary><c>PUT /api/v1/me/factor</c>: a new set of ten codes, the former voided.</summary>
    Replace,

    /// <summary><c>DELETE /api/v1/me/factor</c>: the set voided.</summary>
    Remove,
}

/// <summary>What replacing or removing the stronger factor comes to (contract.md §3.2; ADR-ARCH-057 decision 6).</summary>
internal abstract record ChangeFactorOutcome
{
    private ChangeFactorOutcome()
    {
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); no code or proof verified or counted, nothing written.</summary>
    internal sealed record RecoveryPending : ChangeFactorOutcome;

    /// <summary>200: the factor is replaced; every contact of the account is notified.</summary>
    /// <param name="Codes">The ten new codes, to be answered once and never logged (contract.md §6).</param>
    internal sealed record Replaced(IReadOnlyList<string> Codes) : ChangeFactorOutcome
    {
        /// <summary>Names the outcome without its codes, should it ever be written anywhere.</summary>
        public override string ToString() => nameof(Replaced);
    }

    /// <summary>204: the factor is removed; every contact of the account is notified.</summary>
    internal sealed record Removed : ChangeFactorOutcome;

    /// <summary>422: the code of the pair at <paramref name="Index"/> in the body is wrong, or the pair is malformed.</summary>
    /// <param name="Index">The pair's position in the body, from 0.</param>
    internal sealed record Wrong(int Index) : ChangeFactorOutcome;

    /// <summary>422: the body has more than <see cref="EveryContactCodes.Maximum"/> pairs; none read, held or verified, nothing written.</summary>
    internal sealed record TooManyCodes : ChangeFactorOutcome;

    /// <summary>410: the first faulty pair's code is expired, used or replaced.</summary>
    internal sealed record Expired : ChangeFactorOutcome;

    /// <summary>429: the first faulty pair's contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : ChangeFactorOutcome;

    /// <summary>
    /// 409: the account has no stronger factor, though a correct code for every contact, or a proof that serves, was
    /// given (the maintainer's direction on #280); no code or proof used, nothing written.
    /// </summary>
    internal sealed record NoFactor : ChangeFactorOutcome;

    /// <summary>403: neither a proof that serves the change nor a code for every contact; no code used, nothing written.</summary>
    internal sealed record NotProved : ChangeFactorOutcome;

    /// <summary>400: the body cannot be read.</summary>
    /// <param name="Reason">The class of the reason, for the log.</param>
    internal sealed record Unreadable(string Reason) : ChangeFactorOutcome;
}
