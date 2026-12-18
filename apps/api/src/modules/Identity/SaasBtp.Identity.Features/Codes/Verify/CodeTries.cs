using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Codes.Verify;

/// <summary>
/// The verification of contact codes under the limit on code tries per client address (ADR-ARCH-076): every handler
/// that takes a contact code verifies it through this, never through <see cref="VerifyCodeHandler"/> directly. It
/// holds the current request's place, in its DI scope: reserved by <see cref="Admit"/> before any challenge is
/// held, taken by the request's wrong code, freed when the try ends with none (<see cref="End"/>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="VerifyCodeHandler"/> stays what it is, reading nothing but the clock and the hasher (BP002-R2); this
/// counts against the address each code it answers by raising the contact's failure count, the one that locks the
/// contact included, and nothing else (decision 1).
/// </para>
/// <para>
/// Each handler admits once per request, before holding its challenges, and ends the try once its last code is
/// verified (<see cref="End"/>), so that what the request does next, waiting for an account's row or sending its
/// notices, keeps no place from others at the address. A try the handler did not end, its verification having
/// failed, ends with the scope; each <see cref="Admit"/> ends the scope's previous one too.
/// </para>
/// <para>
/// A try counts at most one wrong code: every route answers the first faulty code and verifies none after it
/// (contract.md §3.2), and a code is verified only in an admitted try, none after a wrong one in it (decision 4). A
/// count stands when the request's unit of work rolls back (fail closed).
/// </para>
/// </remarks>
internal sealed class CodeTries(ICodeTryLimit limit, IClientAddress client, VerifyCodeHandler verifier) : IDisposable
{
    private CodeTryReservation.Reserved? _reserved;
    private bool _wrong;

    /// <summary>Ends the scope's previous try, then reserves a place for the request's client address.</summary>
    /// <returns>
    /// Null when the place is reserved; otherwise the moment to retry at (<see cref="CodeTryReservation.Refused"/>):
    /// the caller holds no challenge, verifies no code, and answers as it answers a locked contact, with that moment
    /// (decision 3).
    /// </returns>
    public DateTimeOffset? Admit()
    {
        End();

        switch (limit.TryReserve(client.Current))
        {
            case CodeTryReservation.Reserved reserved:
                _reserved = reserved;
                return null;

            case CodeTryReservation.Refused refused:
                return refused.RetryAt;

            default:
                throw new InvalidOperationException("A reservation came to an outcome the code tries do not answer.");
        }
    }

    /// <summary>Verifies <paramref name="entered"/> as <see cref="VerifyCodeHandler.Handle(CodeChallenge, string)"/> does, in the admitted try.</summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <param name="entered">The code as entered.</param>
    /// <returns>What the entry comes to.</returns>
    /// <exception cref="InvalidOperationException">The try was not admitted, or a wrong code was counted in it already.</exception>
    public VerifyCodeOutcome Handle(CodeChallenge challenge, string? entered) =>
        Counting(challenge, () => verifier.Handle(challenge, entered));

    /// <summary>Verifies <paramref name="entered"/> as <see cref="VerifyCodeHandler.HandleKeepingReplaced"/> does, in the admitted try.</summary>
    /// <param name="challenge">The contact's challenge.</param>
    /// <param name="entered">The code as entered.</param>
    /// <returns>What the entry comes to.</returns>
    /// <exception cref="InvalidOperationException">The try was not admitted, or a wrong code was counted in it already.</exception>
    public VerifyCodeOutcome HandleKeepingReplaced(CodeChallenge challenge, string? entered) =>
        Counting(challenge, () => verifier.HandleKeepingReplaced(challenge, entered));

    /// <summary>
    /// Ends the try, the request's last code being verified: frees its place when it counted no wrong code. Ending a
    /// try that has ended, or that was refused, does nothing.
    /// </summary>
    public void End()
    {
        if (_reserved is { } reserved && !_wrong)
            limit.Free(reserved);
        _reserved = null;
        _wrong = false;
    }

    /// <summary>Ends the try with the request's scope, when its handler did not.</summary>
    public void Dispose() => End();

    private VerifyCodeOutcome Counting(CodeChallenge challenge, Func<VerifyCodeOutcome> verify)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        if (_reserved is null)
            throw new InvalidOperationException("A contact code was verified in a request that reserved no try for its client address (ADR-ARCH-076).");
        if (_wrong)
            throw new InvalidOperationException("A contact code was verified after a wrong one in the same request (ADR-ARCH-076 decision 4).");

        var failures = challenge.ConsecutiveFailures;
        var outcome = verify();
        if (challenge.ConsecutiveFailures == failures + 1)
        {
            _wrong = true;
            limit.Count(_reserved);
        }
        return outcome;
    }
}
