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
    /// <summary>How many codes a request draws at most: one, and one more when it repeats a held code.</summary>
    private const int Draws = 2;

    /// <summary>
    /// Draws a code; <see cref="SignInCode.Draw"/> unless a test sets it. The constructor stays the clock
    /// and the hasher (BP002-R2).
    /// </summary>
    internal Func<SignInCode> Draw { get; init; } = SignInCode.Draw;

    /// <summary>Draws, hashes and records a new code for the challenge's contact, unless a limit refuses it.</summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <returns>The code to send, or the refusal with when to try again; a refusal hashes nothing and changes nothing.</returns>
    /// <exception cref="InvalidOperationException">Two drawn codes in a row repeated a code the challenge holds.</exception>
    public IssueCodeOutcome Handle(CodeChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var now = clock.GetUtcNow();

        return Prepare(challenge, now) switch
        {
            CodePreparation.Refused refused => refused.Outcome,
            CodePreparation.Prepared prepared => Record(challenge, prepared, now, now),
            _ => throw new InvalidOperationException("A code request came to a preparation the handler does not answer."),
        };
    }

    /// <summary>
    /// Decides at <paramref name="at"/> whether a code may be sent and, when it may, draws it and hashes it,
    /// changing nothing of the challenge (#395): the caller records it later, at an instant not earlier than
    /// <paramref name="at"/>, with <see cref="Record"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A drawn code that repeats a code the challenge holds is drawn again, once: the live code's hash,
    /// whatever its age, since a verification compares it first, and the hashes of the replaced codes sent
    /// within the rolling hour at <paramref name="at"/>, which are those a verification may still answer.
    /// Otherwise an older message would verify as the new code, and would not be voided (BP002-AC-15).
    /// </para>
    /// <para>
    /// Its cost: a draw is reached only when fewer than <see cref="CodeChallenge.CodesPerHour"/> codes were
    /// sent within the hour, so at most 4 hashes are compared, the live one among them, or the live one
    /// alone when it left the hour; a request costs at most 5 hasher operations, or 9 with the redraw.
    /// </para>
    /// </remarks>
    /// <param name="challenge">The contact's challenge, held by the caller's unit of work.</param>
    /// <param name="at">The instant of the decision, read from the clock by the caller.</param>
    /// <returns>The refusal with when to try again, or the code and its hash.</returns>
    /// <exception cref="InvalidOperationException">
    /// The second drawn code also repeated a held code: nothing was changed, and the caller's unit of
    /// work rolls back.
    /// </exception>
    public CodePreparation Prepare(CodeChallenge challenge, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(challenge);

        if (challenge.RefusalAt(at) is { } refusal)
        {
            return new CodePreparation.Refused(refusal.Reason switch
            {
                CodeRefusalReason.Locked => new IssueCodeOutcome.Locked(refusal.RetryAt),
                CodeRefusalReason.Interval => new IssueCodeOutcome.Interval(refusal.RetryAt),
                CodeRefusalReason.HourlyLimit => new IssueCodeOutcome.HourlyLimit(refusal.RetryAt),
                _ => throw new InvalidOperationException($"A code request came to a refusal the handler does not answer: {refusal.Reason}."),
            });
        }

        var held = HeldHashes(challenge, at);
        for (var draw = 1; draw <= Draws; draw++)
        {
            var code = Draw();
            if (!held.Exists(hash => hasher.Matches(hash, code.Value)))
                return new CodePreparation.Prepared(code, hasher.Hash(code.Value));
        }

        throw new InvalidOperationException("A drawn code repeated a code the challenge holds twice in a row.");
    }

    /// <summary>
    /// Records the prepared code as the live code, sent at <paramref name="recordedAt"/> (#395: the instant
    /// the caller read once every lock of its unit of work was held).
    /// </summary>
    /// <param name="challenge">The challenge <see cref="Prepare"/> was given, unchanged since.</param>
    /// <param name="prepared">What <see cref="Prepare"/> returned.</param>
    /// <param name="preparedAt">The instant <see cref="Prepare"/> was given.</param>
    /// <param name="recordedAt">The code's sending instant.</param>
    /// <returns>The code to send.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="recordedAt"/> is earlier than <paramref name="preparedAt"/>: the clock stepped back,
    /// and nothing of the challenge was changed. Every limit only ceases to refuse as time passes, so a
    /// later instant refuses nothing <see cref="Prepare"/> accepted; an earlier one could.
    /// </exception>
    public static IssueCodeOutcome.Sent Record(CodeChallenge challenge, CodePreparation.Prepared prepared, DateTimeOffset preparedAt, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        ArgumentNullException.ThrowIfNull(prepared);

        if (recordedAt < preparedAt)
            throw new InvalidOperationException("The clock stepped back between preparing and recording a code.");

        challenge.Issue(prepared.Hash, recordedAt);
        return new IssueCodeOutcome.Sent(prepared.Code);
    }

    /// <summary>The hashes a new code must not repeat: the live one, and the replaced ones within the hour at <paramref name="at"/>.</summary>
    private static List<string> HeldHashes(CodeChallenge challenge, DateTimeOffset at)
    {
        var held = challenge.Replaced
            .Where(replaced => at - replaced.SentAt < CodeChallenge.RollingHour)
            .Select(replaced => replaced.Hash)
            .ToList();
        if (challenge.Live is { } live)
            held.Add(live.Hash);

        return held;
    }
}

/// <summary>What <see cref="IssueCodeHandler.Prepare"/> comes to.</summary>
internal abstract record CodePreparation
{
    private CodePreparation()
    {
    }

    /// <summary>A limit refuses the code; nothing was drawn or hashed.</summary>
    /// <param name="Outcome">The refusal, with when to try again.</param>
    internal sealed record Refused(IssueCodeOutcome Outcome) : CodePreparation;

    /// <summary>A code drawn and hashed, not recorded yet.</summary>
    /// <param name="Code">The code to send; it prints as a placeholder.</param>
    /// <param name="Hash">Its hash.</param>
    internal sealed record Prepared(SignInCode Code, string Hash) : CodePreparation;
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
