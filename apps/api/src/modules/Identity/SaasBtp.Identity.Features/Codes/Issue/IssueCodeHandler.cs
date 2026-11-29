using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Codes.Issue;

/// <summary>
/// Sends a new code to a contact (TSK-1; ADR-ARCH-046 decisions 1, 3 and 4; ADR-ARCH-047 decision 1),
/// or says when one may be asked again. It reads nothing of an account (BP002-R2): its only ports
/// are the clock and the hasher, and the caller gives it the contact's challenge, loaded and saved
/// in the caller's unit of work.
/// </summary>
internal sealed class IssueCodeHandler(TimeProvider clock, ICodeHasher hasher)
{
    /// <summary>Draws, hashes and records a new code for the challenge's contact, unless a limit refuses it.</summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <returns>The code to send, or the refusal with when to try again; a refusal hashes nothing and changes nothing.</returns>
    public IssueCodeOutcome Handle(CodeChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var now = clock.GetUtcNow();

        if (challenge.RefusalAt(now) is { } refusal)
        {
            return refusal.Reason switch
            {
                CodeRefusalReason.Locked => new IssueCodeOutcome.Locked(refusal.RetryAt),
                CodeRefusalReason.Interval => new IssueCodeOutcome.Interval(refusal.RetryAt),
                CodeRefusalReason.HourlyLimit => new IssueCodeOutcome.HourlyLimit(refusal.RetryAt),
                _ => throw new InvalidOperationException($"A code request came to a refusal the handler does not answer: {refusal.Reason}."),
            };
        }

        var code = SignInCode.Draw();
        challenge.Issue(hasher.Hash(code.Value), now);
        return new IssueCodeOutcome.Sent(code);
    }
}

/// <summary>What a code request comes to (contract.md §3.1: 202 or 429 with when to try again).</summary>
internal abstract record IssueCodeOutcome
{
    private IssueCodeOutcome()
    {
    }

    /// <summary>A new code is recorded, to be sent; it replaces the former one.</summary>
    /// <param name="Code">The code to deliver; it prints as a placeholder, never its digits.</param>
    internal sealed record Sent(SignInCode Code) : IssueCodeOutcome;

    /// <summary>Less than 60 seconds since the previous code.</summary>
    /// <param name="RetryAt">When a request is accepted.</param>
    internal sealed record Interval(DateTimeOffset RetryAt) : IssueCodeOutcome;

    /// <summary>5 codes already sent in the rolling hour.</summary>
    /// <param name="RetryAt">When a request is accepted.</param>
    internal sealed record HourlyLimit(DateTimeOffset RetryAt) : IssueCodeOutcome;

    /// <summary>The contact is locked.</summary>
    /// <param name="RetryAt">When a request is accepted.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : IssueCodeOutcome;
}
