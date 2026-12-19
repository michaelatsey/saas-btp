namespace SaasBtp.Identity.Features.SignIn.StopRecovery;

/// <summary>What a stop at sign-in comes to (contract.md §3.1, "The stop").</summary>
internal abstract record StopRecoveryOutcome
{
    private StopRecoveryOutcome()
    {
    }

    /// <summary>The recovery is stopped: the code is used, nobody is signed in.</summary>
    internal sealed record Stopped : StopRecoveryOutcome;

    /// <summary>The recovery that suspended the contact took effect first; the code is not used.</summary>
    internal sealed record AlreadyTookEffect : StopRecoveryOutcome;

    /// <summary>No pending recovery suspends the contact; the code is not used.</summary>
    internal sealed record NothingToStop : StopRecoveryOutcome;

    /// <summary>The body cannot be used; nothing is held or counted.</summary>
    /// <param name="Contact">Whether the contact cannot be read.</param>
    /// <param name="Code">Whether the code is not 8 digits.</param>
    internal sealed record Unusable(bool Contact, bool Code) : StopRecoveryOutcome;

    /// <summary>A wrong code.</summary>
    internal sealed record Wrong : StopRecoveryOutcome;

    /// <summary>An expired, used or replaced code.</summary>
    internal sealed record Expired : StopRecoveryOutcome;

    /// <summary>The contact is locked, or the client address is above its limit (ADR-ARCH-076).</summary>
    /// <param name="RetryAt">When to try again.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : StopRecoveryOutcome;
}
