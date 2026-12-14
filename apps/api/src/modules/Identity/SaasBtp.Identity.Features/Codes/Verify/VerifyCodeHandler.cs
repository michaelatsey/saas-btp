using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Codes.Verify;

/// <summary>
/// Verifies a code entered for a contact (TSK-2; ADR-ARCH-046 decisions 2, 3 and 5; ADR-ARCH-047
/// decision 1). It reads nothing of an account (BP002-R2): its only ports are the clock and the
/// hasher, and the caller gives it the contact's challenge. A correct code is not used here: the
/// operation it performs uses it (contract.md §3.1, <see cref="CodeChallenge.Use"/>).
/// </summary>
/// <remarks>
/// An entry that is not 8 decimal digits (ADR-ARCH-046 decision 1) is answered wrong, as ADR-ARCH-057
/// decision 6 answers a malformed code, without reading or changing the challenge: it is not counted,
/// whatever the lock, as a signed-in operation checks its body before the codes (contract.md §3.2),
/// so that a malformed code reaches the challenge on no path.
/// </remarks>
internal sealed class VerifyCodeHandler(TimeProvider clock, ICodeHasher hasher)
{
    /// <summary>Verifies <paramref name="entered"/> against the challenge's codes.</summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <param name="entered">The code as entered.</param>
    /// <returns>What the entry comes to.</returns>
    public VerifyCodeOutcome Handle(CodeChallenge challenge, string? entered) =>
        Handle(challenge, entered, keepReplaced: false);

    /// <summary>
    /// Verifies <paramref name="entered"/> as <see cref="Handle(CodeChallenge, string?)"/> does, writing
    /// nothing but the failure count and the lock (<see cref="CodeChallenge.VerifyKeepingReplaced"/>): the
    /// addition of a contact verifies so (#276).
    /// </summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <param name="entered">The code as entered.</param>
    /// <returns>What the entry comes to.</returns>
    public VerifyCodeOutcome HandleKeepingReplaced(CodeChallenge challenge, string? entered) =>
        Handle(challenge, entered, keepReplaced: true);

    private VerifyCodeOutcome Handle(CodeChallenge challenge, string? entered, bool keepReplaced)
    {
        ArgumentNullException.ThrowIfNull(challenge);

        if (!SignInCode.TryParse(entered, out var code))
            return new VerifyCodeOutcome.Wrong();

        var now = clock.GetUtcNow();
        bool Matches(string hash) => hasher.Matches(hash, code.Value);
        var verification = keepReplaced ? challenge.VerifyKeepingReplaced(Matches, now) : challenge.Verify(Matches, now);
        return verification.Check switch
        {
            CodeCheck.Correct => new VerifyCodeOutcome.Correct(now),
            CodeCheck.Wrong => new VerifyCodeOutcome.Wrong(),
            CodeCheck.Expired => new VerifyCodeOutcome.Expired(),
            CodeCheck.Locked => new VerifyCodeOutcome.Locked(verification.RetryAt!.Value),
            _ => throw new InvalidOperationException($"A code came to a check the handler does not answer: {verification.Check}."),
        };
    }
}

/// <summary>What an entered code comes to (contract.md §3.1; ADR-ARCH-057 decision 6: 422, 410, 429).</summary>
internal abstract record VerifyCodeOutcome
{
    private VerifyCodeOutcome()
    {
    }

    /// <summary>The live code, unused and unexpired: the failure count is back to zero; the code is not used yet.</summary>
    /// <param name="VerifiedAt">
    /// The instant the code was verified at, which the operation it performs gives to
    /// <see cref="CodeChallenge.Use"/>, so that a code verified within its 10 minutes is used even when
    /// the operation ends after them.
    /// </param>
    internal sealed record Correct(DateTimeOffset VerifiedAt) : VerifyCodeOutcome;

    /// <summary>A wrong or malformed code (422).</summary>
    internal sealed record Wrong : VerifyCodeOutcome;

    /// <summary>An expired, used or replaced code (410); not counted.</summary>
    internal sealed record Expired : VerifyCodeOutcome;

    /// <summary>The contact is locked (429).</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : VerifyCodeOutcome;
}
